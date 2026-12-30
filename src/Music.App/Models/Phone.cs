using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Library;
using Music.Core.Network;
using Music.Core.Playback;
using Music.Core.Popular;
using QRCoder;

namespace Music.App.Models;

public sealed record PhoneRow(Phone Phone)
{
    public string Name => Phone.Name;
    public string When => $"{Text.When(Phone.Added, DateTime.Now)}에 등록";
}

/// <summary>휴대폰에서 고르고 듣기. 설정에서 켤 때만 서버를 연다.</summary>
public sealed partial class PhoneModel : ObservableObject
{
    const int Ports = 10; // 다른 프로그램이 쓰는 포트면 그다음 것을 써 본다
    readonly AppModel app;
    readonly DispatcherTimer renew;
    readonly string file;
    PhoneServer? server;
    bool changing;

    public PhoneModel(AppModel app)
    {
        this.app = app;
        file = Path.Combine(app.DataFolder, "phones.json");
        // 화면에 보이는 코드는 늘 쓸 수 있게 하되, 찍어 둔 옛 사진은 못 쓰게 한다.
        renew = new(PhoneServer.CodeLife / 2, DispatcherPriority.Background, (_, _) => ShowCode(), app.Dispatcher);
        renew.Stop();
    }

    /// <summary>이 PC 의 주소. 시험에서는 이 PC 안에서만 연다.</summary>
    internal System.Net.IPAddress? Local { get; set; }

