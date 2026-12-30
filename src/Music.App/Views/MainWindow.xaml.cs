using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Music.App.Models;

namespace Music.App.Views;

public partial class MainWindow : Window
{
    // 화면을 기억해 두어 뒤로 돌아왔을 때 보던 자리가 그대로 있다.
    readonly ConditionalWeakTable<object, FrameworkElement> views = [];

    public AppModel Model { get; }

    /// <summary>참이면 닫을 때 알림 영역에 남지 않고 끝낸다.</summary>
    public bool Quitting { get; set; }

    public MainWindow(AppModel model)
    {
        Model = model;
        DataContext = model;
        InitializeComponent();
        var s = model.Settings;
        // 화면 배율이 높으면 쓸 수 있는 넓이가 좁다. 창이 화면 밖으로 나가지 않게 한다.
        var area = SystemParameters.WorkArea;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, area.Width), Math.Min(MinHeight, area.Height));
        (Width, Height) = (Math.Clamp(s.Width, MinWidth, area.Width), Math.Clamp(s.Height, MinHeight, area.Height));
        if (s.Maximized) WindowState = WindowState.Maximized;

        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppModel.Page)) ShowPage();
            if (e.PropertyName == nameof(AppModel.ScanProgress)) scanBar.IsIndeterminate = model.ScanProgress < 0;
        };
        model.Bar.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(PlayerModel.Title) or nameof(PlayerModel.HasTrack)) Title = model.Bar.HasTrack ? $"{model.Bar.Title} - 소리서재" : "소리서재"; };
        ShowPage();

        PlayerInput.Seek(seek, model.Bar);
        PlayerInput.Wheel(volume, model.Bar);
    }

    object? shown;
    readonly ConditionalWeakTable<object, UIElement> focused = []; // 화면마다 마지막으로 초점이 있던 곳

    void ShowPage()
    {
        var page = Model.Page;
        // 창이 뒤에 있을 때도 맞도록 키보드 초점이 아니라 창이 기억하는 초점을 본다.
        var last = FocusManager.GetFocusedElement(this) as UIElement;
        bool inside = last != null && host.IsAncestorOf(last);
        if (inside && shown != null) focused.AddOrUpdate(shown, last!);
        shown = page;
        host.Content = views.GetValue(page, p =>
        {
            FrameworkElement v = p switch
            {
                WelcomePage => new WelcomeView(), HomePage => new HomeView(), ClassicalPage => new ClassicalView(), PopularPage => new PopularView(), AlbumsPage => new AlbumsView(), AlbumPage => new AlbumView(), GroupPage => new GroupView(), PersonPage => new PersonView(),
                TracksPage => new TracksView(), QueuePage => new QueueView(), SearchPage => new SearchView(), SettingsPage => new SettingsView(), FoldersPage => new FoldersView(), FavoritesPage => new FavoritesView(), LaterPage => new LaterView(), RadioPage => new RadioView(),
                PlaylistsPage => new PlaylistsView(), HistoryPage => new HistoryView(), _ => throw new InvalidOperationException(p.ToString()),
            };
            v.DataContext = p;
            return v;
        });
        // 보던 화면이 사라지면 초점도 사라져 키보드로 이어서 쓸 수 없다. 새 화면 안으로 옮긴다.
        if (inside) Dispatcher.BeginInvoke(() =>
        {
            if (Model.Page != page) return;
            if (!(focused.TryGetValue(page, out var before) && before.IsVisible && before.Focus())) host.MoveFocus(new(FocusNavigationDirection.First));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void ShowOutput(object sender, RoutedEventArgs e)
    {
        outputPopup.IsOpen = true;
        Dispatcher.BeginInvoke(() => outputPopup.Child.MoveFocus(new(FocusNavigationDirection.First)), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void OutputKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.OriginalSource is ComboBoxItem or ComboBox { IsDropDownOpen: true }) return;
        outputPopup.IsOpen = false;
        output.Focus();
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); search.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && search.IsKeyboardFocused && search.Text.Length > 0) { search.Clear(); e.Handled = true; }
        else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control) { OpenMini(this, e); e.Handled = true; }
        else PlayerInput.Keys(e, Model.Bar); // 목록이 화살표 키를 먼저 가져가므로 여기서 받는다
    }

    // ── 미니 플레이어 ────────────────────────────────────

    MiniWindow? mini;

    void OpenMini(object sender, RoutedEventArgs e)
    {
        mini = new MiniWindow(Model);
        mini.Closed += (x, _) => { if (x == mini) Appear(); }; // 어떻게 닫든 큰 창으로 돌아온다
        mini.Show();
        Hide();
        mini.Activate();
    }

    void CloseMini() { var m = mini; mini = null; m?.Close(); }

    /// <summary>미니 플레이어, 알림 영역, 작업 표시줄 어디에 있든 큰 창을 앞에 띄운다.</summary>
    public void Appear()
    {
        CloseMini();
        Show();
        if (WindowState == WindowState.Minimized) WindowState = Model.Settings.Maximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
    }

    protected override void OnClosed(EventArgs e) { CloseMini(); base.OnClosed(e); }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.XButton1 && Model.BackCommand.CanExecute(null)) Model.BackCommand.Execute(null);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        var s = Model.Settings;
        if (WindowState != WindowState.Minimized) s.Maximized = WindowState == WindowState.Maximized; // 최소화한 채 닫으면 앞의 상태를 지킨다
        var r = RestoreBounds;
        if (!r.IsEmpty) (s.Width, s.Height) = (r.Width, r.Height);
        if (!s.KeepInTray || Quitting) return;
        e.Cancel = true;
        Hide();
        Model.SaveSettingsSoon();
    }
}
