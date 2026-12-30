using System.Windows;
using Music.Core.Radio;

namespace Music.App.Views;

/// <summary>방송의 이름과 주소를 묻는 창</summary>
public partial class StationDialog : Window
{
    public StationDialog(Station? s)
    {
        InitializeComponent();
        Title = s == null ? "방송 주소 넣기" : "방송 고치기";
        (name.Text, address.Text) = (s?.Name ?? "", s?.Url ?? "");
        name.SelectAll();
        name.Focus();
    }

    /// <summary>취소하면 null</summary>
    public static (string Name, string Address)? Ask(DependencyObject owner, Station? s)
    {
        var d = new StationDialog(s) { Owner = GetWindow(owner) };
        return d.ShowDialog() == true ? (d.name.Text.Trim(), Station.Address(d.address.Text)!) : null;
    }

    void Typed(object sender, RoutedEventArgs e) => ok.IsEnabled = name.Text.Trim().Length > 0 && Station.Address(address.Text) != null;
    void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