    [ObservableProperty] public partial bool Ready { get; set; }
    /// <summary>휴대폰에서 여는 주소</summary>
    [ObservableProperty] public partial string Address { get; set; } = "";
    /// <summary>등록할 때 여는 주소. QR 코드에 든다.</summary>
    [ObservableProperty] public partial string PairAddress { get; set; } = "";
    [ObservableProperty] public partial ImageSource? Code { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PhoneRow> Phones { get; set; } = [];

    public bool On
    {
        get => app.Settings.PhoneOn;
        set
        {
            if (value == On) return;
            app.Settings.PhoneOn = value;
            app.SaveSettingsSoon();
            OnPropertyChanged();
            _ = Apply();
        }
    }

    /// <summary>설정에 맞게 서버를 열거나 닫는다.</summary>
    public async Task Apply()
    {
        if (changing) return; // 끝나면 다시 본다
        changing = true;
        try
        {
            while (On != (server != null))
                if (On) { if (!await Open()) return; }
                else { var s = server!; Shut(); await Task.Run(s.Dispose); }
        }
        finally { changing = false; }
    }

    async Task<bool> Open()
    {
        Exception? trouble = null;
        int first = app.Settings.PhonePort;
        for (int i = 0; i < Ports; i++)
            try
            {
                int port = first + i;
                var s = await Task.Run(() => new PhoneServer(file, app.Library.CoverFolder, port, Call, Song, null, Local));
                if (closed) { s.Dispose(); return false; }
                server = s;
                s.Added += p => app.Dispatcher.BeginInvoke(() => { if (server != s) return; Show(); ShowCode(); app.Notify($"휴대폰을 등록했습니다: {p.Name}"); });
                if (first != 0) app.Settings.PhonePort = s.Port; // 휴대폰에 담아 둔 주소가 바뀌지 않게 한다
                app.SaveSettingsSoon();
                NetworkChange.NetworkAddressChanged += Moved;
                renew.Start();
                Ready = true;
                Show();
                ShowCode();
                return true;
            }
            catch (Exception e) when (e is IOException or SocketException) { trouble = e; }
        app.Settings.PhoneOn = false;
        OnPropertyChanged(nameof(On));
        app.Notify("휴대폰 연결을 켜지 못했습니다", trouble!);
        return false;
    }

    void Moved(object? sender, EventArgs e) => app.Dispatcher.BeginInvoke(ShowCode);

    void Shut()
    {
        NetworkChange.NetworkAddressChanged -= Moved;
        renew.Stop();
        (server, Ready, Address, PairAddress, Code) = (null, false, "", "", null);
    }

    void Show() => Phones = server?.Phones.Reverse().Select(p => new PhoneRow(p)).ToArray() ?? [];

    void ShowCode()
    {
        if (server == null) return;
        if ((Local ?? PhoneServer.Here()) is not { } here) { (Address, PairAddress, Code) = ("집 안의 네트워크에 연결되어 있지 않습니다.", "", null); return; }
        Address = $"http://{here}:{server.Port}";
        PairAddress = $"{Address}/#{server.NewCode()}"; // # 뒤는 서버로 보내지 않는 부분이라 주소 기록에 남지 않는다
        Code = Draw(PairAddress);
    }

    static ImageSource Draw(string text)
    {
        using var q = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var m = q.ModuleMatrix;
        var dark = new GeometryGroup();
        for (int y = 0; y < m.Count; y++)
            for (int x = 0; x < m.Count; x++)
            {
                int from = x;
                while (x < m.Count && m[y][x]) x++;
                if (x > from) dark.Children.Add(new RectangleGeometry(new Rect(from, y, x - from, 1)));
            }
        // 어두운 화면에서도 읽히도록 바탕은 늘 흰색이다.
        var d = new DrawingGroup { Children = { new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, m.Count, m.Count))), new GeometryDrawing(Brushes.Black, null, dark) } };
        RenderOptions.SetEdgeMode(d, EdgeMode.Aliased);
        var image = new DrawingImage(d);
        image.Freeze();
        return image;
    }

    [RelayCommand] void Forget(PhoneRow row) { server?.Remove(row.Phone); Show(); }

    [RelayCommand]
    void CopyAddress()
    {
        try { Clipboard.SetText(Address); app.Notify("주소를 복사했습니다."); }
        catch (System.Runtime.InteropServices.COMException e) { app.Notify("주소를 복사하지 못했습니다", e); }
    }

    bool closed;
    public void Close() { closed = true; var s = server; Shut(); s?.Dispose(); }

    // ── 휴대폰이 부탁하는 일 ─────────────────────────────

    (Catalog Catalog, Dictionary<long, Track> Tracks) numbers = (Catalog.Empty, []);

    /// <summary>곡 번호로 찾기. 서버의 스레드에서도 부른다.</summary>
    Dictionary<long, Track> Tracks()
    {
        lock (file)
        {
            var c = app.Catalog;
            if (numbers.Catalog != c) numbers = (c, c.Tracks.ToDictionary(t => t.Id));
            return numbers.Tracks;
        }
    }

    string? Song(long id) => Tracks().GetValueOrDefault(id)?.Path;

    Task<object?> Call(string name, JsonElement a) => app.Dispatcher.InvokeAsync(() => Answer(name, a)).Task.Unwrap();

    Task devices = Task.CompletedTask; // 소리 장치를 찾는 중

    static object Of(Album a) => new { a.Id, a.Title, a.Artist, a.Cover, year = a.Date is { Length: >= 4 } d ? d[..4] : null };
    static object Of(Note n) => new { n.Kind, n.Title, n.Text, n.Source, n.Article?.Url };
    static object Of(Person p) => new { p.Id, p.Name, p.Albums };
    object Of(Track t) => new { t.Id, t.Title, t.Artist, album = t.AlbumTitle, t.AlbumId, app.Catalog.Album(t.AlbumId)?.Cover, seconds = Math.Round(t.Duration.TotalSeconds, 1), t.Disc, t.Number };
    object[] Of(IEnumerable<TrackRow> rows) => rows.Select(r => r.Track).OfType<Track>().Select(Of).ToArray();

    string[] Paths(JsonElement a)
    {
        var all = Tracks();
        return a.GetProperty("tracks").EnumerateArray().Select(x => all.GetValueOrDefault(x.GetInt64())?.Path).OfType<string>().ToArray();
    }

    async Task<object?> Answer(string name, JsonElement a)
    {
        var (bar, player, c) = (app.Bar, app.Player, app.Catalog);
        long Id() => a.GetProperty("id").GetInt64();
        object done = new { };
        switch (name)
        {
            case "state": return State();
            case "albums": return c.Albums.Select(Of).ToArray();
            case "artists": return c.Artists.Select(Of).ToArray();
            case "album":
                {
                    long id = Id();
                    if (c.Album(id) is not { } album) return null;
                    var list = await Task.Run(() => app.Library.AlbumTracks(id));
                    return new { album = Of(album), tracks = list.Select(Of).ToArray() };
                }
            case "artist": { long id = Id(); return (await Task.Run(() => app.Library.AlbumsBy(id))).Select(Of).ToArray(); }
            case "shelf":
                return new { recent = app.Home.AllAdded.Select(Of), played = app.Home.AllPlayed.Select(Of), favorites = app.Favorites.Albums.Select(c.Album).OfType<Album>().Select(Of), later = app.LaterAlbums.Albums.Select(c.Album).OfType<Album>().Select(Of),
                    songs = app.Favorites.Tracks.Count(p => c.Track(p) != null), lists = app.Playlists.Select(p => new { p.Id, p.Name, p.Count }) };
            case "favorites": return app.Favorites.Tracks.Select(c.Track).OfType<Track>().Select(Of).ToArray();
            case "list": { long id = Id(); return (await Task.Run(() => app.Library.PlaylistItems(id))).Select(x => c.Track(x.Path)).OfType<Track>().Select(Of).ToArray(); }
            case "search":
                {
                    string q = a.GetProperty("q").GetString() ?? "";
                    var r = await Task.Run(() => app.Library.Search(q, 30));
                    return new { artists = r.Artists.Select(Of), albums = r.Albums.Select(Of), tracks = r.Tracks.Select(Of) };
                }
            case "classical":
                await app.Classical.Whole();
                return app.Classical.Composers().GroupBy(x => x.Composer.Era).Select(g => new { name = g.Key, composers = g.Select(x => new { x.Composer.Key, x.Composer.Name, life = x.Composer.Life.Replace('-', '–'), x.Tracks }) }).ToArray();
            case "composer":
                {
                    string key = a.GetProperty("key").GetString() ?? "";
                    await app.Classical.Whole();
                    if (app.Classical.ComposerInfo(key) is not { } i) return null;
                    return new { i.Composer.Key, i.Composer.Name, i.Composer.Era, note = Of(i.Note), works = i.Works.Select(w => new { w.Work?.Id, title = w.Work?.Title ?? "작품을 알 수 없는 곡", w.Work?.Year, w.Albums }),
                        license = ClassicalPage.License, albums = i.Albums.Where(x => !x.Compilation).Select(Of), compilations = i.Albums.Where(x => x.Compilation).Select(Of) };
                }
            case "work":
                {
                    string composer = a.GetProperty("composer").GetString() ?? "";
                    string? id = a.TryGetProperty("work", out var w) ? w.GetString() : null;
                    await app.Classical.Whole();
                    if (app.Classical.WorkInfo(composer, id) is not { } i) return null;
                    return new { composer = new { i.Composer.Key, i.Composer.Name }, title = i.Work?.Title ?? "작품을 알 수 없는 곡", note = Of(i.Note), license = ClassicalPage.License,
                        recordings = i.Recordings.Select(r => new { album = Of(r.Recording.Album), r.Recording.Album.Compilation, r.Recording.Artist, tracks = r.Recording.Tracks.Select(Of), notes = r.Notes.Select(Of) }) };
                }
            case "popular":
                await app.Popular.Whole();
                return app.Popular.Genres().GroupBy(x => x.Genre.Group).Select(g => new { name = g.Key, genres = g.Select(x => new { x.Genre.Key, x.Genre.Name, x.Genre.Years, x.Artists }) }).ToArray();
            case "genre":
                {
                    string key = a.GetProperty("key").GetString() ?? "";
                    await app.Popular.Whole();
                    if (app.Popular.GenreInfo(key) is not { } i) return null;
                    var list = await app.Popular.AlbumsOf(i.People);
                    return new { i.Genre.Name, i.Genre.Group, i.Genre.Years, note = Of(i.Note), license = ClassicalPage.License, artists = i.Artists.Select(x => new { x.Artist.Name, x.Albums }),
                        albums = list.Where(x => !x.Compilation).Select(Of), compilations = list.Where(x => x.Compilation).Select(Of) };
                }
            case "singer":
                {
                    string who = a.GetProperty("name").GetString() ?? "";
                    await app.Popular.Whole();
                    if (app.Popular.Singer(who) is not { } people) return null;
                    var list = await app.Popular.AlbumsOf(people);
                    return new { albums = list.Where(x => !x.Compilation).Select(Of), compilations = list.Where(x => x.Compilation).Select(Of) };
                }
            case "bio": return await Bio(a.GetProperty("name").GetString() ?? "", a.TryGetProperty("find", out var ask) && ask.GetBoolean());
            case "hide": // 다른 사람의 글이면 숨기고, 숨긴 것을 되돌린다
                {
                    string who = a.GetProperty("name").GetString() ?? "";
                    bool hide = a.GetProperty("on").GetBoolean();
                    await app.Popular.Whole();
                    if (!app.Popular.Knows(who)) return null;
                    await Task.Run(() => app.Bios.Hide(who, hide));
                    return done;
                }
            case "about": // 지금 곡이 어느 작품인지
                {
                    if (Tracks().GetValueOrDefault(Id()) is not { } track) return null;
                    await app.Classical.Whole();
                    return app.Classical.Place(track) is { } p ? new { composer = p.Composer.Key, name = p.Composer.Name, work = p.Work?.Id, p.Work?.Title } : done;
                }
            case "queue":
                if (player.Status.Live) return Array.Empty<object>();
                return player.Queue.Order.Select(i => (i.Id, i.Path, Track: c.Track(i.Path))).Select(i => new { queue = i.Id, title = i.Track?.Title ?? Path.GetFileNameWithoutExtension(i.Path), artist = i.Track?.Artist, id = i.Track?.Id, cover = Cover(i.Path), album = i.Track?.AlbumTitle, albumId = i.Track?.AlbumId, seconds = i.Track?.Duration.TotalSeconds }).ToArray();
            case "stations": return app.Radio.Everything.Select(s => new { s.Name, s.Group, s.Region, s.Url, liked = app.RadioFavorites.Has(s.Url) }).ToArray();
            case "devices":
                if (a.TryGetProperty("search", out var again) && again.GetBoolean() && devices.IsCompleted) devices = bar.LoadDevices();
                return new { chosen = bar.Device?.Id, searching = !devices.IsCompleted, list = bar.Devices.Select(d => new { d.Id, d.Name }) };

            case "play":
                {
                    var paths = Paths(a);
                    if (paths.Length == 0) return null;
                    player.Play(paths, Math.Clamp(a.TryGetProperty("start", out var s) ? s.GetInt32() : 0, 0, paths.Length - 1));
                    if (a.TryGetProperty("seconds", out var at) && at.GetDouble() is > 1 and < 1e6 and var to) player.Seek(TimeSpan.FromSeconds(to)); // 휴대폰에서 듣던 자리
                    return done;
                }
            case "next": app.AddNext(Paths(a)); return done;
            case "last": app.AddLast(Paths(a)); return done;
            case "jump": player.JumpTo(Id()); return done;
            case "remove": player.Remove(Id()); return done;
            case "radio":
                {
                    string? url = a.GetProperty("url").GetString();
                    if (app.Radio.Everything.FirstOrDefault(s => s.Url == url) is not { } station) return null; // 목록에 없는 주소로는 잇지 않는다
                    if (bar.Network) return new { problem = "라디오는 네트워크 기기로 들을 수 없습니다. 소리 장치를 PC의 것으로 바꿔 주세요." };
                    app.Radio.Play(station);
                    return done;
                }
            case "device":
                {
                    string? id = a.GetProperty("id").GetString();
                    if (bar.Devices.FirstOrDefault(d => d.Id == id) is not { } device) return null;
                    bar.Device = device;
                    return done;
                }
            case "favorite": if (Song(Id()) is not { } path) return null; await app.ToggleFavorite([path]); return new { on = app.Favorites.Has(path) };
            case "heard": if (Song(Id()) is not { } heard) return null; await app.AddHistory(heard); return done;

            case "playing": if (a.GetProperty("on").GetBoolean()) player.Resume(); else player.Pause(); return done;
            case "skip": if (a.GetProperty("by").GetInt32() < 0) player.Previous(); else player.Next(); return done;
            case "seek": bar.Seek(a.GetProperty("to").GetDouble()); return done;
            case "volume": if (bar.CanSetVolume) bar.Volume = Math.Clamp(a.GetProperty("to").GetDouble(), 0, 100); return done;
            case "mute": bar.Muted = a.GetProperty("on").GetBoolean(); return done;
            case "shuffle": bar.Shuffle = a.GetProperty("on").GetBoolean(); return done;
            case "repeat": bar.Repeat = Choices.Known((RepeatMode)a.GetProperty("mode").GetInt32()); return done;
            default: return null;
        }
    }

    /// <summary>가수의 소개. 담아 둔 글이 없으면 그렇다고 답하고, find 로 다시 부탁하면 위키백과에서 찾는다.</summary>
    async Task<object?> Bio(string who, bool find)
    {
        if (!app.Settings.Bios) return new { off = true };
        await app.Popular.Whole();
        if (who == Library.VariousArtists || !app.Popular.Knows(who)) return new { }; // 라이브러리에도 안내에도 없는 이름은 밖에 묻지 않는다
        var genres = PopGuide.Default.Find(who).Select(x => x.Genre).Distinct().Select(g => new { g.Key, g.Name }).ToArray();
        var (known, article) = await Task.Run(() => (app.Bios.Known(who, out var x), x));
        if (!known)
        {
            if (!find) return new { genres, unknown = true };
            try { article = await Task.Run(() => app.Bios.Find(who)); }
            catch (BusyException e) { return new { genres, wait = Math.Ceiling(e.Wait.TotalSeconds) + 1 }; }
            catch (Exception e) when (Bios.Failed(e)) { return new { genres, failed = true }; }
        }
        return new { genres, hidden = app.Bios.Hidden(who), note = article == null ? null : Of(Models.Bio.Of(article)), license = ClassicalPage.License };
    }

    string? Cover(string path) => app.Catalog.Track(path) is { } t ? app.Catalog.Album(t.AlbumId)?.Cover : null;

    object State()
    {
        var b = app.Bar;
        b.Update();
        var t = b.Live ? null : app.Catalog.Track(b.CurrentPath);
        return new
        {
            has = b.HasTrack, playing = b.IsPlaying, live = b.Live, b.Title, b.Artist, album = b.Album?.Title, albumId = b.Album?.Id, b.Album?.Cover, id = t?.Id, queue = b.CurrentId, favorite = t != null && app.Favorites.Has(t.Path),
            position = b.Live ? b.Listening : b.Position, duration = b.Duration, volume = Math.Round(b.Volume), canVolume = b.CanSetVolume, muted = b.Muted, shuffle = b.Shuffle, repeat = (int)b.Repeat,
            output = b.OutputName, mode = b.OutputMode, message = app.Message,
        };
    }
}
