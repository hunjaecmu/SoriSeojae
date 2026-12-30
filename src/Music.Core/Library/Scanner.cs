using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Music.Core.Library;

public enum ScanStep { Listing, Reading, Covers }
public sealed record ScanProgress(ScanStep Step, int Done, int Total);
public sealed record ScanResult(int Added, int Updated, int Missing, int Skipped, int Unchanged, IReadOnlyList<string> OfflineFolders, TimeSpan Elapsed);

/// <summary>등록한 폴더를 훑어 바뀐 것만 다시 읽는다.</summary>
sealed class Scanner(Db db, Covers covers)
{
    sealed record Known(long Id, long Size, long Modified, long Rules, bool Missing);
    sealed record Found(string Path, long Size, long Modified, long Folder, Known? Known);

    public ScanResult Run(IProgress<ScanProgress>? progress, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        using var c = db.Open();
        var offline = new List<string>();
        var changed = new List<Found>();
        int unchanged = 0, missing = 0, listed = 0;
        bool switched = false;

        foreach (var (folder, root) in c.All("SELECT id, path FROM folders ORDER BY id", r => (r.GetInt64(0), r.GetString(1))))
        {
            var known = c.All("SELECT path, id, size, modified, rules, missing FROM tracks WHERE folder=$0",
                r => (Path: r.GetString(0), Known: new Known(r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetBoolean(5))), folder)
                .ToDictionary(x => x.Path, x => x.Known, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<long>();
            var unread = new List<string>(); // 열지 못한 하위 폴더. 그 안의 곡은 사라졌다고 보지 않는다
            bool online = List(root, root, unread, f =>
            {
                cancel.ThrowIfCancellationRequested();
                if (++listed % 500 == 0) progress?.Report(new(ScanStep.Listing, listed, 0));
                var k = known.GetValueOrDefault(f.FullName);
                if (k != null) seen.Add(k.Id);
                long size = f.Length, modified = f.LastWriteTimeUtc.Ticks;
                if (k is { Missing: false } && k.Size == size && k.Modified == modified && k.Rules == TagReader.Rules) unchanged++;
                else changed.Add(new(f.FullName, size, modified, folder, k));
            });

            lock (db.Writing)
            {
                using var t = c.BeginTransaction();
                switched |= c.One<long>("SELECT online FROM folders WHERE id=$0", folder) != (online ? 1 : 0);
                c.Run("UPDATE folders SET online=$1, scanned=CASE WHEN $1 THEN $2 ELSE scanned END WHERE id=$0", folder, online, Now());
                if (online)
                {
                    c.Run("DELETE FROM skipped WHERE folder=$0", folder);
                    foreach (var (path, k) in known)
                    {
                        if (seen.Contains(k.Id) || k.Missing || unread.Any(u => path.StartsWith(u + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) continue;
                        // 지우지 않고 표시만 한다. 파일이 돌아오면 즐겨찾기와 재생목록도 그대로 살아난다.
                        c.Run("UPDATE tracks SET missing=1 WHERE id=$0", k.Id);
                        missing++;
                    }
                    foreach (var u in unread) c.Run("INSERT OR REPLACE INTO skipped VALUES($0,$1,$2)", u, folder, "폴더를 열 수 없음");
                }
                else offline.Add(root);
                t.Commit();
            }
        }

        var (added, updated, skipped) = ReadAll(c, changed, progress, cancel);
        if (added + updated + missing > 0 || skipped > 0 || switched || c.One<long>("SELECT EXISTS(SELECT 1 FROM albums WHERE compilation<0)") > 0) lock (db.Writing) Summarize(c);
        MakeCovers(c, progress, cancel);
        return new(added, updated, missing, skipped, unchanged, offline, clock.Elapsed);
    }

    internal static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");

    /// <summary>하위 폴더까지 음악 파일을 찾는다. 이 폴더 자체를 열지 못하면 false.</summary>
    static bool List(string root, string dir, List<string> unread, Action<FileInfo> found)
    {
        FileSystemInfo[] all;
        try { all = new DirectoryInfo(dir).GetFileSystemInfos(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (dir != root) unread.Add(dir);
            return false;
        }
        foreach (var x in all)
        {
            // 링크는 따라가지 않는다. 같은 곳을 끝없이 돌 수 있다.
            if (x is DirectoryInfo d)
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) == 0 && (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != (FileAttributes.Hidden | FileAttributes.System))
                    List(root, d.FullName, unread, found);
            }
            else if (x is FileInfo f && TagReader.IsMusic(f.Name) && !f.Name.StartsWith("._")) found(f); // "._" 는 맥이 남기는 부속 파일
        }
        return true;
    }

    (int Added, int Updated, int Skipped) ReadAll(SqliteConnection c, List<Found> files, IProgress<ScanProgress>? progress, CancellationToken cancel)
    {
        int added = 0, updated = 0, skipped = 0, done = 0;
        var writer = new Writer(c);
        using var queue = new BlockingCollection<(int Index, Found File, TrackTags? Tags, string? Error)>(1000);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var reading = Task.Run(() =>
        {
            try
            {
                var o = new ParallelOptions { MaxDegreeOfParallelism = TagReader.CanRunParallel ? Math.Clamp(Environment.ProcessorCount / 2, 2, 8) : 1, CancellationToken = stop.Token };
                Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, files.Count), EnumerablePartitionerOptions.NoBuffering), o, i =>
                {
                    var f = files[i];
                    try { queue.Add((i, f, TagReader.Read(f.Path), null), stop.Token); }
                    catch (Exception e) when (e is not OperationCanceledException) { queue.Add((i, f, null, Errors.Text(e)), stop.Token); }
                });
            }
            finally { queue.CompleteAdding(); }
        });
        try
        {
            // 동시에 읽되 저장은 파일 순서대로 한다. 대소문자만 다른 이름은 먼저 저장한 쪽을 쓰므로, 순서가 같아야 결과도 늘 같다.
            var waiting = new Dictionary<int, (int Index, Found File, TrackTags? Tags, string? Error)>();
            while (queue.TryTake(out var taken, Timeout.Infinite, cancel))
            {
                waiting.Add(taken.Index, taken);
                if (waiting.Count >= 300 && waiting.ContainsKey(done)) Flush();
            }
            reading.GetAwaiter().GetResult();
            Flush();

            void Flush()
            {
                // 묶음마다 확정하므로 중간에 멈춰도 읽은 만큼은 남고, 화면의 조회도 오래 막지 않는다.
                lock (db.Writing)
                {
                    using var t = c.BeginTransaction();
                    while (waiting.Remove(done, out var x))
                    {
                        if (x.Tags is { } tags)
                        {
                            writer.Save(x.File.Known?.Id, x.File.Folder, x.File.Size, x.File.Modified, tags, Now());
                            if (x.File.Known == null) added++; else updated++;
                            if (tags.Warning is { } w) c.Run("INSERT OR REPLACE INTO skipped VALUES($0,$1,$2)", x.File.Path, x.File.Folder, w);
                        }
                        else
                        {
                            skipped++;
                            c.Run("INSERT OR REPLACE INTO skipped VALUES($0,$1,$2)", x.File.Path, x.File.Folder, x.Error);
                            if (x.File.Known is { } k) c.Run("UPDATE tracks SET missing=1 WHERE id=$0", k.Id);
                        }
                        done++;
                    }
                    t.Commit();
                }
                progress?.Report(new(ScanStep.Reading, done, files.Count));
            }
        }
        catch
        {
            stop.Cancel();
            try { reading.Wait(CancellationToken.None); } catch (AggregateException) { }
            lock (db.Writing) Summarize(c); // 멈춰도 읽은 만큼은 앨범으로 보이게
            throw;
        }
        return (added, updated, skipped);
    }

    /// <summary>앨범의 대표 정보를 곡에서 다시 계산한다.</summary>
    public static void Summarize(SqliteConnection c)
    {
        using var t = c.BeginTransaction();
        c.Run("DELETE FROM albums WHERE id NOT IN (SELECT album FROM tracks)");
        MarkCopies(c);
        c.Run("UPDATE albums SET tracks=0 WHERE id NOT IN (SELECT album FROM tracks WHERE missing=0)");
        c.Run("""
            UPDATE albums SET tracks=s.n, duration=s.d, quality=s.q, added=s.a, date=s.y
            FROM (SELECT album, count(*) n, sum(duration) d, min(quality) q, min(added) a, min(date) y FROM tracks WHERE missing=0 AND copy=0 GROUP BY album) s
            WHERE s.album=albums.id
            """);
        c.Run("UPDATE albums SET date=NULL WHERE key LIKE 'p|%'"); // 곡마다 나온 해가 다르다

        // 앨범 아티스트가 없으면 곡 아티스트가 모두 같을 때 그 이름, 아니면 "여러 아티스트"로 한다.
        var owners = new Dictionary<long, string>();
        foreach (var (album, artist, real) in c.All("""
            SELECT t.album, coalesce(aa.names, t.artist), aa.names IS NOT NULL AND t.source IS NULL FROM tracks t
            LEFT JOIN (SELECT track, group_concat(name, ', ' ORDER BY position) names FROM track_people JOIN people ON people.id=person WHERE role=1 GROUP BY track) aa ON aa.track=t.id
            WHERE coalesce(aa.names, t.artist) IS NOT NULL ORDER BY t.missing, t.disc, t.track, t.path
            """, r => (r.GetInt64(0), r.GetString(1), r.GetBoolean(2))))
        {
            if (!owners.TryGetValue(album, out var had)) owners[album] = artist;
            else if (!real && TextTools.Key(had) != TextTools.Key(artist)) owners[album] = Library.VariousArtists;
        }
        var mixed = Recitals(c, owners);
        using var set = c.Command("UPDATE albums SET artist=$1, search=$2, compilation=$3 WHERE id=$0", 0L, "", "", 0);
        foreach (var (id, title, key) in c.All("SELECT id, title, key FROM albums", r => (r.GetInt64(0), r.GetString(1), r.GetString(2))))
        {
            string? artist = owners.GetValueOrDefault(id);
            set.Parameters[0].Value = id;
            set.Parameters[1].Value = (object?)artist ?? DBNull.Value;
            set.Parameters[2].Value = TextTools.Key(title) + "\n" + TextTools.Key(artist ?? "");
            set.Parameters[3].Value = key.StartsWith("p|", StringComparison.Ordinal) || AlbumRules.Various(artist) || mixed.Contains(id) ? 1 : 0;
            set.ExecuteNonQuery();
        }
        c.Run("DELETE FROM people WHERE id NOT IN (SELECT person FROM track_people)");
        c.Run("DELETE FROM genres WHERE id NOT IN (SELECT genre FROM track_genres)");
        t.Commit();
    }

    static readonly Lazy<Classical.Matcher> matcher = new(() => new(Classical.Guide.Default));

    /// <summary>클래식 작곡가가 세 명 이상 섞인 앨범. 한 연주자의 소품집도 컴필레이션으로 본다.</summary>
    static HashSet<long> Recitals(SqliteConnection c, Dictionary<long, string> owners)
    {
        var tracks = c.All("""
            SELECT t.album, t.title, t.artist, coalesce(t.source, a.title), t.source_artist, t.path,
                (SELECT group_concat(p.name, ' / ') FROM track_people x JOIN people p ON p.id=x.person WHERE x.track=t.id AND x.role=2)
            FROM tracks t JOIN albums a ON a.id=t.album WHERE t.missing=0 AND a.tracks>2
            """, r => (Album: r.GetInt64(0), Title: r.GetString(1), Artist: r.Text(2), Name: r.GetString(3), Owner: r.Text(4), Path: r.GetString(5), Composer: r.Text(6)));
        return tracks.AsParallel().Select(t => (t.Album, matcher.Value.Find(t.Title, t.Artist, t.Name, t.Owner ?? owners.GetValueOrDefault(t.Album), t.Path, t.Composer)?.Composer.Key))
            .Where(x => x.Key != null).AsEnumerable().Distinct().GroupBy(x => x.Album).Where(g => g.Count() >= 3).Select(g => g.Key).ToHashSet();
    }

    /// <summary>
    /// 같은 앨범의 같은 곡이 여러 폴더에 있으면 가장 좋은 것만 남기고 나머지에 표시한다.
    /// 번호와 제목이 같아도 같은 폴더에 있거나 길이가 3초 넘게 다르면 다른 곡이다. 다만 플레이리스트 폴더의 번호는 곡마다 하나이므로 같은 폴더에서도 두 번 받은 것이다.
    /// </summary>
    static void MarkCopies(SqliteConnection c)
    {
        var copies = new List<long>();
        foreach (var g in c.All("""
            SELECT t.id, t.path, t.duration, t.album, t.disc, t.track, t.title_key, t.source IS NOT NULL AND t.track>0 FROM tracks t JOIN folders f ON f.id=t.folder WHERE t.missing=0
            ORDER BY f.online DESC, t.quality DESC, t.rate*max(16, t.bits) DESC, t.bitrate DESC, t.path
            """, r => (Id: r.GetInt64(0), Folder: Path.GetDirectoryName(r.GetString(1))!, Length: r.GetInt64(2), Key: (r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6)), Listed: r.GetBoolean(7))).GroupBy(x => x.Key))
        {
            var kept = new List<(long, string Folder, long Length)>();
            foreach (var x in g)
                if (kept.Any(k => (x.Listed || k.Folder != x.Folder) && Math.Abs(k.Length - x.Length) <= 3000)) copies.Add(x.Id);
                else kept.Add((x.Id, x.Folder, x.Length));
        }
        c.Run("UPDATE tracks SET copy=0 WHERE copy=1");
        foreach (long id in copies) c.Run("UPDATE tracks SET copy=1 WHERE id=$0", id);
    }

    void MakeCovers(SqliteConnection c, IProgress<ScanProgress>? progress, CancellationToken cancel)
    {
        var tracks = c.All("""
            SELECT t.album, t.path FROM tracks t JOIN albums a ON a.id=t.album JOIN folders f ON f.id=t.folder
            WHERE a.cover_checked=0 AND t.missing=0 AND f.online=1 ORDER BY t.album, t.disc, t.track, t.path
            """, r => (Album: r.GetInt64(0), Path: r.GetString(1)));
        if (tracks.Count == 0) return;
        // 여러 앨범의 곡이 섞인 폴더에서는 폴더 그림이 누구 것인지 알 수 없으므로 쓰지 않는다.
        var shared = c.All("SELECT album, path FROM tracks WHERE missing=0", r => (Album: r.GetInt64(0), Path: r.GetString(1)))
            .GroupBy(x => Path.GetDirectoryName(x.Path)!).Where(g => g.Select(x => x.Album).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var albums = tracks.GroupBy(x => x.Album, x => x.Path).ToArray();
        int done = 0;
        foreach (var chunk in albums.Chunk(100))
        {
            var made = new ConcurrentBag<(long Album, string? Cover)>();
            Parallel.ForEach(chunk, new ParallelOptions { MaxDegreeOfParallelism = TagReader.CanRunParallel ? Math.Clamp(Environment.ProcessorCount / 2, 2, 8) : 1, CancellationToken = cancel },
                a => { var list = a.ToArray(); made.Add((a.Key, covers.Make(list, !shared.Contains(Path.GetDirectoryName(list[0])!)))); });
            lock (db.Writing)
            {
                using var t = c.BeginTransaction();
                foreach (var (album, cover) in made) c.Run("UPDATE albums SET cover=$1, cover_checked=1 WHERE id=$0", album, cover);
                t.Commit();
            }
            progress?.Report(new(ScanStep.Covers, done += chunk.Length, albums.Length));
        }
        covers.Clean(c.All("SELECT DISTINCT cover FROM albums WHERE cover IS NOT NULL", r => r.GetString(0)).ToHashSet());
    }

    /// <summary>곡 하나를 저장한다. 같은 명령을 계속 다시 써서 빠르다.</summary>
    sealed class Writer(SqliteConnection c)
    {
        const string Columns = "folder, path, size, modified, rules, added, album, title, artist, date, disc, track, duration, codec, rate, bits, bitrate, quality, title_key, search, source, source_artist";
        readonly Dictionary<string, long> albums = [], people = [], genres = [];

        long Id(Dictionary<string, long> cache, string key, string find, string insert, params object?[] values)
        {
            if (cache.TryGetValue(key, out long id)) return id;
            id = c.One<long>(find, key);
            if (id == 0) id = c.One<long>(insert, [key, .. values]);
            return cache[key] = id;
        }

        public void Save(long? id, long folder, long size, long modified, TrackTags t, string now)
        {
            var (key, title) = AlbumRules.Album(t);
            // 플레이리스트의 순서는 파일 이름에 있다. 태그의 번호는 원래 앨범의 것이다.
            bool listed = AlbumRules.Playlist(t.Path) != null;
            if (listed) t = t with { Disc = 1, Track = TagReader.FromName(t.Path).Track };
            long album = Id(albums, key, "SELECT id FROM albums WHERE key=$0", "INSERT INTO albums(key, title) VALUES($0,$1) RETURNING id", title);
            if (id != null) c.Run("UPDATE albums SET cover_checked=0 WHERE id=(SELECT album FROM tracks WHERE id=$0)", id);
            c.Run("UPDATE albums SET cover_checked=0 WHERE id=$0", album);
            string artist = string.Join(", ", t.Artists.Length > 0 ? t.Artists : t.AlbumArtists);
            string search = string.Join('\n', new[] { t.Title, t.Album ?? "" }.Concat(t.Artists).Concat(t.AlbumArtists).Concat(t.Composers).Select(TextTools.Key));
            object?[] v = [folder, t.Path, size, modified, TagReader.Rules, now, album, t.Title, artist.Length > 0 ? artist : null, t.Date, t.Disc, t.Track,
                t.DurationMs, t.Codec, t.SampleRate, t.Bits, t.Bitrate, (int)t.Quality, TextTools.Key(t.Title), search, listed ? t.Album ?? "" : null, listed && t.AlbumArtists.Length > 0 ? string.Join(", ", t.AlbumArtists) : null];
            if (id == null) id = c.One<long>($"INSERT INTO tracks({Columns}) VALUES({string.Join(',', v.Select((_, i) => "$" + i))}) RETURNING id", v);
            else
            {
                // 추가한 날과 번호는 지킨다.
                c.Run($"UPDATE tracks SET missing=0, {string.Join(',', Columns.Split(", ").Select((n, i) => n == "added" ? "added=added" : $"{n}=${i}"))} WHERE id=${v.Length}", [.. v, id]);
                c.Run("DELETE FROM track_people WHERE track=$0", id);
                c.Run("DELETE FROM track_genres WHERE track=$0", id);
            }
            foreach (var (role, names) in new[] { (0, t.Artists), (1, t.AlbumArtists), (2, t.Composers) })
                for (int i = 0; i < names.Length; i++)
                {
                    long person = Id(people, TextTools.Key(names[i]), "SELECT id FROM people WHERE key=$0", "INSERT INTO people(key, name) VALUES($0,$1) RETURNING id", names[i]);
                    c.Run("INSERT OR IGNORE INTO track_people VALUES($0,$1,$2,$3)", id, person, role, i);
                }
            foreach (var g in t.Genres)
                c.Run("INSERT OR IGNORE INTO track_genres VALUES($0,$1)", id, Id(genres, TextTools.Key(g), "SELECT id FROM genres WHERE key=$0", "INSERT INTO genres(key, name) VALUES($0,$1) RETURNING id", g));
        }
    }
}
