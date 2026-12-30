using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Music.App.Models;

namespace Music.App.Views;

/// <summary>누르면 첫 글자들이 펼쳐지고, 글자를 고르면 목록이 그 글자로 건너뛴다.</summary>
public sealed class JumpButton : Button
{
    public static readonly DependencyProperty ListProperty = DependencyProperty.Register(nameof(List), typeof(ListBox), typeof(JumpButton));
    /// <summary>건너뛸 목록</summary>
    public ListBox? List { get => (ListBox?)GetValue(ListProperty); set => SetValue(ListProperty, value); }

    readonly WrapPanel letters = new() { Width = 294 };
    readonly Popup popup;

    public JumpButton()
    {
        SetResourceReference(StyleProperty, "Bare");
        SetResourceReference(BackgroundProperty, "ControlFillColorDefaultBrush");
        (Content, FontSize, Padding, ToolTip) = ("가나다", 12, new(10, 7, 10, 7), "첫 글자로 건너뛰기");
        AutomationProperties.SetName(this, "첫 글자로 건너뛰기");
        var card = new Border { BorderThickness = new(1), CornerRadius = new(8), Padding = new(10), Child = letters };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorQuarternaryBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorFlyoutBrush");
        popup = new() { PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, VerticalOffset = 4, Child = card };
        KeyboardNavigation.SetDirectionalNavigation(letters, KeyboardNavigationMode.Contained);
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { popup.IsOpen = false; Focus(); e.Handled = true; } };
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (List is not { } list || DataContext is not IIndexed page) return;
        letters.Children.Clear();
        foreach (var (letter, item) in page.Letters())
        {
            var b = new Button { Content = letter, MinWidth = 42, Height = 36, FontSize = 14, Padding = new(6, 0, 6, 0) };
            b.SetResourceReference(StyleProperty, "Bare");
            b.Click += (_, _) => { popup.IsOpen = false; Jump(list, item); };
            letters.Children.Add(b);
        }
        if (letters.Children.Count == 0) return;
        popup.IsOpen = true;
        Dispatcher.BeginInvoke(() => { if (popup.IsOpen) letters.Children[0].Focus(); }, DispatcherPriority.Loaded);
    }

    /// <summary>그 줄을 화면 맨 위로 올리고 초점을 준다.</summary>
    static void Jump(ListBox list, object item)
    {
        list.ScrollIntoView(item);
        list.UpdateLayout();
        // 보이는 줄만 그리는 목록은 옮긴 뒤에야 정확한 자리를 안다.
        for (int i = 0; i < 3 && list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row && Scroller(list) is { } s; i++)
        {
            double off = row.TransformToAncestor(s).Transform(new()).Y;
            if (Math.Abs(off) < 1) break;
            s.ScrollToVerticalOffset(s.VerticalOffset + off);
            list.UpdateLayout();
        }
        (list.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
    }

    static ScrollViewer? Scroller(DependencyObject o)
    {
        if (o is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) if (Scroller(VisualTreeHelper.GetChild(o, i)) is { } x) return x;
        return null;
    }
}
