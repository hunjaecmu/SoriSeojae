using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Music.App.Models;

namespace Music.App.Views;

/// <summary>다른 창 위에 떠 있는 작은 재생 창. 닫으면 큰 창으로 돌아간다.</summary>
public partial class MiniWindow : Window
{
    readonly AppModel app;

    public MiniWindow(AppModel app)
    {
        this.app = app;
        DataContext = app.Bar;
        InitializeComponent();
        PlayerInput.Seek(seek, app.Bar);
        PlayerInput.Wheel(this, app.Bar);
        SetTitle();
        app.Bar.PropertyChanged += Changed;
        // 모니터가 바뀌었어도 화면 밖에 뜨지 않게 한다. 처음에는 오른쪽 아래에 둔다.
        var (work, s) = (SystemParameters.WorkArea, app.Settings);
        (double left, double top) = (SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop);
        Left = Math.Clamp(s.MiniLeft ?? work.Right - Width - 20, left, Math.Max(left, left + SystemParameters.VirtualScreenWidth - Width));
        Top = Math.Clamp(s.MiniTop ?? work.Bottom - Height - 20, top, Math.Max(top, top + SystemParameters.VirtualScreenHeight - Height));
    }

    void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(PlayerModel.Title) or nameof(PlayerModel.HasTrack)) SetTitle(); }
    void SetTitle() => Title = app.Bar.HasTrack ? $"{app.Bar.Title} - 소리서재" : "소리서재";

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, 2, 4); // 둥근 모서리와 그림자. 윈도우 10 은 모르는 값이라 그냥 둔다.
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2) Close();
        else if (e.ButtonState == MouseButtonState.Pressed) DragMove(); // 단추와 막대가 아닌 곳을 끌면 옮긴다
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control) { Close(); e.Handled = true; }
        else PlayerInput.Keys(e, app.Bar);
    }

    void Return(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        app.Bar.PropertyChanged -= Changed;
        app.Bar.Dragging = false; // 막대를 끌던 중에 닫혀도 큰 창의 막대가 멈춰 있지 않게 한다
        (app.Settings.MiniLeft, app.Settings.MiniTop) = (Left, Top);
        app.SaveSettingsSoon();
    }
}
