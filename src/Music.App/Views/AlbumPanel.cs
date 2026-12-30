using System.Windows;
using System.Windows.Controls;

namespace Music.App.Views;

/// <summary>
/// 앨범이 몇 장뿐인 목록을 앨범 화면과 같은 간격으로 놓는다.
/// 보이는 칸만 그리는 VirtualizingWrapPanel 은 바깥에서 스크롤하는 화면에 넣으면 창 폭을 바꿀 때 칸이 빠진다.
/// </summary>
public sealed class AlbumPanel : Panel
{
    const double Item = 180;
    double row;

    /// <summary>폭에 들어가는 칸 수</summary>
    public static int Fit(double width) => Math.Max(1, (int)((width + 0.5) / Item));

    protected override Size MeasureOverride(Size available)
    {
        row = 0;
        foreach (UIElement c in InternalChildren) { c.Measure(new(Item, double.PositiveInfinity)); row = Math.Max(row, c.DesiredSize.Height); }
        int n = double.IsInfinity(available.Width) ? Math.Max(1, InternalChildren.Count) : Fit(available.Width);
        return new(double.IsInfinity(available.Width) ? Item * n : available.Width, row * ((InternalChildren.Count + n - 1) / n));
    }

    protected override Size ArrangeOverride(Size size)
    {
        int n = Fit(size.Width);
        double step = n == 1 ? Item : (size.Width - Item) / (n - 1);
        for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Arrange(new(step * (i % n), row * (i / n), Item, row));
        return size;
    }
}
