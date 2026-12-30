using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Music.App.Models;
using Music.Core.Library;

namespace Music.App.Views;

/// <summary>고른 곡이 어느 작품인지 직접 정하는 창</summary>
public partial class WorkDialog : Window
{
    /// <param name="Work">작품 번호. 빈 글자면 클래식이 아님, null 이면 자동으로 찾기</param>
    public sealed record Answer(string? Work);
    sealed record Item(string Id, string Text, string Key) { public override string ToString() => Text; }

    readonly Item[] all;
    Answer? answer;

    WorkDialog(ClassicalPage page)
    {
        InitializeComponent();
        all = page.AllWorks.Select(w => (Work: w, page.Of(w).Name)).Select(x => new Item(x.Work.Id, $"{x.Name}  ·  {x.Work.Title}", TextTools.Key($"{x.Name} {x.Work.Title} {x.Work.Composer} {string.Join(' ', x.Work.Words)}"))).ToArray();
        list.ItemsSource = all;
    }

    /// <summary>취소하면 null</summary>
    public static Answer? Ask(DependencyObject owner, ClassicalPage page, IReadOnlyCollection<string> paths)
    {
        page.Prepare();
        var d = new WorkDialog(page) { Owner = GetWindow(owner) };
        string first = page.App.Catalog.Track(paths.First())?.Title ?? System.IO.Path.GetFileName(paths.First());
        d.what.Text = paths.Count == 1 ? first : $"{first} 외 {paths.Count - 1:N0}곡";
        d.box.Focus();
        return d.ShowDialog() == true ? d.answer : null;
    }

    void Typed(object sender, RoutedEventArgs e)
    {
        var terms = TextTools.Terms(box.Text);
        var some = all.Where(i => terms.All(t => TextTools.Find(i.Key, t) > 0)).ToArray();
        list.ItemsSource = some;
        if (terms.Length > 0 && some.Length > 0) { list.SelectedIndex = 0; list.ScrollIntoView(some[0]); }
    }

    void Moved(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down) || list.Items.Count == 0) return;
        list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
        list.ScrollIntoView(list.SelectedItem);
        e.Handled = true;
    }

    void Picked(object sender, SelectionChangedEventArgs e) => ok.IsEnabled = list.SelectedItem != null;
    void Clicked(object sender, MouseButtonEventArgs e) { if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is ListBoxItem) Accept(sender, e); }
    void Accept(object sender, RoutedEventArgs e) { if (list.SelectedItem is Item i) Close(new(i.Id)); }
    void Auto(object sender, RoutedEventArgs e) => Close(new((string?)null));
    void None(object sender, RoutedEventArgs e) => Close(new(""));
    void Close(Answer a) { answer = a; DialogResult = true; }
}
