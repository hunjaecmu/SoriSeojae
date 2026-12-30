using System.Windows;
using Music.App.Models;

namespace Music.App.Views;

public partial class QueueView : System.Windows.Controls.UserControl
{
    public QueueView() => InitializeComponent();

    /// <summary>화면에 보이는 순서, 곧 재생되는 순서대로 저장한다.</summary>
    async void Save(object sender, RoutedEventArgs e)
    {
        var page = (QueuePage)DataContext;
        string[] paths = page.Rows.Select(r => r.Path).ToArray(); // 이름을 적는 동안 곡이 바뀌어도 누른 때의 것을 저장한다
        if (NameDialog.Ask(this, "재생목록으로 저장", $"{DateTime.Now:M월 d일} 대기열") is { } name) await page.App.CreatePlaylist(name, paths);
    }
}
