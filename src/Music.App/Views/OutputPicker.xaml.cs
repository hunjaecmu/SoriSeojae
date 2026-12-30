using Music.App.Models;

namespace Music.App.Views;

/// <summary>소리 장치와 독점 모드 고르기. 보일 때마다 장치 목록을 새로 읽는다.</summary>
public partial class OutputPicker : System.Windows.Controls.UserControl
{
    public OutputPicker()
    {
        InitializeComponent();
        Loaded += (_, _) => _ = (DataContext as PlayerModel)?.LoadDevices();
    }
}
