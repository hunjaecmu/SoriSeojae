using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Music.App.Models;

namespace Music.App.Views;

public partial class ClassicalView : UserControl
{
    public ClassicalView()
    {
        InitializeComponent();
        // 화면은 열 때마다 새로 만들어지지만 모델은 하나다. 닫힌 화면이 남지 않게 연결을 끊는다.
        Loaded += (_, _) => { if (page == null && DataContext is ClassicalPage p) { page = p; p.PropertyChanged += Changed; if (p.Target != null) { Reveal(); Aim(); } } };
        Unloaded += (_, _) => { if (page != null) page.PropertyChanged -= Changed; page = null; };
    }

    ClassicalPage? page;

    void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClassicalPage.Notes)) text.ScrollToTop();
        // 곡이 많은 컴필레이션에서도 고른 작품이 바로 보이게 한다.
        if (e.PropertyName == nameof(ClassicalPage.Rows) && !Aim() && page?.Rows.FirstOrDefault(r => r.Marked) is { } first)
            Dispatcher.BeginInvoke(() => { if (page?.Rows.Contains(first) == true) tracks.ScrollIntoView(first); }, System.Windows.Threading.DispatcherPriority.Loaded);
        // 앞의 작곡가를 접으면 줄이 밀리므로 고른 줄을 다시 보이게 한다.
        if (e.PropertyName == nameof(ClassicalPage.Selected) && page?.Selected is { } row && !GuideList.Hidden(row)) Reveal();
    }

    void Reveal() => Dispatcher.BeginInvoke(() => { if (page?.Selected is { } row && !GuideList.Hidden(row)) list.ScrollIntoView(row); }, System.Windows.Threading.DispatcherPriority.Loaded);

    /// <summary>다른 화면에서 누른 곡을 골라 보인다. 곡 목록이 아직 그 앨범이 아니면 바뀔 때 다시 한다.</summary>
    bool Aim()
    {
        if (page is not { Target: { } path } p || p.Rows.FirstOrDefault(r => r.Path == path) is not { } row) return false;
        p.Target = null;
        Dispatcher.BeginInvoke(() => { if (page?.Rows.Contains(row) == true) { tracks.SelectedItem = row; tracks.ScrollIntoView(row); } }, System.Windows.Threading.DispatcherPriority.Loaded);
        return true;
    }
}
