using System.Windows.Controls;
using System.Windows.Threading;

namespace Music.App.Views;

public partial class ShelfView : UserControl
{
    public ShelfView()
    {
        InitializeComponent();
        // 곡을 펼치면 격자가 낮아진다. 누른 앨범이 가려지지 않게 한다.
        albums.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Height < e.PreviousSize.Height && albums.SelectedItem is { } a) Dispatcher.BeginInvoke(() => albums.ScrollIntoView(a), DispatcherPriority.Loaded);
        };
    }
}
