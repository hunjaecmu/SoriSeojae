using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Music.App.Models;

namespace Music.App.Views;

public partial class ClassicalView : UserControl
{
    public ClassicalView()
    {
        InitializeComponent();
        // 화면은 열 때마다 새로 만들어지지만 모델은 하나다. 닫힌 화면이 남지 않게 연결을 끊는다.
        Loaded += (_, _) => { if (page == null && DataContext is ClassicalPage p) { page = p; p.PropertyChanged += Changed; if (p.Target != null) { Reveal(); Aim(); } } };
        Unloaded += (_, _) => { if (page != null) page.PropertyChanged -= Changed; page = null; };
    }

    ClassicalPage? page;

    void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClassicalPage.Notes)) text.ScrollToTop();
        // 곡이 많은 컴필레이션에서도 고른 작품이 바로 보이게 한다.
        if (e.PropertyName == nameof(ClassicalPage.Rows) && !Aim() && page?.Rows.FirstOrDefault(r => r.Marked) is { } first)
            Dispatcher.BeginInvoke(() => { if (page?.Rows.Contains(first) == true) tracks.ScrollIntoView(first); }, System.Windows.Threading.DispatcherPriority.Loaded);
        // 앞의 작곡가를 접으면 줄이 밀리므로 고른 줄을 다시 보이게 한다.
        if (e.PropertyName == nameof(ClassicalPage.Selected) && page?.Selected is { } row && !Hidden(row)) Reveal();
    }

    void Reveal() => Dispatcher.BeginInvoke(() => { if (page?.Selected is { } row && !Hidden(row)) list.ScrollIntoView(row); }, System.Windows.Threading.DispatcherPriority.Loaded);

    /// <summary>다른 화면에서 누른 곡을 골라 보인다. 곡 목록이 아직 그 앨범이 아니면 바뀔 때 다시 한다.</summary>
    bool Aim()
    {
        if (page is not { Target: { } path } p || p.Rows.FirstOrDefault(r => r.Path == path) is not { } row) return false;
        p.Target = null;
        Dispatcher.BeginInvoke(() => { if (page?.Rows.Contains(row) == true) { tracks.SelectedItem = row; tracks.ScrollIntoView(row); } }, System.Windows.Threading.DispatcherPriority.Loaded);
        return true;
    }

    static bool Hidden(object row) => row is ComposerRow { Era.Open: false } or WorkRow { Era.Open: false };

    /// <summary>화살표로 시대 줄에도 갈 수 있게 한다. 시대 줄에서는 왼쪽·오른쪽 화살표로 접고 편다.</summary>
    void Move(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not FrameworkElement { DataContext: ClassicalRow from }) return;
        if (from is EraRow era && e.Key is (Key.Left or Key.Right)) { era.Open = e.Key == Key.Right; e.Handled = true; return; }
        if (e.Key is not (Key.Up or Key.Down)) return;
        int step = e.Key == Key.Down ? 1 : -1, at = list.Items.IndexOf(from) + step;
        while (at >= 0 && at < list.Items.Count && Hidden(list.Items[at])) at += step;
        if (at < 0 || at >= list.Items.Count) { e.Handled = from is EraRow; return; }
        object to = list.Items[at];
        if (from is not EraRow && to is not EraRow) return; // 나머지는 목록이 알아서 한다
        e.Handled = true;
        list.ScrollIntoView(to);
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromItem(to) is not ListBoxItem item) return;
        if (to is EraRow) Button(item)?.Focus();
        else { list.SelectedItem = to; item.Focus(); }
    }

    static ToggleButton? Button(DependencyObject o)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if ((c as ToggleButton ?? Button(c)) is { } b) return b;
        }
        return null;
    }

    void Arrange(object sender, SizeChangedEventArgs e)
    {
        bool side = e.NewSize.Width >= 600;
        right.Width = new GridLength(side ? 1 : 0, GridUnitType.Star);
        bottom.Height = new GridLength(side ? 0 : 1.3, GridUnitType.Star);
        (int column, int row) = side ? (1, 0) : (0, 1);
        Grid.SetColumn(music, column);
        Grid.SetRow(music, row);
        music.Margin = new Thickness(0, side ? 0 : 16, 0, 0);
    }
}

/// <summary>시대 줄은 고를 수 없고, 안의 단추만 누를 수 있다.</summary>
public sealed class ClassicalRowStyle : StyleSelector
{
    public Style? Row { get; set; }
    static readonly Style era = Era();

    static Style Era()
    {
        var s = new Style(typeof(ListBoxItem));
        s.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        var body = new FrameworkElementFactory(typeof(ContentPresenter));
        s.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = body }));
        return s;
    }

    public override Style? SelectStyle(object item, DependencyObject container) => item is EraRow ? era : Row;
}
