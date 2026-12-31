using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Classical;
using Music.Core.Library;
using Music.Core.Popular;

namespace Music.App.Models;

/// <summary>화면에 보이는 한 가수의 소개. 처음 보는 가수면 위키백과에서 받는다.</summary>
public sealed partial class Bio(AppModel app) : ObservableObject
{
    int runs;
    /// <summary>보고 있는 가수. 없으면 null</summary>
    [ObservableProperty] public partial string? Name { get; set; }

    public AppModel App => app;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Any), nameof(CanHide), nameof(Long))] public partial Note? Note { get; set; }
    /// <summary>글이 없을 때의 말</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Any))] public partial string State { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Any))] public partial bool Hidden { get; set; }
    /// <summary>이 가수가 대표하는 갈래</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Any))] public partial IReadOnlyList<Genre> Genres { get; set; } = [];
    /// <summary>글을 끝까지 펼쳤는가</summary>
    [ObservableProperty] public partial bool Open { get; set; }
    public bool Any => Note != null || State.Length > 0 || Hidden || Genres.Count > 0;
    public bool CanHide => Note != null;
    /// <summary>접어 둘 만큼 긴 글인가</summary>
    public bool Long => Note?.Text.Length > 160;

    /// <summary>같은 가수를 다시 보이면 아무것도 하지 않는다. 받지 못했던 것은 다시 해 본다.</summary>
    public async Task Show(string? who)
    {
        if (!app.Settings.Bios || who is null or "" || who == Library.VariousArtists) { ++runs; (Name, Note, State, Hidden, Genres) = (null, null, "", false, []); return; }
        if (who == Name && (State.Length == 0)) return;
        int mine = ++runs;
        (Name, Note, State, Hidden, Open, Genres) = (who, null, "", false, false, []);
        var (known, article, genres) = await Task.Run(() => (app.Bios.Known(who, out var a), a, PopGuide.Default.Find(who).Select(x => x.Genre).Distinct().ToArray()));
        if (mine != runs) return;
        Genres = genres;
        while (!known)
        {
            await Task.Delay(500); // 화살표로 빠르게 지나가는 가수는 묻지 않는다
            if (mine != runs) return;
            State = "소개를 찾고 있습니다.";
            try { (article, known) = (await Task.Run(() => app.Bios.Find(who)), true); }
            catch (BusyException e)
            {
                if (mine != runs) return;
                State = "위키백과가 잠시 쉬어 달라고 해서 기다리고 있습니다. 곧 다시 받습니다.";
                await Task.Delay(e.Wait + TimeSpan.FromSeconds(1));
            }
            catch (Exception e) when (Bios.Failed(e)) { if (mine == runs) State = "소개를 받지 못했습니다. 인터넷 연결을 확인해 주세요."; return; }
            if (mine != runs) return;
        }
        State = "";
        Hidden = app.Bios.Hidden(who);
        if (article != null) Note = Of(article);
    }

    public static Note Of(Article a) => new("소개", a.Title, a) { Lead = !Bios.Bundled(a) };

    [RelayCommand] void Toggle() => Open = !Open;

    [RelayCommand]
    async Task Hide()
    {
        if (Name is not { } n) return;
        await Task.Run(() => app.Bios.Hide(n, true));
        if (Name == n) (Note, Hidden) = (null, true);
    }

    [RelayCommand]
    async Task Restore()
    {
        if (Name is not { } n) return;
        await Task.Run(() => app.Bios.Hide(n, false));
        Name = null;
        await Show(n);
    }
}

public sealed record GenreRow(EraRow Era, Genre Genre, int Artists) : GuideRow(Genre.Name) { public bool Owned => Artists > 0; public string Years => Genre.Years; public override EraRow Under => Era; }
/// <param name="People">라이브러리에서 이 가수인 사람. 표기가 여럿일 수 있다.</param>
public sealed record ArtistRow(EraRow Era, Genre Genre, PopArtist Artist, IReadOnlyList<Person> People) : GuideRow(Artist.Name) { public bool Owned => People.Count > 0; public int Albums => People.Sum(p => p.Albums); public override EraRow Under => Era; }

/// <summary>대중음악: 갈래의 안내와 그 갈래를 대표하는 가수</summary>
public sealed partial class PopularPage(AppModel app) : ObservableObject
{
    Dictionary<string, Person[]> people = [];
    bool stale = true, filling;
    int runs, shows;
    Task loading = Task.CompletedTask;
    GenreRow? expanded;

