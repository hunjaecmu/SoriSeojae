using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Music.App.Models;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Music.App.Views;

/// <summary>키보드의 미디어 키를 받고, 윈도우의 음량 창과 잠금 화면에 지금 곡을 보인다.</summary>
public sealed class MediaControls : IDisposable
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(5); // 윈도우가 그 사이의 위치는 스스로 센다

    readonly AppModel app;
    readonly PlayerModel bar;
    readonly SystemMediaTransportControls controls;
    bool waiting, closed;
    string? cover;
    double sent;
    DateTime sentAt;

    public MediaControls(Window window, AppModel app)
    {
        (this.app, bar) = (app, app.Bar);
        // 알림 영역에 숨은 채 시작하면 창을 아직 띄우지 않았으므로 손잡이를 먼저 만든다.
        controls = SystemMediaTransportControlsInterop.GetForWindow(new WindowInteropHelper(window).EnsureHandle());
        controls.IsPlayEnabled = controls.IsPauseEnabled = controls.IsStopEnabled = controls.IsNextEnabled = controls.IsPreviousEnabled = true;
        // 단추는 다른 스레드에서 온다.
        controls.ButtonPressed += (_, e) => { var b = e.Button; app.Dispatcher.BeginInvoke(() => Press(b)); };
        controls.PlaybackPositionChangeRequested += (_, e) => { double at = e.RequestedPlaybackPosition.TotalSeconds; app.Dispatcher.BeginInvoke(() => { if (bar.HasTrack) bar.Seek(at); }); };
        bar.PropertyChanged += Changed;
        Show();
    }

    void Press(SystemMediaTransportControlsButton b)
    {
        if (closed || !bar.HasTrack) return;
        switch (b)
        {
            case SystemMediaTransportControlsButton.Play: if (!bar.IsPlaying) bar.ToggleCommand.Execute(null); break;
            case SystemMediaTransportControlsButton.Pause or SystemMediaTransportControlsButton.Stop: if (bar.IsPlaying) bar.ToggleCommand.Execute(null); break;
            case SystemMediaTransportControlsButton.Next: bar.NextCommand.Execute(null); break;
            case SystemMediaTransportControlsButton.Previous: bar.PreviousCommand.Execute(null); break;
        }
    }

    void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerModel.Position))
        {
            // 건너뛰었거나 오래되었을 때만 다시 알린다.
            var since = DateTime.UtcNow - sentAt;
            if (since >= Every || Math.Abs(bar.Position - sent - (bar.IsPlaying ? since.TotalSeconds : 0)) > 1.5) ShowPosition();
        }
        else if (e.PropertyName == nameof(PlayerModel.Duration)) ShowPosition();
        else if (!waiting && e.PropertyName is nameof(PlayerModel.IsPlaying) or nameof(PlayerModel.HasTrack) or nameof(PlayerModel.CurrentId) or nameof(PlayerModel.Title) or nameof(PlayerModel.Artist) or nameof(PlayerModel.Album))
        {
            // 곡이 바뀌면 제목, 아티스트, 앨범이 잇달아 바뀐다. 다 바뀐 뒤에 한 번만 알린다.
            waiting = true;
            app.Dispatcher.BeginInvoke(Show, DispatcherPriority.Normal);
        }
    }

    void Show()
    {
        waiting = false;
        if (closed) return;
        controls.IsEnabled = bar.HasTrack;
        controls.PlaybackStatus = !bar.HasTrack ? MediaPlaybackStatus.Closed : bar.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        var d = controls.DisplayUpdater;
        if (!bar.HasTrack) { cover = null; d.ClearAll(); d.Update(); return; }
        d.Type = MediaPlaybackType.Music;
        (d.MusicProperties.Title, d.MusicProperties.Artist, d.MusicProperties.AlbumTitle) = (bar.Title, bar.Artist, bar.Album?.Title ?? "");
        if (bar.Album?.Cover != cover) { cover = bar.Album?.Cover; d.Thumbnail = null; if (cover != null) ShowCover(cover); }
        d.Update();
        ShowPosition();
    }

    async void ShowCover(string file)
    {
        try
        {
            var f = await StorageFile.GetFileFromPathAsync(Path.Combine(app.Library.CoverFolder, file));
            if (closed || cover != file) return; // 그 사이 곡이 바뀌었다
            controls.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromFile(f);
            controls.DisplayUpdater.Update();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException) { /* 표지 없이 보인다 */ }
    }

    void ShowPosition()
    {
        if (closed || !bar.HasTrack) return;
        (sent, sentAt) = (bar.Position, DateTime.UtcNow);
        var end = TimeSpan.FromSeconds(bar.Duration);
        controls.UpdateTimelineProperties(new() { StartTime = default, MinSeekTime = default, EndTime = end, MaxSeekTime = end, Position = TimeSpan.FromSeconds(Math.Min(bar.Position, bar.Duration)) });
    }

    public void Dispose()
    {
        closed = true;
        bar.PropertyChanged -= Changed;
        controls.DisplayUpdater.ClearAll();
        controls.IsEnabled = false;
    }
}
