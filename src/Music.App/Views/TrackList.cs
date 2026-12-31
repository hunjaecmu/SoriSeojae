using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Music.App.Models;
using Music.Core.Library;

namespace Music.App.Views;

/// <summary>곡 목록. 두 번 누르거나 Enter 를 누르면 그 곡부터 재생한다. 유럽 클래식에 든 곡은 한 번만 눌러도 그 작품으로 간다.</summary>
public sealed class TrackList : ListBox
{
    public static readonly RoutedUICommand Play = new("재생", "Play", typeof(TrackList));
    public static readonly RoutedUICommand Favorite = new("즐겨찾기", "Favorite", typeof(TrackList));
    static readonly RoutedUICommand up = new("위로 옮기기", "Up", typeof(TrackList), [new KeyGesture(Key.Up, ModifierKeys.Alt)]);
    static readonly RoutedUICommand down = new("아래로 옮기기", "Down", typeof(TrackList), [new KeyGesture(Key.Down, ModifierKeys.Alt)]);
    static readonly RoutedUICommand next = new("다음에 재생", "Next", typeof(TrackList));
    static readonly RoutedUICommand last = new("대기열 끝에 추가", "Last", typeof(TrackList));
    static readonly RoutedUICommand album = new("앨범으로 가기", "Album", typeof(TrackList));
    static readonly RoutedUICommand artist = new("아티스트로 가기", "Artist", typeof(TrackList));
    static readonly RoutedUICommand work = new("클래식 작품 정하기…", "Work", typeof(TrackList));
    static readonly RoutedUICommand classical = new("유럽 클래식에서 보기", "Classical", typeof(TrackList));
    static readonly RoutedUICommand remove = new("목록에서 빼기", "Remove", typeof(TrackList), [new KeyGesture(Key.Delete)]);

    /// <summary>번호 대신 앨범 이름까지 보이는 넓은 줄로 그린다.</summary>
    public static readonly DependencyProperty WideProperty = DependencyProperty.Register(nameof(Wide), typeof(bool), typeof(TrackList));
    public bool Wide { get => (bool)GetValue(WideProperty); set => SetValue(WideProperty, value); }

    /// <summary>자리가 좁으면 제목이 보이도록 음질을 숨긴다.</summary>
    public static readonly DependencyProperty NarrowProperty = DependencyProperty.Register(nameof(Narrow), typeof(bool), typeof(TrackList));
    public bool Narrow { get => (bool)GetValue(NarrowProperty); private set => SetValue(NarrowProperty, value); }

    /// <summary>아주 좁으면 아티스트도 숨긴다.</summary>
    public static readonly DependencyProperty SlimProperty = DependencyProperty.Register(nameof(Slim), typeof(bool), typeof(TrackList));
    public bool Slim { get => (bool)GetValue(SlimProperty); private set => SetValue(SlimProperty, value); }

    /// <summary>대기열이나 재생목록이면 순서를 바꾸고 뺄 수 있다.</summary>
    public bool Queue { get; set; }
    public bool Playlist { get; set; }
    HashSet<long>? moving; // 옮긴 뒤 새 목록에서 다시 골라 둘 줄

    AppModel App => ((MainWindow)Window.GetWindow(this)).Model;
    TrackRow[] Chosen => Items.Cast<TrackRow>().Where(new HashSet<TrackRow>(SelectedItems.Cast<TrackRow>()).Contains).ToArray(); // 고른 순서가 아니라 목록 순서

