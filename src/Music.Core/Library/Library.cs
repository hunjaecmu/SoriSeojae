using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Music.Core.Library;

public sealed record MusicFolder(long Id, string Path, bool Online, int Tracks);
public sealed record Album(long Id, string Title, string? Artist, string? Date, string? Added, Quality Quality, int Tracks, TimeSpan Duration, string? Cover, bool Compilation = false);
/// <param name="Source">플레이리스트 폴더의 곡이면 태그에 적힌 원래 앨범. 앨범은 폴더 이름이다.</param>
public sealed record Track(long Id, string Path, string Title, string? Artist, long AlbumId, string AlbumTitle, string? Date, int Disc, int Number,
    TimeSpan Duration, string Codec, int SampleRate, int Bits, int Bitrate, Quality Quality, bool Online, string Added, string? Source = null, string? SourceArtist = null);
/// <summary>앨범을 묶어 보는 이름 하나. 아티스트, 작곡가, 장르에 함께 쓴다.</summary>
public sealed record Person(long Id, string Name, int Albums, int Tracks);
public sealed record SearchResult(IReadOnlyList<Album> Albums, IReadOnlyList<Person> Artists, IReadOnlyList<Person> Composers, IReadOnlyList<Track> Tracks);
public enum AlbumSort { Artist, Title, Date, Added }
public enum TrackSort { Title, Artist, Album, Added }
public enum GroupKind { Person, Composer, Genre }

