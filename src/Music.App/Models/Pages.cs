using CommunityToolkit.Mvvm.ComponentModel;
using Music.Core.Library;

namespace Music.App.Models;

public sealed class WelcomePage(AppModel app) { public AppModel App => app; }

public sealed record Choice<T>(T Value, string Text) { public override string ToString() => Text; }

public enum QualityFilter { All, HiRes, Lossless, Lossy }
public enum AlbumKind { Regular, Compilations, All }

public static class Choices
{
    public static IReadOnlyList<Choice<AlbumSort>> AlbumSorts { get; } = [new(AlbumSort.Artist, "아티스트순"), new(AlbumSort.Title, "제목순"), new(AlbumSort.Date, "최근 발매순"), new(AlbumSort.Added, "최근 추가순")];
    public static IReadOnlyList<Choice<AlbumKind>> AlbumKinds { get; } = [new(AlbumKind.Regular, "일반 앨범"), new(AlbumKind.Compilations, "컴필레이션"), new(AlbumKind.All, "모든 앨범")];
    public static IReadOnlyList<Choice<TrackSort>> TrackSorts { get; } = [new(TrackSort.Title, "제목순"), new(TrackSort.Artist, "아티스트순"), new(TrackSort.Album, "앨범순"), new(TrackSort.Added, "최근 추가순")];
    public static IReadOnlyList<Choice<QualityFilter>> Qualities { get; } = [new(QualityFilter.All, "모든 음질"), new(QualityFilter.HiRes, "고해상도"), new(QualityFilter.Lossless, "무손실 이상"), new(QualityFilter.Lossy, "손실 압축")];
    public static IReadOnlyList<Choice<Theme>> Themes { get; } = [new(Theme.System, "윈도우 설정을 따름"), new(Theme.Light, "밝게"), new(Theme.Dark, "어둡게")];

    public static bool Fits(this QualityFilter f, Quality q) => f switch { QualityFilter.HiRes => q == Quality.HiRes, QualityFilter.Lossless => q != Quality.Lossy, QualityFilter.Lossy => q == Quality.Lossy, _ => true };
    /// <summary>설정 파일에 모르는 값이 적혀 있으면 기본값</summary>
    public static T Known<T>(T v) where T : struct, Enum => Enum.IsDefined(v) ? v : default;
}

public sealed partial class AlbumsPage : ObservableObject, IIndexed
{
    public bool Indexed => Sort is AlbumSort.Artist or AlbumSort.Title;
    public IReadOnlyList<(string Letter, object Item)> Letters() => IIndexed.Of(Albums, Sort == AlbumSort.Title ? a => a.Title : a => a.Artist);

    int runs;
    readonly bool ready;

    public AlbumsPage(AppModel app)
    {
        App = app;
        (Kind, Sort, Quality, HideSingles) = (Choices.Known(app.Settings.AlbumKind), Choices.Known(app.Settings.AlbumSort), Choices.Known(app.Settings.AlbumQuality), app.Settings.HideSingles);
        ready = true;
    }

