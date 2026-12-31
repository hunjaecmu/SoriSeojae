using System.Windows;
using System.Windows.Controls;

namespace Music.App.Views;

/// <summary>앨범 격자 아래에 펼친 앨범을 놓는다. 둘이 들어가지 않게 낮으면 펼친 앨범만 보인다.</summary>
public sealed class ShelfPanel : Panel
{
    const double Row = 250, Both = 460; // 앨범 한 줄, 둘을 함께 놓을 만한 높이

    double Top(double height) => InternalChildren[1].Visibility == Visibility.Collapsed ? height : height < Both ? 0 : Math.Min(Row, height * 0.45);

    protected override Size MeasureOverride(Size available)
    {
        double top = Top(available.Height);
        InternalChildren[0].Measure(new(available.Width, top));
        InternalChildren[1].Measure(new(available.Width, available.Height - top));
        return new(InternalChildren.Cast<UIElement>().Max(c => c.DesiredSize.Width), InternalChildren.Cast<UIElement>().Sum(c => c.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size size)
    {
        double top = Top(size.Height);
        InternalChildren[0].Arrange(new(0, 0, size.Width, top));
        InternalChildren[1].Arrange(new(0, top, size.Width, size.Height - top));
        return size;
    }
}
