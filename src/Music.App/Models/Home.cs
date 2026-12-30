using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Library;
using Library = Music.Core.Library.Library;

namespace Music.App.Models;

/// <summary>누르면 그 메뉴로 가는 숫자 하나</summary>
public sealed record HomeCount(string Label, int Count, Section Section) { public override string ToString() => $"{Label} {Count:N0}"; }

/// <summary>한 음질의 곡 수와 전체에서 차지하는 몫</summary>
public sealed record QualityShare(string Name, int Count, int Total)
{
    public string Text => $"{Count:N0}곡  ·  {(Count * 100.0 / Math.Max(1, Total)) switch { 0 => "0%", < 1 => "1% 미만", > 99 and < 100 => "99% 이상", var p => $"{p:0}%" }}";
}

/// <summary>라이브러리 전체를 한눈에 보는 첫 화면</summary>
public sealed partial class HomePage(AppModel app) : ObservableObject
{
    const int Most = 16; // 아주 넓은 창에서도 한 줄을 채울 만큼
    int runs;
    IReadOnlyList<Album> played = [], added = [], picked = [], loved = [];

    public AppModel App => app;
    /// <summary>앨범 한 줄에 들어가는 개수. 화면이 폭에 맞춰 정한다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Played), nameof(Added), nameof(Picked), nameof(Loved))] public partial int Columns { get; set; } = 5;

    public IReadOnlyList<Album> AllPlayed => played;
    public IReadOnlyList<Album> AllAdded => added;
    public IReadOnlyList<Album> Played => Row(played);
    public IReadOnlyList<Album> Added => Row(added);
    public IReadOnlyList<Album> Picked => Row(picked);
    public IReadOnlyList<Album> Loved => Row(loved);
    IReadOnlyList<Album> Row(IReadOnlyList<Album> all) => all.Take(Columns).ToArray();

    /// <summary>두 번 이상 들은 곡</summary>
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Often { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<HomeCount> Counts { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<QualityShare> Qualities { get; set; } = [];
    [ObservableProperty] public partial string Length { get; set; } = "";
    [ObservableProperty] public partial bool HasMusic { get; set; }

    /// <summary>라이브러리를 새로 읽었을 때</summary>
    public async Task Refresh()
    {
        int mine = ++runs;
        var c = app.Catalog;
        var (recent, hours, shares) = await Task.Run(() =>
        {
            QualityShare Share(string name, Quality q) => new(name, c.Tracks.Count(t => t.Quality == q), c.Tracks.Count);
            return (Library.Sort(c.Albums, AlbumSort.Added).Take(Most).ToArray(), TimeSpan.FromMilliseconds(c.Tracks.Sum(t => t.Duration.TotalMilliseconds)),
                new[] { Share("고해상도", Quality.HiRes), Share("무손실", Quality.Lossless), Share("손실 압축", Quality.Lossy) });
        });
        if (mine != runs) return;
        Set(ref added, recent, nameof(Added));
        // 훑을 때마다 추천이 바뀌면 어지럽다. 고른 앨범이 그대로 있으면 둔다.
        var kept = picked.Select(a => c.Album(a.Id)).OfType<Album>().ToArray();
        if (kept.Length > 0 && kept.Length == picked.Count) Set(ref picked, kept, nameof(Picked)); else Pick();
        Length = c.Tracks.Count == 0 ? "" : hours.TotalHours >= 100 ? $"모두 들으면 {hours.TotalHours:N0}시간" : $"모두 들으면 {Text.LongTime(hours)}";
        if (!Qualities.SequenceEqual(shares)) Qualities = shares;
        Count();
        HasMusic = c.Albums.Count > 0;
    }

    /// <summary>즐겨찾기나 재생 기록이 바뀌었을 때</summary>
    public void Refresh(IReadOnlyList<Album> favorites, IEnumerable<HistoryItem> history, IEnumerable<(string Path, int Times)> often)
    {
        var c = app.Catalog;
        Set(ref loved, favorites.Take(Most).ToArray(), nameof(Loved));
        Set(ref played, history.Select(h => c.Track(h.Path)?.AlbumId).OfType<long>().Distinct().Select(c.Album).OfType<Album>().Take(Most).ToArray(), nameof(Played));
        Often = TrackRow.Keep(Often, often.Where(o => c.Track(o.Path) != null).Take(5).Select((o, i) => new TrackRow(o.Path, c.Track(o.Path), $"{i + 1}", note: $"{o.Times:N0}번 들음")));
        Count();
    }

    void Count()
    {
        var c = app.Catalog;
        HomeCount[] now = [new("앨범", c.Albums.Count(a => !a.Compilation), Section.Albums), new("컴필레이션", c.Albums.Count(a => a.Compilation), Section.Compilations), new("아티스트", c.Artists.Count, Section.Artists), new("곡", c.Tracks.Count, Section.Tracks), new("장르", c.Genres.Count(g => g.Id != 0), Section.Genres),
            new("즐겨찾기", app.Favorites.Tracks.Count + app.Favorites.Albums.Count, Section.Favorites), new("재생목록", app.Playlists.Count, Section.Playlists)];
        if (!Counts.SequenceEqual(now)) Counts = now;
    }

    /// <summary>앨범을 무작위로 고른다. 낱곡은 되도록 빼고, 앨범이 몇 장 없으면 고를 것도 없다.</summary>
    [RelayCommand]
    void Pick()
    {
        var all = app.Catalog.Albums;
        var some = all.Where(a => a.Tracks > 1).ToArray();
        if (some.Length < Most) some = all.ToArray();
        Random.Shared.Shuffle(some);
        Set(ref picked, all.Count > Most ? some[..Most] : [], nameof(Picked));
    }

    // 같은 앨범이면 그대로 둔다. 새 목록으로 바꾸면 초점과 고른 칸이 풀린다.
    void Set(ref IReadOnlyList<Album> field, IReadOnlyList<Album> now, string name)
    {
        if (field.SequenceEqual(now)) return;
        field = now;
        OnPropertyChanged(name);
    }
}
