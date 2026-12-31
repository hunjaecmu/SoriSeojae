using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core;
using Music.Core.Library;
using Library = Music.Core.Library.Library;
using Music.Core.Playback;
using Music.Core.Popular;
using Music.Core.Radio;

namespace Music.App.Models;

public enum Section { None, Home, Albums, Artists, Tracks, Genres, Composers, Classical, Folders, Favorites, Playlists, History, Queue, Settings, Compilations, Later, Radio, Popular }

/// <summary>프로그램 전체의 상태와 화면 이동. 만든 스레드에서만 쓴다.</summary>
public sealed partial class AppModel : ObservableObject
{
    readonly string settingsPath;
    readonly DispatcherTimer saving, searching, toast, queueSaving, positionSaving;
    readonly Stack<object> back = new();
    readonly SearchPage search;
    readonly HomePage home;
    readonly AlbumsPage albums;
    readonly GroupPage artists, composers, genres;
    readonly ClassicalPage classical;
    readonly PopularPage popular;
    readonly FoldersPage folders;
    readonly FavoritesPage favorites;
    readonly LaterPage later;
    readonly PlaylistsPage playlists;
    readonly HistoryPage history;
    readonly TracksPage tracks;
    readonly QueuePage queue;
    readonly SettingsPage settingsPage;
    readonly Dictionary<Section, object> sections;
    CancellationTokenSource? scanCancel;
    Task scan = Task.CompletedTask;

    public AppModel(string dataFolder, Player? player = null, Autostart? autostart = null, Schedules? schedules = null, Bios? bios = null)
    {
        Autostart = autostart ?? new();
        Dispatcher = Dispatcher.CurrentDispatcher;
        DataFolder = Directory.CreateDirectory(dataFolder).FullName;
        settingsPath = Path.Combine(DataFolder, "settings.json");
        Settings = Settings.Load(settingsPath);
        Library = new Library(dataFolder);
        Schedules = schedules ?? new Schedules(DataFolder);
        Bios = bios ?? new Bios(DataFolder);
        Player = player ?? new Player();
        saving = Timer(1000, SaveSettings);
        searching = Timer(120, RunSearch);
        toast = Timer(6000, () => Message = null);
        queueSaving = Timer(2000, SaveQueue);
        positionSaving = Timer(15000, SavePosition);
        (albums, tracks, folders, favorites, playlists, history, queue, search, settingsPage) = (new(this), new(this), new(this), new(this), new(this), new(this), new(this), new(this), new(this));
        (artists, composers, genres) = (new(this, "아티스트", GroupKind.Person), new(this, "작곡가", GroupKind.Composer), new(this, "장르", GroupKind.Genre));
        home = new(this);
        classical = new(this);
        popular = new(this);
        later = new(this);
        radio = new(this);
        sections = new()
        {
            [Section.Home] = home, [Section.Classical] = classical, [Section.Popular] = popular,
            [Section.Albums] = albums, [Section.Artists] = artists, [Section.Tracks] = tracks, [Section.Genres] = genres, [Section.Composers] = composers, [Section.Folders] = folders, [Section.Radio] = radio,
            [Section.Favorites] = favorites, [Section.Later] = later, [Section.Playlists] = playlists, [Section.History] = history, [Section.Queue] = queue, [Section.Settings] = settingsPage,
        };
        Bar = new PlayerModel(this);
        Phone = new PhoneModel(this);
        // 재생 엔진의 알림은 다른 스레드에서 온다.
        Player.QueueChanged += () => Dispatcher.BeginInvoke(() => { queue.Refresh(); SaveQueueSoon(); });
        Player.TrackStarted += _ => Dispatcher.BeginInvoke(() => { queue.Refresh(); Bar.Started(); SaveQueueSoon(); });
        Player.TrackFailed += (item, e) => Dispatcher.BeginInvoke(() => { Failed?.Invoke(new InvalidOperationException(item.Path, e)); Notify(Player.Status.Live ? $"방송을 듣지 못합니다: {Bar.Name(item.Path)} ({Errors.Text(e)})" : $"재생하지 못해 건너뜁니다: {Catalog.Track(item.Path)?.Title ?? Path.GetFileName(item.Path)} ({Reason(e, item.Path)})"); });
        Player.DeviceFailed += e => Dispatcher.BeginInvoke(() => Notify("소리 장치를 쓸 수 없어 멈췄습니다", e));
        Page = home;
    }

