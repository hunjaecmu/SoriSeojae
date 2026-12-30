using System.Windows.Input;
using Music.App.Models;

namespace Music.App.Views;

public partial class SearchView : System.Windows.Controls.UserControl
{
    public SearchView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ((SearchPage)DataContext).PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SearchPage.Query)) scroll.ScrollToTop(); };
    }

    // 안쪽 목록은 스스로 스크롤하지 않으면서도 휠을 가져가므로 바깥에서 먼저 받는다.
    void Wheel(object sender, MouseWheelEventArgs e) { scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta); e.Handled = true; }
}
