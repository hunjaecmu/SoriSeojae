using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Music.App.Models;
using Music.App.Views;
using Music.Core.Library;
using Music.Core.Playback;
using Music.Core.Popular;
using Music.Core.Radio;

namespace Music.Tests;

/// <summary>화면 없이 화면 모델만 시험한다. 모델은 화면 스레드에서만 쓰므로 시험마다 그런 스레드를 만든다.</summary>
public sealed class AppTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("music-app-").FullName;
    readonly string music;
    readonly FakeOutputs outs = new();
    FakeRenderer? amp; // 네트워크의 재생 기기
    string Data => Path.Combine(root, "data");

    public AppTests() => music = Directory.CreateDirectory(Path.Combine(root, "음악")).FullName;
    public void Dispose() { amp?.Dispose(); Directory.Delete(root, true); }

    string Song(string path, string title, string artist, string album, int n, double seconds = 60)
    {
        path = Path.GetFullPath(Path.Combine(music, path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Wav.Write(path, 8000, 16, 2, (int)(8000 * seconds), (i, _) => Math.Sin(i * 0.05) * 0.3);
        Assert.True(new ATL.Track(path) { Title = title, Artist = artist, Album = album, AlbumArtist = artist, TrackNumber = n }.Save());
        return path;
    }

    void Songs()
    {
        for (int i = 1; i <= 3; i++) Song($"꽃/{i}.wav", $"꽃 {i}", "아이유", "꽃갈피", i);
        for (int i = 1; i <= 2; i++) Song($"길/{i}.wav", $"길 {i}", "나얼", "같은 시간", i);
    }

    /// <summary>위키백과 대신 답하는 것. 시험은 인터넷에 묻지 않는다.</summary>
    Func<string, Task<string>> wiki = _ => Task.FromException<string>(new System.Net.Http.HttpRequestException("시험"));

    void Run(Func<AppModel, Task> test, bool addFolder = true) => OnUi(async () =>
    {
        var app = new AppModel(Data, new Player(outs, renderers: new(_ => Task.FromResult<IReadOnlyCollection<Uri>>(amp == null ? [] : [amp.Location]))), new Autostart(@"Software\MusicTest-없음"), new Schedules(Data, (url, _) => url.Contains("tbs.seoul") ? Task.FromResult(Schedule) : Task.FromException<string>(new IOException()), pause: TimeSpan.Zero), new Bios(Data, (url, _) => wiki(url))); // 실제 자동 시작 설정을 건드리지 않는다
        try
        {
            await app.Start();
            if (addFolder && app.Library.Folders().Count == 0) await app.AddFolder(music);
            await test(app);
        }
        finally { app.Close(); }
    });

    /// <summary>하루 내내 한 시간마다 방송이 바뀌는 편성표</summary>
    static readonly string Schedule = string.Concat(Enumerable.Range(0, 24).Select(h => $"<tr><td>{h:00}:00</td><td class=\"tleft\">{h}시 방송</td></tr>"));

    static void OnUi(Func<Task> test)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            var d = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
            d.BeginInvoke(async () =>
            {
                try { await test(); }
                catch (Exception e) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); }
                d.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(30000), "30초 안에 끝나지 않음");
        error?.Throw();
    }

    static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 500; i++) { if (done()) return; await Task.Delay(10); }
        Assert.Fail("기다렸지만 되지 않음: " + what);
    }

    [Fact]
    public void 처음에는_폴더를_고르게_하고_고르면_홈이_보인다()
    {
        Songs();
        Run(async app =>
        {
            Assert.IsType<WelcomePage>(app.Page);
            app.OpenCommand.Execute(Section.Tracks);
            Assert.IsType<WelcomePage>(app.Page);
            await app.AddFolder(music);
            Assert.True(Assert.IsType<HomePage>(app.Page).HasMusic);
            Assert.False(app.BackCommand.CanExecute(null));
            Assert.False(app.Scanning);
            Assert.Equal(["같은 시간", "꽃갈피"], Open<AlbumsPage>(app, Section.Albums).Albums.Select(a => a.Title));
        }, addFolder: false);
    }

    [Fact]
    public void 라디오_목록을_고르고_고치고_즐겨찾는다()
    {
        Songs();
        Run(async app =>
        {
            var page = Open<RadioPage>(app, Section.Radio);
            Assert.Equal(22, page.Stations.Count);
            Assert.Equal(["모든 방송", "즐겨찾기", "직접 넣은 방송"], page.Groups.Take(3).Select(g => g.Name));
            page.Region = "부산";
            Assert.NotEmpty(page.Stations);
            Assert.All(page.Stations, s => Assert.Equal("부산", s.Region));
            page.Selected = page.Groups.Single(g => g.Name == "EBS"); // 부산이 없는 묶음으로 가면 지역을 푼다
            Assert.Equal(("모든 지역", 1), (page.Region, page.Stations.Count));

            await page.ToggleFavoriteCommand.ExecuteAsync(page.Stations[0]);
            await page.Save(null, "가", "http://a/1");
            Assert.Equal("직접 넣은 방송", page.Selected!.Name);
            await page.Save(null, "나", page.Everything[^1].Url); // 이미 있는 주소
            Assert.StartsWith("이미 있는 주소", app.Message);
            await page.Save(page.Stations.Single(), "가나", "http://a/2");
            Assert.Equal(("가나", "http://a/2"), (page.Stations.Single().Name, page.Stations.Single().Url));
            page.Selected = page.Groups[1];
            Assert.Equal("EBS", page.Stations.Single().Group);
            page.Selected = page.Groups[2];
            await page.Remove(page.Stations.Single());
            Assert.Empty(page.Stations);
            Assert.Contains("+ 단추", page.EmptyText);
        });
    }

    [Fact]
    public void 가수의_소개를_보이고_갈래로_간다()
    {
        Songs();
        int asked = 0;
        var back = new TaskCompletionSource<string>();
        wiki = url => { asked++; return url.Contains(Uri.EscapeDataString("나얼")) ? back.Task : Task.FromResult(PopularTests.Answer(url, new PopularTests.Doc("ko", "아이유", "가수", "아이유는 가수이다."))); };
        Run(async app =>
        {
            Assert.Equal(0, asked); // 열어 보기 전에는 묻지 않는다
            await app.OpenArtistCommand.ExecuteAsync("나얼");
            var first = Assert.IsType<PersonPage>(app.Page).Bio;
            await Until(() => asked == 1, "물어봄");
            Assert.Equal("소개를 찾고 있습니다.", first.State);
            back.SetException(new System.Net.Http.HttpRequestException("끊김"));
            await Until(() => first.State.StartsWith("소개를 받지 못했습니다"), "알림");

            await app.OpenArtistCommand.ExecuteAsync("아이유");
            var bio = Assert.IsType<PersonPage>(app.Page).Bio;
            await Until(() => bio.Note != null, "소개");
            Assert.Equal(("아이유는 가수이다.", "위키백과 '아이유'의 도입부"), (bio.Note!.Text, bio.Note.Source));
            await bio.HideCommand.ExecuteAsync(null);
            Assert.True(bio is { Note: null, Hidden: true });
            await bio.RestoreCommand.ExecuteAsync(null);
            Assert.True(bio is { Note: not null, Hidden: false });

            await app.OpenGenreCommand.ExecuteAsync(bio.Genres.Single());
            Assert.Equal(Section.Popular, app.Section);
            Assert.Equal("케이팝", Assert.IsType<GenreRow>(app.Popular.Selected).Name);
            await Until(() => app.Popular.Albums.Count == 1, "앨범");
            app.BackCommand.Execute(null);
            Assert.Same(bio, Assert.IsType<PersonPage>(app.Page).Bio);

            app.SettingsPage.Bios = false;
            int before = asked;
            await app.OpenArtistCommand.ExecuteAsync("나얼");
            await Task.Delay(700);
            Assert.Equal(before, asked);
            Assert.False(Assert.IsType<PersonPage>(app.Page).Bio.Any);
        });
    }

    [Fact]
    public void 안내의_앨범을_그_자리에서_펼쳐_재생한다()
    {
        Songs();
        Song("베토벤/1.wav", "Beethoven: Symphony No. 5 in C Minor, Op. 67 - 1", "누군가", "Symphonies", 1);
        Song("다른/1.wav", "Beethoven: Egmont, Op. 84", "누군가", "Other", 1);
        Run(async app =>
        {
            var page = Open<ClassicalPage>(app, Section.Classical);
            await Until(() => page.Items.Count > 0, "잇기");
            page.Selected = page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "beethoven");
            var notes = page.Notes;
            Album Of(string title) => page.Albums.Single(a => a.Title == title);
            await page.Shelf.OpenCommand.ExecuteAsync(Of("Symphonies"));
            await Until(() => app.Bar.IsPlaying && app.Bar.Title.Contains("No. 5"), "재생");
            Assert.Equal((page, notes, "Symphonies"), (app.Page, page.Notes, page.Shelf.Opened!.Album.Title));

            // 라이브러리를 새로 읽어도 펼친 채 남고, 재생은 건드리지 않는다.
            app.Player.Pause();
            await Until(() => !app.Bar.IsPlaying, "멈춤");
            var before = page.Shelf.Opened;
            Song("새것/1.wav", "새 곡", "나얼", "새것", 1);
            await app.Scan();
            await Until(() => page.Shelf.Opened is { } o && o != before, "다시 펼침");
            Assert.Equal("Symphonies", page.Shelf.Opened!.Album.Title);
            Assert.False(app.Bar.IsPlaying);

            // 듣던 앨범을 다시 누르면 새로 시작하지 않고 이어서 재생한다.
            var id = app.Bar.CurrentId;
            await page.Shelf.OpenCommand.ExecuteAsync(Of("Symphonies"));
            await Until(() => app.Bar.IsPlaying, "이어서 재생");
            Assert.Equal(id, app.Bar.CurrentId);

            // 잇달아 누르면 나중 것만 남는다.
            await Task.WhenAll(page.Shelf.OpenCommand.ExecuteAsync(Of("Symphonies")), page.Shelf.OpenCommand.ExecuteAsync(Of("Other")));
            await Until(() => app.Bar.Title.Contains("Egmont"), "다른 앨범");
            Assert.Equal("Other", page.Shelf.Opened!.Album.Title);

            // 다른 작곡가를 고르면 접고, 재생은 이어진다.
            page.Selected = page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "bach");
            Assert.Null(page.Shelf.Opened);
            await Task.Delay(300);
            Assert.True(app.Bar.IsPlaying);

            var popular = Open<PopularPage>(app, Section.Popular);
            await Until(() => popular.Items.Count > 0, "갈래");
            popular.Selected = popular.Items.OfType<GenreRow>().Single(g => g.Genre.Key == "kpop");
            await Until(() => popular.Albums.Count == 1, "앨범");
            await popular.Shelf.OpenCommand.ExecuteAsync(popular.Albums[0]);
            await Until(() => app.Bar.Title == "꽃 1", "재생");
            Assert.Same(popular, app.Page);
            await app.PlayPageCommand.ExecuteAsync(popular.Shelf.Opened); // 처음부터 재생
            Assert.Equal(3, app.Player.Queue.Order.Count);
            popular.Selected = popular.Items.OfType<ArtistRow>().Single(a => a.Name == "아이유");
            Assert.Null(popular.Shelf.Opened);
        });
    }

    [Fact]
    public void 설정에서_첫_폴더를_넣어도_첫_화면으로_돌아가지_않는다()
    {
        Songs();
        Run(async app =>
        {
            app.OpenCommand.Execute(Section.Settings);
            await app.AddFolder(music);
            Assert.False(app.BackCommand.CanExecute(null));
            Assert.Equal(5, Assert.Single(Assert.IsType<SettingsPage>(app.Page).Folders).Tracks);
        }, addFolder: false);
    }

    [Fact]
    public void 앨범을_열고_곡을_누르면_재생_바에_보인다()
    {
        Songs();
        Run(async app =>
        {
            app.OpenCommand.Execute(Section.Albums);
            await app.OpenAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            var page = Assert.IsType<AlbumPage>(app.Page);
            Assert.Equal(["1", "2", "3"], page.Rows.Select(r => r.Number));
            Assert.Equal(Section.Albums, app.Section);
            app.Play(page.Rows, 1);
            await Until(() => app.Bar.IsPlaying && app.Bar.Title == "꽃 2", "재생 시작");
            Assert.Equal(("아이유", "꽃갈피", page.Rows[1].Path), (app.Bar.Artist, app.Bar.Album?.Title, app.Bar.CurrentPath));
            Assert.Equal(60, app.Bar.Duration, 1);
            app.OpenCommand.Execute(Section.Queue);
            var queue = Assert.IsType<QueuePage>(app.Page);
            Assert.Equal(["꽃 1", "꽃 2", "꽃 3"], queue.Rows.Select(r => r.Title));
            Assert.Equal(app.Bar.CurrentId, queue.Rows[1].QueueId);
            app.BackCommand.Execute(null);
            Assert.Same(page, app.Page);
        });
    }

    [Fact]
    public void 대기열에_넣고_빼고_비운다()
    {
        Songs();
        Run(async app =>
        {
            QueuePage Queue() { app.OpenCommand.Execute(Section.Queue); return (QueuePage)app.Page; }
            var (road, flower) = (app.Catalog.Albums[0], app.Catalog.Albums[1]);
            await app.PlayAlbumCommand.ExecuteAsync(flower);
            await app.PlayAlbumNextCommand.ExecuteAsync(road);
            await Until(() => Queue().Rows.Count == 5, "5곡");
            Assert.Equal(["꽃 1", "길 1", "길 2", "꽃 2", "꽃 3"], Queue().Rows.Select(r => r.Title));
            app.RemoveFromQueue(Queue().Rows.Take(2)); // 지금 곡과 그다음 곡
            await Until(() => Queue().Rows.Count == 3 && app.Bar.Title == "길 2", "길 2 로 넘어감");
            app.Play(Queue().Rows, 2);
            await Until(() => app.Bar.Title == "꽃 3", "대기열에서 고른 곡");
            Assert.Equal(3, Queue().Rows.Count);
            app.ClearQueueCommand.Execute(null);
            await Until(() => Queue().Rows.Count == 0 && !app.Bar.HasTrack, "비움");
            Assert.False(app.Bar.ToggleCommand.CanExecute(null));
        });
    }

    [Fact]
    public void 재생_바의_단추와_위치_막대()
    {
        Songs();
        Run(async app =>
        {
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            await Until(() => app.Bar.IsPlaying && app.Bar.Position > 0, "재생");
            app.Bar.Dragging = true;
            app.Bar.Position = 50;
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Equal(50, app.Bar.Position); // 끄는 동안 막대가 튀지 않는다
            app.Bar.ToggleCommand.Execute(null);
            app.Bar.Seek(30);
            app.Bar.Dragging = false;
            await Until(() => !app.Bar.IsPlaying && app.Bar.Position >= 29.9, "일시 정지하고 옮긴 자리"); // 두 명령은 따로 처리된다
            Assert.InRange(app.Bar.Position, 29.9, 50);
            Assert.Equal("1:00", app.Bar.DurationText);
            app.Bar.NextCommand.Execute(null);
            await Until(() => app.Bar.Title == "꽃 2", "다음");
            app.Bar.CycleRepeatCommand.Execute(null);
            await Until(() => app.Player.Queue.Repeat == RepeatMode.All, "반복");
            app.Bar.ToggleShuffleCommand.Execute(null);
            await Until(() => app.Player.Queue.Shuffle, "섞기");
        });
    }

    [Fact]
    public void 검색하고_지우면_보던_화면으로_돌아온다()
    {
        Songs();
        Run(async app =>
        {
            app.OpenCommand.Execute(Section.Artists);
            var artists = app.Page;
            app.SearchText = "ㄲ";
            await Until(() => app.Page is SearchPage, "검색 화면");
            var page = (SearchPage)app.Page;
            Assert.Equal((1, 3, false), (page.Albums.Count, page.Rows.Count, page.Empty));
            Assert.Equal(Section.None, app.Section);
            app.SearchText = "없는말";
            await Until(() => page.Empty, "결과 없음");
            app.SearchText = "";
            Assert.Same(artists, app.Page);

            // 다른 메뉴로 가면 검색어를 비우고, 뒤로 돌아오면 되살린다.
            app.SearchText = "길";
            await Until(() => app.Page is SearchPage, "다시 검색");
            app.OpenCommand.Execute(Section.Tracks);
            Assert.Equal("", app.SearchText);
            Assert.IsType<TracksPage>(app.Page);
            app.BackCommand.Execute(null);
            Assert.Equal(("길", true), (app.SearchText, app.Page is SearchPage));
            app.BackCommand.Execute(null);
            Assert.Equal(("", true), (app.SearchText, app.Page == artists));
        });
    }

    [Fact]
    public void 아티스트를_고르면_그_앨범이_보인다()
    {
        Songs();
        Run(async app =>
        {
            app.OpenCommand.Execute(Section.Artists);
            var page = (GroupPage)app.Page;
            Assert.Equal(["나얼", "아이유"], page.Items.Select(a => a.Name));
            page.Selected = page.Items[1];
            await Until(() => page.Albums.Count == 1 && page.Albums[0].Title == "꽃갈피", "앨범");
            await app.OpenArtistCommand.ExecuteAsync("나얼");
            Assert.Equal("같은 시간", Assert.Single(Assert.IsType<PersonPage>(app.Page).Albums).Title);
        });
    }

    [Fact]
    public void 고른_장치와_음량을_기억한다()
    {
        Songs();
        Run(async app =>
        {
            Assert.False(app.Bar.Exclusive); // 처음에는 다른 프로그램의 소리를 막지 않는다
            await app.Bar.LoadDevices();
            Assert.Equal(["윈도우 기본 장치 (가짜 A)", "가짜 A", "가짜 B"], app.Bar.Devices.Select(d => d.Name));
            app.Bar.Device = app.Bar.Devices[2];
            app.Bar.Exclusive = true;
            app.Bar.Volume = 40;
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[0]);
            await Until(() => outs.Last is { DeviceName: "b", Exclusive: true }, "고른 장치로 재생");
        });
        Run(async app =>
        {
            Assert.Equal(("b", "가짜 B", true, 40.0), (app.Bar.Device!.Id, app.Bar.Device.Name, app.Bar.Exclusive, app.Bar.Volume));
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[0]);
            await Until(() => outs.Opened.Count > 1 && outs.Last!.DeviceName == "b", "다시 켠 뒤에도 같은 장치");
        });
    }

    [Fact]
    public void 네트워크_기기를_골라_재생하고_이_PC로_돌아온다()
    {
        Songs();
        amp = new();
        Run(async app =>
        {
            app.Bar.Volume = 80;
            await app.Bar.LoadDevices();
            Assert.Equal("가짜 앰프", app.Bar.Devices[^1].Name);
            app.Bar.Device = app.Bar.Devices[^1];
            await Until(() => app.Bar is { CanSetVolume: true, Volume: 12 }, "기기의 음량");
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[0]);
            await Until(() => app.Bar.IsPlaying && amp.Next is { Length: > 0 } && app.Bar.OutputMode == "네트워크", "기기로 재생");
            Assert.Equal((12, "가짜 앰프"), (amp.Volume, app.Bar.OutputName));
            Assert.Contains(app.Bar.Title, amp.About);
            app.Bar.Volume = 20;
            await Until(() => amp.Volume == 20, "음량 보내기");
            app.Radio.Play(app.Radio.Everything[0]);
            Assert.Contains("라디오는 네트워크 기기로", app.Message);
            Assert.Equal(80, Math.Round(app.Settings.Volume * 100));
        });
        Assert.Equal("STOPPED", amp.State); // 끄면 기기도 멈춘다
        int did = amp.Did.Count;
        Run(async app =>
        {
            Assert.Equal((amp.Id, "가짜 앰프"), (app.Bar.Device!.Id, app.Bar.Device.Name));
            await Until(() => app.Bar.CanSetVolume && app.Bar.Volume == 20, "다시 켠 뒤에도 같은 기기");
            Assert.Equal(did, amp.Did.Count); // 켜기만 해서는 아무것도 시키지 않는다
            await app.Bar.LoadDevices();
            app.Bar.Device = app.Bar.Devices[0];
            Assert.Equal(80, app.Bar.Volume);
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[0]);
            await Until(() => outs.Last != null && app.Bar.IsPlaying, "이 PC 로 재생");
            await Task.Delay(500);
            Assert.Equal((80.0, 20), (app.Bar.Volume, amp.Volume));
        });
    }

    /// <summary>휴대폰 연결을 켜고 시험을 휴대폰으로 등록한다.</summary>
    static async Task<(System.Net.Http.HttpClient, Func<string, object?, Task<System.Text.Json.JsonElement>>)> Pair(AppModel app)
    {
        Assert.False(app.Phone.On); // 켜지 않으면 열지 않는다
        app.Settings.PhonePort = 0;
        app.Phone.Local = System.Net.IPAddress.Loopback;
        app.Phone.On = true;
        await Until(() => app.Phone.Ready, "서버 열림");
        Assert.NotNull(app.Phone.Code);
        string first = app.Phone.PairAddress;
        var http = new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { UseProxy = false }) { BaseAddress = new(app.Phone.Address) };
        async Task<System.Text.Json.JsonElement> Ask(string name, object? args)
        {
            var r = await http.PostAsync((name == "/pair" ? "" : "/api/") + name, System.Net.Http.Json.JsonContent.Create(args ?? new { }), TestContext.Current.CancellationToken);
            r.EnsureSuccessStatusCode();
            return System.Text.Json.JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        }
        await Ask("/pair", new { code = first.Split('#')[1] });
        await Until(() => app.Phone.Phones.Count == 1 && app.Phone.PairAddress != first, "등록하면 새 코드");
        return (http, Ask);
    }

    [Fact]
    public void 휴대폰에서_유럽_클래식을_본다()
    {
        for (int i = 1; i <= 3; i++) Song($"베토벤/{i}.wav", $"Beethoven: Symphony No. 5 in C Minor, Op. 67 - {i}", "Herbert von Karajan", "Symphonies", i, 1);
        Song("베토벤/4.wav", "Beethoven: Egmont, Op. 84", "Herbert von Karajan", "Symphonies", 4, 1);
        Song("다른/1.wav", "Beethoven: Symphony No. 5 in C Minor, Op. 67 - 1", "누군가", "Other", 1, 1);
        Song("가요/1.wav", "봄날", "아이유", "봄", 1, 1);
        Run(async app =>
        {
            var (http, Ask) = await Pair(app);
            using var _ = http;
            string Text(System.Text.Json.JsonElement e, string name) => e.GetProperty(name).GetString()!;

            var eras = (await Ask("classical", null)).EnumerateArray().ToArray(); // PC 에서 이 화면을 연 적이 없어도 된다
            Assert.Equal("바로크", Text(eras[0], "name"));
            var beethoven = eras.SelectMany(e => e.GetProperty("composers").EnumerateArray()).Single(c => Text(c, "key") == "beethoven");
            Assert.Equal(5, beethoven.GetProperty("tracks").GetInt32());

            var composer = await Ask("composer", new { key = "beethoven" });
            Assert.Contains("wikipedia.org", Text(composer.GetProperty("note"), "url"));
            Assert.Equal(["Symphonies", "Other"], composer.GetProperty("albums").EnumerateArray().Select(x => Text(x, "title")));
            var five = composer.GetProperty("works").EnumerateArray().Single(w => w.GetProperty("id").GetString() == "beethoven/symphony-no-5");
            Assert.Equal(2, five.GetProperty("albums").GetInt32());

            var work = await Ask("work", new { composer = "beethoven", work = "beethoven/symphony-no-5" });
            var recordings = work.GetProperty("recordings").EnumerateArray().ToArray();
            Assert.Equal([3, 1], recordings.Select(r => r.GetProperty("tracks").GetArrayLength())); // 그 작품의 곡만
            Assert.Contains("카라얀", Text(recordings[0].GetProperty("notes")[0], "title"));
            Assert.StartsWith("https://creativecommons.org/", Text(work, "license"));

            Assert.Equal("beethoven/symphony-no-5", Text(await Ask("about", new { id = recordings[0].GetProperty("tracks")[0].GetProperty("id").GetInt64() }), "work"));
            var song = (await Ask("search", new { q = "봄날" })).GetProperty("tracks")[0].GetProperty("id").GetInt64();
            Assert.False((await Ask("about", new { id = song })).TryGetProperty("composer", out var none)); // 클래식이 아닌 곡
            foreach (var (name, args) in new (string, object)[] { ("composer", new { key = "없음" }), ("work", new { composer = "beethoven", work = "없음" }), ("work", new { composer = "없음" }) })
                Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.PostAsync("/api/" + name, System.Net.Http.Json.JsonContent.Create(args), TestContext.Current.CancellationToken)).StatusCode);
        });
    }

    [Fact]
    public void 휴대폰에서_대중음악과_가수_소개를_본다()
    {
        Songs();
        int asked = 0;
        Func<string, Task<string>> answer = url => Task.FromResult(PopularTests.Answer(url, new PopularTests.Doc("ko", "아이유", "가수", "아이유는 가수이다.")));
        wiki = url => { asked++; return answer(url); };
        Run(async app =>
        {
            var (http, Ask) = await Pair(app);
            using var _ = http;
            string Text(System.Text.Json.JsonElement e, string name) => e.GetProperty(name).GetString()!;
            bool Has(System.Text.Json.JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind is not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.False);

            var groups = (await Ask("popular", null)).EnumerateArray().ToArray(); // PC 에서 이 화면을 연 적이 없어도 된다
            Assert.Equal(["재즈", "팝", "록", "한국 대중음악", "그 밖의 갈래"], groups.Select(g => Text(g, "name")));
            var kpop = groups.SelectMany(g => g.GetProperty("genres").EnumerateArray()).Single(g => Text(g, "name") == "케이팝");
            Assert.True(kpop.GetProperty("artists").GetInt32() > 0);

            var genre = await Ask("genre", new { key = Text(kpop, "key") });
            Assert.Contains("wikipedia.org", Text(genre.GetProperty("note"), "url"));
            Assert.StartsWith("https://creativecommons.org/", Text(genre, "license"));
            Assert.Equal(1, genre.GetProperty("artists").EnumerateArray().Single(a => Text(a, "name") == "아이유").GetProperty("albums").GetInt32());
            Assert.Equal(["꽃갈피"], genre.GetProperty("albums").EnumerateArray().Select(a => Text(a, "title")));
            Assert.Equal(["꽃갈피"], (await Ask("singer", new { name = "아이유" })).GetProperty("albums").EnumerateArray().Select(a => Text(a, "title")));
            Assert.Empty((await Ask("singer", new { name = "마일스 데이비스" })).GetProperty("albums").EnumerateArray());

            // 담아 둔 글이 없으면 그렇다고 바로 답하고, 찾아 달라고 할 때만 밖에 묻는다.
            var bio = await Ask("bio", new { name = "아이유" });
            Assert.True(Has(bio, "unknown"));
            Assert.Equal("케이팝", Text(bio.GetProperty("genres")[0], "name"));
            Assert.Equal(0, asked);
            Assert.Equal("아이유는 가수이다.", Text((await Ask("bio", new { name = "아이유", find = true })).GetProperty("note"), "text"));
            int once = asked;
            bio = await Ask("bio", new { name = "아이유" });
            Assert.Equal(("위키백과 '아이유'의 도입부", once), (Text(bio.GetProperty("note"), "source"), asked));

            await Ask("hide", new { name = "아이유", on = true });
            bio = await Ask("bio", new { name = "아이유", find = true });
            Assert.True(Has(bio, "hidden") && !Has(bio, "note") && app.Bios.Hidden("아이유"));
            await Ask("hide", new { name = "아이유", on = false });
            Assert.True(Has(await Ask("bio", new { name = "아이유" }), "unknown"));

            // 라이브러리에도 안내에도 없는 이름은 밖에 묻지 않는다.
            Assert.False(Has(await Ask("bio", new { name = "모르는 사람", find = true }), "unknown"));
            Assert.Equal(once, asked);

            answer = _ => Task.FromException<string>(new System.Net.Http.HttpRequestException("끊김"));
            Assert.True(Has(await Ask("bio", new { name = "나얼", find = true }), "failed"));
            answer = _ => Task.FromException<string>(new BusyException(TimeSpan.FromSeconds(30)));
            Assert.Equal(31, (await Ask("bio", new { name = "나얼", find = true })).GetProperty("wait").GetDouble());

            app.Settings.Bios = false;
            int before = asked;
            Assert.True(Has(await Ask("bio", new { name = "나얼", find = true }), "off"));
            Assert.Equal(before, asked);
            foreach (var (name, args) in new (string, object)[] { ("genre", new { key = "없음" }), ("singer", new { name = "없음" }), ("hide", new { name = "모르는 사람", on = true }) })
                Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.PostAsync("/api/" + name, System.Net.Http.Json.JsonContent.Create(args), TestContext.Current.CancellationToken)).StatusCode);
        });
    }

    [Fact]
    public void 위키백과를_기다리는_휴대폰이_있어도_닫힌다()
    {
        Songs();
        var never = new TaskCompletionSource<string>();
        int asked = 0;
        wiki = _ => { asked++; return never.Task; };
        Run(async app =>
        {
            var (http, Ask) = await Pair(app);
            using var _ = http;
            var waiting = Ask("bio", new { name = "아이유", find = true });
            await Until(() => asked == 1, "물어봄");
            app.Phone.On = false;
            await Until(() => !app.Phone.Ready, "닫힘");
            await Assert.ThrowsAnyAsync<System.Net.Http.HttpRequestException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            never.SetException(new System.Net.Http.HttpRequestException("끝"));
        });
    }

    [Fact]
    public void 휴대폰에서_고르고_조작한다()
    {
        Songs();
        Run(async app =>
        {
            var (http, Ask) = await Pair(app);
            using var _ = http;

            var albums = await Ask("albums", null);
            Assert.Equal(["같은 시간", "꽃갈피"], albums.EnumerateArray().Select(a => a.GetProperty("title").GetString()));
            var tracks = (await Ask("album", new { id = albums[1].GetProperty("id").GetInt64() })).GetProperty("tracks").EnumerateArray().Select(t => t.GetProperty("id").GetInt64()).ToArray();
            await Ask("play", new { tracks, start = 1, seconds = 20.0 }); // 휴대폰에서 듣던 자리에서
            await Until(() => app.Bar.IsPlaying && app.Bar.Title == "꽃 2" && app.Bar.Position >= 20, "듣던 자리에서 재생");
            await Ask("playing", new { on = false });
            await Until(() => !app.Bar.IsPlaying, "멈춤");
            await Ask("seek", new { to = 5 });
            await Until(() => app.Bar.Position is >= 5 and < 20, "위치");
            await Ask("volume", new { to = 35 });
            await Ask("shuffle", new { on = true });
            await Ask("repeat", new { mode = 2 });
            var state = await Ask("state", null);
            Assert.Equal((35, true, 2, "꽃 2"), (state.GetProperty("volume").GetInt32(), state.GetProperty("shuffle").GetBoolean(), state.GetProperty("repeat").GetInt32(), state.GetProperty("title").GetString()));
            Assert.Equal(35, app.Bar.Volume);
            await Ask("shuffle", new { on = false });
            await Ask("last", new { tracks = new[] { tracks[0] } });
            await Until(() => app.Player.Queue.Order.Count == 4, "대기열에 넣음");
            var queue = await Ask("queue", null);
            await Ask("remove", new { id = queue[3].GetProperty("queue").GetInt64() });
            await Ask("jump", new { id = queue[2].GetProperty("queue").GetInt64() });
            await Until(() => app.Bar.Title == "꽃 3" && app.Player.Queue.Order.Count == 3, "고른 곡");
            Assert.True((await Ask("favorite", new { id = tracks[0] })).GetProperty("on").GetBoolean());
            Assert.Single((await Ask("favorites", null)).EnumerateArray());
            await Ask("heard", new { id = tracks[0] });
            Assert.Single(app.Library.History());
            Assert.Equal(2, (await Ask("search", new { q = "나얼" })).GetProperty("tracks").GetArrayLength());
            await Ask("devices", new { search = true });
            await Until(() => app.Bar.Devices.Count == 3, "장치");
            await Ask("device", new { id = "b" });
            Assert.Equal("b", app.Bar.Device!.Id);
            Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.PostAsync("/api/radio", System.Net.Http.Json.JsonContent.Create(new { url = "http://example.com/x" }), TestContext.Current.CancellationToken)).StatusCode);
            foreach (string name in new[] { "artists", "shelf", "stations" }) await Ask(name, null);

            app.Phone.On = false;
            await Until(() => !app.Phone.Ready, "닫힘");
            for (int i = 0; ; i++) // 닫는 데 잠깐 걸린다
                try { await Ask("state", null); Assert.True(i < 100); await Task.Delay(20); } catch (System.Net.Http.HttpRequestException) { break; }
        });
    }

    [Fact]
    public void 뽑힌_장치도_목록에_남고_재생하면_알린다()
    {
        Songs();
        Directory.CreateDirectory(Data);
        new Settings { DeviceId = "dac", DeviceName = "내 DAC" }.Save(Path.Combine(Data, "settings.json"));
        outs.Missing = true;
        Run(async app =>
        {
            await app.Bar.LoadDevices();
            Assert.Equal("내 DAC (연결 안 됨)", app.Bar.Device!.Name);
            app.Message = null;
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[0]);
            await Until(() => app.Message?.StartsWith("소리 장치를 쓸 수 없어") == true, "알림");
            app.Bar.Update();
            Assert.False(app.Bar.IsPlaying);
            Assert.Equal("dac", app.Settings.DeviceId);
        });
    }

    [Fact]
    public void 없어진_파일은_건너뛰고_알린다()
    {
        Songs();
        Run(async app =>
        {
            File.Delete(Path.Combine(music, "꽃", "1.wav"));
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            await Until(() => app.Bar.Title == "꽃 2" && app.Bar.IsPlaying, "다음 곡");
            Assert.Equal("재생하지 못해 건너뜁니다: 꽃 1 (파일이 없음)", app.Message);
        });
    }

    [Fact]
    public void 훑는_중에_폴더를_빼도_된다()
    {
        var first = Song("a/0.wav", "곡", "가수", "앨범", 1, 0.1);
        for (int i = 1; i < 900; i++) File.Copy(first, Path.Combine(music, "a", $"{i}.wav"));
        Run(async app =>
        {
            var adding = app.AddFolder(music);
            await Until(() => app.Scanning, "훑기 시작");
            await Until(() => app.ScanProgress >= 0, "읽는 중");
            await app.RemoveFolder(app.Library.Folders()[0]);
            await adding;
            await Until(() => !app.Scanning, "멈춤");
            Assert.Empty(app.Catalog.Tracks);
            Assert.Empty(app.Library.Folders());
        }, addFolder: false);
    }

    [Fact]
    public void 같은_폴더를_또_넣으면_알린다()
    {
        Songs();
        Run(async app =>
        {
            await app.AddFolder(music);
            Assert.StartsWith("이미 등록한 폴더", app.Message);
            Assert.Equal(5, app.Catalog.Tracks.Count);
        });
    }

    [Fact]
    public void 망가진_설정_파일이면_기본값으로_켜진다()
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "settings.json"), "{ 깨짐");
        Run(app => { Assert.Equal(100, app.Bar.Volume); return Task.CompletedTask; }, addFolder: false);
    }

    /// <summary>실제 창을 화면 밖에 띄워 모든 화면을 그리고 마우스 동작을 흉내 낸다. 바인딩 오류도 잡는다.</summary>
    [Fact]
    public void 모든_화면이_오류_없이_그려지고_눌러진다()
    {
        wiki = url => Task.FromResult(PopularTests.Answer(url, new PopularTests.Doc("ko", "아이유", "가수", "아이유는 가수이다.")));
        Songs();
        Run(async app =>
        {
            var errors = new StringWriter();
            System.Diagnostics.PresentationTraceSources.Refresh();
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Warning;
            System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(new System.Diagnostics.TextWriterTraceListener(errors));

            // Music.App.App 을 만들면 시작 코드가 돌아 사용자의 실제 자료 폴더를 연다. 모양만 얹은 빈 앱을 쓴다.
            var wpf = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
#pragma warning disable WPF0001
            wpf.ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
            wpf.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SoriSeojae;component/Views/Styles.xaml", UriKind.Relative) });
            CoverImage.Folder = app.Library.CoverFolder;
            var window = new MainWindow(app) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            async Task Draw()
            {
                await Task.Delay(150);
                await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); // 그리기와 초점 옮기기가 늦어지면 끝날 때까지 기다린다
                window.UpdateLayout();
            }
            T[] All<T>() where T : DependencyObject => Under(window).OfType<T>().Where(x => x is not UIElement { IsVisible: false }).ToArray();
            // 실제 입력과 같은 길로 보낸다. 누른 횟수는 공개된 설정 방법이 없다.
            void Click(FrameworkElement on, RoutedEvent e, int count = 1)
            {
                var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = e };
                typeof(MouseButtonEventArgs).GetField("_count", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(args, count);
                on.RaiseEvent(args);
            }

            app.OpenCommand.Execute(Section.Albums);
            await Draw();
            var item = All<ListBoxItem>().First(i => ((Album)i.DataContext).Title == "꽃갈피");
            item.Focus();
            Click(Under(item).OfType<TextBlock>().First(t => t.Text == "꽃갈피"), Mouse.MouseUpEvent);
            await Until(() => app.Page is AlbumPage, "앨범을 눌러 열기");
            await Draw();
            // 초점이 새 화면으로 옮겨 가고, 돌아오면 보던 앨범으로 돌아간다.
            Assert.Contains(Under(All<AlbumView>().Single()), x => x == FocusManager.GetFocusedElement(window));
            app.BackCommand.Execute(null);
            await Draw();
            Assert.Same(item, FocusManager.GetFocusedElement(window));
            await app.OpenAlbumCommand.ExecuteAsync(item.DataContext);
            await Draw();
            var row = All<ListBoxItem>()[1];
            Click(Under(row).OfType<TextBlock>().First(t => t.Text == "꽃 2"), Mouse.MouseDownEvent, 2);
            await Until(() => app.Bar.IsPlaying && app.Bar.Title == "꽃 2", "두 번 눌러 재생");
            Assert.Equal("꽃 2 - 소리서재", window.Title);
            await Draw();
            Assert.Equal(FontWeights.SemiBold, Under(row).OfType<TextBlock>().First(t => t.Text == "꽃 2").FontWeight); // 재생 중인 줄

            // 하트: 줄의 단추를 누르면 채워지고 재생 바에도 보인다.
            string[] Hearts() => All<Button>().Where(b => b.Command == TrackList.Favorite || b.Command == app.Bar.ToggleFavoriteCommand).Select(b => (string)b.Content).ToArray();
            Assert.All(Hearts(), h => Assert.Equal("\uEB51", h));
            await app.CreatePlaylist("밑_줄", [((TrackRow)row.DataContext).Path]);
            var heart = Under(row).OfType<Button>().Single(b => b.Command == TrackList.Favorite);
            Assert.Equal(Visibility.Hidden, heart.Visibility);
            TrackList.Favorite.Execute(row.DataContext, heart);
            await Until(() => Hearts().Count(h => h == "\uEB52") == 2, "하트가 채워짐"); // 줄과 재생 바
            Assert.Equal(Visibility.Visible, heart.Visibility);
            await app.ToggleFavoriteAlbumCommand.ExecuteAsync(app.Catalog.Albums[0]);

            // 시계 단추: 누르면 담기고 단추의 이름이 바뀐다.
            var clock = All<Button>().Single(b => b.Command == app.ToggleLaterCommand);
            Assert.Equal("나중에 듣기에 담기", System.Windows.Automation.AutomationProperties.GetName(clock));
            clock.Command.Execute(clock.CommandParameter);
            await Until(() => System.Windows.Automation.AutomationProperties.GetName(clock) == "나중에 듣기에서 빼기", "담김");

            // 파형 막대: 파형이 그려지고, 누른 자리로 간다.
            var seek = All<Slider>().Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "재생 위치");
            await Until(() => Under(seek).OfType<WaveBar>().Single().Wave != null, "파형");
            var track = (System.Windows.Controls.Primitives.Track)seek.Template.FindName("PART_Track", seek);
            Assert.Equal(seek.Maximum / 2, track.ValueFromPoint(new(track.ActualWidth / 2, 5)), 1);

            // 목록에서도 Ctrl+→ 로 다음 곡에 간다. 화살표 키를 목록이 먼저 가져가면 안 된다.
            string playing = app.Bar.CurrentPath!;
            var keys = new byte[256];
            keys[0x11] = keys[0xA2] = 0x80; // Ctrl, 왼쪽 Ctrl
            SetKeyboardState(keys);
            row.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Right) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            SetKeyboardState(new byte[256]);
            await Until(() => app.Bar.CurrentPath != playing, "Ctrl+→");

            foreach (var s in Enum.GetValues<Section>().Where(s => s is not (Section.None or Section.Compilations)).OrderBy(s => s == app.Section))
            {
                var menu = All<MenuButton>().Single(b => b.Section == s);
                ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(menu)).Invoke();
                await Until(() => app.Section == s && menu.Chosen, "메뉴 " + s);
                await Draw();
                if (s == Section.Home)
                {
                    Assert.Equal(["앨범 2", "컴필레이션 0", "아티스트 2", "곡 5", "장르 0", "즐겨찾기 2", "재생목록 1"], ((HomePage)app.Page).Counts.Select(c => c.ToString()));
                    Assert.Equal(3, All<ListBoxItem>().Length); // 최근에 추가한 앨범 둘, 즐겨찾기한 앨범 하나
                    var count = All<Button>().Single(b => b.DataContext is HomeCount { Section: Section.Artists });
                    count.Command.Execute(count.CommandParameter);
                    Assert.Equal(Section.Artists, app.Section);
                    app.BackCommand.Execute(null);
                    continue;
                }
                if (s == Section.Classical)
                {
                    var page = (ClassicalPage)app.Page;
                    await Until(() => page.Items.Count > 60, "작곡가 목록");
                    await page.Choose([app.Catalog.Tracks.First(t => t.Title == "꽃 2").Path], "bach/cello-suites");
                    page.Selected = page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "bach");
                    await Draw();
                    Assert.Equal("꽃갈피", ((Album)All<AlbumGrid>().Single().Items[0]).Title);
                    page.Selected = page.Items.OfType<WorkRow>().Single(w => w.Work?.Id == "bach/cello-suites");
                    await Until(() => page.Rows.Count == 3, "앨범의 곡");
                    await Draw();
                    Assert.Equal([false, true, false], All<TrackList>().Single(l => l.IsVisible).Items.Cast<TrackRow>().Select(x => x.Marked));
                    Assert.Contains(All<TextBlock>(), t => t.Text == page.Notes[0].Text);
                    Assert.Equal(2, All<TextBlock>().SelectMany(t => t.Inlines).OfType<System.Windows.Documents.Hyperlink>().Count()); // 출처와 사용 조건

                    // 시대를 누르면 작곡가와 작품이 숨고, 오른쪽은 그대로다.
                    var chosen = page.Selected;
                    var era = ((WorkRow)chosen!).Era;
                    ListBoxItem[] Shown() => All<ListBoxItem>().Where(x => x.IsVisible && x.DataContext is (ComposerRow or WorkRow)).ToArray();
                    var head = All<System.Windows.Controls.Primitives.ToggleButton>().Single(b => Equals(b.DataContext, era));
                    Assert.Contains(Shown(), x => x.DataContext is WorkRow);
                    head.IsChecked = false;
                    await Draw();
                    Assert.False(era.Open);
                    Assert.DoesNotContain(Shown(), x => x.DataContext is WorkRow || ((ComposerRow)x.DataContext).Era == era);
                    Assert.Same(chosen, page.Selected);
                    Assert.Equal(3, page.Rows.Count);
                    Assert.Equal([era.Name], app.Settings.ClosedEras);
                    era.Open = true;
                    await Draw();
                    Assert.Contains(Shown(), x => Equals(x.DataContext, chosen));
                    continue;
                }
                if (s == Section.Popular)
                {
                    var page = (PopularPage)app.Page;
                    await Until(() => page.Items.Count > 50, "갈래 목록");
                    var kpop = page.Items.OfType<GenreRow>().Single(g => g.Genre.Key == "kpop");
                    page.Selected = kpop;
                    await Until(() => page.Albums.Count == 1, "갈래의 앨범");
                    await Draw();
                    Assert.Contains(All<TextBlock>(), t => t.Text == page.Notes[0].Text);
                    Assert.Equal(2, All<TextBlock>().SelectMany(t => t.Inlines).OfType<System.Windows.Documents.Hyperlink>().Count());
                    page.Selected = page.Items.OfType<ArtistRow>().Single(a => a.Name == "아이유");
                    await Until(() => page.Bio.Note != null && page.Albums.Count == 1, "가수의 소개");
                    await Draw();
                    Assert.Contains(All<TextBlock>(), t => t.IsVisible && t.Text == "아이유는 가수이다.");
                    // 줄을 돌려 쓰면서 묶음의 모양이 남으면 누를 수 없는 줄이 된다.
                    Assert.All(All<ListBoxItem>().Where(x => x.DataContext is GuideRow), x => Assert.Equal(x.DataContext is not EraRow, x.Focusable));

                    // 앨범을 누르면 소개를 둔 채 그 아래에 곡이 펼쳐지고 재생된다.
                    Assert.DoesNotContain(All<TrackList>(), l => l.IsVisible);
                    app.Player.Stop();
                    Press(All<ListBoxItem>().Single(x => x.IsVisible && x.DataContext is Album));
                    await Until(() => app.Bar.IsPlaying && app.Bar.Album?.Title == "꽃갈피", "누른 앨범을 재생");
                    await Draw();
                    Assert.Same(page, app.Page);
                    Assert.Contains(All<TextBlock>(), t => t.IsVisible && t.Text == "아이유는 가수이다.");
                    Assert.Equal(["꽃 1", "꽃 2", "꽃 3"], All<TrackList>().Single(l => l.IsVisible).Items.Cast<TrackRow>().Select(r => r.Title));
                    Assert.True(All<AlbumGrid>().Single(g => g.IsVisible).ActualHeight <= 250);
                    page.Shelf.CloseCommand.Execute(null);
                    await Draw();
                    Assert.DoesNotContain(All<TrackList>(), l => l.IsVisible);

                    kpop.Era.Open = false;
                    await Draw();
                    Assert.DoesNotContain(All<ListBoxItem>(), x => x.IsVisible && x.DataContext is ArtistRow);
                    Assert.Equal(["한국 대중음악"], app.Settings.ClosedGenres);
                    kpop.Era.Open = true;
                    continue;
                }
                if (s == Section.Artists)
                {
                    var page = (GroupPage)app.Page;
                    page.Selected = page.Items.Single(p => p.Name == "아이유");
                    await Until(() => page.Bio.Note != null, "아티스트의 소개");
                    await Draw();
                    Assert.Contains(All<Button>(), x => x.IsVisible && x.Content as string == "케이팝");
                    Assert.Contains(All<TextBlock>(), t => t.IsVisible && t.Text == "아이유는 가수이다.");
                }
                if (s == Section.Tracks) Assert.Equal(5, All<ListBoxItem>().Length);
                if (s == Section.Folders) Assert.Equal(3, All<TreeViewItem>().Length); // 음악, 길, 꽃
                if (s == Section.Later) Assert.IsType<Album>(Assert.Single(All<ListBoxItem>()).DataContext);
                if (s == Section.Queue) Assert.Single(All<Button>(), b => b.Content as string == "재생목록으로 저장");
                if (s == Section.Playlists) Assert.Equal(2, All<ListBoxItem>().Length); // 목록 하나와 곡 하나
                if (s == Section.Favorites)
                {
                    Assert.Single(All<ListBoxItem>());
                    ((FavoritesPage)app.Page).ShowAlbums = true;
                    await Draw();
                    Assert.IsType<Album>(Assert.Single(All<ListBoxItem>()).DataContext);
                }
            }
            // 한 번 누르면 유럽 클래식의 작품으로 가고, 클래식이 아닌 곡은 고르기만 한다.
            static void Press(ListBoxItem on, int count = 1)
            {
                foreach (var (preview, bubble) in new[] { (Mouse.PreviewMouseDownEvent, Mouse.MouseDownEvent), (Mouse.PreviewMouseUpEvent, Mouse.MouseUpEvent) })
                    foreach (var kind in new[] { preview, bubble })
                    {
                        var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = kind };
                        typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(e, count);
                        on.RaiseEvent(e);
                    }
            }
            app.OpenCommand.Execute(Section.Tracks);
            await Draw();
            ListBoxItem Song(string title) => All<ListBoxItem>().Single(x => x.IsVisible && x.DataContext is TrackRow t && t.Title == title);
            Press(Song("꽃 1"));
            await Task.Delay(900);
            Assert.IsType<TracksPage>(app.Page);
            Assert.True(Song("꽃 1").IsSelected);
            Press(Song("꽃 2"));
            Assert.IsType<TracksPage>(app.Page); // 두 번 누르는지 기다린다
            await Until(() => app.Page is ClassicalPage, "작품으로 감");
            await Until(() => app.Classical.Target == null, "누른 곡을 고름");
            await Draw();
            Assert.Equal(("꽃 2", "bach/cello-suites"), (((TrackRow)All<TrackList>().Single(l => l.IsVisible).SelectedItem).Title, ((WorkRow)app.Classical.Selected!).Work!.Id));
            app.BackCommand.Execute(null);
            await Draw();
            app.Player.Stop();
            await Until(() => !app.Bar.IsPlaying, "멈춤");
            Press(Song("꽃 2"));
            Press(Song("꽃 2"), 2);
            await Until(() => app.Page is ClassicalPage && app.Bar.IsPlaying && app.Bar.Title == "꽃 2", "두 번 누르면 재생하면서 감");

            // 대기열에서는 한 번 누르기가 곡을 고르는 일이다.
            app.OpenCommand.Execute(Section.Queue);
            await Draw();
            Press(Song("꽃 2"));
            await Task.Delay(900);
            Assert.IsType<QueuePage>(app.Page);

            // 라디오: 묶음과 지역으로 좁히고, 두 번 누르면 듣는다. 재생 바는 위치 막대 대신 생방송이라고 알린다.
            await app.Radio.Save(null, "내 방송", "http://127.0.0.1:1/none");
            app.OpenCommand.Execute(Section.Radio);
            await Draw();
            Assert.Equal((Station.Mine, "내 방송"), (app.Radio.Selected!.Name, app.Radio.Stations.Single().Name));
            Assert.Empty(All<ComboBox>()); // 지역이 하나뿐이면 고를 것이 없다
            app.Radio.Selected = app.Radio.Groups[0];
            await Draw();
            Assert.Single(All<ComboBox>());
            var station = All<ListBoxItem>().First(x => x.DataContext is StationRow { Name: "내 방송" });
            Assert.Contains(Under(station).OfType<TextBlock>(), t => t.Text == "http://127.0.0.1:1/none");
            Click(Under(station).OfType<TextBlock>().First(t => t.Text == "내 방송"), Mouse.MouseDownEvent, 2);
            await Until(() => app.Bar.Live, "방송 듣기");
            await Until(() => !app.Bar.IsPlaying && app.Message?.Contains("내 방송") == true, "열지 못한 까닭 알리기");
            await Draw();
            Assert.Contains(All<TextBlock>(), t => t.Text == "생방송");
            Assert.False(Under(window).OfType<Slider>().Single(s => s.Name == "seek").IsVisible);
            // 편성표: 지금 방송이 보이고, 누르면 하루치를 펼친다.
            app.Radio.Selected = app.Radio.Groups.Single(g => g.Name == "TBS");
            await Until(() => app.Radio.Rows.Count(x => x.HasSchedule) == 2, "편성표");
            await Draw();
            var shown = All<ListBoxItem>().First(x => x.DataContext is StationRow { HasSchedule: true });
            var line = (StationRow)shown.DataContext;
            Assert.Equal($"{app.Schedules.Now.Hour}시 방송", line.Program);
            Assert.StartsWith($"{app.Schedules.Now:HH}:00 – ", line.Info);
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(Under(shown).OfType<Button>().Single(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == "하루 편성표"))).Invoke();
            await Until(() => line.Open, "펼치기");
            await Draw();
            Assert.Equal(24, Under(shown).OfType<TextBlock>().Count(t => t.IsVisible && t.DataContext is AiringRow && t.Text.EndsWith("시 방송")));
            Assert.Single(line.Day, a => a.Now);
            shown.Focus();
            shown.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(shown)!, 0, Key.Left) { RoutedEvent = Keyboard.KeyDownEvent });
            Assert.False(line.Open);
            app.Radio.Selected = app.Radio.Groups[0];

            app.OpenCommand.Execute(Section.Home);
            app.Bar.OpenAlbumCommand.Execute(null);
            Assert.IsType<RadioPage>(app.Page);
            foreach (Window dialog in new Window[] { new StationDialog(null), new StationDialog(app.Radio.Stations[0]) }) { dialog.Left = -20000; dialog.WindowStartupLocation = WindowStartupLocation.Manual; dialog.ShowActivated = false; dialog.Show(); await Draw(); dialog.Close(); }

            await app.OpenArtistCommand.ExecuteAsync("나얼");
            await Draw();
            app.SearchText = "꽃";
            await Until(() => app.Page is SearchPage, "검색");
            await Draw();
            Assert.Equal(4, All<ListBoxItem>().Length); // 앨범 1, 곡 3
            var panel = new AlbumPanel();
            for (int i = 0; i < 7; i++) panel.Children.Add(new Border { Height = 200 });
            panel.Measure(new(760, double.PositiveInfinity));
            Assert.Equal(new Size(760, 400), panel.DesiredSize); // 네 칸씩 두 줄
            panel.Arrange(new(0, 0, 760, 400));
            Assert.Equal(new Vector(580, 0), VisualTreeHelper.GetOffset(panel.Children[3])); // 마지막 칸이 오른쪽 끝에 닿는다
            Assert.Equal(new Vector(0, 200), VisualTreeHelper.GetOffset(panel.Children[4]));
            app.Notify("알림");
            await Draw();

            // 첫 글자로 건너뛰기: 목록에 있는 글자만 나오고, 고르면 그 줄에 초점이 간다.
            app.OpenCommand.Execute(Section.Artists);
            await Draw();
            var jump = All<JumpButton>().Single();
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(jump)).Invoke();
            var popup = (System.Windows.Controls.Primitives.Popup)typeof(JumpButton).GetField("popup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(jump)!;
            await Until(() => popup.IsOpen, "글자 펼치기");
            var letters = ((WrapPanel)((Border)popup.Child).Child).Children.Cast<Button>().ToArray();
            Assert.Equal(["ㄴ", "ㅇ"], letters.Select(b => (string)b.Content));
            letters[1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Draw();
            Assert.False(popup.IsOpen);
            Assert.Equal("아이유", ((Person)((ListBoxItem)FocusManager.GetFocusedElement(window)).DataContext).Name);

            // 미니 플레이어: 큰 창은 숨고, 닫으면 돌아온다. 둔 자리를 기억한다.
            (app.Settings.MiniLeft, app.Settings.MiniTop) = (SystemParameters.VirtualScreenLeft + 30, SystemParameters.VirtualScreenTop + 40);
            var open = Under(window).OfType<Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "미니 플레이어");
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(open)).Invoke();
            await Until(() => wpf.Windows.OfType<MiniWindow>().Any(), "미니 플레이어 열기");
            var mini = wpf.Windows.OfType<MiniWindow>().Single();
            await Task.Delay(150);
            Assert.Equal((false, true, true), (window.IsVisible, mini.IsVisible, mini.Topmost));
            Assert.Equal((SystemParameters.VirtualScreenLeft + 30, SystemParameters.VirtualScreenTop + 40), (mini.Left, mini.Top));
            Assert.Contains(Under(mini).OfType<TextBlock>(), t => t.Text == app.Bar.Title);
            bool was = app.Bar.IsPlaying;
            Under(mini).OfType<Button>().Single(b => b.Command == app.Bar.ToggleCommand).Command.Execute(null);
            await Until(() => app.Bar.IsPlaying != was, "미니 플레이어의 재생 단추");
            mini.Left += 10;
            mini.Close();
            await Draw();
            Assert.True(window.IsVisible);
            Assert.Equal(SystemParameters.VirtualScreenLeft + 40, app.Settings.MiniLeft);

            Assert.Same(window, Assert.Single(wpf.Windows.Cast<Window>())); // 시작 코드가 돌아 실제 자료로 연 창이 없다
            window.Close();
            Assert.True(errors.ToString() == "", errors.ToString());
        });
    }

    static IEnumerable<DependencyObject> Under(DependencyObject o)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i);
            yield return c;
            foreach (var x in Under(c)) yield return x;
        }
    }

    T Open<T>(AppModel app, Section s) { app.OpenCommand.Execute(s); return Assert.IsType<T>(app.Page); }

    [Fact]
    public void 정렬과_걸러_보기를_기억한다()
    {
        Songs();
        Song("낱곡/1.wav", "홀로", "가수", "가나다", 1);
        Run(async app =>
        {
            var page = Open<AlbumsPage>(app, Section.Albums);
            Assert.Equal(["가나다", "같은 시간", "꽃갈피"], page.Albums.Select(a => a.Title)); // 가수, 나얼, 아이유
            page.HideSingles = true;
            page.Sort = AlbumSort.Title;
            await Until(() => page.Albums.Count == 2, "한 곡짜리 숨김");
            page.Quality = QualityFilter.HiRes;
            await Until(() => page.NoMatch, "맞는 것 없음");
            page.Quality = QualityFilter.Lossless;
            await Until(() => page.Albums.Count == 2 && !page.NoMatch, "무손실");
            var tracks = Open<TracksPage>(app, Section.Tracks);
            tracks.Sort = TrackSort.Album;
            await Until(() => tracks.Rows[0].Title == "홀로" && tracks.Rows[1].Title == "길 1", "앨범순");
        });
        Run(app =>
        {
            var page = Open<AlbumsPage>(app, Section.Albums);
            Assert.Equal((AlbumSort.Title, QualityFilter.Lossless, true, 2), (page.Sort, page.Quality, page.HideSingles, page.Albums.Count));
            Assert.Equal(TrackSort.Album, Open<TracksPage>(app, Section.Tracks).Sort);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void 컴필레이션을_따로_보고_옮긴다()
    {
        Songs();
        for (int i = 1; i <= 2; i++) Song($"Playlist/모음/0{i}. 곡.wav", "Beethoven: Symphony No. 5 in C Minor, Op. 67", $"가수 {i}", $"원래 {i}", i, 1);
        Song("베토벤/1.wav", "Beethoven: Symphony No. 5 in C Minor, Op. 67", "악단", "교향곡", 1, 1);
        Run(async app =>
        {
            var home = Open<HomePage>(app, Section.Home);
            Assert.Equal((3, 1), (home.Counts[0].Count, home.Counts[1].Count));
            app.OpenCommand.Execute(home.Counts[1].Section);
            var page = Assert.IsType<AlbumsPage>(app.Page);
            Assert.Equal((Section.Albums, AlbumKind.Compilations), (app.Section, page.Kind));
            await Until(() => page.Albums.Count == 1, "컴필레이션만");
            Assert.Equal("모음", page.Albums[0].Title);
            page.Kind = AlbumKind.All;
            await Until(() => page.Albums.Count == 4, "모두");
            page.Kind = AlbumKind.Regular;
            await Until(() => page.Albums.Count == 3, "일반만");

            // 클래식에서는 곡이 더 많아도 컴필레이션이 뒤에 온다.
            var classical = Open<ClassicalPage>(app, Section.Classical);
            await Until(() => classical.Items.Count > 0, "잇기");
            classical.Selected = classical.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "beethoven");
            Assert.True(classical.Both);
            Assert.Equal("교향곡", Assert.Single(classical.Albums).Title);
            classical.ShowCompilations = true;
            Assert.Equal("모음", Assert.Single(classical.Albums).Title);
            classical.Selected = classical.Items.OfType<WorkRow>().Single(w => w.Work?.Id == "beethoven/symphony-no-5");
            Assert.Equal(["교향곡", "모음"], classical.Recordings.Select(r => r.Album.Title));
            Assert.Equal(["일반 앨범", "컴필레이션"], classical.Choices.Groups.Cast<System.Windows.Data.CollectionViewGroup>().Select(g => g.Name));
            Assert.EndsWith("컴필레이션 1장", classical.CountText);

            await app.ToggleCompilationCommand.ExecuteAsync(app.Catalog.Albums.Single(a => a.Title == "꽃갈피"));
            await Until(() => page.Albums.Count == 2, "옮김");
            await app.ToggleCompilationCommand.ExecuteAsync(app.Catalog.Albums.Single(a => a.Title == "꽃갈피"));
            await Until(() => page.Albums.Count == 3, "되돌림");
        });
    }

    [Fact]
    public void 폴더_나무에서_고르면_아래_폴더의_곡까지_보인다()
    {
        Songs();
        Song("꽃/뒷면/9.wav", "꽃 9", "아이유", "꽃갈피", 9);
        Song("맨위.wav", "맨 위", "가수", "낱장", 1);
        Run(async app =>
        {
            var page = Open<FoldersPage>(app, Section.Folders);
            var top = Assert.Single(page.Roots);
            Assert.Equal((music, 7, true), (top.Name, top.Count, top.IsExpanded));
            Assert.Equal([("길", 2), ("꽃", 4)], top.Children.Select(c => (c.Name, c.Count)));
            Assert.Equal(["맨 위", "길 1", "길 2", "꽃 1", "꽃 2", "꽃 3", "꽃 9"], page.Rows.Select(r => r.Title));
            var flower = top.Children[1];
            flower.IsExpanded = true;
            page.Selected = flower.Children[0];
            Assert.Equal(["꽃 9"], page.Rows.Select(r => r.Title));
            Song("꽃/뒷면/8.wav", "꽃 8", "아이유", "꽃갈피", 8);
            await app.Scan();
            Assert.Equal(["꽃 8", "꽃 9"], page.Rows.Select(r => r.Title)); // 보던 폴더가 그대로 골라져 있다
            Assert.True(page.Roots[0].Children[1].IsExpanded);
            await app.PlayPageCommand.ExecuteAsync(null);
            await Until(() => app.Bar.Title == "꽃 8" && app.Player.Queue.Items.Count == 2, "폴더 재생");
        });
    }

    [Fact]
    public void 즐겨찾기에_넣고_뺀다()
    {
        Songs();
        Run(async app =>
        {
            var page = Open<FavoritesPage>(app, Section.Favorites);
            var (road, flower) = (app.Catalog.Albums[0], app.Catalog.Albums[1]);
            string[] paths = await app.Paths(flower);
            await app.ToggleFavorite([paths[0]]);
            await app.ToggleFavorite(paths); // 하나라도 없으면 모두 넣는다
            Assert.Equal(3, page.Rows.Count);
            await app.ToggleFavoriteAlbumCommand.ExecuteAsync(road);
            Assert.Equal("같은 시간", Assert.Single(page.Albums).Title);
            await app.ToggleFavorite(paths[..2]);
            Assert.Equal("꽃 3", Assert.Single(page.Rows).Title);
            Assert.True(app.Favorites.Has(page.Rows[0]) && app.Favorites.Has(road) && !app.Favorites.Has(flower));
            await app.PlayAlbumCommand.ExecuteAsync(road);
            await Until(() => app.Bar.Title == "길 1", "재생");
            await app.Bar.ToggleFavoriteCommand.ExecuteAsync(null);
            Assert.Equal(["길 1", "꽃 3"], page.Rows.Select(r => r.Title)); // 나중에 넣은 것이 앞
        });
        Run(app => { Assert.Equal(2, Open<FavoritesPage>(app, Section.Favorites).Rows.Count); return Task.CompletedTask; });
    }

    [Fact]
    public void 나중에_들을_앨범을_담고_뺀다()
    {
        Songs();
        Run(async app =>
        {
            var page = Open<LaterPage>(app, Section.Later);
            Assert.Empty(page.Albums);
            foreach (var a in app.Catalog.Albums) await app.ToggleLaterCommand.ExecuteAsync(a);
            Assert.Equal(["꽃갈피", "같은 시간"], page.Albums.Select(a => a.Title));
            Assert.False(app.Favorites.Has(page.Albums[0]));
            await app.ToggleLaterCommand.ExecuteAsync(page.Albums[0]);
            Assert.Equal("같은 시간", Assert.Single(page.Albums).Title);
        });
        Run(app => { Assert.True(app.LaterAlbums.Has(Assert.Single(Open<LaterPage>(app, Section.Later).Albums))); return Task.CompletedTask; });
    }

    [Fact]
    public void 앨범에서_같은_아티스트의_다른_앨범을_본다()
    {
        Songs();
        Song("밤/1.wav", "밤 1", "아이유", "밤편지", 1);
        Run(async app =>
        {
            async Task<AlbumPage> Page(string title) { await app.OpenAlbumCommand.ExecuteAsync(app.Catalog.Albums.Single(a => a.Title == title)); return Assert.IsType<AlbumPage>(app.Page); }
            var page = await Page("꽃갈피");
            Assert.Equal("밤편지", Assert.Single(page.Others).Title);
            Assert.True(page.ShowTracks);
            Assert.Equal("꽃갈피", Assert.Single((await Page("밤편지")).Others).Title);
            Assert.Empty((await Page("같은 시간")).Others);
        });
    }

    [Fact]
    public void 재생한_곡의_파형을_만들어_두고_다음에는_바로_보인다()
    {
        Songs();
        Run(async app =>
        {
            Assert.Null(app.Bar.Wave);
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            await Until(() => app.Bar.IsPlaying && app.Bar.Wave != null, "파형");
            Assert.NotNull(app.Library.Wave(app.Bar.CurrentPath!));
            string first = app.Bar.CurrentPath!;
            app.Bar.NextCommand.Execute(null);
            await Until(() => app.Bar.CurrentPath != first, "다음 곡");
            Assert.Null(app.Bar.Wave); // 앞 곡의 파형이 남지 않는다
            await Until(() => app.Bar.Wave != null, "다음 곡의 파형");
            app.Bar.ToggleCommand.Execute(null);
            await Until(() => !app.Bar.IsPlaying, "일시 정지");
        });
        Run(async app => await Until(() => app.Bar.Wave != null && !app.Bar.IsPlaying, "껐다 켜도 바로 보임"));
    }

    [Fact]
    public void 재생목록을_만들고_옮기고_뺀다()
    {
        Songs();
        Run(async app =>
        {
            var page = Open<PlaylistsPage>(app, Section.Playlists);
            string[] paths = await app.Paths(app.Catalog.Albums[1]);
            await app.CreatePlaylist("산책", paths);
            Assert.Equal("산책", page.Selected!.Name);
            await app.AddToPlaylist(page.Playlists[0], [paths[0]]);
            await Until(() => page.Rows.Count == 4, "추가");
            Assert.True(await app.MoveRows(page.Rows, page.Rows.Skip(2).ToArray(), -1));
            await Until(() => page.Rows[0].Title == "꽃 1" && page.Rows[1].Title == "꽃 3", "위로");
            Assert.Equal(["꽃 1", "꽃 3", "꽃 1", "꽃 2"], page.Rows.Select(r => r.Title));
            Assert.False(await app.MoveRows(page.Rows, page.Rows.Take(2).ToArray(), -1)); // 맨 위에서는 더 가지 않는다
            await app.RemoveFromPlaylist([page.Rows[2]]);
            await Until(() => page.Rows.Count == 3, "빼기");
            Assert.Equal("꽃 1", page.Rows[0].Title); // 같은 곡 가운데 고른 자리만 빠진다
            await app.CreatePlaylist("가을");
            Assert.Equal(("가을", 2), (page.Selected!.Name, app.Playlists.Count));
            await app.RenamePlaylist(page.Selected, "하늘");
            Assert.Equal(["산책", "하늘"], page.Playlists.Select(p => p.Name));
            await app.DeletePlaylist(page.Selected!);
            await Until(() => page.Selected?.Name == "산책" && page.Rows.Count == 3, "지운 뒤 다른 목록");
            await app.PlayPageCommand.ExecuteAsync(null);
            await Until(() => app.Player.Queue.Items.Count == 3 && app.Bar.Title == "꽃 1", "재생");
        });
    }

    [Fact]
    public void 대기열의_순서를_바꾼다()
    {
        Songs();
        Run(async app =>
        {
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            var page = Open<QueuePage>(app, Section.Queue);
            await Until(() => page.Rows.Count == 3, "대기열");
            Assert.True(await app.MoveRows(page.Rows, page.Rows.Take(2).ToArray(), 1));
            await Until(() => page.Rows[0].Title == "꽃 3", "아래로");
            Assert.Equal(["꽃 3", "꽃 1", "꽃 2"], page.Rows.Select(r => r.Title));
        });
    }

    [Fact]
    public void 삼십_초_넘게_들은_곡만_기록한다()
    {
        Songs();
        Run(async app =>
        {
            var page = Open<HistoryPage>(app, Section.History);
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            await Until(() => app.Bar.IsPlaying && app.Bar.Position > 1, "재생");
            app.Bar.Seek(40); // 건너뛴 40초는 들은 것이 아니다
            await Until(() => app.Bar.Title == "꽃 2", "다음 곡");
            Assert.Empty(page.Rows);
            await Until(() => page.Rows.Count == 1, "기록");
            Assert.Equal("꽃 2", page.Rows[0].Title);
            Assert.StartsWith("오늘 ", page.Rows[0].Quality);
            app.Bar.ToggleCommand.Execute(null);
            await app.ClearHistory();
            Assert.Empty(page.Rows);
        });
    }

    [Fact]
    public void 홈에서_라이브러리를_한눈에_본다()
    {
        Songs();
        for (int i = 1; i <= 16; i++) Song($"낱곡/{i}.wav", $"낱곡 {i}", "여럿", $"앨범 {i:00}", 1, 1);
        Run(async app =>
        {
            var page = Open<HomePage>(app, Section.Home);
            Assert.Equal(["앨범 18", "컴필레이션 0", "아티스트 3", "곡 21", "장르 0", "즐겨찾기 0", "재생목록 0"], page.Counts.Select(c => c.ToString()));
            Assert.Equal("모두 들으면 5분", page.Length);
            Assert.Equal([0, 21, 0], page.Qualities.Select(q => q.Count));
            Assert.Equal("21곡  ·  100%", page.Qualities[1].Text);
            Assert.Empty(page.Played);
            Assert.Empty(page.Often);

            // 앨범 줄은 폭에 맞는 만큼만 보이고, 고른 앨범은 다시 훑어도 그대로다.
            Assert.Equal((5, 5), (page.Added.Count, page.Picked.Count));
            page.Columns = 16;
            var picked = page.Picked;
            Assert.Equal(16, picked.Distinct().Count());
            Song("새것/1.wav", "새 곡", "새 사람", "새 앨범", 1, 1);
            await app.Scan();
            Assert.Equal(picked, page.Picked);
            Assert.Equal(19, page.Counts[0].Count);
            Assert.Contains("새 앨범", page.Added.Select(a => a.Title));
            page.PickCommand.Execute(null);
            Assert.NotEqual(picked, page.Picked);

            string[] flower = await app.Paths(app.Catalog.Albums.Single(a => a.Title == "꽃갈피")), road = await app.Paths(app.Catalog.Albums.Single(a => a.Title == "같은 시간"));
            foreach (var p in new[] { flower[0], road[1], flower[2], road[1], flower[2], flower[2], Path.Combine(music, "없는 곡.wav"), Path.Combine(music, "없는 곡.wav") }) await app.AddHistory(p);
            Assert.Equal(["꽃갈피", "같은 시간"], page.Played.Select(a => a.Title));
            Assert.Equal([("꽃 3", "3번 들음"), ("길 2", "2번 들음")], page.Often.Select(r => (r.Title, r.Quality)));
            await app.ToggleFavoriteAlbumCommand.ExecuteAsync(page.Played[1]);
            Assert.Equal("같은 시간", Assert.Single(page.Loved).Title);
            Assert.Equal(1, page.Counts.Single(c => c.Section == Section.Favorites).Count);
            await app.ClearHistory();
            Assert.Empty(page.Played);
        });
    }

    [Fact]
    public void 가진_곡을_클래식_작품에_잇는다()
    {
        for (int i = 1; i <= 3; i++) Song($"베토벤/{i}.wav", $"Beethoven: Symphony No. 5 in C Minor, Op. 67 - {i}", "Herbert von Karajan", "Symphonies", i, 1);
        Song("베토벤/4.wav", "Beethoven: Egmont, Op. 84", "Herbert von Karajan", "Symphonies", 4, 1);
        Song("다른/1.wav", "Beethoven: Symphony No. 5 in C Minor, Op. 67 - 1", "누군가", "Other", 1, 1);
        Song("가요/1.wav", "봄날", "아이유", "봄", 1, 1);
        Run(async app =>
        {
            var page = Open<ClassicalPage>(app, Section.Classical);
            await Until(() => page.Items.Count > 0, "잇기");
            var composer = page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "beethoven");
            Assert.Equal((5, true), (composer.Tracks, composer.Owned));
            page.Selected = composer;
            Assert.Equal(["Symphonies", "Other"], page.Albums.Select(a => a.Title));
            var years = page.Items.OfType<WorkRow>().Where(w => w.Work != null).Select(w => w.Work!.Year).ToArray();
            Assert.Equal(years.Order(), years);

            WorkRow Row(string id) => page.Items.OfType<WorkRow>().Single(w => w.Work?.Id == id);
            page.Selected = Row("beethoven/symphony-no-5");
            Assert.Equal(2, Row("beethoven/symphony-no-5").Albums);
            Assert.Equal((2, "Symphonies"), (page.Recordings.Count, page.Current!.Album.Title));
            await Until(() => page.Rows.Count == 4, "앨범의 곡");
            Assert.Equal([true, true, true, false], page.Rows.Select(r => r.Marked));
            Assert.Equal(["작품", "연주"], page.Notes.Select(n => n.Kind));
            Assert.Contains("카라얀", page.Notes[1].Title);
            page.PlayWorkCommand.Execute(null);
            app.OpenCommand.Execute(Section.Queue);
            await Until(() => ((QueuePage)app.Page).Rows.Count == 3, "작품만 재생");
            app.BackCommand.Execute(null);
            Assert.Same(page, app.Page);

            page.Current = page.Recordings[1];
            await Until(() => page.Rows.Count == 1, "다른 앨범");
            Assert.False(page.Rows[0].Marked); // 앨범이 통째로 그 작품이면 표시하지 않는다
            Assert.Single(page.Notes);

            // 고르던 자리는 다시 훑어도 그대로고, 새 곡은 바로 이어진다.
            Song("셋째/1.wav", "Beethoven: Symphony No. 5 in C Minor, Op. 67 - 1", "누군가", "Third", 1, 1);
            await app.Scan();
            await Until(() => page.Recordings.Count == 3, "새 앨범");
            Assert.Equal("Other", page.Current!.Album.Title);

            // 직접 고친 것이 자동보다 앞서고, 껐다 켜도 남는다.
            string spring = app.Catalog.Tracks.Single(t => t.Title == "봄날").Path, egmont = app.Catalog.Tracks.Single(t => t.Title.Contains("Egmont")).Path;
            await page.Choose([spring], "vivaldi/the-four-seasons");
            await page.Choose([egmont], "");
            Assert.Equal((0, 5), (Row("beethoven/egmont").Albums, page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "beethoven").Tracks));
            Assert.Equal(1, page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "vivaldi").Tracks);
            await page.Choose([egmont], null);
            Assert.Equal(1, Row("beethoven/egmont").Albums);
            page.Selected = Row("beethoven/fidelio");
            Assert.NotEqual("", page.Empty);
            Assert.Null(page.Current);
            await Task.Delay(50);
            Assert.Empty(page.Rows);
        });
        Run(async app =>
        {
            var page = Open<ClassicalPage>(app, Section.Classical);
            await Until(() => page.Items.Count > 0, "잇기");
            var vivaldi = page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "vivaldi");
            Assert.Equal(1, vivaldi.Tracks);
            page.Selected = vivaldi;
            vivaldi.Era.Open = false;
            await app.Scan();
            await page.Refresh(); // 고른 작곡가가 접힌 시대에 있어도 접은 그대로 둔다
            Assert.Equal((vivaldi, false), (page.Selected, ((ComposerRow)page.Selected!).Era.Open));
        });
        Run(async app =>
        {
            var page = Open<ClassicalPage>(app, Section.Classical);
            await Until(() => page.Items.Count > 0, "잇기");
            var closed = Assert.Single(page.Items.OfType<EraRow>(), e => !e.Open); // 껐다 켜도 접혀 있다
            Assert.True(((ComposerRow)page.Selected!).Era.Open);
            page.Selected = page.Items.OfType<ComposerRow>().Single(c => c.Composer.Key == "vivaldi"); // 글자를 쳐서 찾아가면 편다
            Assert.True(closed.Open);
            Assert.Empty(app.Settings.ClosedEras);
        });
    }

    [Fact]
    public void 다른_화면의_클래식_곡에서_작품으로_간다()
    {
        for (int i = 1; i <= 2; i++) Song($"베토벤/{i}.wav", $"Beethoven: Symphony No. 5 in C Minor, Op. 67 - {i}", "Herbert von Karajan", "Symphonies", i, 1);
        Song("베토벤/3.wav", "Beethoven: Egmont, Op. 84", "Herbert von Karajan", "Symphonies", 3, 1);
        Song("다른/1.wav", "Beethoven: Symphony No. 5 in C Minor, Op. 67 - 1", "누군가", "Other", 1, 1);
        Song("모름/1.wav", "Beethoven: 알 수 없는 소품", "누군가", "모음", 1, 1);
        Song("가요/1.wav", "봄날", "아이유", "봄", 1, 1);
        Run(async app =>
        {
            var tracks = Open<TracksPage>(app, Section.Tracks);
            await Until(() => tracks.Rows.Count == 6, "곡");
            TrackRow Row(string title, string album) => tracks.Rows.Single(r => r.Title.Contains(title) && r.Track!.AlbumTitle == album);
            var page = app.Classical; // 한 번도 연 적이 없다

            Assert.False(await app.OpenClassical(Row("봄날", "봄")));
            Assert.Same(tracks, app.Page);

            Assert.True(await app.OpenClassical(Row("Symphony No. 5", "Other")));
            Assert.Same(page, app.Page);
            Assert.Equal(("beethoven/symphony-no-5", "Other"), (((WorkRow)page.Selected!).Work!.Id, page.Current!.Album.Title));

            // 같은 작품의 다른 앨범, 접힌 시대, 같은 앨범의 다른 작품
            app.BackCommand.Execute(null);
            Assert.Same(tracks, app.Page);
            ((WorkRow)page.Selected!).Era.Open = false;
            var second = Row("Op. 67 - 2", "Symphonies");
            Assert.True(await app.OpenClassical(second));
            Assert.Equal(("Symphonies", true, second.Path), (page.Current!.Album.Title, ((WorkRow)page.Selected!).Era.Open, page.Target));
            await Until(() => page.Rows.Count == 3, "앨범의 곡");
            Assert.False(await app.OpenClassical(page.Rows[2])); // 이 화면 안에서는 옮겨 가지 않는다
            app.BackCommand.Execute(null);
            Assert.True(await app.OpenClassical(Row("Egmont", "Symphonies")));
            Assert.Equal("beethoven/egmont", ((WorkRow)page.Selected!).Work!.Id);

            // 검색에서 가도 뒤로 가면 찾던 말이 남아 있다.
            app.SearchText = "알 수 없는";
            await Until(() => app.Page is SearchPage, "검색");
            Assert.True(await app.OpenClassical(((SearchPage)app.Page).Rows.Single()));
            Assert.Equal((null, "beethoven", ""), (((WorkRow)page.Selected!).Work, ((WorkRow)page.Selected!).Composer.Key, app.SearchText));
            app.BackCommand.Execute(null);
            Assert.Equal("알 수 없는", app.SearchText);
        });
    }

    [Fact]
    public void 껐다_켜면_대기열과_위치가_그대로다()
    {
        Songs();
        string[] order = [];
        Run(async app =>
        {
            app.Bar.Shuffle = true;
            app.Bar.Repeat = RepeatMode.All;
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            await Until(() => app.Bar.IsPlaying, "재생");
            app.Bar.ToggleCommand.Execute(null);
            await Until(() => !app.Bar.IsPlaying, "일시 정지");
            app.Bar.Seek(42);
            await Until(() => Math.Abs(app.Player.Status.Position.TotalSeconds - 42) < 0.1, "위치");
            order = app.Player.Queue.Order.Select(q => q.Path).ToArray();
        });
        int before = outs.Opened.Count;
        Run(async app =>
        {
            await Until(() => app.Bar.HasTrack, "되살림");
            Assert.Equal((order[0], false, true, RepeatMode.All), (app.Bar.CurrentPath, app.Bar.IsPlaying, app.Bar.Shuffle, app.Bar.Repeat));
            Assert.Equal((42.0, 60.0), (Math.Round(app.Bar.Position), Math.Round(app.Bar.Duration)));
            Assert.Equal(order, Open<QueuePage>(app, Section.Queue).Rows.Select(r => r.Path));
            Assert.Equal(before, outs.Opened.Count); // 켜자마자 소리를 내지 않는다
            app.Bar.ToggleCommand.Execute(null);
            await Until(() => app.Bar.IsPlaying && app.Bar.Position > 42, "이어 듣기");
            Assert.Equal(order[0], app.Bar.CurrentPath);
        });
    }

    [Fact]
    public void 재생_중에도_대기열을_저장해_둔다()
    {
        Songs();
        Run(async app =>
        {
            await app.PlayAlbumCommand.ExecuteAsync(app.Catalog.Albums[1]);
            await Until(() => app.Library.LoadQueue()?.Paths.Count == 3, "닫지 않아도 저장됨"); // 갑자기 꺼졌을 때를 위해
        });
    }

    [Fact]
    public async Task 앞_버전의_라이브러리를_프로그램_폴더로_가져온다()
    {
        Songs();
        string old = Path.Combine(root, "예전"), home = Path.Combine(root, "풀기", "MusicPlayer-2", "data");
        var problems = new List<Exception>();
        (string, string?) Prepare(string to) => DataFolder.Prepare(to, old, problems.Add);
        Assert.Equal((home, null), Prepare(home)); // 앞 버전이 없으면 빈 채로 시작한다

        using (var lib = new Core.Library.Library(old))
        {
            lib.AddFolder(music);
            await lib.Scan(null, TestContext.Current.CancellationToken);
            File.WriteAllText(Path.Combine(lib.CoverFolder, "a.jpg"), "그림");
            File.WriteAllText(Path.Combine(old, "settings.json"), "{\"Volume\":0.3}");
            Assert.Equal((home, old), Prepare(home)); // 앞 버전이 켜져 있어도 베낀다
        }
        Assert.Equal((home, null), Prepare(home)); // 두 번 베끼지 않는다
        Assert.True(Core.Library.Library.Exists(old));
        Assert.Equal("그림", File.ReadAllText(Path.Combine(home, "art", "a.jpg")));
        Assert.Equal(0.3, Settings.Load(Path.Combine(home, "settings.json")).Volume);
        using (var lib = new Core.Library.Library(home)) Assert.Equal(5, lib.Tracks().Count);

        // 나란히 푼 다음 버전은 예전 자리보다 최근에 쓴 옆 폴더의 것을 가져온다.
        File.SetLastWriteTimeUtc(Path.Combine(old, "library.db"), DateTime.UtcNow.AddDays(-1));
        string next = Path.Combine(root, "풀기", "SoriSeojae-3", "data");
        Assert.Equal((next, home), Prepare(next));

        // 바뀐 이름의 폴더끼리도 이어진다.
        File.SetLastWriteTimeUtc(Path.Combine(home, "library.db"), DateTime.UtcNow.AddHours(-1));
        string later = Path.Combine(root, "풀기", "SoriSeojae-4", "data");
        Assert.Equal((later, next), Prepare(later));

        // 쓸 수 없는 자리이면 예전 자리를 쓴다.
        Assert.Empty(problems);
        File.WriteAllText(Path.Combine(root, "막힘"), "");
        Assert.Equal((old, null), Prepare(Path.Combine(root, "막힘", "data")));
        Assert.Single(problems);
    }

    [Fact]
    public void 자동_시작을_켜고_끈다()
    {
        string key = @"Software\MusicTest-" + Guid.NewGuid().ToString("N");
        try
        {
            var a = new Autostart(key);
            Assert.False(a.On);
            a.On = true;
            Assert.True(a.On);
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key + @"\Explorer\StartupApproved\Run")) k.SetValue("SoriSeojae", new byte[] { 3, 0, 0, 0 });
            Assert.False(a.On); // 작업 관리자에서 끈 상태
            a.On = true;
            Assert.True(a.On);
            using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key + @"\Run")) k.SetValue("SoriSeojae", "옛 위치");
            a.Repair();
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key + @"\Run")!) Assert.Equal(Autostart.Command, k.GetValue("SoriSeojae"));
            a.On = false;
            a.Repair();
            Assert.False(a.On);

            // 옛 이름(MusicPlayer)으로 켜 둔 것은 이어받고, 이름만 같은 다른 프로그램은 건드리지 않는다.
            using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key + @"\Run");
            using var approved = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key + @"\Explorer\StartupApproved\Run");
            run.SetValue("MusicPlayer", @"""C:\다른 회사\MusicPlayer.exe""");
            a.Repair();
            Assert.False(a.On);
            Assert.NotNull(run.GetValue("MusicPlayer"));
            foreach (bool off in new[] { false, true })
            {
                run.SetValue("MusicPlayer", @"""C:\풀기\MusicPlayer-1.7.1-win-x64\MusicPlayer.exe"" --hidden");
                if (off) approved.SetValue("MusicPlayer", new byte[] { 3, 0, 0, 0 });
                a.Repair();
                Assert.Equal(!off, a.On);
                Assert.Equal(Autostart.Command, run.GetValue("SoriSeojae"));
                Assert.Null(run.GetValue("MusicPlayer"));
                Assert.Null(approved.GetValue("MusicPlayer"));
                a.On = false;
            }
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);
}
