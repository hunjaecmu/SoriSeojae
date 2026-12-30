using System.Windows;
using Microsoft.Win32;
using Music.App.Models;

namespace Music.App.Views;

public partial class WelcomeView : System.Windows.Controls.UserControl
{
    public WelcomeView() => InitializeComponent();

    void Add(object sender, RoutedEventArgs e) => AddFolder(this, ((WelcomePage)DataContext).App);

    public static async void AddFolder(FrameworkElement owner, AppModel app)
    {
        var dialog = new OpenFolderDialog { Title = "음악 폴더 고르기" };
        if (dialog.ShowDialog(Window.GetWindow(owner)) == true) await app.AddFolder(dialog.FolderName);
    }
}