    public AppModel App { get; }
    [ObservableProperty] public partial IReadOnlyList<Album> Albums { get; set; } = [];
    /// <summary>컴필레이션은 따로 모아 본다.</summary>
    [ObservableProperty] public partial AlbumKind Kind { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Indexed))] public partial AlbumSort Sort { get; set; }
    [ObservableProperty] public partial QualityFilter Quality { get; set; }
    /// <summary>낱곡으로 받은 한 곡짜리 앨범을 숨긴다.</summary>
    [ObservableProperty] public partial bool HideSingles { get; set; }
    /// <summary>라이브러리에 앨범은 있지만 조건에 맞는 것이 없다.</summary>
    [ObservableProperty] public partial bool NoMatch { get; set; }

    partial void OnKindChanged(AlbumKind value) => Changed();
    partial void OnSortChanged(AlbumSort value) => Changed();
    partial void OnQualityChanged(QualityFilter value) => Changed();
    partial void OnHideSinglesChanged(bool value) => Changed();

    void Changed()
    {
        if (!ready) return;
        (App.Settings.AlbumKind, App.Settings.AlbumSort, App.Settings.AlbumQuality, App.Settings.HideSingles) = (Kind, Sort, Quality, HideSingles);
        App.SaveSettingsSoon();
        _ = Refresh();
    }

    public async Task Refresh()
    {
        int mine = ++runs;
        var (all, kind, sort, quality, hide) = (App.Catalog.Albums, Kind, Sort, Quality, HideSingles);
        var list = await Task.Run(() => Core.Library.Library.Sort(all.Where(a => (kind == AlbumKind.All || a.Compilation == (kind == AlbumKind.Compilations)) && quality.Fits(a.Quality) && !(hide && a.Tracks == 1)), sort));
        if (mine != runs) return; // 그 사이 조건을 또 바꿨다
        Albums = list;
        NoMatch = list.Count == 0 && all.Count > 0;
    }
}

public sealed partial class AlbumPage : ObservableObject, IRows
{
    public AlbumPage(AppModel app, Album album, IReadOnlyList<Track> tracks, IReadOnlyList<Album> others)
    {
        (App, Album, Others) = (app, album, others);
        bool discs = tracks.Any(t => t.Disc > 1);
        Rows = tracks.Select(t => new TrackRow(t, t.Number == 0 ? "" : discs ? $"{Math.Max(1, t.Disc)}-{t.Number:00}" : $"{t.Number}")).ToArray();
        var info = new List<string>();
        if (album.Compilation) info.Add("컴필레이션");
        if (album.Date is { Length: >= 4 } d) info.Add(d[..4]);
        info.Add($"{tracks.Count}곡");
        info.Add(Text.LongTime(TimeSpan.FromMilliseconds(tracks.Sum(t => t.Duration.TotalMilliseconds))));
        var kinds = tracks.Select(Text.Quality).Distinct().ToArray();
        info.Add(kinds.Length == 1 ? kinds[0] : string.Join(", ", tracks.Select(t => t.Codec).Distinct()));
        Info = string.Join("  ·  ", info);
    }

    public AppModel App { get; }
    public Album Album { get; }
    public IReadOnlyList<TrackRow> Rows { get; }
    /// <summary>같은 아티스트의 다른 앨범. 있으면 곡 목록과 번갈아 본다.</summary>
    public IReadOnlyList<Album> Others { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTracks))] public partial bool ShowOthers { get; set; }
    public bool ShowTracks { get => !ShowOthers; set => ShowOthers = !value; }
    public string Info { get; }
}

/// <summary>왼쪽에서 이름을 고르면 오른쪽에 앨범이 보이는 화면. 아티스트, 작곡가, 장르가 함께 쓴다.</summary>
public sealed partial class GroupPage(AppModel app, string title, GroupKind kind) : ObservableObject, IIndexed
{
    public IReadOnlyList<(string Letter, object Item)> Letters() => IIndexed.Of(Items, p => p.Name);

    public AppModel App => app;
    public string Title => title;
    [ObservableProperty] public partial IReadOnlyList<Person> Items { get; set; } = [];
    [ObservableProperty] public partial Person? Selected { get; set; }
    [ObservableProperty] public partial IReadOnlyList<Album> Albums { get; set; } = [];

    /// <summary>고른 사람의 소개. 장르에는 없다.</summary>
    public Bio Bio { get; } = new(app);
    /// <summary>화면이 보일 때만 소개를 받는다. 라이브러리를 읽으며 첫 줄을 고를 때마다 묻지 않는다.</summary>
    public void Tell() { if (kind != GroupKind.Genre && app.Page == this) _ = Bio.Show(Selected?.Name); }