    public TrackList()
    {
        SelectionMode = SelectionMode.Extended;
        SetResourceReference(StyleProperty, "TrackListStyle");
        Bind(Play, e => PlayRow((e.Parameter ?? Focused ?? SelectedItem) as TrackRow));
        Bind(next, _ => App.AddNext(Chosen.Select(r => r.Path).ToArray()));
        Bind(last, _ => App.AddLast(Chosen.Select(r => r.Path).ToArray()));
        Bind(remove, e => { if (Queue) App.RemoveFromQueue(Chosen); else if (Playlist) _ = App.RemoveFromPlaylist(Chosen); });
        Bind(up, _ => Shift(-1));
        Bind(down, _ => Shift(1));
        Bind(Favorite, e => _ = App.ToggleFavorite(e.Parameter is TrackRow r ? [r.Path] : Chosen.Select(x => x.Path).ToArray()));
        Bind(album, _ => { if ((SelectedItem as TrackRow)?.Track is { } t && App.Catalog.Album(t.AlbumId) is { } a) App.OpenAlbumCommand.Execute(a); });
        Bind(artist, _ => App.OpenArtistCommand.Execute((SelectedItem as TrackRow)?.Artist));
        Bind(classical, async _ => { if (SelectedItem is TrackRow r && !await App.OpenClassical(r)) App.Notify("유럽 클래식에 든 곡이 아닙니다."); });
        Bind(work, e => { var paths = Chosen.Select(r => r.Path).ToArray(); if (WorkDialog.Ask(this, App.Classical, paths) is { } answer) _ = App.Classical.Choose(paths, answer.Work); });
        InputBindings.Add(new KeyBinding(Play, Key.Enter, ModifierKeys.None));
        SizeChanged += (_, e) => (Narrow, Slim) = (e.NewSize.Width < 560, e.NewSize.Width < 440);
        MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left && Row(e.OriginalSource) is { } r) PlayRow(r); };
        clicked.Tick += (_, _) => { clicked.Stop(); if (pressed is { } r && IsVisible && SelectedItems.Count == 1 && SelectedItem == r) _ = App.OpenClassical(r); };
        IsVisibleChanged += (_, _) => clicked.Stop();
    }

    // 두 번 누르면 재생이므로, 한 번 누른 것인지 윈도우가 정한 시간만큼 기다려 본다.
    readonly DispatcherTimer clicked = new() { Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime()) };
    TrackRow? pressed;

    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        clicked.Stop();
        // 순서를 바꾸고 빼는 목록에서는 한 번 누르기가 곡을 고르는 일이므로 두 번 누를 때만 간다.
        pressed = e.ClickCount == 1 && !Queue && !Playlist && Keyboard.Modifiers == ModifierKeys.None ? Row(e.OriginalSource) : null;
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (pressed != null && Row(e.OriginalSource) == pressed) clicked.Start();
        base.OnPreviewMouseLeftButtonUp(e);
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        ContextMenu = new ContextMenu();
        ContextMenuOpening += (_, x) => { SelectedItem ??= Focused; if (SelectedItem == null) x.Handled = true; else FillMenu(ContextMenu); };
    }

    // 재생목록 이름과 즐겨찾기 여부가 때마다 달라 열 때 새로 채운다.
    void FillMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        void Add(ICommand c, string? text = null) { var i = new MenuItem { Command = c, CommandTarget = this }; if (text != null) i.Header = text; menu.Items.Add(i); }
        var chosen = Chosen;
        Add(Play);
        if (!Queue) { Add(next); Add(last); }
        menu.Items.Add(new Separator());
        Add(Favorite, chosen.All(App.Favorites.Has) ? "즐겨찾기에서 빼기" : "즐겨찾기에 넣기");
        menu.Items.Add(PlaylistMenu.Make(this, App, () => Task.FromResult(chosen.Select(r => r.Path).ToArray())));
        if (Queue || Playlist)
        {
            menu.Items.Add(new Separator());
            Add(up); Add(down);
            Add(remove, Queue ? "대기열에서 빼기" : "재생목록에서 빼기");
        }
        menu.Items.Add(new Separator());
        Add(album); Add(artist); if (App.Page is not ClassicalPage) Add(classical); Add(work);
    }

    async void Shift(int by)
    {
        if (!Queue && !Playlist) return;
        var chosen = Chosen;
        moving = chosen.Select(Slot).ToHashSet();
        if (!await App.MoveRows(Items.Cast<TrackRow>().ToArray(), chosen, by)) moving = null;
    }

    static long Slot(TrackRow r) => r.QueueId ?? r.ItemId ?? 0;

    protected override void OnItemsSourceChanged(System.Collections.IEnumerable oldValue, System.Collections.IEnumerable newValue)
    {
        base.OnItemsSourceChanged(oldValue, newValue);
        if (moving is not { } keys || newValue == null) return;
        moving = null;
        var again = newValue.Cast<TrackRow>().Where(r => keys.Contains(Slot(r))).ToArray();
        foreach (var r in again) SelectedItems.Add(r);
        if (again.Length == 0) return;
        // 줄이 다시 그려진 뒤에 초점을 돌려주어야 Alt+화살표를 이어서 누를 수 있다.
        Dispatcher.BeginInvoke(() => { ScrollIntoView(again[0]); UpdateLayout(); (ItemContainerGenerator.ContainerFromItem(again[0]) as UIElement)?.Focus(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void Bind(ICommand c, Action<ExecutedRoutedEventArgs> run) => CommandBindings.Add(new CommandBinding(c, (_, e) => run(e), (_, e) => e.CanExecute = e.Parameter != null || Focused != null || SelectedItem != null));

    // 탭 키로 막 들어온 줄은 초점만 있고 아직 선택되지 않았다.
    object? Focused => (Keyboard.FocusedElement as ListBoxItem)?.DataContext;

    void PlayRow(TrackRow? row)
    {
        if (row == null) return;
        var rows = Items.Cast<TrackRow>().ToArray();
        App.Play(rows, Array.IndexOf(rows, row));
        _ = App.OpenClassical(row);
    }

    static TrackRow? Row(object source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase) return null; // 단추를 빨리 두 번 누른 것
            if (d is ListBoxItem i) return i.DataContext as TrackRow;
        }
        return null;
    }
}

/// <summary>앨범 격자. 한 번 누르거나 Enter 를 누르면 앨범을 연다.</summary>
public sealed class AlbumGrid : ListBox
{
    AppModel App => ((MainWindow)Window.GetWindow(this)).Model;

    /// <summary>앨범을 여는 명령. 없으면 앨범 화면으로 간다.</summary>
    public static readonly DependencyProperty OpenProperty = DependencyProperty.Register(nameof(Open), typeof(ICommand), typeof(AlbumGrid));
    public ICommand? Open { get => (ICommand?)GetValue(OpenProperty); set => SetValue(OpenProperty, value); }
    ICommand Opening => Open ?? App.OpenAlbumCommand;

    public AlbumGrid()
    {
        SetResourceReference(StyleProperty, "AlbumGridStyle");
        ContextMenu = new ContextMenu();
        ContextMenuOpening += (_, x) => { SelectedItem ??= (Keyboard.FocusedElement as ListBoxItem)?.DataContext; if (SelectedItem is Album a) FillMenu(ContextMenu, a); else x.Handled = true; };
    }

    void FillMenu(ContextMenu menu, Album a)
    {
        menu.Items.Clear();
        void Add(string text, ICommand c) => menu.Items.Add(new MenuItem { Header = text, Command = c, CommandParameter = a });
        Add("재생", App.PlayAlbumCommand);
        Add("다음에 재생", App.PlayAlbumNextCommand);
        Add("대기열 끝에 추가", App.PlayAlbumLastCommand);
        menu.Items.Add(new Separator());
        Add(App.Favorites.Has(a) ? "즐겨찾기에서 빼기" : "즐겨찾기에 넣기", App.ToggleFavoriteAlbumCommand);
        Add(App.LaterAlbums.Has(a) ? "나중에 듣기에서 빼기" : "나중에 듣기에 담기", App.ToggleLaterCommand);
        menu.Items.Add(PlaylistMenu.Make(this, App, () => App.Paths(a)));
        Add(a.Compilation ? "컴필레이션에서 빼기" : "컴필레이션에 넣기", App.ToggleCompilationCommand);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (ContainerFromElement((DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: { } a }) Opening.Execute(a);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ((Keyboard.FocusedElement as ListBoxItem)?.DataContext ?? SelectedItem) is { } a) { Opening.Execute(a); e.Handled = true; }
        else base.OnKeyDown(e);
    }
}

static class PlaylistMenu
{
    /// <summary>"재생목록에 추가" 아래에 새로 만들기와 있는 재생목록을 늘어놓는다.</summary>
    public static MenuItem Make(DependencyObject owner, AppModel app, Func<Task<string[]>> paths)
    {
        var menu = new MenuItem { Header = "재생목록에 추가" };
        var make = new MenuItem { Header = "새 재생목록…" };
        make.Click += async (_, _) => { if (NameDialog.Ask(owner, "새 재생목록") is { } name) await app.CreatePlaylist(name, await paths()); };
        menu.Items.Add(make);
        if (app.Playlists.Count > 0) menu.Items.Add(new Separator());
        foreach (var p in app.Playlists)
        {
            var item = new MenuItem { Header = new TextBlock { Text = p.Name } }; // 글자를 그대로 넣으면 이름의 밑줄이 사라진다
            item.Click += async (_, _) => await app.AddToPlaylist(p, await paths());
            menu.Items.Add(item);
        }
        return menu;
    }
}
