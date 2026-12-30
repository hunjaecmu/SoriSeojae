using System.Windows;
using Music.App.Models;
using Forms = System.Windows.Forms;

namespace Music.App.Views;

/// <summary>알림 영역의 아이콘. 설정에서 켰을 때만 보인다.</summary>
public sealed class Tray : IDisposable
{
    readonly Forms.NotifyIcon icon;
    readonly MainWindow window;

    public Tray(MainWindow window)
    {
        this.window = window;
        var app = window.Model;
        using var s = Application.GetResourceStream(new Uri("/SoriSeojae;component/Music.ico", UriKind.Relative)).Stream;
        icon = new() { Icon = new System.Drawing.Icon(s, Forms.SystemInformation.SmallIconSize), Text = "소리서재" };
        var menu = icon.ContextMenuStrip = new();
        menu.Items.Add("열기", null, (_, _) => window.Appear());
        menu.Items.Add(new Forms.ToolStripSeparator());
        var toggle = menu.Items.Add("재생", null, (_, _) => app.Bar.ToggleCommand.Execute(null));
        var next = menu.Items.Add("다음 곡", null, (_, _) => app.Bar.NextCommand.Execute(null));
        var previous = menu.Items.Add("이전 곡", null, (_, _) => app.Bar.PreviousCommand.Execute(null));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("끝내기", null, (_, _) => { window.Quitting = true; window.Close(); });
        menu.Opening += (_, _) =>
        {
            toggle.Text = app.Bar.IsPlaying ? "일시 정지" : "재생";
            toggle.Enabled = next.Enabled = previous.Enabled = app.Bar.HasTrack;
        };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) window.Appear(); };
        app.Bar.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(PlayerModel.Title) or nameof(PlayerModel.Artist)) ShowTrack(); };
        ShowTrack();
        icon.Visible = app.Settings.KeepInTray;
        app.SettingsPage.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsPage.KeepInTray)) icon.Visible = app.Settings.KeepInTray; };
    }

    void ShowTrack()
    {
        var b = window.Model.Bar;
        string text = !b.HasTrack ? "소리서재" : b.Artist.Length > 0 ? $"{b.Title} - {b.Artist}" : b.Title;
        icon.Text = text.Length > 127 ? text[..126] + "…" : text; // 윈도우가 받는 길이의 한계
    }

    public void Dispose() { icon.Visible = false; icon.Dispose(); }
}