    public AppModel App => app;
    public ObservableCollection<GuideRow> Items { get; } = [];
    [ObservableProperty] public partial GuideRow? Selected { get; set; }
    [ObservableProperty] public partial IReadOnlyList<Note> Notes { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Album> Albums { get; set; } = [];
    [ObservableProperty] public partial string Empty { get; set; } = "";
    /// <summary>가수를 골랐을 때의 소개</summary>
    public Bio Bio { get; } = new(app);
    /// <summary>앨범 칸에서 펼친 앨범</summary>
    public Shelf Shelf { get; } = new(app);
    /// <summary>소개를 끈 것을 알린다.</summary>
    public string Off => Selected is ArtistRow && !app.Settings.Bios ? "가수 소개를 설정에서 꺼 두었습니다." : "";

    public Task Load() => stale ? loading = Read() : loading;

    /// <summary>다시 읽는 중이면 새것이 올 때까지 기다린다.</summary>
    public async Task Whole()
    {
        Task mine;
        do await (mine = Load()); while (mine != loading);
    }

    // ── 휴대폰이 보는 것 ─────────────────────────────────

    /// <returns>갈래마다 라이브러리에 있는 대표 가수의 수</returns>
    public IEnumerable<(Genre Genre, int Artists)> Genres() => PopGuide.Default.Genres.Select(g => (g, g.Artists.Count(a => Who(a).Count > 0)));

    public (Genre Genre, Note Note, (PopArtist Artist, int Albums)[] Artists, IReadOnlyList<Person> People)? GenreInfo(string key) =>
        PopGuide.Default.Genres.FirstOrDefault(g => g.Key == key) is { } g ? (g, About(g), g.Artists.Select(a => (a, Who(a).Sum(p => p.Albums))).ToArray(), g.Artists.SelectMany(Who).DistinctBy(p => p.Id).ToArray()) : null;

    /// <summary>안내에 든 가수. 라이브러리에 없으면 사람이 비어 있다.</summary>
    public IReadOnlyList<Person>? Singer(string name) => PopGuide.Default.Genres.SelectMany(g => g.Artists).FirstOrDefault(a => a.Name == name) is { } a ? Who(a) : null;

    /// <summary>라이브러리나 안내에 있는 이름인가</summary>
    public bool Knows(string name) => people.ContainsKey(TextTools.Key(name)) || PopGuide.Default.Find(name).Any();

    static Note About(Genre g) => new("갈래", $"{g.Name} ({g.Years})", g.Article);

    public Task<Album[]> AlbumsOf(IReadOnlyList<Person> who) => Task.Run(() => who.SelectMany(p => app.Library.AlbumsBy(p.Id)).DistinctBy(x => x.Id).OrderBy(x => x.Compilation).ToArray());

    public Task Refresh()
    {
        stale = true;
        return app.Page == this || Items.Count > 0 ? Load() : Task.CompletedTask;
    }

    async Task Read()
    {
        int mine = ++runs;
        stale = false;
        var found = await Task.Run(() => { _ = PopGuide.Default; return app.Library.Everyone().GroupBy(p => TextTools.Key(p.Name)).ToDictionary(g => g.Key, g => g.ToArray()); });
        if (mine != runs) return;
        people = found;
        var (genre, artist) = (Selected switch { GenreRow g => g.Genre, ArtistRow a => a.Genre, _ => null }, (Selected as ArtistRow)?.Artist);
        long? opened = Shelf.Opened?.Album.Id;
        filling = true;
        Items.Clear();
        expanded = null;
        foreach (var group in PopGuide.Default.Genres.GroupBy(g => g.Group))
        {
            var head = new EraRow(group.Key) { Open = !app.Settings.ClosedGenres.Contains(group.Key) };
            head.PropertyChanged += (_, _) => { app.Settings.ClosedGenres = Items.OfType<EraRow>().Where(e => !e.Open).Select(e => e.Name).ToArray(); app.SaveSettingsSoon(); };
            Items.Add(head);
            foreach (var g in group) Items.Add(new GenreRow(head, g, g.Artists.Count(a => Who(a).Count > 0)));
        }
        Choose(genre, artist);
        filling = false;
        if (opened is { } id && app.Catalog.Album(id) is { } again) _ = Shelf.Show(again);
    }

    void Choose(Genre? genre, PopArtist? artist)
    {
        var rows = Items.OfType<GenreRow>().ToArray();
        var row = rows.FirstOrDefault(r => r.Genre == genre) ?? rows.FirstOrDefault(r => r.Era.Open && r.Owned) ?? rows.FirstOrDefault(r => r.Era.Open) ?? rows.FirstOrDefault();
        if (row != null) Expand(row);
        Selected = artist != null && Items.OfType<ArtistRow>().FirstOrDefault(a => a.Artist == artist) is { } a ? a : row;
    }

    /// <summary>다른 화면에서 고른 갈래를 보인다.</summary>
    public async Task Show(Genre genre)
    {
        await Load();
        Choose(genre, null);
    }

    IReadOnlyList<Person> Who(PopArtist a) => PopGuide.Keys(a).SelectMany(k => people.GetValueOrDefault(k) ?? []).DistinctBy(p => p.Id).ToArray();

    void Expand(GenreRow row)
    {
        if (row == expanded) return;
        foreach (var a in Items.OfType<ArtistRow>().ToArray()) Items.Remove(a);
        expanded = row;
        int at = Items.IndexOf(row) + 1;
        foreach (var a in row.Genre.Artists) Items.Insert(at++, new ArtistRow(row.Era, row.Genre, a, Who(a)));
    }

    async partial void OnSelectedChanged(GuideRow? value)
    {
        int mine = ++shows;
        (Notes, Albums, Empty) = ([], [], "");
        Shelf.Close();
        OnPropertyChanged(nameof(Off));
        if (value == null) return;
        if (!filling && value.Under is { } era) era.Open = true;
        IReadOnlyList<Person> who;
        if (value is GenreRow g)
        {
            Expand(g);
            Notes = [About(g.Genre)];
            _ = Bio.Show(null);
            who = Items.OfType<ArtistRow>().SelectMany(a => a.People).DistinctBy(p => p.Id).ToArray();
        }
        else if (value is ArtistRow a)
        {
            _ = Bio.Show(a.Name);
            who = a.People;
        }
        else return;
        var albums = await AlbumsOf(who);
        if (mine != shows) return;
        Albums = albums;
        Empty = albums.Length > 0 ? "" : value is GenreRow ? "이 갈래를 대표하는 가수의 앨범이 라이브러리에 없습니다." : "이 가수의 앨범이 라이브러리에 없습니다.";
    }
}
