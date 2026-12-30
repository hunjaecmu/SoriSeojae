using System.Windows;
using Music.App.Models;
using Music.App.Views;
using Music.Core;

namespace Music.App;

public partial class App : Application
{
    AppModel? model;
    EventWaitHandle? wake;
    string? log;
    Tray? tray;
    MediaControls? media;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // --data <폴더>: 시험용으로 다른 자료 폴더를 쓴다.
        int at = Array.IndexOf(e.Args, "--data");
        bool test = at >= 0 && at + 1 < e.Args.Length;
        string data = Path.GetFullPath(test ? e.Args[at + 1] : DataFolder.Home);

        // 같은 자료로 두 번 켜면 먼저 켠 창을 앞으로 부르고 끝낸다.
        wake = new EventWaitHandle(false, EventResetMode.AutoReset, "SoriSeojae." + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant()))), out bool first);
        if (!first) { wake.Set(); Shutdown(); return; }

        string? from = null;
        Exception? trouble = null;
        if (!test) (data, from) = DataFolder.Prepare(data, DataFolder.Old, x => trouble = x);

        try
        {
            log = Path.Combine(Directory.CreateDirectory(data).FullName, "log.txt");
            if (File.Exists(log) && new FileInfo(log).Length > 1 << 20) File.Move(log, Path.ChangeExtension(log, ".old.txt"), true);
            DispatcherUnhandledException += (_, x) =>
            {
                Log(x.Exception);
                x.Handled = true;
                if (MainWindow?.IsLoaded == true) model?.Notify("문제가 생겼습니다: " + Errors.Text(x.Exception));
                else { Fail(x.Exception, data); Shutdown(1); }
            };
            AppDomain.CurrentDomain.UnhandledException += (_, x) => Log(x.ExceptionObject);
            if (trouble != null) Log(trouble);
            model = new AppModel(data);
            model.Failed += Log;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log(x);
            Fail(x, data);
            Shutdown(1);
            return;
        }

        CoverImage.Folder = model.Library.CoverFolder;
        ApplyTheme();
        model.SettingsPage.PropertyChanged += (_, x) => { if (x.PropertyName == nameof(SettingsPage.Theme)) ApplyTheme(); };
        var window = new MainWindow(model);
        MainWindow = window;
        tray = new Tray(window);
        // 미디어 기능을 뺀 윈도우(N 에디션 등)에서는 없을 수 있다. 재생에는 지장이 없다.
        try { media = new MediaControls(window, model); } catch (Exception x) when (x is System.Runtime.InteropServices.COMException or TypeLoadException or InvalidCastException) { Log(x); }
        // --hidden: 윈도우와 함께 시작할 때. 알림 영역을 쓰지 않으면 작업 표시줄에 최소화해 둔다.
        if (!e.Args.Contains("--hidden")) window.Show();
        else if (!model.Settings.KeepInTray) { window.WindowState = WindowState.Minimized; window.Show(); }
        try { if (!test) model.Autostart.Repair(); } catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log(x); }
        ThreadPool.RegisterWaitForSingleObject(wake, (_, _) => Dispatcher.BeginInvoke(window.Appear), null, -1, false);
        if (from != null) model.Notify($"쓰던 라이브러리를 프로그램 폴더로 가져왔습니다. 앞으로는 {data} 에 저장합니다.");
        _ = Begin();
    }

    void ApplyTheme() => ThemeMode = model!.SettingsPage.Theme switch { Theme.Light => ThemeMode.Light, Theme.Dark => ThemeMode.Dark, _ => ThemeMode.System };

    async Task Begin()
    {
        try { await model!.Start(); }
        catch (Exception x) { Log(x); model!.Notify("라이브러리를 읽지 못했습니다: " + Errors.Text(x)); }
    }

    static void Fail(Exception x, string data)
    {
        string help = x is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 11 or 26 }
            ? $"아래 파일을 다른 곳으로 옮긴 뒤 다시 켜면 라이브러리를 새로 만듭니다. 즐겨찾기와 재생목록은 새로 만들어야 합니다. 음악 파일은 그대로입니다.\n{Path.Combine(data, "library.db")}"
            : $"자세한 내용은 아래 파일에 있습니다.\n{Path.Combine(data, "log.txt")}";
        MessageBox.Show($"프로그램을 시작하지 못했습니다: {Errors.Text(x)}\n\n{help}", "소리서재", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    void Log(object x)
    {
        try { File.AppendAllText(log!, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {x}\n\n"); } catch (Exception) { /* 기록을 못 해도 계속한다 */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        media?.Dispose();
        tray?.Dispose();
        model?.Close();
        base.OnExit(e);
    }
}
