using System.Windows;
using Music.App.Models;

namespace Music.App.Views;

public partial class HistoryView : System.Windows.Controls.UserControl
{
    public HistoryView() => InitializeComponent();

    async void Clear(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this), "재생 기록을 모두 지울까요? 되돌릴 수 없습니다.", "재생 기록 지우기", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
            await ((HistoryPage)DataContext).App.ClearHistory();
    }
}
