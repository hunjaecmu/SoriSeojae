using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Music.Core.Network;

namespace Music.Core.Playback;

/// <summary>
/// 네트워크 기기(DLNA)로 재생하는 부분. PC 는 곡의 주소를 알려 주고 기기가 파일을 가져가 스스로 재생한다.
/// 대기열과 명령은 PC 로 재생할 때와 같고, 기기에 묻고 시키는 일은 모두 엔진 스레드에서 한다.
/// </summary>
public sealed partial class Player
{
    /// <param name="Url">내줄 때마다 다르다. 기기가 말하는 주소로 어느 곡을 재생하는지 안다.</param>
    sealed record Handed(Cursor Cursor, QueueItem Item, string Url, bool Converted, double Length);

    static readonly TimeSpan Every = TimeSpan.FromMilliseconds(500), Idle = TimeSpan.FromSeconds(3);
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);     // 명령을 받은 기기가 옛 상태를 말하는 동안
    /// <summary>기기가 곡을 가지러 오거나 소리를 내기를 이만큼 기다린다. 이미 가져갔으면 그 세 배까지 기다린다.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(12);

    volatile string? remoteId; // null 이면 이 PC 로 재생한다
    Renderer? device;
    Task<Renderer?>? finding;
    MediaServer? server;
    Handed? onDevice, afterThat;
    double? wantStart;   // 이 위치부터 시작해야 한다. 기기를 찾는 동안이나 단추를 잇달아 누르는 동안 기다린다
    double? seekTo;      // 소리가 나기 시작하면 옮길 위치
    double? wantVolume;
    bool begun, nextTried, nextStale;
    bool again;          // 재생을 한 번 더 시켰다
    double heardAt;      // 기기가 마지막으로 말한 위치
    double deviceVolume;
    bool deviceMuted;
    readonly Stopwatch sinceHeard = new(), sinceStart = new(), sinceCommand = new(), sincePoll = new(), sinceSound = new();

    bool Nothing => remoteId != null ? onDevice == null && wantStart == null : active == null && pending == null;

    /// <summary>곡의 제목 따위를 알려 준다. 엔진 스레드에서 부른다.</summary>
    public Func<string, SongInfo?>? Describe { get; set; }

    /// <summary>네트워크의 재생 기기를 찾는다. 몇 초 걸린다.</summary>
    public async Task<IReadOnlyList<AudioDevice>> RemoteDevices(CancellationToken cancel = default) =>
        (await renderers.Search(cancel).ConfigureAwait(false)).Select(r => new AudioDevice(r.Id, r.Name, false)).ToArray();

    public static bool IsRemote(string? id) => id?.StartsWith(Renderer.Prefix, StringComparison.Ordinal) == true;

    double RemoteAt()
    {
        if (wantStart is { } w) return w;
        if (onDevice == null) return resumeAt;
        if (!begun) return seekTo ?? 0;
        double at = heardAt + (playing ? sinceHeard.Elapsed.TotalSeconds : 0);
        return onDevice.Length > 0 ? Math.Min(at, onDevice.Length) : at;
    }

    void Heard(double at) { heardAt = at; sinceHeard.Restart(); }

    /// <summary>재생할 곳을 이 PC 와 네트워크 기기 사이에서 바꾼다. 듣던 곡은 듣던 자리에서 잇는다.</summary>
    void SwitchRemote(string? id, bool useExclusive)
    {
        if (remoteId == null) Sync();
        bool had = !Nothing, on = playing && !live;
        double at = live ? musicAt : Where();
        StopAll();
        live = false;
        CloseRemote();
        remoteId = IsRemote(id) ? id : null;
        (deviceId, exclusive) = (remoteId != null ? null : id, useExclusive);
        if (remoteId != null) finding = renderers.Find(remoteId);
        if (had && on) { long? id0 = Queue.Current?.Id; StartCurrent(at); startedId = id0; }
        else resumeAt = at;
    }

    void CloseRemote()
    {
        server?.Dispose();
        server = null;
        device = null;
        finding = null;
        wantVolume = null;
    }

    void StopRemote()
    {
        if (onDevice != null && device != null) try { device.Stop(); } catch (InvalidOperationException) { /* 이미 멈췄거나 꺼졌다 */ }
        ForgetRemote();
    }

    void ForgetRemote()
    {
        onDevice = afterThat = null;
        wantStart = seekTo = null;
        begun = nextStale = false;
    }

    /// <summary>멈춘 채 위치를 지킨다. 다시 누르면 그 자리에서 잇는다.</summary>
    void Rest(double at)
    {
        ForgetRemote();
        playing = false;
        resumeAt = at;
    }

    void Lost(Exception e, bool gone)
    {
        Rest(RemoteAt());
        if (gone) CloseRemote();
        DeviceFailed?.Invoke(e);
    }

    void PauseRemote()
    {
        double at = RemoteAt(); // 재생 중일 때의 위치를 먼저 읽는다
        playing = false;
        if (wantStart != null) { Rest(at); return; }
        if (onDevice == null) return;
        sinceCommand.Restart();
        if (begun)
            try { device!.Pause(); Heard(at); return; }
            catch (RefusedException) { /* 멈춤을 모르는 기기. 정지하고 위치를 기억한다 */ }
        StopRemote();
        resumeAt = at;
    }

    void ResumeRemote()
    {
        if (Nothing) { StartCurrent(resumeAt); return; }
        if (playing) return;
        double at = RemoteAt();
        playing = true;
        if (wantStart != null) return;
        sinceCommand.Restart();
        try { device!.Play(); Heard(at); }
        catch (RefusedException) { StartCurrent(at); } // 오래 멈춰 두면 곡을 잊는 기기가 있다
    }

    void SeekRemote(double to)
    {
        if (Nothing) { if (Queue.Current != null) resumeAt = to; return; }
        if (wantStart != null) { wantStart = to; return; }
        if (!begun) { seekTo = to; return; }
        sinceCommand.Restart();
        try { device!.Seek(to); Heard(to); } catch (RefusedException) { /* 옮기지 못하는 기기 */ }
    }

    /// <summary>대기열이 바뀌었다. 미리 알려 준 다음 곡도 맞춘다.</summary>
    void ChangedRemote(long? before)
    {
        if (Nothing) { if (Queue.Current?.Id != before) resumeAt = 0; return; }
        if (Queue.Current is not { } now) { StopAll(); return; }
        if (now.Id != before)
        {
            if (playing) StartCurrent(); else { StopRemote(); startedId = null; resumeAt = 0; }
            return;
        }
        if (onDevice != null) onDevice = onDevice with { Cursor = Queue.CurrentCursor!.Value };
        nextStale = true;
    }

    void TickRemote()
    {
        if (finding is { IsCompleted: true } f)
        {
            finding = null;
            device = f.IsCompletedSuccessfully ? f.Result : null;
            if (device != null)
                try
                {
                    device.Prepare();
                    // 이 PC 의 음량을 기기에 보내지 않는다. 앰프가 갑자기 크게 울릴 수 있다.
                    if (device.HasVolume) (deviceVolume, deviceMuted) = device.Sound();
                }
                catch (RefusedException) { }
                catch (InvalidOperationException e) { Lost(e, true); }
            else if (wantStart != null) Lost(new InvalidOperationException("네트워크에서 기기를 찾지 못함. 기기가 켜져 있는지 확인해 주세요"), true);
        }
        if (commands.Count > 0) return; // 잇달아 누른 단추는 마지막 것만 기기에 시킨다
        if (device == null)
        {
            if (wantStart != null) finding ??= renderers.Find(remoteId!);
            return;
        }
        try
        {
            if (wantStart is { } at) StartRemote(at);
            SendSound();
            if (onDevice != null) PollRemote();
        }
        catch (LostException e) { Lost(e, true); }
        catch (RefusedException e) { Lost(e, false); }
    }

    void SendSound()
    {
        if (!device!.HasVolume) return;
        if (wantVolume is { } v)
        {
            if (sinceSound.IsRunning && sinceSound.ElapsedMilliseconds < 120) return;
            wantVolume = null;
            sinceSound.Restart();
            try { device.SetVolume(v); } catch (RefusedException) { }
        }
        else if (!sinceSound.IsRunning || sinceSound.Elapsed > Idle)
        {
            // 기기의 손잡이나 다른 앱으로 바꾼 음량을 따라간다.
            sinceSound.Restart();
            try { (deviceVolume, deviceMuted) = device.Sound(); } catch (RefusedException) { }
        }
    }

    void SetRemoteVolume(double v) { if (device != null) wantVolume = deviceVolume = v; }

    void SetRemoteMuted(bool on)
    {
        if (device is not { HasVolume: true }) return;
        deviceMuted = on;
        try { device.SetMuted(on); } catch (RefusedException) { }
    }

    SongInfo About(QueueItem item) => Describe?.Invoke(item.Path) ?? new(Path.GetFileNameWithoutExtension(item.Path), null, null, default);

    /// <summary>곡을 내줄 준비를 한다. 파일이 없으면 null</summary>
    Handed? Hand(Cursor c, QueueItem item, out string mime, out SongInfo about)
    {
        string? direct = device!.Takes(item.Path);
        mime = direct ?? device.Wav;
        about = About(item);
        if (!File.Exists(item.Path)) return null;
        if (server == null)
        {
            using var way = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            way.Connect(device.Address, 9); // 보내지는 않는다. 기기로 가는 길의 이 PC 주소만 알아낸다
            server = new MediaServer(((IPEndPoint)way.LocalEndPoint!).Address, device.Address, openPcm);
        }
        return new(c, item, server.Add(item.Path, mime, direct == null), direct == null, about.Duration.TotalSeconds);
    }

    void StartRemote(double at)
    {
        for (int tries = Queue.Items.Count; ; tries--)
        {
            if (Queue.CurrentCursor is not { } c || Queue.At(c) is not { } item) { StopAll(); return; }
            Exception? why;
            var h = Hand(c, item, out string mime, out var about);
            if (h == null) why = new FileNotFoundException();
            else
                try
                {
                    if (onDevice != null || begun) try { device!.Stop(); } catch (RefusedException) { }
                    device!.SetUri(h.Url, mime, about);
                    device.Play();
                    ForgetRemote();
                    onDevice = h;
                    nextTried = again = false;
                    seekTo = at >= 1 ? at : null;
                    foreach (var w in new[] { sinceStart, sinceCommand, sincePoll }) w.Restart();
                    return;
                }
                catch (RefusedException e) { why = e; }
            if (!SkipRemote(item, c, why, tries)) return;
            at = 0;
        }
    }

    /// <summary>재생하지 못한 곡을 알리고 다음 곡으로 간다. 갈 곳이 없으면 멈춘다.</summary>
    bool SkipRemote(QueueItem item, Cursor c, Exception why, int tries)
    {
        Queue.MarkFailed(item);
        TrackFailed?.Invoke(item, why);
        if (tries > 1 && Queue.Next(c, true) is { } n) { Queue.MoveTo(n.Cursor); return true; }
        StopAll();
        return false;
    }

    void PollRemote()
    {
        if (!nextStale && sincePoll.Elapsed < (playing ? Every : Idle)) return;
        var s = device!.Poll();
        sincePoll.Restart();
        bool settling = sinceCommand.Elapsed < Settle;
        var now = onDevice!;

        if (afterThat != null && s.Uri == afterThat.Url) { Arrive(afterThat); now = onDevice!; }
        else if (begun && s.Uri.Length > 0 && s.Uri != now.Url && s.State is "PLAYING" or "TRANSITIONING" && !settling)
        {
            // 대기열에서 뺀 곡을 기기가 이미 받아 두었다가 이은 것이면 대기열대로 다시 시작한다.
            if (server!.Owns(s.Uri)) { NextRemote(); return; }
            Rest(RemoteAt());
            DeviceFailed?.Invoke(new InvalidOperationException("다른 앱이 이 기기를 쓰기 시작함"));
            return;
        }

        if (!begun)
        {
            // 앞 곡의 상태를 아직 말하고 있을 수 있으니 이 곡의 주소인지도 본다.
            if (s.State == "PLAYING" && (s.Uri == now.Url || s.Uri.Length == 0))
            {
                begun = true;
                Heard(s.Seconds);
                if (startedId != now.Item.Id) { startedId = now.Item.Id; TrackStarted?.Invoke(now.Item); }
                if (seekTo is { } to) { seekTo = null; SeekRemote(to); }
            }
            else if (!again && sinceStart.Elapsed > Patience / 3 && s.State is "STOPPED" or "NO_MEDIA_PRESENT" or "")
            {
                // 자고 있던 기기는 첫 명령을 깨어나는 데 쓰고 버린다. 깨어나면 한 번 더 시킨다.
                if (s.State.Length == 0 && sinceStart.Elapsed < Patience * 3) return;
                again = true;
                var about = About(now.Item);
                try
                {
                    device.SetUri(now.Url, now.Converted ? device.Wav : device.Takes(now.Item.Path)!, about);
                    device.Play();
                }
                catch (RefusedException) { } // 그래도 안 되면 아래에서 건너뛴다
                sinceStart.Restart();
            }
            else if (sinceStart.Elapsed > Patience && !server!.Asked(now.Url))
            {
                StopRemote();
                Rest(seekTo ?? 0);
                DeviceFailed?.Invoke(new InvalidOperationException("기기가 이 PC에서 음악을 가져가지 못함. 윈도우 방화벽에서 소리서재를 허용했는지 확인해 주세요"));
                return;
            }
            else if (sinceStart.Elapsed > (s.State is "STOPPED" or "NO_MEDIA_PRESENT" ? Patience : Patience * 3))
            {
                if (SkipRemote(now.Item, now.Cursor, new InvalidDataException("기기가 이 곡을 재생하지 못함"), Queue.Items.Count)) { wantStart = 0; onDevice = null; }
                return;
            }
            else return;
        }
        else if (s.State is "STOPPED" or "NO_MEDIA_PRESENT")
        {
            if (settling) return;
            double at = heardAt + (playing ? sinceHeard.Elapsed.TotalSeconds : 0);
            if (playing && (now.Length <= 0 || at >= now.Length - 3)) NextRemote();
            else Rest(at); // 기기나 다른 앱에서 정지를 눌렀다
            return;
        }
        else if (s.State == "PAUSED_PLAYBACK") { if (!settling && playing) playing = false; if (!settling) Heard(s.Seconds); }
        else if (s.State == "PLAYING" && !settling)
        {
            playing = true;
            if (s.Seconds > 0 || RemoteAt() < 2) Heard(s.Seconds); // 위치를 모르는 기기는 늘 0 이라고 한다
        }

        if (s.Length > 0 && onDevice!.Length <= 0) onDevice = onDevice with { Length = s.Length };
        if (playing) PrepareNext();
    }

    /// <summary>기기가 미리 받은 다음 곡으로 스스로 넘어갔다.</summary>
    void Arrive(Handed h)
    {
        Queue.MoveTo(h.Cursor);
        (onDevice, afterThat, nextTried) = (h, null, false);
        Heard(0);
        startedId = h.Item.Id;
        TrackStarted?.Invoke(h.Item);
    }

    void NextRemote()
    {
        if (Queue.CurrentCursor is { } c && Queue.Next(c, true) is { } n) { Queue.MoveTo(n.Cursor); StartCurrent(); }
        else StopAll();
    }

    void PrepareNext()
    {
        if (nextTried && !nextStale) return;
        (nextTried, nextStale) = (true, false);
        var want = Queue.Next(onDevice!.Cursor, true);
        if (afterThat != null && want?.Item.Id == afterThat.Item.Id) { afterThat = afterThat with { Cursor = want.Value.Cursor }; return; }
        bool had = afterThat != null;
        afterThat = null;
        try
        {
            if (want is { } n && Hand(n.Cursor, n.Item, out string mime, out var about) is { } h) { device!.SetNext(h.Url, mime, about); afterThat = h; }
            else if (had) device!.ClearNext();
        }
        catch (RefusedException) { /* 미리 받지 못하는 기기. 곡이 끝나면 다음 곡을 시킨다 */ }
    }
}