    // 화살표 키로 빠르게 지나갈 때 늦게 끝난 조회가 새 결과를 덮지 않게 한다.
    async partial void OnSelectedChanged(Person? value)
    {
        Tell();
        if (value == null) { Albums = []; return; }
        var albums = await Task.Run(() => app.Library.AlbumsBy(value.Id, kind));
        if (Selected == value) Albums = albums;
    }

    public async Task<IReadOnlyList<TrackRow>> Tracks() =>
        Selected is { } p ? (await Task.Run(() => app.Library.TracksBy(p.Id, kind))).Select(t => new TrackRow(t)).ToArray() : [];

    public void Refresh(IReadOnlyList<Person> items)
    {
        long? id = Selected?.Id;
        Items = items;
        Selected = items.FirstOrDefault(a => a.Id == id) ?? items.FirstOrDefault();
    }
}

/// <summary>참여한 사람 하나. 곡 아티스트나 작곡가처럼 아티스트 목록에 없는 사람도 연다.</summary>
public sealed class PersonPage
{
    public PersonPage(AppModel app, Person person, IReadOnlyList<Album> albums)
    {
        (App, Person, Albums, Bio) = (app, person, albums, new(app));
        _ = Bio.Show(person.Name);
    }

    public AppModel App { get; }
    public Person Person { get; }
    public IReadOnlyList<Album> Albums { get; }
    public Bio Bio { get; }
}

public sealed partial class TracksPage : ObservableObject, IRows, IIndexed
{
    public bool Indexed => Sort != TrackSort.Added;
    public IReadOnlyList<(string Letter, object Item)> Letters() => IIndexed.Of(Rows, Sort switch { TrackSort.Artist => r => r.Artist, TrackSort.Album => r => r.AlbumTitle, _ => r => r.Title });

    int runs;
    readonly bool ready;

    public TracksPage(AppModel app)
    {
        App = app;
        (Sort, Quality) = (Choices.Known(app.Settings.TrackSort), Choices.Known(app.Settings.TrackQuality));
        ready = true;
    }

    public AppModel App { get; }
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Rows { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Indexed))] public partial TrackSort Sort { get; set; }
    [ObservableProperty] public partial QualityFilter Quality { get; set; }
    [ObservableProperty] public partial bool NoMatch { get; set; }

    partial void OnSortChanged(TrackSort value) => Changed();
    partial void OnQualityChanged(QualityFilter value) => Changed();

    void Changed()
    {
        if (!ready) return;
        (App.Settings.TrackSort, App.Settings.TrackQuality) = (Sort, Quality);
        App.SaveSettingsSoon();
        _ = Refresh();
    }

    public async Task Refresh()
    {
        int mine = ++runs;
        var (all, sort, quality) = (App.Catalog.Tracks, Sort, Quality);
        var rows = await Task.Run(() =>
        {
            var some = all.Where(t => quality.Fits(t.Quality));
            return (sort == TrackSort.Title ? some : Core.Library.Library.Sort(some, sort)).Select(t => new TrackRow(t)).ToArray(); // 처음부터 제목순이다
        });
        if (mine != runs) return;
        Rows = rows;
        NoMatch = rows.Length == 0 && all.Count > 0;
    }
}

public sealed partial class QueuePage(AppModel app) : ObservableObject, IRows
{
    public AppModel App => app;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Info))] public partial IReadOnlyList<TrackRow> Rows { get; set; } = [];

    public string Info => Text.Summary(Rows);

    /// <param name="force">순서는 같아도 곡 정보가 바뀌었을 때</param>
    public void Refresh(bool force = false)
    {
        var order = app.Player.Queue.Order;
        if (!force && order.Count == Rows.Count && order.Zip(Rows).All(x => x.First.Id == x.Second.QueueId)) return;
        Rows = order.Select((q, i) => new TrackRow(q.Path, app.Catalog.Track(q.Path), $"{i + 1}", q.Id)).ToArray();
    }
}

