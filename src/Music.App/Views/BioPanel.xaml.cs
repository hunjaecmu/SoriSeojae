using System.Windows;
using System.Windows.Controls;

namespace Music.App.Views;

public partial class BioPanel : UserControl
{
    public static readonly DependencyProperty WholeProperty = DependencyProperty.Register(nameof(Whole), typeof(bool), typeof(BioPanel), new(false));

    public BioPanel() => InitializeComponent();

    /// <summary>자리가 넉넉한 화면이라 줄이지 않고 다 보인다.</summary>
    public bool Whole { get => (bool)GetValue(WholeProperty); set => SetValue(WholeProperty, value); }
}
