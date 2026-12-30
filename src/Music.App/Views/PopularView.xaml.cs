using System.Windows.Controls;
using System.Windows.Threading;
using Music.App.Models;

namespace Music.App.Views;

public partial class PopularView : UserControl
{
    public PopularView()
    {
        InitializeComponent();
        // 화면은 열 때마다 새로 만들어지지만 모델은 하나다. 닫힌 화면이 남지 않게 연결을 끊는다.
        Loaded += (_, _) => { if (page == null && DataContext is PopularPage p) { page = p; p.PropertyChanged += Changed; Reveal(); } };
        Unloaded += (_, _) => { if (page != null) page.PropertyChanged -= Changed; page = null; };
    }

    PopularPage? page;

    void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PopularPage.Selected)) return;
        text.ScrollToTop();
        Reveal(); // 앞의 갈래를 접으면 줄이 밀리므로 고른 줄을 다시 보이게 한다
    }

    void Reveal() => Dispatcher.BeginInvoke(() => { if (page?.Selected is { } row && !GuideList.Hidden(row)) list.ScrollIntoView(row); }, DispatcherPriority.Loaded);
}
