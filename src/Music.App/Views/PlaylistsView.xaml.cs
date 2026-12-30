using System.Windows;
using Music.App.Models;

namespace Music.App.Views;

public partial class PlaylistsView : System.Windows.Controls.UserControl
{
    public PlaylistsView() => InitializeComponent();

    PlaylistsPage Page => (PlaylistsPage)DataContext;

    async void New(object sender, RoutedEventArgs e) { if (NameDialog.Ask(this, "새 재생목록") is { } name) await Page.App.CreatePlaylist(name); }

    async void Rename(object sender, RoutedEventArgs e)
    {
        if (Page.Selected is { } p && NameDialog.Ask(this, "이름 바꾸기", p.Name) is { } name) await Page.App.RenamePlaylist(p, name);
    }

    async void Delete(object sender, RoutedEventArgs e)
    {
        if (Page.Selected is { } p && MessageBox.Show(Window.GetWindow(this), $"재생목록 \"{p.Name}\"을(를) 지울까요? 음악 파일은 지워지지 않습니다.", "재생목록 지우기", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
            await Page.App.DeletePlaylist(p);
    }
}
