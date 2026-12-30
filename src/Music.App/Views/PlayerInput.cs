using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Music.App.Models;

namespace Music.App.Views;

/// <summary>큰 창과 미니 플레이어가 함께 쓰는 재생 조작</summary>
static class PlayerInput
{
    /// <summary>위치 막대. 끄는 동안에는 두었다가 놓을 때 한 번만 옮긴다.</summary>
    public static void Seek(Slider seek, PlayerModel bar)
    {
        void End()
        {
            if (!bar.Dragging) return;
            bar.Seek(seek.Value);
            bar.Dragging = false;
        }
        seek.PreviewMouseLeftButtonDown += (_, _) => bar.Dragging = true;
        seek.PreviewMouseLeftButtonUp += (_, _) => End();
        seek.LostMouseCapture += (_, _) => { if (Mouse.LeftButton != MouseButtonState.Pressed) End(); };
        seek.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right)) return;
            bar.Seek(seek.Value + (e.Key == Key.Left ? -5 : 5));
            e.Handled = true;
        };
    }

    public static void Wheel(System.Windows.UIElement on, PlayerModel bar) =>
        on.MouseWheel += (_, e) => { if (bar.CanSetVolume) bar.Volume = Math.Clamp(bar.Volume + Math.Sign(e.Delta) * 2, 0, 100); };

    /// <summary>스페이스는 재생과 일시 정지, Ctrl+화살표는 이전 곡과 다음 곡</summary>
    public static void Keys(KeyEventArgs e, PlayerModel bar)
    {
        if (e.Handled || Keyboard.FocusedElement is TextBoxBase) return;
        ICommand? c = e.Key switch
        {
            Key.Left when Keyboard.Modifiers == ModifierKeys.Control => bar.PreviousCommand,
            Key.Right when Keyboard.Modifiers == ModifierKeys.Control => bar.NextCommand,
            Key.Space when Keyboard.Modifiers == ModifierKeys.None && Keyboard.FocusedElement is not (ToggleButton or ComboBox or ComboBoxItem) => bar.ToggleCommand,
            _ => null,
        };
        if (c == null) return;
        if (c.CanExecute(null)) c.Execute(null);
        e.Handled = true;
    }
}
