using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Radio;

namespace Music.App.Models;

public sealed record StationGroup(string Name, int Count);

/// <param name="Now">지금 나오는 방송</param>
public sealed record AiringRow(string Time, string Title, bool Past, bool Now);

/// <summary>방송 한 줄과 그 편성표</summary>
public sealed partial class StationRow(Station station) : ObservableObject
{
    public Station Station => station;
    public string Name => station.Name;
    public string Where => station.Region.Length > 0 ? station.Region : station.Url;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSchedule))] public partial string Program { get; set; } = "";
    /// <summary>방송 시간</summary>
    [ObservableProperty] public partial string Info { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<AiringRow> Day { get; set; } = [];
    [ObservableProperty] public partial string DayTitle { get; set; } = "";
    /// <summary>하루 편성표를 펼쳤는지</summary>
    [ObservableProperty] public partial bool Open { get; set; }
    public bool HasSchedule => Program.Length > 0;

    [RelayCommand] public void Toggle() => Open = !Open && HasSchedule;

    public void Update(Schedules all)
    {
        if (station.Schedule == null) return;
        var now = all.Now;
        var day = all.Today(station.Schedule);
        static string At(DateTime t) => t.ToString("HH:mm");
        var current = day.FirstOrDefault(a => a.Start <= now && now < a.End);
        Program = current?.Title ?? (day.Count > 0 ? "편성표 보기" : "");
        Info = current == null ? "" : $"{At(current.Start)} – {At(current.End)}";
        DayTitle = $"{now:M월 d일 dddd}";
        var rows = day.Select(a => new AiringRow(At(a.Start), a.Title, a.End <= now, a == current)).ToArray();
        if (!rows.SequenceEqual(Day)) Day = rows;
        if (day.Count == 0) Open = false;
    }
}

/// <summary>인터넷 라디오</summary>
public sealed partial class RadioPage(AppModel app) : ObservableObject
{
    const string All = "모든 방송", Liked = "즐겨찾기", Anywhere = "모든 지역";
    bool refreshing;

    public AppModel App => app;
    public IReadOnlyList<Station> Everything { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<StationGroup> Groups { get; set; } = [];
    [ObservableProperty] public partial StationGroup? Selected { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRegions))] public partial IReadOnlyList<string> Regions { get; set; } = [];
    [ObservableProperty] public partial string? Region { get; set; }
    /// <summary>화면에 보이는 줄. 방송마다 하나를 계속 써서 펼친 것이 남는다.</summary>
    [ObservableProperty] public partial IReadOnlyList<StationRow> Rows { get; set; } = [];
    readonly Dictionary<Station, StationRow> rows = [];

    partial void OnStationsChanged(IReadOnlyList<Station> value) => Rows = value.Select(s =>
    {
        if (rows.TryGetValue(s, out var r)) return r;
        rows[s] = r = new(s);
        r.Update(app.Schedules);
        return r;
    }).ToArray();

    /// <summary>지금 시각에 맞추고, 아직 없는 오늘의 편성표를 받는다. 화면이 보이는 동안 이따금 부른다.</summary>
    public Task UpdateSchedules()
    {
        void Show() { foreach (var r in rows.Values) r.Update(app.Schedules); }
        Show();
        return app.Schedules.Refresh(() => app.Dispatcher.BeginInvoke(Show));
    }

    public bool HasRegions => Regions.Count > 2;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EmptyText))] public partial IReadOnlyList<Station> Stations { get; set; } = [];

    public string EmptyText => Stations.Count > 0 || Selected == null ? "" : Selected.Name == Liked ? "하트를 누른 방송이 여기에 모입니다." : "+ 단추로 방송 주소를 넣어 보세요.";

    partial void OnSelectedChanged(StationGroup? value) => Show();
    partial void OnRegionChanged(string? value) => Show();

    IEnumerable<Station> In(string? group) => group switch
    {
        null or All => Everything,
        Liked => app.RadioFavorites.Tracks.Select(u => Everything.FirstOrDefault(s => s.Url == u)).OfType<Station>(),
        _ => Everything.Where(s => s.Group == group),
    };

    /// <param name="select">방금 넣은 것처럼 보여 줄 묶음</param>
    public void Refresh(IReadOnlyList<Station> mine, string? select = null)
    {
        string? group = select ?? Selected?.Name ?? All;
        refreshing = true;
        Everything = [.. mine, .. Station.Known];
        string[] names = [All, Liked, Station.Mine, .. Station.Known.Select(s => s.Group).Distinct()];
        Groups = names.Select(n => new StationGroup(n, In(n).Count())).ToArray();
        Selected = Groups.FirstOrDefault(g => g.Name == group) ?? Groups[0];
        refreshing = false;
        Show();
    }

    void Show()
    {
        if (refreshing) return;
        refreshing = true;
        var all = In(Selected?.Name).ToArray();
        string[] regions = [Anywhere, .. all.Select(s => s.Region).Where(r => r.Length > 0).Distinct()];
        string? region = regions.Contains(Region) ? Region : Anywhere;
        if (!regions.SequenceEqual(Regions)) Regions = regions;
        Region = region;
        var shown = region == Anywhere ? all : all.Where(s => s.Region == region).ToArray();
        if (!shown.SequenceEqual(Stations)) Stations = shown;
        OnPropertyChanged(nameof(EmptyText));
        refreshing = false;
    }

    /// <summary>이 방송을 듣는다. 다음과 이전 단추는 지금 보이는 목록 안에서 옮긴다.</summary>
    public void Play(Station s)
    {
        if (app.Bar.Network) { app.Notify("라디오는 네트워크 기기로 들을 수 없습니다. 소리 장치를 이 PC의 것으로 바꿔 주세요."); return; }
        var list = Stations.Contains(s) ? Stations : [s];
        app.Player.PlayRadio(list.Select(x => x.Url), list.ToList().IndexOf(s));
    }

    [RelayCommand] Task ToggleFavorite(Station s) => app.ChangeRadio(l => l.SetRadioFavorite(s.Url, !app.RadioFavorites.Has(s.Url)));
    public Task Remove(Station s) => app.ChangeRadio(l => l.RemoveStation(s.Id!.Value));

    /// <summary>새로 넣거나(old 가 null) 고친다. 이미 있는 주소면 하지 않고 알린다.</summary>
    public async Task Save(Station? old, string name, string address)
    {
        if (Everything.FirstOrDefault(s => s.Url == address && (old == null || s.Id != old.Id)) is { } same) { app.Notify($"이미 있는 주소입니다: {same.Name}"); return; }
        await app.ChangeRadio(l => { if (old?.Id is { } id) l.EditStation(id, name, address); else l.AddStation(name, address); }, old == null ? Station.Mine : null);
        if (old == null) app.Notify($"방송 \"{name}\"을(를) 넣었습니다.");
    }
}

public sealed partial class AppModel
{
    readonly RadioPage radio;

    public RadioPage Radio => radio;
    public Schedules Schedules { get; }
    /// <summary>즐겨찾는 방송의 주소. 곡의 하트와 같은 방법으로 화면에 알린다.</summary>
    [ObservableProperty] public partial Favorites RadioFavorites { get; set; } = new([], []);

    public async Task ChangeRadio(Action<Music.Core.Library.Library>? change = null, string? select = null)
    {
        var (mine, liked) = await Task.Run(() => { change?.Invoke(Library); return (Library.Stations(), Library.RadioFavorites()); });
        RadioFavorites = new(liked, []);
        radio.Refresh(mine, select);
        Bar.Refresh();
    }
}
