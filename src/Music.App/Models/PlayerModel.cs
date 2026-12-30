using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Music.Core.Library;
using Music.Core.Playback;

namespace Music.App.Models;

public sealed record DeviceChoice(string? Id, string Name)
{
    /// <summary>화면 읽기 프로그램이 목록에서 읽는 말</summary>
    public override string ToString() => Name;
}

/// <summary>아래쪽 재생 바</summary>
public sealed partial class PlayerModel : ObservableObject
{
    readonly AppModel app;
    readonly Player player;
    readonly DispatcherTimer timer;
    bool loading;

    public PlayerModel(AppModel app)
    {
        (this.app, player) = (app, app.Player);
        var s = app.Settings;
        loading = true;
        (Volume, Muted, Exclusive, DsdNative) = (Math.Clamp(s.Volume, 0, 1) * 100, s.Muted, s.Exclusive, s.DsdNative);
        Devices = [new(s.DeviceId, s.DeviceId == null ? DefaultName : s.DeviceName ?? "소리 장치")];
        player.Describe = path => app.Catalog.Track(path) is { } t ? new(t.Title, t.Artist, app.Catalog.Album(t.AlbumId)?.Title, t.Duration) : null;
        Device = Devices[0];
        loading = false;
        player.SetVolume(Volume / 100);
        player.SetMuted(Muted);
        player.SetOutput(s.DeviceId, s.Exclusive);
        player.SetDsdNative(s.DsdNative);
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, (_, _) => Update(), app.Dispatcher);
        Update();
    }

    const string DefaultName = "윈도우 기본 장치";

    [ObservableProperty] public partial bool IsPlaying { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ToggleCommand), nameof(NextCommand), nameof(PreviousCommand))] public partial bool HasTrack { get; set; }
    [ObservableProperty] public partial string? CurrentPath { get; set; }
    [ObservableProperty] public partial long? CurrentId { get; set; }
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Artist { get; set; } = "";
    [ObservableProperty] public partial Album? Album { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(PositionText))] public partial double Position { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DurationText), nameof(SeekMaximum))] public partial double Duration { get; set; }
    public string PositionText => HasTrack ? Text.Time(TimeSpan.FromSeconds(Live ? Listening : Position)) : "";
    public string DurationText => HasTrack && !Live ? Text.Time(TimeSpan.FromSeconds(Duration)) : "";

    /// <summary>라디오를 듣는 중. 길이가 없고 위치를 옮길 수 없다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PositionText), nameof(DurationText), nameof(Glyph))] public partial bool Live { get; set; }
    /// <summary>방송에 잇는 중이거나 늦게 오는 소리를 기다리는 중</summary>
    [ObservableProperty] public partial bool Waiting { get; set; }
    /// <summary>방송을 들은 시간(초)</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PositionText))] public partial double Listening { get; set; }
    /// <summary>표지가 없을 때 보일 그림</summary>
    public string Glyph => Live ? "\uEC05" : "\uE8D6";

    /// <summary>길이를 모를 때 막대의 손잡이가 끝에 가지 않게 한다.</summary>
    public double SeekMaximum => Math.Max(Duration, 1);

    /// <summary>위치 막대를 끄는 동안에는 재생 위치가 막대를 움직이지 않는다.</summary>
    public bool Dragging { get; set; }

    [ObservableProperty] public partial bool Shuffle { get; set; }
    [ObservableProperty] public partial RepeatMode Repeat { get; set; }
    [ObservableProperty] public partial double Volume { get; set; }
    [ObservableProperty] public partial bool Muted { get; set; }

    [ObservableProperty] public partial IReadOnlyList<DeviceChoice> Devices { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Network))] public partial DeviceChoice? Device { get; set; }
    /// <summary>네트워크 기기로 재생한다. 독점 모드와 DSD 설정은 쓰지 않고, 음량은 기기의 것을 조절한다.</summary>
    public bool Network => Player.IsRemote(Device?.Id);
    [ObservableProperty] public partial bool SearchingDevices { get; set; }
    /// <summary>기기의 음량을 아직 모른다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSetVolume), nameof(VolumeOpacity), nameof(VolumeTip))] public partial bool VolumeUnknown { get; set; }
    readonly System.Diagnostics.Stopwatch volumeSet = new();
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DsdNeedsExclusive))] public partial bool Exclusive { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DsdNeedsExclusive))] public partial bool DsdNative { get; set; }
    public bool DsdNeedsExclusive => DsdNative && !Exclusive;
    /// <summary>DSD 원본이 나가는 중. 음량을 바꿀 수 없다.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSetVolume), nameof(VolumeOpacity), nameof(VolumeTip))] public partial bool DsdPlaying { get; set; }
    public bool CanSetVolume => !DsdPlaying && !VolumeUnknown;
    public double VolumeOpacity => !CanSetVolume ? 0.35 : 1;
    public string? VolumeTip => DsdPlaying ? "DSD 원본을 보내는 동안에는 음량을 바꿀 수 없습니다. 앰프에서 조절해 주세요." : VolumeUnknown ? "네트워크 기기에 연결되면 조절할 수 있습니다." : null;
    /// <summary>원본을 골랐지만 장치가 받지 않아 PCM 으로 바꿔 재생하는 중</summary>
    [ObservableProperty] public partial bool DsdFellBack { get; set; }
    [ObservableProperty] public partial string OutputName { get; set; } = "";
    [ObservableProperty] public partial string OutputMode { get; set; } = "";
    /// <summary>독점을 골랐지만 장치가 받지 않아 공유 모드로 재생하는 중</summary>
    [ObservableProperty] public partial bool FellBack { get; set; }

    double listened, heardAt;
    bool recorded;
    const double Enough = 30; // 이만큼 들은 곡만 기록한다

    /// <summary>새 곡이 시작됐다. 한 곡 반복으로 다시 시작할 때도 온다.</summary>
    public void Started()
    {
        (listened, heardAt, recorded) = (0, 0, false);
        Update();
    }

    /// <summary>실제로 흘러간 위치만 더한다. 막대나 화살표 키로 건너뛴 만큼은 듣지 않은 것이다.</summary>
    void Listen(double at)
    {
        double step = at - heardAt;
        heardAt = at;
        if (!IsPlaying || Live || recorded || step is <= 0 or >= 5) return;
        listened += step;
        if (listened < Enough || CurrentPath == null) return;
        recorded = true;
        _ = app.AddHistory(CurrentPath);
    }

    /// <summary>되살린 대기열의 섞기와 반복을 단추에도 보인다.</summary>
    public void Restore(QueueState s) => (Shuffle, Repeat) = (s.Shuffle, Choices.Known(s.Repeat));

    public void Update()
    {
        var s = player.Status;
        IsPlaying = s.State == PlayState.Playing;
        bool again = (Live, Waiting) != (s.Live, s.Waiting);
        (Live, Waiting) = (s.Live, s.Waiting);
        if (again || s.Item?.Id != CurrentId || HasTrack != (s.Item != null)) Show(s.Item);
        Listen(s.Position.TotalSeconds);
        if (Live) (Duration, Position, Listening) = (0, 0, s.Position.TotalSeconds);
        else if (!Dragging)
        {
            double length = s.Duration.TotalSeconds;
            if (length <= 0) length = app.Catalog.Track(CurrentPath)?.Duration.TotalSeconds ?? 0; // 여는 중에는 태그의 길이
            Duration = length;
            Position = Math.Min(s.Position.TotalSeconds, length);
        }
        if (s.Remote is { } r)
        {
            VolumeUnknown = !r.Connected || !r.HasVolume;
            // 막대를 끄는 동안 기기가 늦게 답한 옛 음량으로 되돌아가지 않게 한다.
            if (Network && !VolumeUnknown && !(volumeSet.IsRunning && volumeSet.ElapsedMilliseconds < 1500)) ShowSound(s.Volume * 100, s.Muted);
            (FellBack, DsdPlaying, DsdFellBack) = (false, false, false);
            OutputName = Device?.Name ?? s.Device ?? "네트워크 기기";
            OutputMode = r.Connected ? r.Converted ? "네트워크  ·  WAV로 바꿔 보냄" : "네트워크" : r.Searching ? "기기를 찾는 중…" : "연결 안 됨";
            return;
        }
        VolumeUnknown = false;
        FellBack = Exclusive && s.Device != null && !s.Exclusive;
        OutputName = s.Device ?? (Device?.Id == null ? DefaultName : Device.Name);
        OutputMode = s.Device == null ? Exclusive ? "독점 모드" : "공유 모드" : $"{(s.Exclusive ? "독점" : "공유")}  ·  {(s.Dsd ? $"{Text.Dsd(s.SampleRate * 16)} 원본" : Text.Rate(s.SampleRate))}";
        DsdPlaying = s.Dsd;
        DsdFellBack = DsdNative && s.Exclusive && !s.Dsd && app.Catalog.Track(CurrentPath)?.Codec == "DSD";
    }

    void ShowSound(double volume, bool muted)
    {
        loading = true;
        (Volume, Muted) = (volume, muted);
        loading = false;
    }

    /// <summary>라이브러리를 새로 읽었을 때 곡 정보도 다시 찾는다.</summary>
    public void Refresh() { Show(player.Status.Item); Update(); }

    void Show(QueueItem? item)
    {
        var t = app.Catalog.Track(item?.Path);
        var station = Live ? app.Radio.Everything.FirstOrDefault(x => x.Url == item?.Path) : null;
        (CurrentId, CurrentPath, HasTrack) = (item?.Id, item?.Path, item != null);
        Title = item == null ? "" : Live ? Name(item.Path) : t?.Title ?? Path.GetFileNameWithoutExtension(item.Path);
        Artist = !Live ? t?.Artist ?? "" : Waiting ? "방송에 연결하는 중…" : station == null ? "라디오" : station.Region.Length == 0 ? station.Group : $"{station.Group}  ·  {station.Region}";
        Album = t == null ? null : app.Catalog.Album(t.AlbumId);
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(DurationText));
    }

    /// <summary>방송의 이름. 목록에서 지운 방송이면 주소의 앞부분</summary>
    public string Name(string address) => app.Radio.Everything.FirstOrDefault(x => x.Url == address)?.Name ?? (Uri.TryCreate(address, UriKind.Absolute, out var u) ? u.Host : address);

    [RelayCommand(CanExecute = nameof(HasTrack))] void Toggle() { if (IsPlaying) player.Pause(); else player.Resume(); }
    [RelayCommand(CanExecute = nameof(HasTrack))] void Next() => player.Next();
    [RelayCommand(CanExecute = nameof(HasTrack))] void Previous() => player.Previous();
    [RelayCommand] void ToggleShuffle() => Shuffle = !Shuffle;
    [RelayCommand] void ToggleMute() => Muted = !Muted;
    [RelayCommand] void CycleRepeat() => Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
    [RelayCommand] async Task ToggleFavorite() { if (CurrentPath is { } p && !Live) await app.ToggleFavorite([p]); }
    [RelayCommand] void OpenAlbum() { if (Live) app.OpenCommand.Execute(Section.Radio); else if (Album is { } a) app.OpenAlbumCommand.Execute(a); }

    public void Seek(double seconds)
    {
        if (Live) return;
        Position = Math.Clamp(seconds, 0, Duration);
        player.Seek(TimeSpan.FromSeconds(Position));
    }

    partial void OnShuffleChanged(bool value) => player.SetShuffle(value);
    partial void OnRepeatChanged(RepeatMode value) => player.SetRepeat(value);

    partial void OnVolumeChanged(double value)
    {
        if (loading) return;
        volumeSet.Restart();
        player.SetVolume(value / 100);
        if (!Network) app.Settings.Volume = value / 100; // 기기의 음량은 기기가 기억한다
        if (Muted && value > 0) Muted = false;
        app.SaveSettingsSoon();
    }

    partial void OnMutedChanged(bool value)
    {
        if (loading) return;
        volumeSet.Restart();
        player.SetMuted(value);
        if (!Network) app.Settings.Muted = value;
        app.SaveSettingsSoon();
    }

    partial void OnDeviceChanged(DeviceChoice? value) => ApplyOutput();
    partial void OnExclusiveChanged(bool value) => ApplyOutput();

    partial void OnDsdNativeChanged(bool value)
    {
        if (loading) return;
        player.SetDsdNative(value);
        app.Settings.DsdNative = value;
        app.SaveSettingsSoon();
    }

    void ApplyOutput()
    {
        if (loading || Device == null) return;
        player.SetOutput(Device.Id, Exclusive);
        if (!Network) ShowSound(app.Settings.Volume * 100, app.Settings.Muted);
        (app.Settings.DeviceId, app.Settings.DeviceName, app.Settings.Exclusive) = (Device.Id, Device.Id == null ? null : Device.Name.Replace(" (연결 안 됨)", ""), Exclusive);
        app.SaveSettingsSoon();
        Update();
    }

    /// <summary>장치 목록을 새로 읽는다. 고른 장치가 뽑혀 있어도 목록에 남긴다.</summary>
    public async Task LoadDevices()
    {
        IReadOnlyList<AudioDevice> found;
        try { found = await Task.Run(player.Devices); }
        catch (Exception e) { app.Notify("소리 장치 목록을 읽지 못했습니다", e); return; }
        var list = new List<DeviceChoice> { new(null, DefaultName + (found.FirstOrDefault(d => d.IsDefault) is { } d ? $" ({d.Name})" : "")) };
        list.AddRange(found.Select(d => new DeviceChoice(d.Id, d.Name)));
        // 네트워크를 뒤지는 데는 몇 초 걸린다. 이 PC 의 장치부터 보인다.
        ShowDevices(list, Network ? app.Settings.DeviceName : $"{app.Settings.DeviceName} (연결 안 됨)");
        if (SearchingDevices) return;
        SearchingDevices = true;
        try
        {
            var remote = await player.RemoteDevices();
            list.AddRange(remote.Select(d => new DeviceChoice(d.Id, d.Name)));
            ShowDevices(list, $"{app.Settings.DeviceName} (연결 안 됨)");
        }
        catch (Exception e) { app.Notify("네트워크 기기를 찾지 못했습니다", e); }
        finally { SearchingDevices = false; }
    }

    void ShowDevices(List<DeviceChoice> found, string? missing)
    {
        string? id = Device?.Id;
        var list = found.ToList();
        if (list.All(d => d.Id != id)) list.Add(new(id, missing ?? "소리 장치"));
        loading = true;
        Devices = list;
        Device = list.First(d => d.Id == id);
        loading = false;
    }

    public void Stop() { timer.Stop(); stopped = true; waving?.Cancel(); }
}
