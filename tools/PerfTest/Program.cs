// 성능을 재는 도구. 릴리스로 빌드해서 쓴다.
//   PerfTest scan   <자료 폴더> [음악 폴더]   훑기 (음악 폴더를 주면 먼저 등록)
//   PerfTest search <자료 폴더>              검색 질의
//   PerfTest play   <자료 폴더>              형식마다 재생을 누른 뒤 소리가 나갈 때까지 (음소거)
//   PerfTest scale  <자료 폴더> <그림 폴더> [화면 이름]   화면 배율마다 창을 그려 그림으로 저장
//   PerfTest window <자료 폴더>              실제 창에서 시작, 화면 바꾸기, 검색, 스크롤
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Music.App.Models;
using Music.App.Views;
using Music.Core.Playback;
using Library = Music.Core.Library.Library;

static partial class Program
{
    static readonly string[] words = ["봄", "사랑", "love", "아이유", "the", "a", "bach", "없는말입니다", "사랑 노래"];

    [STAThread]
    static void Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        switch (args[0])
        {
            case "scan": Scan(args[1], args.ElementAtOrDefault(2)).GetAwaiter().GetResult(); break;
            case "search": Search(args[1]); break;
            case "play": Play(args[1]); break;
            case "window": Window(args[1]); break;
            case "scale": Scale(args[1], args[2], args.ElementAtOrDefault(3)); break;
        }
    }

    static async Task Scan(string data, string? music)
    {
        using var lib = new Library(data);
        if (music != null && lib.Folders().Count == 0) lib.AddFolder(music);
        var r = await lib.Scan();
        Console.WriteLine($"훑기 {r.Elapsed.TotalSeconds:0.0}초: 새 곡 {r.Added}, 그대로 {r.Unchanged}, 건너뜀 {r.Skipped}");
    }

    static void Search(string data)
    {
        using var lib = new Library(data);
        lib.Search("준비");
        foreach (var w in words)
        {
            var t = Enumerable.Range(0, 5).Select(_ => { var c = Stopwatch.StartNew(); lib.Search(w); return c.Elapsed.TotalMilliseconds; }).Order().ToArray();
            Console.WriteLine($"검색 '{w}': 가운데 {t[2]:0}ms, 가장 느림 {t[4]:0}ms");
        }
    }

    static void Play(string data)
    {
        using var lib = new Library(data);
        using var player = new Player();
        player.SetMuted(true);
        player.SetOutput(null, false);
        foreach (var g in lib.Tracks().Where(t => t.Duration.TotalSeconds > 60).GroupBy(t => (t.Codec, HiRes: t.SampleRate > 48000)))
        {
            var some = g.OrderBy(t => t.Path.GetHashCode()).Take(6).ToArray();
            var ms = new List<double>();
            foreach (var t in some)
            {
                var c = Stopwatch.StartNew();
                player.Play([t.Path]);
                while (!(player.Status.Item?.Path == t.Path && player.Status.Position > TimeSpan.Zero) && c.ElapsedMilliseconds < 8000) Thread.Sleep(1);
                ms.Add(c.Elapsed.TotalMilliseconds);
            }
            Console.WriteLine($"재생 {g.Key.Codec}{(g.Key.HiRes ? " 고해상도" : "")}: {string.Join(" ", ms.Select(x => $"{x:0}"))} ms");
        }
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "SendMessageW")] private static partial nint SendMessage(nint h, uint m, nint w, ref Rect r);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }

    static void Scale(string data, string folder, string? only)
    {
        var (wpf, app, window) = Make(data);
        window.Show();
        async Task Run()
        {
            await app.Start();
            nint h = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            int scale = 100, dpi = 96; Section shot = default;
            static ScrollViewer? Scroller(DependencyObject o) => o is HomeView v ? (ScrollViewer)v.FindName("scroll") : Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).Select(i => Scroller(VisualTreeHelper.GetChild(o, i))).FirstOrDefault(x => x != null);
            void Shot(string tail)
            {
                var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(root.ActualWidth * scale / 100), (int)(root.ActualHeight * scale / 100), dpi, dpi, PixelFormats.Pbgra32);
                b.Render(root);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(b) } };
                using var o = File.Create(Path.Combine(folder, $"scale{scale}-{shot}{tail}.png"));
                png.Save(o);
            }
            foreach (var (percent, w, ht) in new[] { (100, 1180, 780), (125, 1093, 570), (200, 960, 500) })
                foreach (var s in new[] { Section.Home, Section.Classical, Section.Albums, Section.Folders, Section.Settings }.Where(s => only == null || only == $"{s}"))
                {
                    app.OpenCommand.Execute(s);
                    (scale, dpi, shot) = (percent, 96 * percent / 100, s);
                    window.MinHeight = Math.Min(window.MinHeight, ht); // 실제로는 창을 만들 때 화면 크기에 맞춘다
                    var r = new Rect { R = w * percent / 100, B = ht * percent / 100 };
                    SendMessage(h, 0x02E0, dpi | dpi << 16, ref r);
                    await Task.Delay(700);
                    Shot("");
                    if (app.Page is ClassicalPage c)
                    {
                        while (c.Items.Count == 0) await Task.Delay(50);
                        foreach (string work in new[] { "beethoven/symphony-no-5", "bach/st-mark-passion-bwv-247", "chopin/piano-concerto-no-2" })
                        {
                            c.Selected = c.Items.OfType<ComposerRow>().Single(x => x.Composer.Key == work.Split('/')[0]);
                            await Task.Delay(500); Shot("-" + work.Split('/')[0]);
                            c.Selected = c.Items.OfType<WorkRow>().Single(x => x.Work?.Id == work);
                            await Task.Delay(700); Shot("-" + work.Replace('/', '-'));
                        }
                    }
                    if (app.Page is HomePage) { Scroller(window)!.ScrollToVerticalOffset(560); await Task.Delay(300); Shot("-중간"); Scroller(window)!.ScrollToEnd(); await Task.Delay(300); Shot("-아래"); Scroller(window)!.ScrollToTop(); }
                    Console.WriteLine($"{percent}% {s}: 창 {window.ActualWidth:0}x{window.ActualHeight:0}, 배율 {VisualTreeHelper.GetDpi(window).DpiScaleX}");
                }
            if (only != null) { window.Close(); app.Close(); wpf.Shutdown(); return; }
            // 화면을 연 채 창 폭을 바꿔도 앨범이 빠짐없이 그려지는지 본다.
            app.OpenCommand.Execute(Section.Home);
            for (int turn = 0; turn < 2; turn++)
            {
                foreach (int width in new[] { 860, 1500, 1000, 1240 })
                {
                    window.Width = width;
                    await Task.Delay(500);
                    static IEnumerable<ListBox> Lists(DependencyObject o) => o is AlbumGrid g ? [g] : Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o)).SelectMany(i => Lists(VisualTreeHelper.GetChild(o, i)));
                    Console.WriteLine($"{app.Page.GetType().Name} 폭 {width}: 앨범 목록마다 그린 것/있는 것 " + string.Join(", ", Lists(window).Where(g => g.IsVisible).Select(g => $"{Enumerable.Range(0, g.Items.Count).Count(i => g.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem { IsVisible: true })}/{g.Items.Count}")));
                }
                app.SearchText = "love";
                await Task.Delay(1200);
            }
            window.Close();
            app.Close();
            wpf.Shutdown();
        }
        wpf.Startup += (_, _) => _ = Run().ContinueWith(t => { Console.WriteLine(t.Exception); Environment.Exit(1); }, TaskContinuationOptions.OnlyOnFaulted);
        wpf.Run();
    }

    static (Application, AppModel, MainWindow) Make(string data)
    {
        var wpf = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown, ThemeMode = ThemeMode.Light };
        wpf.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SoriSeojae;component/Views/Styles.xaml", UriKind.Relative) });
        var app = new AppModel(data, new Player(), new Autostart(@"Software\MusicTest-없음"));
        CoverImage.Folder = app.Library.CoverFolder;
        return (wpf, app, new MainWindow(app) { ShowActivated = false });
    }

    static void Window(string data)
    {
        var clock = Stopwatch.StartNew();
        var (wpf, app, window) = Make(data);
        window.Show();
        Console.WriteLine($"창 표시 {clock.ElapsedMilliseconds}ms");

        // 화면 스레드가 막힌 시간을 잰다.
        double worst = 0, last = 0; int frames = 0, slow = 0; var tick = Stopwatch.StartNew();
        CompositionTarget.Rendering += (_, _) => { double n = tick.Elapsed.TotalMilliseconds, d = n - last; last = n; frames++; worst = Math.Max(worst, d); if (d > 50) slow++; };
        void Reset() { last = tick.Elapsed.TotalMilliseconds; worst = 0; frames = 0; slow = 0; }
        string Frames() => $"화면 {frames}번, 가장 긴 멈춤 {worst:0}ms, 50ms 넘은 멈춤 {slow}번";
        IEnumerable<T> All<T>() where T : DependencyObject { var q = new Stack<DependencyObject>([window]); while (q.TryPop(out var d)) { if (d is T t && t is not UIElement { IsVisible: false }) yield return t; for (int i = VisualTreeHelper.GetChildrenCount(d) - 1; i >= 0; i--) q.Push(VisualTreeHelper.GetChild(d, i)); } }
        async Task Idle() { await wpf.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle); }
        async Task<double> Until(Func<bool> done) { var c = Stopwatch.StartNew(); while (!done() && c.Elapsed.TotalSeconds < 20) await Task.Delay(5); await Idle(); return c.Elapsed.TotalMilliseconds; }

        async Task Run()
        {
            _ = app.Start();
            await Until(() => app.Loaded && All<ListBoxItem>().Any(i => i.DataContext is Music.Core.Library.Album));
            Console.WriteLine($"첫 화면까지 {clock.ElapsedMilliseconds}ms (앨범 {app.Catalog.Albums.Count:N0}, 곡 {app.Catalog.Tracks.Count:N0}), {Frames()}");
            Reset();
            double scan = await Until(() => !app.Scanning);
            Console.WriteLine($"켠 뒤 다시 훑기 {scan:0}ms, {Frames()}");
            await Task.Delay(800);

            foreach (var s in Enum.GetValues<Section>().Where(s => s != Section.None))
            {
                Reset();
                var c = Stopwatch.StartNew();
                app.OpenCommand.Execute(s);
                await Idle();
                double t = c.Elapsed.TotalMilliseconds;
                await Task.Delay(400);
                Console.WriteLine($"화면 {s}: {t:0}ms, {Frames()}");
            }
            foreach (var w in words)
            {
                Reset();
                app.SearchText = "";
                await Task.Delay(100);
                var c = Stopwatch.StartNew();
                app.SearchText = w;
                await Until(() => app.Page is SearchPage p && p.Query == w && p.Result != null);
                Console.WriteLine($"검색 표시 '{w}': {c.Elapsed.TotalMilliseconds:0}ms (입력을 기다리는 시간 포함), {Frames()}");
            }
            app.SearchText = "";
            foreach (var s in new[] { Section.Albums, Section.Tracks })
            {
                app.OpenCommand.Execute(s);
                await Task.Delay(600);
                var v = All<ScrollViewer>().OrderByDescending(x => x.ExtentHeight).First();
                Reset();
                for (int i = 0; i < 150; i++) { v.ScrollToVerticalOffset(v.VerticalOffset + (s == Section.Albums || v.CanContentScroll && v.ExtentHeight > 1e6 ? 120 : 3)); await Task.Delay(16); }
                Console.WriteLine($"천천히 스크롤 {s}: {Frames()}");
                Reset();
                for (int i = 0; i < 100; i++) { v.ScrollToVerticalOffset(v.ScrollableHeight * i / 100); await Task.Delay(16); }
                await Idle();
                Console.WriteLine($"막대를 끌어 스크롤 {s}: {Frames()}");
            }
            Console.WriteLine($"메모리 {Process.GetCurrentProcess().PrivateMemorySize64 >> 20}MB");
            window.Close();
            app.Close();
            wpf.Shutdown();
        }
        wpf.Startup += (_, _) => _ = Run().ContinueWith(t => { Console.WriteLine(t.Exception); Environment.Exit(1); }, TaskContinuationOptions.OnlyOnFaulted);
        wpf.Run();
    }
}
