using System.Windows;
using Music.App.Models;

namespace Music.App.Views;

public partial class FoldersView : System.Windows.Controls.UserControl
{
    public FoldersView() => InitializeComponent();

    // 목록을 새로 읽는 사이에는 잠깐 아무것도 고르지 않은 상태가 되는데, 그것은 사용자가 고른 것이 아니다.
    void Chosen(object sender, RoutedPropertyChangedEventArgs<object> e) { if (e.NewValue is FolderNode n) ((FoldersPage)DataContext).Selected = n; }
}