    DispatcherTimer Timer(int ms, Action act)
    {
        var t = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); act(); };
        return t;
    }

    string Reason(Exception e, string path) => File.Exists(path) ? Errors.Text(e) : Catalog.Track(path) is { Online: false } || !Directory.Exists(Path.GetPathRoot(path)) ? "폴더가 연결되어 있지 않음" : "파일이 없음";

    /// <summary>화면에 짧게 알린 문제의 자세한 내용. 기록 파일에 남긴다.</summary>
    public event Action<Exception>? Failed;

    public Dispatcher Dispatcher { get; }
    /// <summary>라이브러리와 설정을 둔 폴더</summary>
    public string DataFolder { get; }
    public Library Library { get; }
    public Player Player { get; }
    public Settings Settings { get; }
    public Bios Bios { get; }
    public Autostart Autostart { get; }
    public PlayerModel Bar { get; }
    public PhoneModel Phone { get; }
    public HomePage Home => home;
    public Catalog Catalog { get; private set; } = Catalog.Empty;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Section))] public partial object Page { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    /// <summary>잠깐 떴다 사라지는 알림</summary>
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EmptyText))] public partial bool Scanning { get; set; }
    [ObservableProperty] public partial string ScanText { get; set; } = "";
    /// <summary>0~1. 전체를 아직 모르면 음수</summary>
    [ObservableProperty] public partial double ScanProgress { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EmptyText))] public partial bool Loaded { get; set; }

    /// <summary>앨범이 하나도 없을 때 보일 말</summary>
    public string EmptyText => !Loaded || Catalog.Albums.Count > 0 ? "" : Scanning ? "음악을 살펴보고 있습니다. 끝나면 여기에 앨범이 나타납니다." : settingsPage.Folders.Count == 0 ? "왼쪽 아래 설정에서 음악 폴더를 추가해 주세요." : "등록한 폴더에서 음악을 찾지 못했습니다.";

    public SettingsPage SettingsPage => settingsPage;
    public ClassicalPage Classical => classical;
    public PopularPage Popular => popular;

    /// <summary>왼쪽 메뉴에서 켜질 항목</summary>
    public Section Section => Of(Page) != Section.None || Page is not (AlbumPage or PersonPage) ? Of(Page) : back.Select(Of).FirstOrDefault(s => s != Section.None);

    Section Of(object page) => sections.FirstOrDefault(s => s.Value == page).Key;

    // ── 시작과 끝 ────────────────────────────────────────

    public async Task Start()
    {
        if (await Task.Run(Library.LoadQueue) is { } last)
        {
            Player.Restore(last);
            Bar.Restore(last);
        }
        restored = true;
        _ = Phone.Apply();
        await ChangeRadio();
        await Reload();
        Loaded = true;
        positionSaving.Start();
        if (settingsPage.Folders.Count == 0) Page = new WelcomePage(this);
        else await Scan();
    }

    public void Close()
    {
        scanCancel?.Cancel();
        Phone.Close();
        Bar.Stop();
        foreach (var t in new[] { searching, toast, saving, queueSaving, positionSaving }) t.Stop();
        SaveSettings();
        var state = Player.Save();
        Player.Dispose();
        try { Task.WaitAll([scan, reading, writing, Bar.Waving], 3000); } catch (AggregateException) { } // 훑기는 묶음마다 저장하므로 멈춰도 잃는 것이 없다
        try { if (restored) Library.SaveQueue(state); } // 되살리기 전에 닫으면 빈 대기열로 덮어쓰지 않는다
        catch (Microsoft.Data.Sqlite.SqliteException) { /* 닫는 중이라 알릴 곳이 없다 */ }
        Library.Dispose();
    }

    [RelayCommand]
    void OpenDataFolder()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DataFolder) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Notify("폴더를 열지 못했습니다", e); }
    }

    public void SaveSettingsSoon() { saving.Stop(); saving.Start(); }

    void SaveSettings()
    {
        try { Settings.Save(settingsPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify("설정을 저장하지 못했습니다", e); }
    }

    // ── 대기열 저장 ──────────────────────────────────────

    bool restored;
    Task writing = Task.CompletedTask; // 먼저 저장한 것이 나중 것을 덮지 않게 차례로 쓴다

    void SaveQueueSoon() { if (restored) { queueSaving.Stop(); queueSaving.Start(); } }

    void SaveQueue()
    {
        var state = Player.Save();
        Later(() => Library.SaveQueue(state));
    }

    // 갑자기 꺼져도 듣던 위치 근처에서 이어지게 한다.
    void SavePosition()
    {
        if (Bar.IsPlaying && !queueSaving.IsEnabled) SaveQueuePosition();
        positionSaving.Start();
    }

    void SaveQueuePosition()
    {
        var state = Player.Save();
        Later(() => Library.SavePosition(state.Current, state.Seconds));
    }

    void Later(Action write) => writing = writing.ContinueWith(_ =>
    {
        try { write(); } catch (Microsoft.Data.Sqlite.SqliteException e) { Dispatcher.BeginInvoke(() => Notify("대기열을 저장하지 못했습니다", e)); }
    }, TaskScheduler.Default);

    public void Notify(string text) { Message = text; toast.Stop(); toast.Start(); }
    public void Notify(string text, Exception e) { Failed?.Invoke(e); Notify($"{text}: {Errors.Text(e)}"); }

    // ── 화면 이동 ────────────────────────────────────────

    void Go(object page)
    {
        if (page == Page) return;
        back.Push(Page);
        Page = page;
        BackCommand.NotifyCanExecuteChanged();
    }

    bool CanBack => back.Count > 0;

    [RelayCommand(CanExecute = nameof(CanBack))]
    void Back()
    {
        if (!back.TryPop(out var page)) return;
        bool left = Page == search;
        Page = page;
        if (page == search) SearchText = search.Query;
        else if (left) SearchText = "";
        BackCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    void Open(Section section)
    {
        if (Page is WelcomePage && section != Section.Settings) return;
        // 홈의 숫자를 누르면 센 것이 그대로 보여야 한다.
        if (section == Section.Compilations) (section, albums.Kind) = (Section.Albums, AlbumKind.Compilations);
        else if (section == Section.Albums && Page == home && albums.Kind == AlbumKind.Compilations) albums.Kind = AlbumKind.Regular;
        Go(sections[section]);
        if (section == Section.Classical) _ = classical.Load();
        if (section == Section.Popular) _ = popular.Load();
        (sections[section] as GroupPage)?.Tell();
        SearchText = "";
    }

    /// <summary>가수의 소개에 적힌 갈래를 연다.</summary>
    [RelayCommand]
    async Task OpenGenre(Genre genre)
    {
        object from = Page;
        await popular.Show(genre);
        if (Page != from) return;
        Go(popular);
        SearchText = "";
    }

    [RelayCommand]
    void OpenLink(string url)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Notify("브라우저를 열지 못했습니다", e); }
    }

    /// <summary>유럽 클래식에 든 곡이면 그 작품을 연다. 보던 화면은 뒤로 가기로 돌아간다.</summary>
    public async Task<bool> OpenClassical(TrackRow row)
    {
        object from = Page;
        if (row.Track is not { } t || from == classical || from is WelcomePage) return false;
        await classical.Load();
        if (Page != from || !classical.Show(t)) return false; // 기다리는 동안 다른 화면으로 갔으면 그대로 둔다
        Go(classical);
        SearchText = "";
        return true;
    }

    [RelayCommand]
    async Task OpenAlbum(Album album)
    {
        if (Page is AlbumPage p && p.Album.Id == album.Id) return;
        var list = await Task.Run(() => Library.AlbumTracks(album.Id));
        if (list.Count == 0) Notify("이 앨범의 파일을 찾지 못했습니다.");
        else Go(new AlbumPage(this, album, list, await Others(album)));
    }

    /// <summary>같은 아티스트의 다른 앨범. 여러 아티스트의 앨범이면 없다.</summary>
    async Task<IReadOnlyList<Album>> Others(Album album)
    {
        if (string.IsNullOrEmpty(album.Artist) || album.Artist == Library.VariousArtists || Catalog.Artists.FirstOrDefault(a => a.Name == album.Artist) is not { } p) return [];
        return (await Task.Run(() => Library.AlbumsBy(p.Id))).Where(a => a.Id != album.Id && !a.Compilation).ToArray();
    }

    [RelayCommand]
    async Task OpenPerson(Person person)
    {
        var list = await Task.Run(() => Library.AlbumsBy(person.Id));
        Go(new PersonPage(this, person, list));
    }

    /// <summary>화면에 적힌 아티스트 이름으로 연다. 여러 명을 이어 적은 이름이면 검색으로 보낸다.</summary>
    [RelayCommand]
    async Task OpenArtist(string? name)
    {
        if (string.IsNullOrEmpty(name) || name == Library.VariousArtists) return;
        if (Catalog.Artists.FirstOrDefault(a => a.Name == name) is { } p) await OpenPerson(p);
        else SearchText = name;
    }

    // ── 검색 ─────────────────────────────────────────────

    partial void OnSearchTextChanged(string value)
    {
        searching.Stop();
        if (value.Trim().Length > 0) searching.Start();
        else if (Page == search) Back();
    }

    async void RunSearch()
    {
        string query = SearchText;
        var result = await Task.Run(() => Library.Search(query));
        if (query != SearchText) return; // 그 사이 더 입력했다
        (search.ShowAll, search.Query, search.Result) = (false, query.Trim(), result);
        if (Page is not WelcomePage) Go(search);
    }

    // ── 재생 ─────────────────────────────────────────────

    public void Play(IReadOnlyList<TrackRow> rows, int start)
    {
        if (rows.Count == 0) return;
        if (rows[start].QueueId is { } id) Player.JumpTo(id);
        else Player.Play(rows.Select(r => r.Path), start);
    }

    async Task<IReadOnlyList<TrackRow>> PageRows() => Page switch { IRows p => p.Rows, GroupPage g => await g.Tracks(), _ => [] };

    /// <param name="part">화면 안에 펼친 앨범. 없으면 화면 전체</param>
    [RelayCommand] async Task PlayPage(IRows? part) => Play(part?.Rows ?? await PageRows(), 0);

    [RelayCommand]
    async Task ShufflePage(IRows? part)
    {
        var rows = part?.Rows ?? await PageRows();
        if (rows.Count == 0) return;
        Bar.Shuffle = true;
        Play(rows, Random.Shared.Next(rows.Count));
    }

    /// <summary>컴필레이션으로 보거나 보지 않게 한다. 자동 판단보다 앞선다.</summary>
    [RelayCommand]
    async Task ToggleCompilation(Album a)
    {
        await Task.Run(() => Library.SetCompilation(a.Id, !a.Compilation));
        await Reload();
        Notify(a.Compilation ? $"'{a.Title}'을(를) 일반 앨범으로 옮겼습니다." : $"'{a.Title}'을(를) 컴필레이션으로 옮겼습니다.");
    }

    [RelayCommand] async Task PlayAlbum(Album a) => Player.Play(await Paths(a));
    [RelayCommand] async Task PlayAlbumNext(Album a) => AddNext(await Paths(a));
    [RelayCommand] async Task PlayAlbumLast(Album a) => AddLast(await Paths(a));
    public Task<string[]> Paths(Album a) => Task.Run(() => Library.AlbumTracks(a.Id).Select(t => t.Path).ToArray());

    public void AddNext(IReadOnlyCollection<string> paths) { Player.AddNext(paths); Notify($"{paths.Count:N0}곡을 다음에 재생합니다."); }
    public void AddLast(IReadOnlyCollection<string> paths) { Player.AddLast(paths); Notify($"{paths.Count:N0}곡을 대기열 끝에 넣었습니다."); }

    public void RemoveFromQueue(IEnumerable<TrackRow> rows)
    {
        // 지금 곡은 맨 나중에 뺀다. 먼저 빼면 곧 빠질 다음 곡이 잠깐 재생된다.
        foreach (var r in rows.OrderBy(r => r.QueueId == Bar.CurrentId).ToArray()) if (r.QueueId is { } id) Player.Remove(id);
    }

    [RelayCommand] void ClearQueue() => Player.ClearQueue();

    // ── 폴더와 훑기 ──────────────────────────────────────

    public async Task AddFolder(string path)
    {
        if (!await ChangeFolders(() => Library.AddFolder(path))) return;
        if (Page is WelcomePage) Page = home;
        if (back.Any(p => p is WelcomePage)) back.Clear();
        BackCommand.NotifyCanExecuteChanged();
        await Scan();
    }

    public async Task RemoveFolder(MusicFolder folder)
    {
        if (!await ChangeFolders(() => Library.RemoveFolder(folder.Id))) return;
        await Reload();
        if (settingsPage.Folders.Count > 0) await Scan(); // 멈춘 훑기를 이어서 한다
    }

    async Task<bool> ChangeFolders(Action change)
    {
        // 훑는 중에 폴더가 바뀌면 없어진 폴더의 곡을 저장하려다 실패하므로 먼저 멈춘다.
        bool stopped = Scanning;
        scanCancel?.Cancel();
        try { await scan; } catch (Exception) { /* Scan 이 이미 알렸다 */ }
        try { await Task.Run(change); return true; }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            if (e is InvalidOperationException) Notify(e.Message); // 이미 등록한 폴더라는 안내
            else Notify("폴더를 바꾸지 못했습니다", e);
            if (stopped) _ = Scan();
            return false;
        }
    }

    [RelayCommand]
    public async Task Scan()
    {
        if (Scanning) return;
        Scanning = true;
        (ScanText, ScanProgress) = ("음악 찾는 중", -1);
        using var cancel = scanCancel = new CancellationTokenSource();
        bool covers = false;
        var progress = new Progress<ScanProgress>(p =>
        {
            if (!Scanning || cancel != scanCancel) return; // 끝난 뒤에 늦게 온 것
            ScanProgress = p.Total > 0 ? (double)p.Done / p.Total : -1;
            ScanText = p.Step switch { ScanStep.Listing => $"음악 찾는 중  {p.Done:N0}곡", ScanStep.Reading => $"태그 읽는 중  {p.Done:N0} / {p.Total:N0}", _ => $"표지 만드는 중  {p.Done:N0} / {p.Total:N0}" };
            if (p.Step == ScanStep.Covers && !covers) { covers = true; _ = Reload(); } // 표지가 없어도 먼저 보여 준다
        });
        try
        {
            var run = Library.Scan(progress, cancel.Token);
            scan = run;
            var r = await run;
            bool offline = settingsPage.Folders.Any(f => f.Online == r.OfflineFolders.Contains(f.Path));
            if (r.Added + r.Updated + r.Missing + r.Skipped > 0 || covers || offline) await Reload();
            if (r.OfflineFolders.Count > 0) Notify($"연결되지 않은 폴더가 있습니다: {string.Join(", ", r.OfflineFolders)}");
            else if (r.Added > 0) Notify($"새 곡 {r.Added:N0}개를 넣었습니다.");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Notify("음악 폴더를 살펴보다 멈췄습니다", e); }
        finally { Scanning = false; if (scanCancel == cancel) scanCancel = null; }
    }

    int reloads;
    Task reading = Task.CompletedTask;

    async Task Reload()
    {
        int mine = ++reloads;
        var run = Task.Run(async () => (await Catalog.Load(Library), Library.Folders(), Library.Skipped()));
        reading = Task.WhenAll(reading, run);
        var (catalog, registered, skipped) = await run;
        if (mine != reloads) return; // 더 새로운 읽기가 뒤따른다
        Catalog = catalog;
        artists.Refresh(catalog.Artists);
        composers.Refresh(catalog.Composers);
        genres.Refresh(catalog.Genres);
        folders.Refresh(catalog.Folders);
        settingsPage.Folders = registered;
        settingsPage.Skipped = skipped.Select(s => new SkippedFile(s.Path, s.Reason)).ToArray();
        queue.Refresh(true);
        Bar.Refresh();
        OnPropertyChanged(nameof(EmptyText));
        await Task.WhenAll(classical.Refresh(), popular.Refresh(), home.Refresh(), albums.Refresh(), tracks.Refresh(), LoadPersonal());
    }
}
