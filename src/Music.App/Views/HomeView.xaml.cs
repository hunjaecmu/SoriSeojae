using System.Windows.Input;
using Music.App.Models;

namespace Music.App.Views;

public partial class HomeView : System.Windows.Controls.UserControl
{
    public HomeView()
    {
        InitializeComponent();
        // 앨범 목록은 양쪽으로 8씩 나와 있다.
        body.SizeChanged += (_, e) => { if (e.WidthChanged && DataContext is HomePage p) p.Columns = AlbumPanel.Fit(e.NewSize.Width + 16); };
    }

    // 안쪽 목록은 스스로 스크롤하지 않으면서도 휠을 가져가므로 바깥에서 먼저 받는다.
    void Wheel(object sender, MouseWheelEventArgs e) { scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta); e.Handled = true; }
}
