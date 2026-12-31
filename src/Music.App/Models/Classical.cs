using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Classical;
using Music.Core.Library;

namespace Music.App.Models;

/// <summary>왼쪽 목록의 한 줄. 유럽 클래식은 시대, 작곡가, 작품이고 대중음악은 묶음, 갈래, 가수이다.</summary>
public abstract record GuideRow(string Name)
{
    /// <summary>글자를 쳐서 찾을 때 볼 이름</summary>
    public virtual string Find => Name;
    /// <summary>이 줄이 든 시대나 묶음. 접혀 있으면 이 줄은 보이지 않는다.</summary>
    public virtual EraRow? Under => null;
}
/// <summary>시대. 접으면 그 아래의 작곡가와 작품이 숨는다.</summary>
public sealed record EraRow(string Name) : GuideRow(Name), INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Open { get; set { if (field == value) return; field = value; PropertyChanged?.Invoke(this, new(nameof(Open))); } } = true;
    public override string Find => "";
    // 목록이 줄을 해시로 기억하므로 접고 펴도 값이 바뀌지 않게 이름만 견준다.
    public bool Equals(EraRow? other) => Name == other?.Name;
    public override int GetHashCode() => Name.GetHashCode();
}
public sealed record ComposerRow(EraRow Era, Composer Composer, int Tracks) : GuideRow(Composer.Name) { public bool Owned => Tracks > 0; public string Life => Composer.Life.Replace('-', '–'); public override EraRow Under => Era; }
/// <param name="Work">없으면 어느 작품인지 모르는 곡을 모은 줄</param>
public sealed record WorkRow(EraRow Era, Composer Composer, Work? Work, int Albums) : GuideRow(Work?.Title ?? "작품을 알 수 없는 곡") { public bool Owned => Albums > 0; public string Year => Work == null ? "" : $"{Work.Year}"; public override EraRow Under => Era; }

/// <summary>한 앨범에 든 그 작품의 연주</summary>
public sealed record Recording(Album Album, IReadOnlyList<Track> Tracks)
{
    public string Kind => Album.Compilation ? "컴필레이션" : "일반 앨범";
    public string Artist => Tracks.Select(t => t.Artist).Distinct().Take(2).ToArray() is [{ Length: > 0 } one] ? one : Album.Artist ?? "";
    public override string ToString() => Artist.Length > 0 ? $"{Album.Title}  ·  {Artist}" : Album.Title;
}

/// <summary>설명 한 토막</summary>
public sealed record Note(string Kind, string Title, Article? Article)
{
    public string Text => Article?.Text ?? "설명이 없습니다.";
    /// <summary>문서의 도입부를 그대로 보인 것. 번역하지 않았다.</summary>
    public bool Lead { get; init; }
    public string Source => Article == null ? "" : Lead ? $"{(Article.Lang == "ko" ? "" : "영어 ")}위키백과 '{Article.Title}'의 도입부" : Article.Lang == "ko" ? $"위키백과 '{Article.Title}'에서 발췌" : $"{(Article.Lang == "fr" ? "프랑스어" : "영어")} 위키백과 '{Article.Title}'을(를) 간추려 번역";
}

public sealed partial class ClassicalPage(AppModel app) : ObservableObject, IRows
{
    public const string License = "https://creativecommons.org/licenses/by-sa/4.0/deed.ko";

    Guide? guide;
    Matcher? matcher;
    Dictionary<string, List<Track>> works = [], others = []; // 작품 번호마다, 작곡가마다(작품을 모르는 곡)
    bool stale = true;
    int runs, shows;
    Task loading = Task.CompletedTask;

