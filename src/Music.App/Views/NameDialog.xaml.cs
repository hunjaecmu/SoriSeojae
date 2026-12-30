using System.Windows;

namespace Music.App.Views;

/// <summary>이름 하나를 묻는 작은 창</summary>
public partial class NameDialog : Window
{
    NameDialog() => InitializeComponent();

    /// <summary>취소하면 null</summary>
    public static string? Ask(DependencyObject owner, string title, string name = "")
    {
        var d = new NameDialog { Owner = GetWindow(owner), Title = title };
        d.box.Text = name;
        d.box.SelectAll();
        d.box.Focus();
        return d.ShowDialog() == true ? d.box.Text.Trim() : null;
    }

    void Typed(object sender, RoutedEventArgs e) => ok.IsEnabled = box.Text.Trim().Length > 0;
    void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