public sealed partial class SearchPage(AppModel app) : ObservableObject
{
    public AppModel App => app;
    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Empty), nameof(Artists), nameof(Composers), nameof(More))] public partial SearchResult? Result { get; set; }
    /// <summary>앨범과 사람을 모두 펼친다. 처음에는 곡 목록이 밀려나지 않게 앞의 몇 개만 보인다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Artists), nameof(Composers), nameof(More))] public partial bool ShowAll { get; set; }

    const int Few = 12;
    public IReadOnlyList<Person> Artists => Some(Result?.Artists);
    public IReadOnlyList<Person> Composers => Some(Result?.Composers);
    IReadOnlyList<T> Some<T>(IReadOnlyList<T>? all) => all == null ? [] : ShowAll ? all : all.Take(Few).ToArray();
    public bool More => !ShowAll && Result is { } r && (r.Albums.Count > Few || r.Artists.Count > Few || r.Composers.Count > Few);
    [CommunityToolkit.Mvvm.Input.RelayCommand] void Expand() { ShowAll = true; _ = AddAlbums(Albums); }

    [ObservableProperty] public partial System.Collections.ObjectModel.ObservableCollection<Album> Albums { get; set; } = [];
    [ObservableProperty] public partial System.Collections.ObjectModel.ObservableCollection<TrackRow> Rows { get; set; } = [];

    async Task AddAlbums(System.Collections.ObjectModel.ObservableCollection<Album> list)
    {
        while (list == Albums && Some(Result?.Albums) is var all && list.Count < all.Count)
        {
            await app.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (list == Albums && list.Count < all.Count) list.Add(all[list.Count]);
        }
    }

    // 앨범과 줄을 한꺼번에 그리면 결과가 늦게 보인다. 화면에 들어올 만큼 먼저 그리고 나머지는 틈틈이 붙인다.
    async partial void OnResultChanged(SearchResult? value)
    {
        const int Then = 4;
        int first = value is { Albums.Count: > 0 } ? 3 : 12; // 앨범이 있으면 곡은 그 아래로 밀려난다
        _ = AddAlbums(Albums = new(Some(value?.Albums).Take(4)));
        var all = value?.Tracks.Select(t => new TrackRow(t)).ToArray() ?? [];
        var rows = Rows = new(all.Take(first));
        for (int i = first; i < all.Length; i += Then)
        {
            await app.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (rows != Rows) return; // 새로 검색했다
            foreach (var r in all.Skip(i).Take(Then)) rows.Add(r);
        }
    }

    public bool Empty => Result is { } r && r.Albums.Count + r.Artists.Count + r.Composers.Count + r.Tracks.Count == 0;
}

public sealed partial class SettingsPage(AppModel app) : ObservableObject
{
    public AppModel App => app;
    [ObservableProperty] public partial IReadOnlyList<MusicFolder> Folders { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SkippedTitle))] public partial IReadOnlyList<SkippedFile> Skipped { get; set; } = [];
    public Theme Theme { get => Choices.Known(app.Settings.Theme); set { app.Settings.Theme = value; app.SaveSettingsSoon(); OnPropertyChanged(); } }
    /// <summary>창을 닫아도 알림 영역에 남아 계속 재생한다.</summary>
    public bool KeepInTray { get => app.Settings.KeepInTray; set { app.Settings.KeepInTray = value; app.SaveSettingsSoon(); OnPropertyChanged(); } }

    public bool Bios { get => app.Settings.Bios; set { app.Settings.Bios = value; app.SaveSettingsSoon(); OnPropertyChanged(); } }

    public bool Autostart
    {
        get => app.Autostart.On;
        set
        {
            try { app.Autostart.On = value; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { app.Notify("자동 시작을 바꾸지 못했습니다", e); }
            OnPropertyChanged();
        }
    }

    public string SkippedTitle => $"읽지 못했거나 태그가 잘못된 파일 {Skipped.Count:N0}개";
}

public sealed record SkippedFile(string Path, string Reason);