    public AppModel App => app;
    public ObservableCollection<GuideRow> Items { get; } = [];
    [ObservableProperty] public partial GuideRow? Selected { get; set; }
    [ObservableProperty] public partial bool Loading { get; set; }
    [ObservableProperty] public partial IReadOnlyList<Note> Notes { get; set; } = [];
    /// <summary>작곡가를 골랐을 때 그 사람의 곡이 든 앨범</summary>
    [ObservableProperty] public partial IReadOnlyList<Album> Albums { get; set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Several), nameof(CountText), nameof(Choices))] public partial IReadOnlyList<Recording> Recordings { get; set; } = [];
    [ObservableProperty] public partial Recording? Current { get; set; }
    [ObservableProperty] public partial IReadOnlyList<TrackRow> Rows { get; set; } = [];
    /// <summary>오른쪽에 보일 것이 없을 때의 말</summary>
    [ObservableProperty] public partial string Empty { get; set; } = "";
    public bool Several => Recordings.Count > 1;
    public string CountText => $"이 작품이 든 앨범 {Recordings.Count:N0}장" + (Recordings.Count(r => r.Album.Compilation) is > 0 and var n && n < Recordings.Count ? $"  ·  컴필레이션 {n:N0}장" : "");
    /// <summary>앨범 고르기 목록. 일반 앨범을 먼저, 컴필레이션을 그 아래에 따로 놓는다.</summary>
    public ICollectionView Choices { get { var v = new ListCollectionView(Recordings.ToArray()); v.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Recording.Kind))); return v; } }

    /// <summary>앨범 칸에서 펼친 앨범</summary>
    public Shelf Shelf { get; } = new(app);

    IReadOnlyList<Album> all = [];
    /// <summary>작곡가의 앨범에서 컴필레이션 쪽을 보는가</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowRegular))] public partial bool ShowCompilations { get; set; }
    public bool ShowRegular { get => !ShowCompilations; set => ShowCompilations = !value; }
    /// <summary>두 가지가 다 있을 때만 나누어 보는 단추를 보인다.</summary>
    [ObservableProperty] public partial bool Both { get; set; }
    [ObservableProperty] public partial string RegularText { get; set; } = "";
    [ObservableProperty] public partial string CompilationText { get; set; } = "";
    partial void OnShowCompilationsChanged(bool value) => Albums = all.Where(a => a.Compilation == value).ToArray();

    void Split(IReadOnlyList<Album> some)
    {
        all = some;
        int n = some.Count(a => a.Compilation);
        (Both, RegularText, CompilationText) = (n > 0 && n < some.Count, $"일반 앨범 {some.Count - n:N0}", $"컴필레이션 {n:N0}");
        ShowCompilations = n > 0 && n == some.Count;
        OnShowCompilationsChanged(ShowCompilations);
    }

    public IReadOnlyList<Work> AllWorks => guide?.Works ?? [];
    public Composer Of(Work w) => guide!.Of(w);

    /// <summary>이 화면을 연 적이 없어도 작품 목록을 쓸 수 있게 한다.</summary>
    public void Prepare() => guide ??= Guide.Default;

    /// <summary>처음 열 때와, 라이브러리가 바뀐 뒤 다시 열 때 잇는다.</summary>
    public Task Load() => stale ? loading = Read() : loading;

    public Task Refresh()
    {
        stale = true;
        return app.Page == this || Items.Count > 0 ? Load() : Task.CompletedTask;
    }

    async Task Read()
    {
        int mine = ++runs;
        stale = false;
        Loading = Items.Count == 0;
        var tracks = app.Catalog.Tracks;
        var (g, m, byWork, byComposer) = await Task.Run(() =>
        {
            var g = guide ?? Guide.Default;
            var m = matcher ?? new Matcher(g);
            var (tags, chosen) = (app.Library.ComposerTags(), app.Library.ChosenWorks());
            var albums = app.Catalog.Albums.ToDictionary(a => a.Id);
            var found = tracks.AsParallel().AsOrdered().Select(t =>
            {
                if (chosen.TryGetValue(t.Path, out var id)) return (t, Match: g.Work(id) is { } w ? new Match(g.Of(w), w) : (Match?)null);
                return (t, Match: m.Find(t.Title, t.Artist, t.Source ?? t.AlbumTitle, t.SourceArtist ?? albums.GetValueOrDefault(t.AlbumId)?.Artist, t.Path, tags.GetValueOrDefault(t.Id)));
            }).Where(x => x.Match != null).ToArray();
            var works = found.Where(x => x.Match!.Value.Work != null).GroupBy(x => x.Match!.Value.Work!.Id).ToDictionary(x => x.Key, x => x.Select(y => y.t).ToList());
            var others = found.Where(x => x.Match!.Value.Work == null).GroupBy(x => x.Match!.Value.Composer.Key).ToDictionary(x => x.Key, x => x.Select(y => y.t).ToList());
            return (g, m, works, others);
        });
        if (mine != runs) return;
        (guide, matcher, works, others) = (g, m, byWork, byComposer);
        Fill();
        Loading = false;
    }

    /// <summary>그 곡이 든 작품(또는 작품을 모르는 곡을 모은 자리)을 고르고 곡이 보이게 한다. 클래식이 아닌 곡이면 아무것도 하지 않고 false</summary>
    public bool Show(Track t)
    {
        if (Place(t) is not { } place || Items.OfType<ComposerRow>().FirstOrDefault(c => c.Composer.Key == place.Composer.Key) is not { } row) return false;
        Expand(row);
        row.Era.Open = true;
        (Target, wanted) = (t.Path, t.AlbumId);
        Selected = Items.OfType<WorkRow>().Single(w => w.Work?.Id == place.Work?.Id);
        wanted = null;
        if (Recordings.FirstOrDefault(r => r.Album.Id == t.AlbumId) is { } r) Current = r; // 이미 고른 작품이면 앨범만 바뀐다
        return true;
    }

    /// <summary>다른 화면에서 찾아온 곡. 화면이 이 줄을 골라 보인 뒤 지운다.</summary>
    [ObservableProperty] public partial string? Target { get; set; }

    // 새로 읽어도 펼친 작곡가와 고른 작품은 그대로 둔다.
    void Fill()
    {
        var (composer, work, album) = (Selected switch { ComposerRow c => c.Composer.Key, WorkRow w => w.Composer.Key, _ => null }, Selected as WorkRow, Current?.Album.Id);
        long? opened = Shelf.Opened?.Album.Id;
        Items.Clear();
        foreach (var era in guide!.Composers.GroupBy(c => c.Era))
        {
            var head = new EraRow(era.Key) { Open = !app.Settings.ClosedEras.Contains(era.Key) };
            head.PropertyChanged += (_, _) => { app.Settings.ClosedEras = Items.OfType<EraRow>().Where(e => !e.Open).Select(e => e.Name).ToArray(); app.SaveSettingsSoon(); };
            Items.Add(head);
            foreach (var c in era) Items.Add(new ComposerRow(head, c, Tracks(c).Count()));
        }
        expanded = null;
        var row = Items.OfType<ComposerRow>().FirstOrDefault(c => c.Composer.Key == composer) ?? Items.OfType<ComposerRow>().FirstOrDefault(c => c.Era.Open) ?? Items.OfType<ComposerRow>().FirstOrDefault();
        filling = true;
        if (row != null) Expand(row);
        wanted = album;
        Selected = work == null ? row : Items.OfType<WorkRow>().FirstOrDefault(w => w.Work?.Id == work.Work?.Id) ?? (GuideRow?)row;
        (wanted, filling) = (null, false);
        if (opened is { } id && all.FirstOrDefault(a => a.Id == id) is { } again) _ = Shelf.Show(again);
    }

    IEnumerable<Track> Tracks(Composer c) => guide!.Works.Where(w => w.Composer == c.Key).SelectMany(w => works.GetValueOrDefault(w.Id) ?? []).Concat(others.GetValueOrDefault(c.Key) ?? []);

    ComposerRow? expanded;
    long? wanted;
    bool filling;

    void Expand(ComposerRow row)
    {
        if (row == expanded) return;
        foreach (var w in Items.OfType<WorkRow>().ToArray()) Items.Remove(w);
        expanded = row;
        int at = Items.IndexOf(row) + 1;
        foreach (var w in guide!.Works.Where(w => w.Composer == row.Composer.Key).OrderBy(w => w.Year)) Items.Insert(at++, new WorkRow(row.Era, row.Composer, w, Count(works.GetValueOrDefault(w.Id))));
        if (others.TryGetValue(row.Composer.Key, out var rest)) Items.Insert(at, new WorkRow(row.Era, row.Composer, null, Count(rest)));
    }

    static int Count(List<Track>? t) => t?.Select(x => x.AlbumId).Distinct().Count() ?? 0;

    partial void OnSelectedChanged(GuideRow? value)
    {
        (Current, Recordings, Empty) = (null, [], "");
        Shelf.Close();
        Split([]);
        // 글자를 쳐서 접힌 시대의 작곡가로 가면 펴서 보인다. 다시 읽을 때는 접은 그대로 둔다.
        if (!filling && (value switch { ComposerRow c => c.Era, WorkRow w => w.Era, _ => null }) is { } era) era.Open = true;
        switch (value)
        {
            case ComposerRow c:
                Expand(c);
                Notes = [new("작곡가", $"{c.Composer.Name} ({c.Life})", c.Composer.Article)];
                Split(AlbumsOf(Tracks(c.Composer)));
                if (all.Count == 0) Empty = "이 작곡가의 곡이 라이브러리에 없습니다.";
                break;
            case WorkRow w:
                var tracks = w.Work == null ? others.GetValueOrDefault(w.Composer.Key) : works.GetValueOrDefault(w.Work.Id);
                Recordings = RecordingsOf(tracks);
                Current = Recordings.FirstOrDefault(r => r.Album.Id == wanted) ?? Recordings.FirstOrDefault();
                if (Current == null) { Empty = "이 작품은 라이브러리에 없습니다."; Describe(); }
                break;
            default: Notes = []; break;
        }
    }

    IReadOnlyList<Album> AlbumsOf(IEnumerable<Track> tracks) => tracks.GroupBy(t => t.AlbumId).OrderByDescending(g => g.Count()).Select(g => app.Catalog.Album(g.Key)).OfType<Album>().ToArray();

    async partial void OnCurrentChanged(Recording? value)
    {
        int mine = ++shows;
        if (value == null) { Rows = []; return; }
        Describe();
        var all = await Task.Run(() => app.Library.AlbumTracks(value.Album.Id));
        if (mine != shows) return;
        var ids = value.Tracks.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool part = all.Any(t => !ids.Contains(t.Path)); // 앨범이 통째로 그 작품이면 표시할 필요가 없다
        Rows = all.Select(t => new TrackRow(t, t.Number == 0 ? "" : $"{t.Number}") { Marked = part && ids.Contains(t.Path) }).ToArray();
    }

    void Describe()
    {
        if (Selected is not WorkRow w) return;
        Notes = [About(w.Composer, w.Work), .. Current is { } r ? Performers(r) : []];
    }

    static Note About(Composer c, Work? w) => w == null ? new("작곡가", c.Name, c.Article) : new("작품", $"{w.Title} ({w.Year})", w.Article);

    IEnumerable<Note> Performers(Recording r) => matcher!.Performers([.. r.Tracks.Select(t => t.Artist).Distinct(), .. r.Tracks.SelectMany(t => new[] { t.SourceArtist, t.Source }).Distinct(), r.Album.Artist, r.Album.Title, System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(r.Tracks[0].Path))])
        .Select(p => new Note("연주", p.Name, p.Article));

    Recording[] RecordingsOf(IEnumerable<Track>? tracks) => (tracks ?? []).GroupBy(t => t.AlbumId).Select(g => app.Catalog.Album(g.Key) is { } a ? new Recording(a, g.OrderBy(t => t.Disc).ThenBy(t => t.Number).ToArray()) : null).OfType<Recording>()
        .OrderBy(r => r.Album.Compilation).ThenByDescending(r => r.Tracks.Count).ThenBy(r => r.Album.Title, Core.Library.Library.Korean).ToArray();

    // ── 휴대폰 화면에 보일 것. 이 화면에서 고른 것은 건드리지 않는다. ──

    /// <summary>곡과 작품을 다 이을 때까지 기다린다. 기다리는 사이 라이브러리가 바뀌면 새로 잇는 것까지 기다린다.</summary>
    public async Task Whole()
    {
        Task mine;
        do await (mine = Load()); while (mine != loading);
    }

    public IEnumerable<(Composer Composer, int Tracks)> Composers() => guide!.Composers.Select(c => (c, Tracks(c).Count()));

    /// <returns>작품마다 그 작품이 든 앨범 수. 작품이 없는 것은 어느 작품인지 모르는 곡이다.</returns>
    public (Composer Composer, Note Note, (Work? Work, int Albums)[] Works, IReadOnlyList<Album> Albums)? ComposerInfo(string key)
    {
        if (guide!.Composers.FirstOrDefault(c => c.Key == key) is not { } c) return null;
        var list = guide.Works.Where(w => w.Composer == key).OrderBy(w => w.Year).Select(w => ((Work?)w, Count(works.GetValueOrDefault(w.Id)))).ToList();
        if (others.TryGetValue(key, out var rest)) list.Add((null, Count(rest)));
        return (c, About(c, null), [.. list], AlbumsOf(Tracks(c)));
    }

    /// <param name="work">없으면 그 작곡가의 작품을 알 수 없는 곡</param>
    public (Composer Composer, Work? Work, Note Note, (Recording Recording, Note[] Notes)[] Recordings)? WorkInfo(string composer, string? work)
    {
        var w = guide!.Work(work);
        if (guide.Composers.FirstOrDefault(c => c.Key == (w?.Composer ?? composer)) is not { } c || work != null && w == null) return null;
        return (c, w, About(c, w), [.. RecordingsOf(w == null ? others.GetValueOrDefault(c.Key) : works.GetValueOrDefault(w.Id)).Select(r => (r, Performers(r).ToArray()))]);
    }

    /// <summary>그 곡이 어느 작곡가의 어느 작품인지. 클래식이 아니면 null</summary>
    public (Composer Composer, Work? Work)? Place(Track t)
    {
        bool Has(List<Track> list) => list.Any(x => x.Path == t.Path);
        if (works.FirstOrDefault(w => Has(w.Value)).Key is { } id && guide!.Work(id) is { } work) return (guide.Of(work), work);
        return others.FirstOrDefault(o => Has(o.Value)).Key is { } key ? (guide!.Composers.First(c => c.Key == key), null) : null;
    }

    /// <summary>앨범의 다른 곡은 빼고 이 작품만 재생한다.</summary>
    [RelayCommand] void PlayWork() { if (Current is { } r) app.Play(r.Tracks.Select(t => new TrackRow(t)).ToArray(), 0); }

    /// <param name="work">작품 번호. 빈 글자면 클래식이 아님, null 이면 자동</param>
    public async Task Choose(IReadOnlyCollection<string> paths, string? work)
    {
        await Task.Run(() => app.Library.ChooseWork(paths, work));
        stale = true;
        await Load();
        app.Notify(work == null ? $"{paths.Count:N0}곡의 작품을 자동으로 찾습니다." : work.Length == 0 ? $"{paths.Count:N0}곡을 유럽 클래식에서 뺐습니다." : $"{paths.Count:N0}곡을 '{guide!.Work(work)!.Title}'에 넣었습니다.");
    }
}
