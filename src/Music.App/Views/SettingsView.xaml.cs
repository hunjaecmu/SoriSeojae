using System.Windows;
using Music.App.Models;
using Music.Core.Library;

namespace Music.App.Views;

public partial class SettingsView : System.Windows.Controls.UserControl
{
    public SettingsView() => InitializeComponent();

    AppModel App => ((SettingsPage)DataContext).App;

    void Add(object sender, RoutedEventArgs e) => WelcomeView.AddFolder(this, App);

    async void Remove(object sender, RoutedEventArgs e)
    {
        var folder = (MusicFolder)((FrameworkElement)sender).DataContext;
        if (MessageBox.Show(Window.GetWindow(this), $"{folder.Path}\n\n이 폴더의 곡을 라이브러리에서 뺄까요? 음악 파일은 지워지지 않습니다.", "음악 폴더 빼기", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
            await App.RemoveFolder(folder);
    }
}
