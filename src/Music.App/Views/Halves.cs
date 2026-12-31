using System.Windows;
using System.Windows.Controls;

namespace Music.App.Views;

/// <summary>두 칸을 넓으면 나란히, 좁으면 위아래로 놓는다.</summary>
public sealed class Halves : Grid
{
    readonly ColumnDefinition right = new();
    readonly RowDefinition bottom = new() { Height = new(0) };

    /// <summary>위아래로 놓을 때 아래 칸의 높이. 위 칸은 1이다.</summary>
    public static readonly DependencyProperty LowerProperty = DependencyProperty.Register(nameof(Lower), typeof(double), typeof(Halves), new(1.3, (d, _) => { var h = (Halves)d; if (h.ActualWidth > 0) h.Place(h.ActualWidth >= 600); }));
    public double Lower { get => (double)GetValue(LowerProperty); set => SetValue(LowerProperty, value); }

    public Halves()
    {
        ColumnDefinitions.Add(new());
        ColumnDefinitions.Add(right);
        RowDefinitions.Add(new());
        RowDefinitions.Add(bottom);
        SizeChanged += (_, e) => Place(e.NewSize.Width >= 600);
    }

    void Place(bool side)
    {
        right.Width = new GridLength(side ? 1 : 0, GridUnitType.Star);
        bottom.Height = new GridLength(side ? 0 : Lower, GridUnitType.Star);
        var second = (FrameworkElement)Children[1];
        SetColumn(second, side ? 1 : 0);
        SetRow(second, side ? 0 : 1);
        second.Margin = new Thickness(0, side ? 0 : 16, 0, 0);
    }
}
