using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Music.App.Models;
using Music.Core.Radio;

namespace Music.App.Views;

public partial class RadioView : UserControl
{
    public RadioView()
    {
        InitializeComponent();
        // 보이는 동안만 시각을 맞춘다.
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        clock.Tick += (_, _) => Page.UpdateSchedules();
        IsVisibleChanged += (_, _) => { if (IsVisible) { Page.UpdateSchedules(); clock.Start(); } else clock.Stop(); };
    }

    RadioPage Page => (RadioPage)DataContext;

    void Play(object sender, RoutedEventArgs e) => Page.Play(((StationRow)((FrameworkElement)sender).DataContext).Station);

    void Clicked(object sender, MouseButtonEventArgs e)
    {
        // 하트나 재생 단추를 빨리 두 번 누른 것은 빼고, 줄을 두 번 누른 것만
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject d && list.ContainerFromElement(d) is ListBoxItem { DataContext: StationRow s } row && !OnButton(d, row)) Page.Play(s.Station);
    }

    static bool OnButton(DependencyObject? d, DependencyObject row)
    {
        for (; d != null && d != row; d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) if (d is Button) return true;
        return false;
    }

    StationRow? Chosen => (Keyboard.FocusedElement as ListBoxItem)?.DataContext as StationRow ?? list.SelectedItem as StationRow;

    void Typed(object sender, KeyEventArgs e)
    {
        if (Chosen is not { } row) return;
        var s = row.Station;
        if (e.Key == Key.Enter) Page.Play(s);
        else if (e.Key == Key.Right && row is { Open: false, HasSchedule: true } || e.Key == Key.Left && row.Open) row.Toggle();
        else if (e.Key == Key.Delete && s.Id != null) Remove(s);
        else return;
        e.Handled = true;
    }

    void FillMenu(object sender, ContextMenuEventArgs e)
    {
        list.SelectedItem ??= Chosen;
        if (list.SelectedItem is not StationRow row) { e.Handled = true; return; }
        var s = row.Station;
        var menu = list.ContextMenu!;
        menu.Items.Clear();
        void Add(string text, Action act) { var i = new MenuItem { Header = text }; i.Click += (_, _) => act(); menu.Items.Add(i); }
        Add("듣기", () => Page.Play(s));
        if (row.HasSchedule) Add(row.Open ? "편성표 접기" : "하루 편성표", row.Toggle);
        Add(Page.App.RadioFavorites.Has(s.Url) ? "즐겨찾기에서 빼기" : "즐겨찾기에 넣기", () => Page.ToggleFavoriteCommand.Execute(s));
        Add("주소 복사", () => { try { Clipboard.SetText(s.Url); } catch (System.Runtime.InteropServices.COMException x) { Page.App.Notify("복사하지 못했습니다", x); } });
        if (s.Id == null) return;
        menu.Items.Add(new Separator());
        Add("고치기…", () => Edit(s));
        Add("지우기", () => Remove(s));
    }

    void New(object sender, RoutedEventArgs e) => Edit(null);

    async void Edit(Station? s) { if (StationDialog.Ask(this, s) is { } a) await Page.Save(s, a.Name, a.Address); }

    async void Remove(Station s)
    {
        if (MessageBox.Show(Window.GetWindow(this), $"방송 \"{s.Name}\"을(를) 목록에서 지울까요?", "방송 지우기", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK) await Page.Remove(s);
    }
}
