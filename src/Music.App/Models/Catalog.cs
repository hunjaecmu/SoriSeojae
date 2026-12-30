using Music.Core.Library;
using Library = Music.Core.Library.Library;

namespace Music.App.Models;

/// <summary>화면에 보이는 라이브러리 전체. 훑기가 끝나면 통째로 새로 읽는다.</summary>
public sealed class Catalog(IReadOnlyList<Album> albums, IReadOnlyList<Person> artists, IReadOnlyList<Person> composers, IReadOnlyList<Person> genres, IReadOnlyList<Track> tracks, IReadOnlyList<FolderNode> folders)
{
    readonly Dictionary<string, Track> byPath = tracks.ToDictionary(t => t.Path, StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<long, Album> byId = albums.ToDictionary(a => a.Id);

    public static readonly Catalog Empty = new([], [], [], [], [], []);
    /// <summary>곡이 많으면 정렬까지 오래 걸리므로 나누어 함께 읽는다.</summary>
    public static async Task<Catalog> Load(Library library)
    {
        var (albums, artists, composers, genres) = (Task.Run(() => library.Albums()), Task.Run(library.Artists), Task.Run(library.Composers), Task.Run(library.Genres));
        var tracks = Task.Run(library.Tracks);
        var folders = tracks.ContinueWith(t => FolderNode.Build(library.Folders().Select(f => f.Path), t.Result), TaskContinuationOptions.OnlyOnRanToCompletion);
        await Task.WhenAll(albums, artists, composers, genres, tracks).ConfigureAwait(false);
        return new(albums.Result, artists.Result, composers.Result, genres.Result, tracks.Result, await folders.ConfigureAwait(false));
    }

    public IReadOnlyList<Album> Albums => albums;
    public IReadOnlyList<Person> Artists => artists;
    public IReadOnlyList<Person> Composers => composers;
    public IReadOnlyList<Person> Genres => genres;
    public IReadOnlyList<Track> Tracks => tracks;
    public IReadOnlyList<FolderNode> Folders => folders;
    public Track? Track(string? path) => path == null ? null : byPath.GetValueOrDefault(path);
    public Album? Album(long id) => byId.GetValueOrDefault(id);
}

/// <summary>곡 목록이 있는 화면. 머리의 재생 단추가 이 곡들을 재생한다.</summary>
public interface IRows { IReadOnlyList<TrackRow> Rows { get; } }

/// <summary>이름순으로 늘어놓아 첫 글자로 건너뛸 수 있는 화면</summary>
public interface IIndexed
{
    /// <summary>글자마다 그 글자로 시작하는 첫 줄. 목록에 나오는 차례대로</summary>
    IReadOnlyList<(string Letter, object Item)> Letters();

    static IReadOnlyList<(string, object)> Of<T>(IEnumerable<T> items, Func<T, string?> name) where T : class =>
        items.Where(i => !string.IsNullOrEmpty(name(i))).Select(i => (TextTools.Initial(name(i)), (object)i)).DistinctBy(x => x.Item1).ToArray();
}

/// <summary>곡 목록의 한 줄</summary>
public sealed class TrackRow(string path, Track? track, string number = "", long? queueId = null, long? itemId = null, string? note = null)
{
    public TrackRow(Track track, string number = "") : this(track.Path, track, number) { }

    public string Path => path;
    /// <summary>앨범에서 지금 고른 작품에 드는 줄</summary>
    public bool Marked { get; init; }
    public Track? Track => track;
    public string Number => number;
    /// <summary>대기열의 자리. 같은 곡이 두 번 들어 있을 때 구별한다.</summary>
    public long? QueueId => queueId;
    /// <summary>재생목록의 자리</summary>
    public long? ItemId => itemId;
    public string Title => track?.Title ?? System.IO.Path.GetFileNameWithoutExtension(path);
    public string Artist => track?.Artist ?? "";
    public string AlbumTitle => track?.AlbumTitle ?? "";
    public string Duration => track == null ? "" : Text.Time(track.Duration);
    /// <summary>음질. 재생 기록에서는 들은 때를 보인다.</summary>
    public string Quality => note ?? (track == null ? "" : Text.Quality(track));
    public bool Offline => track is not { Online: true };

    /// <summary>내용이 그대로면 앞의 목록을 돌려준다. 새 목록으로 바꾸면 고른 줄이 풀린다.</summary>
    public static IReadOnlyList<TrackRow> Keep(IReadOnlyList<TrackRow> before, IEnumerable<TrackRow> rows)
    {
        var now = rows.ToArray();
        return now.Length == before.Count && now.Zip(before).All(x => (x.First.Path, x.First.Track, x.First.Number, x.First.QueueId, x.First.ItemId, x.First.Quality) == (x.Second.Path, x.Second.Track, x.Second.Number, x.Second.QueueId, x.Second.ItemId, x.Second.Quality)) ? before : now;
    }
    public override string ToString() => Artist.Length > 0 ? $"{Title}, {Artist}" : Title; // 화면 낭독기가 읽는다
}

public static class Text
{
    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    public static string LongTime(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}시간 {t.Minutes}분" : $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))}분";
    public static string Summary(IReadOnlyList<TrackRow> rows) => rows.Count == 0 ? "" : $"{rows.Count:N0}곡  ·  {LongTime(TimeSpan.FromMilliseconds(rows.Sum(r => r.Track?.Duration.TotalMilliseconds ?? 0)))}";
    public static string When(DateTime t, DateTime now) => t.Date == now.Date ? $"오늘 {t:HH:mm}" : t.Date == now.Date.AddDays(-1) ? $"어제 {t:HH:mm}" : t.Year == now.Year ? $"{t:M월 d일 HH:mm}" : $"{t:yyyy-MM-dd}";
    public static string Rate(int hz) => $"{hz / 1000.0:0.#}kHz";
    /// <summary>CD 의 44.1kHz 에 견준 배수로 부르는 것이 관례다. 48kHz 계열도 같은 이름을 쓴다.</summary>
    public static string Dsd(int hz) => $"DSD{64 * Math.Max(1, (int)Math.Round(hz / 2_900_000.0))}";
    public static string Quality(Track t) => t.Quality == Core.Library.Quality.Lossy
        ? t.Bitrate > 0 ? $"{t.Codec} {t.Bitrate}k" : t.Codec
        : t.Codec == "DSD" ? $"{Dsd(t.SampleRate)} {t.SampleRate / 1e6:0.0}MHz"
        : t.Bits > 0 ? $"{t.Codec} {t.Bits}bit {Rate(t.SampleRate)}" : $"{t.Codec} {Rate(t.SampleRate)}";
}