/// <summary>음악 라이브러리. 음악 파일은 읽기만 하고, 정보는 따로 둔 폴더에 저장한다.</summary>
public sealed partial class Library : IDisposable
{
    public const string VariousArtists = "여러 아티스트";
    /// <summary>가나다순. 대소문자를 가리지 않고 숫자는 크기대로 놓는다.</summary>
    public static readonly StringComparer Korean = StringComparer.Create(CultureInfo.GetCultureInfo("ko-KR"), CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    readonly Db db;
    readonly Scanner scanner;
    readonly SemaphoreSlim scanning = new(1, 1);

    /// <param name="folder">library.db 와 표지 축소본을 둘 폴더</param>
    public Library(string folder)
    {
        CoverFolder = Directory.CreateDirectory(Path.Combine(folder, "art")).FullName;
        db = new Db(FileIn(folder));
        scanner = new Scanner(db, new Covers(CoverFolder));
    }

    public string CoverFolder { get; }

    static string FileIn(string folder) => Path.Combine(folder, "library.db");
    public static bool Exists(string folder) => File.Exists(FileIn(folder));
    /// <summary>마지막으로 쓴 때. 빈 -wal 은 읽기만 해도 생기므로 치지 않는다.</summary>
    public static DateTime Used(string folder) => new[] { FileIn(folder), FileIn(folder) + "-wal" }.Select(p => new FileInfo(p)).Where(f => f.Exists && f.Length > 0).Select(f => f.LastWriteTimeUtc).DefaultIfEmpty().Max();

    /// <summary>라이브러리, 표지, 설정을 다른 폴더에 베낀다. 열 수 없는 더 새로운 버전의 것이면 하지 않고 거짓을 돌려준다.</summary>
    public static bool Copy(string from, string to)
    {
        // library.db 가 있으면 다 베낀 것으로 본다. 도중에 꺼져도 다음에 처음부터 다시 하도록 맨 나중에 제 이름을 준다.
        string made = FileIn(to) + ".new";
        File.Delete(made);
        if (!Db.Copy(FileIn(from), made)) { File.Delete(made); return false; }
        var (art, covers) = (new DirectoryInfo(Path.Combine(from, "art")), Directory.CreateDirectory(Path.Combine(to, "art")).FullName);
        if (art.Exists) foreach (var f in art.EnumerateFiles()) f.CopyTo(Path.Combine(covers, f.Name), true);
        string settings = Path.Combine(from, "settings.json");
        if (File.Exists(settings)) File.Copy(settings, Path.Combine(to, "settings.json"), true);
        File.Move(made, FileIn(to));
        return true;
    }

    // ── 폴더 ─────────────────────────────────────────────

    public IReadOnlyList<MusicFolder> Folders()
    {
        using var c = db.Open();
        return c.All("SELECT id, path, online, (SELECT count(*) FROM tracks WHERE folder=folders.id AND missing=0) FROM folders ORDER BY id",
            r => new MusicFolder(r.GetInt64(0), r.GetString(1), r.GetBoolean(2), r.GetInt32(3)));
    }

    /// <summary>폴더를 등록한다. 훑는 것은 <see cref="Scan"/> 이 한다.</summary>
    public void AddFolder(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("폴더를 찾을 수 없습니다: " + path);
        lock (db.Writing)
        {
            using var c = db.Open();
            using var t = c.BeginTransaction();
            var all = c.All("SELECT id, path FROM folders", r => (Id: r.GetInt64(0), Path: r.GetString(1)));
            if (all.Any(f => Inside(path, f.Path))) throw new InvalidOperationException("이미 등록한 폴더이거나 그 안에 있는 폴더입니다.");
            long id = c.One<long>("INSERT INTO folders(path) VALUES($0) RETURNING id", path);
            // 등록한 폴더의 위 폴더를 넣으면 합친다. 이미 읽은 곡은 그대로 옮긴다.
            foreach (var f in all.Where(f => Inside(f.Path, path)))
            {
                c.Run("UPDATE tracks SET folder=$1 WHERE folder=$0", f.Id, id);
                c.Run("DELETE FROM folders WHERE id=$0", f.Id);
            }
            t.Commit();
        }
    }

    static bool Inside(string path, string parent) =>
        path.Equals(parent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>등록을 해제한다. 라이브러리에서만 빠지고 음악 파일은 그대로다.</summary>
    public void RemoveFolder(long id)
    {
        lock (db.Writing)
        {
            using var c = db.Open();
            using var t = c.BeginTransaction();
            c.Run("DELETE FROM folders WHERE id=$0", id);
            t.Commit();
            Scanner.Summarize(c);
        }
    }

    /// <summary>모든 폴더에서 바뀐 것만 다시 읽는다. 이미 훑는 중이면 끝난 뒤에 시작한다.</summary>
    public async Task<ScanResult> Scan(IProgress<ScanProgress>? progress = null, CancellationToken cancel = default)
    {
        await scanning.WaitAsync(cancel).ConfigureAwait(false);
        try { return await Task.Run(() => scanner.Run(progress, cancel), cancel).ConfigureAwait(false); }
        finally { scanning.Release(); }
    }

    /// <summary>읽지 못해 건너뛴 파일과 이유</summary>
    public IReadOnlyList<(string Path, string Reason)> Skipped()
    {
        using var c = db.Open();
        return c.All("SELECT path, reason FROM skipped ORDER BY path", r => (r.GetString(0), r.GetString(1)));
    }

    // ── 둘러보기 ─────────────────────────────────────────

    const string AlbumColumns = "a.id, a.title, a.artist, a.date, a.added, a.quality, a.tracks, a.duration, a.cover, coalesce((SELECT yes FROM compilations WHERE key=a.key), a.compilation>0)";
    static Album ToAlbum(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.Text(2), r.Text(3), r.Text(4), (Quality)r.GetInt32(5), r.GetInt32(6), TimeSpan.FromMilliseconds(r.GetInt64(7)), r.Text(8), r.GetBoolean(9));

    const string TrackSelect = "SELECT t.id, t.path, t.title, t.artist, t.album, a.title, t.date, t.disc, t.track, t.duration, t.codec, t.rate, t.bits, t.bitrate, t.quality, f.online, t.added, t.source, t.source_artist FROM tracks t JOIN albums a ON a.id=t.album JOIN folders f ON f.id=t.folder WHERE t.missing=0 ";
    static Track ToTrack(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.Text(3), r.GetInt64(4), r.GetString(5), r.Text(6), r.GetInt32(7), r.GetInt32(8),
        TimeSpan.FromMilliseconds(r.GetInt64(9)), r.GetString(10), r.GetInt32(11), r.GetInt32(12), r.GetInt32(13), (Quality)r.GetInt32(14), r.GetBoolean(15), r.GetString(16), r.Text(17), r.Text(18));

    public IReadOnlyList<Album> Albums(AlbumSort sort = AlbumSort.Artist)
    {
        using var c = db.Open();
        return Sort(c.All($"SELECT {AlbumColumns} FROM albums a WHERE a.tracks>0", ToAlbum), sort);
    }

    public static IReadOnlyList<Album> Sort(IEnumerable<Album> all, AlbumSort sort) => (sort switch
    {
        AlbumSort.Title => all.OrderBy(a => a.Title, Korean).ThenBy(a => a.Artist, Korean),
        AlbumSort.Date => all.OrderByDescending(a => a.Date, StringComparer.Ordinal).ThenBy(a => a.Title, Korean),
        AlbumSort.Added => all.OrderByDescending(a => a.Added, StringComparer.Ordinal).ThenBy(a => a.Title, Korean),
        _ => all.OrderBy(a => a.Artist == null).ThenBy(a => a.Artist, Korean).ThenBy(a => a.Date, StringComparer.Ordinal).ThenBy(a => a.Title, Korean),
    }).ToArray();

    public static IReadOnlyList<Track> Sort(IEnumerable<Track> all, TrackSort sort) => (sort switch
    {
        TrackSort.Artist => all.OrderBy(t => t.Artist == null).ThenBy(t => t.Artist, Korean).ThenBy(t => t.AlbumTitle, Korean).ThenBy(t => t.AlbumId).ThenBy(t => t.Disc).ThenBy(t => t.Number),
        TrackSort.Album => all.OrderBy(t => t.AlbumTitle, Korean).ThenBy(t => t.AlbumId).ThenBy(t => t.Disc).ThenBy(t => t.Number),
        TrackSort.Added => all.OrderByDescending(t => t.Added, StringComparer.Ordinal).ThenBy(t => t.AlbumTitle, Korean).ThenBy(t => t.AlbumId).ThenBy(t => t.Disc).ThenBy(t => t.Number),
        _ => all.OrderBy(t => t.Title, Korean),
    }).ToArray();

    /// <summary>앨범의 곡. 같은 곡이 여러 폴더에 있으면 음질이 가장 좋은 것 하나만 보인다.</summary>
    public IReadOnlyList<Track> AlbumTracks(long album)
    {
        using var c = db.Open();
        return c.All(TrackSelect + "AND t.album=$0 AND t.copy=0 ORDER BY t.disc, t.track, t.path", ToTrack, album);
    }

    /// <summary>앨범 아티스트. 앨범 아티스트가 없는 곡은 곡 아티스트를 쓴다.</summary>
    public IReadOnlyList<Person> Artists()
    {
        using var c = db.Open();
        return People(c, "").OrderBy(p => p.Name, Korean).ToArray();
    }

    /// <summary>한 곡에라도 아티스트나 앨범 아티스트로 적힌 사람 모두</summary>
    public IReadOnlyList<Person> Everyone()
    {
        using var c = db.Open();
        return c.All("SELECT p.id, p.name, count(DISTINCT t.album), count(DISTINCT t.id) FROM people p JOIN track_people x ON x.person=p.id AND x.role<2 JOIN tracks t ON t.id=x.track AND t.missing=0 GROUP BY p.id", ToPerson);
    }

    static List<Person> People(SqliteConnection c, string where, params object?[] values) => c.All($"""
        SELECT p.id, p.name, count(DISTINCT t.album), count(DISTINCT t.id) FROM people p JOIN track_people x ON x.person=p.id JOIN tracks t ON t.id=x.track AND t.missing=0
        WHERE (x.role=1 OR x.role=0 AND NOT EXISTS(SELECT 1 FROM track_people y WHERE y.track=t.id AND y.role=1)) {where} GROUP BY p.id
        """, ToPerson, values);

    public IReadOnlyList<Person> Composers()
    {
        using var c = db.Open();
        return c.All("SELECT p.id, p.name, count(DISTINCT t.album), count(*) FROM people p JOIN track_people x ON x.person=p.id AND x.role=2 JOIN tracks t ON t.id=x.track AND t.missing=0 GROUP BY p.id", ToPerson)
            .OrderBy(p => p.Name, Korean).ToArray();
    }

    /// <summary>장르. 장르가 적히지 않은 곡이 있으면 번호 0 으로 맨 뒤에 넣는다.</summary>
    public IReadOnlyList<Person> Genres()
    {
        using var c = db.Open();
        var all = c.All("SELECT g.id, g.name, count(DISTINCT t.album), count(*) FROM genres g JOIN track_genres x ON x.genre=g.id JOIN tracks t ON t.id=x.track AND t.missing=0 GROUP BY g.id", ToPerson)
            .OrderBy(g => g.Name, Korean).ToList();
        var none = c.All($"SELECT 0, '장르 없음', count(DISTINCT t.album), count(*) FROM tracks t WHERE t.missing=0 AND {In(GroupKind.Genre, 0)}", ToPerson)[0];
        if (none.Tracks > 0) all.Add(none);
        return all;
    }

    static Person ToPerson(SqliteDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3));

    static string In(GroupKind kind, long id) => kind switch
    {
        GroupKind.Genre when id == 0 => "t.id NOT IN (SELECT track FROM track_genres)",
        GroupKind.Genre => "t.id IN (SELECT track FROM track_genres WHERE genre=$0)",
        GroupKind.Composer => "t.id IN (SELECT track FROM track_people WHERE person=$0 AND role=2)",
        _ => "t.id IN (SELECT track FROM track_people WHERE person=$0)",
    };

    /// <summary>묶음에 든 곡 전체. 앨범 순서로 놓는다.</summary>
    public IReadOnlyList<Track> TracksBy(long id, GroupKind kind = GroupKind.Person)
    {
        using var c = db.Open();
        return Sort(c.All($"{TrackSelect} AND t.copy=0 AND {In(kind, id)}", ToTrack, id), TrackSort.Album);
    }

    /// <summary>묶음의 곡이 든 앨범. 사람이면 다른 앨범에 참여한 것까지</summary>
    public IReadOnlyList<Album> AlbumsBy(long id, GroupKind kind = GroupKind.Person)
    {
        using var c = db.Open();
        return c.All($"SELECT {AlbumColumns} FROM albums a WHERE a.tracks>0 AND a.id IN (SELECT t.album FROM tracks t WHERE t.missing=0 AND {In(kind, id)})", ToAlbum, id)
            .OrderByDescending(a => a.Date, StringComparer.Ordinal).ThenBy(a => a.Title, Korean).ToArray();
    }

    public IReadOnlyList<Track> Tracks()
    {
        using var c = db.Open();
        return Sort(c.All(TrackSelect, ToTrack), TrackSort.Title);
    }

    // ── 검색 ─────────────────────────────────────────────

    /// <summary>띄어쓰기로 나눈 낱말이 모두 들어 있는 것을 찾는다. 이름이 정확히 같거나 그 말로 시작하는 것이 앞에 온다. 한글은 초성만 적어도 된다.</summary>
    public SearchResult Search(string query, int limit = 50)
    {
        var terms = TextTools.Terms(query);
        if (terms.Length == 0) return new([], [], [], []);
        string whole = string.Concat(terms);
        object?[] values = [.. terms, whole, limit];
        // 초성이 있을 때만 우리 함수로 찾는다. 내장 함수보다 느리다.
        bool lead = TextTools.HasLead(whole);
        string find = lead ? "lead" : "instr";
        string All(string column) => string.Join(" AND ", terms.Select((_, i) => $"{find}({column},${i})>0"));
        string rank = $"CASE {find}({{0}},${terms.Length}) WHEN 0 THEN 3 WHEN 1 THEN length({{0}})>length(${terms.Length}) ELSE 2 END";
        string tail = $" LIMIT ${terms.Length + 1}";

        // 곡이 많으면 네 가지를 차례로 찾는 시간이 느껴지므로 함께 찾는다.
        Task<List<T>> Find<T>(string sql, Func<SqliteDataReader, T> map) => Task.Run(() =>
        {
            using var c = db.Open();
            if (lead) c.CreateFunction("lead", (string text, string term) => TextTools.Find(text, term), isDeterministic: true);
            return c.All(sql, map, values);
        });
        var albums = Find($"SELECT {AlbumColumns} FROM albums a WHERE a.tracks>0 AND {All("a.search")} ORDER BY {string.Format(rank, "substr(a.search,1,instr(a.search,char(10))-1)")}, a.tracks DESC, a.title{tail}", ToAlbum);
        Task<List<Person>> Role(int role) => Find($"""
            SELECT p.id, p.name, count(DISTINCT t.album), count(DISTINCT t.id) FROM people p JOIN track_people x ON x.person=p.id AND {(role == 2 ? "x.role=2" : "x.role<2")} JOIN tracks t ON t.id=x.track AND t.missing=0
            WHERE {All("p.key")} GROUP BY p.id ORDER BY {string.Format(rank, "p.key")}, 4 DESC{tail}
            """, ToPerson);
        var (artists, composers) = (Role(0), Role(2));
        var tracks = Find($"{TrackSelect} AND {All("t.search")} ORDER BY {string.Format(rank, "t.title_key")}, t.title, t.quality DESC{tail}", ToTrack);
        Task.WaitAll(albums, artists, composers, tracks);
        return new(albums.Result, artists.Result, composers.Result, tracks.Result);
    }

    public void Dispose() => db.Close();
}
