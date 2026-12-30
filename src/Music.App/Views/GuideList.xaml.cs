using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Music.App.Models;

namespace Music.App.Views;

public partial class GuideList : ListBox
{
    public GuideList() => InitializeComponent();

    /// <summary>줄의 모양을 정한다. ItemContainerStyleSelector 는 돌려 쓰는 줄의 모양을 바꾸지 않을 때가 있어, 작품이나 가수가 누를 수 없는 줄이 된다.</summary>
    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        ((ListBoxItem)element).Style = (Style)Resources[item is EraRow ? "Era" : "Row"];
    }

    public static bool Hidden(object row) => row is GuideRow { Under.Open: false };

    /// <summary>화살표로 시대 줄에도 갈 수 있게 한다. 시대 줄에서는 왼쪽·오른쪽 화살표로 접고 편다.</summary>
    void Move(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not FrameworkElement { DataContext: GuideRow from }) return;
        if (from is EraRow era && e.Key is (Key.Left or Key.Right)) { era.Open = e.Key == Key.Right; e.Handled = true; return; }
        if (e.Key is not (Key.Up or Key.Down)) return;
        int step = e.Key == Key.Down ? 1 : -1, at = Items.IndexOf(from) + step;
        while (at >= 0 && at < Items.Count && Hidden(Items[at])) at += step;
        if (at < 0 || at >= Items.Count) { e.Handled = from is EraRow; return; }
        object to = Items[at];
        if (from is not EraRow && to is not EraRow) return; // 나머지는 목록이 알아서 한다
        e.Handled = true;
        ScrollIntoView(to);
        UpdateLayout();
        if (ItemContainerGenerator.ContainerFromItem(to) is not ListBoxItem item) return;
        if (to is EraRow) Button(item)?.Focus();
        else { SelectedItem = to; item.Focus(); }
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
}
