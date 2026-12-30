using System.Collections.Concurrent;
using Music.Core.Network;

namespace Music.Core.Playback;

public enum PlayState { Stopped, Playing, Paused }

public sealed record PlayerStatus(PlayState State, QueueItem? Item, TimeSpan Position, TimeSpan Duration, int SampleRate,
    string? Device, bool Exclusive, OutputFormat? Format, double Volume, bool Muted, bool Dsd = false, bool Live = false, bool Waiting = false,
    RemoteInfo? Remote = null);

/// <summary>네트워크 기기로 재생할 때의 모습. 이때 음량은 기기의 것이다.</summary>
/// <param name="Connected">기기를 찾았다. 아니면 음량을 모른다.</param>
/// <param name="Converted">기기가 모르는 형식이라 WAV 로 바꿔 보내는 중</param>
public sealed record RemoteInfo(bool Connected, bool Searching, bool Converted, bool HasVolume);

/// <summary>
/// 재생 엔진. 모든 명령은 전용 스레드 하나가 순서대로 처리하므로 어느 스레드에서 불러도 되고 기다리지 않는다.
/// 이벤트는 엔진 스레드에서 오므로 화면은 자기 스레드로 옮겨 받아야 한다.
/// </summary>
public sealed partial class Player : IDisposable
{
    readonly BlockingCollection<Action> commands = [];
    readonly ConcurrentQueue<(QueueItem Item, Exception Error)> failures = new();
    readonly IAudioOutputFactory outputs;
    readonly Func<string, Decoder> open, openPcm;
    readonly Renderers renderers;
    readonly Mixer mixer = new();
    readonly Thread thread;

    Pipeline? active;    // 소리가 나가는 것
    Pipeline? pending;   // 사용자가 고른 곡이나 위치를 준비하는 것
    Pipeline? following; // 샘플레이트가 다른 다음 곡
    long? startedId; // 이미 시작을 알린 곡. 위치만 옮겼을 때 다시 알리지 않는다
    IAudioOutput? output;
    (int Rate, bool Dsd) outputKind;
    bool playing, muted;
    volatile bool exclusive = true, dsdNative; // 디코딩 스레드도 읽는다
    volatile string? deviceId;
    double volume = 1;
    readonly PlayQueue radio = new(lastId: 1L << 40) { Repeat = RepeatMode.One }; // 끊겨도 같은 방송을 다시 연다
    volatile bool live; // 라디오를 듣는 중. 음악 대기열은 그대로 두고 돌아올 자리를 musicAt 에 적어 둔다
    double musicAt;
    double resumeAt; // 아직 열지 않은 지금 곡을 이어 들을 위치
    volatile PlayerStatus status = new(PlayState.Stopped, null, default, default, 0, null, false, null, 1, false);

    public Player(IAudioOutputFactory? outputs = null, Func<string, Decoder>? open = null, PlayQueue? queue = null, Renderers? renderers = null)
    {
        this.renderers = renderers ?? new();
        this.outputs = outputs ?? new WasapiOutputFactory();
        openPcm = open ?? Decoder.Open;
        this.open = path => OpenDsd(path) ?? openPcm(path);
        Queue = queue ?? new PlayQueue();
        thread = new Thread(Run) { IsBackground = true, Name = "재생 엔진" };
        thread.Start();
    }

    /// <summary>읽기 전용으로만 쓴다. 바꿀 때는 이 클래스의 메서드를 부른다.</summary>
    public PlayQueue Queue { get; }
    PlayQueue Now => live ? radio : Queue;
    public PlayerStatus Status => status;
    public int Underruns => mixer.Underruns;
    public IReadOnlyList<AudioDevice> Devices() => outputs.Devices();

    /// <summary>새 곡의 소리가 나가기 시작했다.</summary>
    public event Action<QueueItem>? TrackStarted;
    public event Action<QueueItem, Exception>? TrackFailed;
    /// <summary>장치를 열지 못했거나 재생 중 사라졌다. 위치를 지킨 채 일시 정지된다.</summary>
    public event Action<Exception>? DeviceFailed;
    public event Action? QueueChanged;

    // ── 명령 ─────────────────────────────────────────────

    public void Play(IEnumerable<string> paths, int start = 0)
    {
        var list = paths.ToArray();
        Do(() => { live = false; Queue.Set(list, start); QueueChanged?.Invoke(); StartCurrent(); });
    }

    public void PlayNow(IEnumerable<string> paths)
    {
        var list = paths.ToArray();
        Do(() =>
        {
            Sync();
            if (Queue.AddNext(list) is not { } item) return;
            live = false;
            QueueChanged?.Invoke();
            Queue.MoveTo(Queue.Find(item.Id)!.Value);
            StartCurrent();
        });
    }

    public void AddNext(IEnumerable<string> paths) { var list = paths.ToArray(); Change(q => q.AddNext(list)); }
    public void AddLast(IEnumerable<string> paths) { var list = paths.ToArray(); Change(q => q.AddLast(list)); }
    public void Remove(long id) => Change(q => q.Remove(id));
    public void Move(long id, int to) => Change(q => q.Move(id, to));
    public void ClearQueue() => Change(q => q.Clear());
    public void SetShuffle(bool on) => Change(q => q.Shuffle = on);
    public void SetRepeat(RepeatMode mode) => Change(q => q.Repeat = mode);

    /// <summary>대기열의 곡으로 간다. 라디오를 듣다가 듣던 곡으로 돌아오면 멈춘 자리에서 잇는다.</summary>
    public void JumpTo(long id) => Do(() =>
    {
        if (Queue.Find(id) is not { } c) return;
        double at = live && Queue.Current?.Id == id ? musicAt : 0;
        live = false;
        Queue.MoveTo(c);
        StartCurrent(at);
    });

    /// <summary>방송을 듣는다. 다음과 이전은 이 목록 안에서 옮긴다. 음악 대기열은 건드리지 않는다.</summary>
    public void PlayRadio(IEnumerable<string> addresses, int start = 0)
    {
        var list = addresses.ToArray();
        Do(() =>
        {
            if (remoteId != null) return; // 방송은 네트워크 기기로 보내지 않는다
            Sync();
            if (!live) Volatile.Write(ref musicAt, Where());
            live = true;
            radio.Set(list, start);
            StartCurrent();
        });
    }

    /// <summary>지난번 대기열을 되살린다. 파일은 재생을 누를 때 연다. NAS 가 꺼져 있어도 곡을 잃지 않는다.</summary>
    public void Restore(QueueState state) => Do(() =>
    {
        StopAll();
        live = false;
        Queue.Restore(state);
        resumeAt = Math.Max(0, state.Seconds);
        QueueChanged?.Invoke();
    });

    public QueueState Save() { var s = status; return s.Live ? Queue.Save(Queue.Current?.Id, Volatile.Read(ref musicAt)) : Queue.Save(s.Item?.Id, s.Position.TotalSeconds); }

    public void Resume() => Do(() =>
    {
        if (remoteId != null) { ResumeRemote(); return; }
        if (active == null && pending == null) { StartCurrent(resumeAt); return; }
        playing = true;
        if (pending == null) StartOutput();
    });

    public void Pause() => Do(() => { if (remoteId != null) { PauseRemote(); return; } playing = false; mixer.Paused = true; });
    public void Stop() => Do(StopAll);

    public void Next() => Do(() =>
    {
        Sync();
        if (Now.CurrentCursor is not { } c) return;
        if (Now.Next(c, false) is { } n) { Now.MoveTo(n.Cursor); StartCurrent(); }
        else StopAll();
    });

    public void Previous() => Do(() =>
    {
        Sync();
        if ((pending != null || live || Position().Seconds <= 3) && Now.Previous() is { } c) Now.MoveTo(c);
        StartCurrent();
    });

    public void Seek(TimeSpan to) => Do(() =>
    {
        if (live) return;
        if (remoteId != null) { SeekRemote(Math.Max(0, to.TotalSeconds)); return; }
        Sync();
        if (active == null && pending == null) { if (Queue.Current != null) resumeAt = Math.Max(0, to.TotalSeconds); return; }
        Prepare(Math.Max(0, to.TotalSeconds));
    });

    /// <param name="value">0~1. 귀에 고르게 들리도록 세제곱해 적용한다.</param>
    public void SetVolume(double value) => Do(() => { if (remoteId != null) { SetRemoteVolume(Math.Clamp(value, 0, 1)); return; } volume = Math.Clamp(value, 0, 1); ApplyVolume(); });
    public void SetMuted(bool on) => Do(() => { if (remoteId != null) { SetRemoteMuted(on); return; } muted = on; ApplyVolume(); });

    /// <param name="id">null 이면 윈도우 기본 장치. 네트워크 기기는 <see cref="RemoteDevices"/> 가 준 것</param>
    public void SetOutput(string? id, bool useExclusive) => Do(() =>
    {
        string? before = remoteId ?? deviceId;
        if (id == before && useExclusive == exclusive) return;
        if (id != before && (remoteId != null || IsRemote(id)))
        {
            SwitchRemote(id, useExclusive);
            return;
        }
        if (remoteId != null) { exclusive = useExclusive; return; }
        (deviceId, exclusive) = (id, useExclusive);
        // DSD 를 원본으로 보낼지는 장치에 따라 다르다. 파일을 여는 것부터 다시 한다.
        double at = Where();
        bool again = dsdNative && (active != null || pending != null);
        CloseOutput();
        if (again) Prepare(at);
        else if (playing && active != null) StartOutput();
    });

    /// <summary>DSD 를 PCM 으로 바꾸지 않고 원본 그대로(DoP) 보낸다. 독점 모드이고 장치가 받을 때만 그렇게 하고, 아니면 PCM 으로 바꾼다.</summary>
    public void SetDsdNative(bool on) => Do(() =>
    {
        if (dsdNative == on) return;
        double at = Where();
        dsdNative = on;
        if (active != null || pending != null) Prepare(at);
    });

    double Where() => remoteId != null ? RemoteAt() : pending?.StartSeconds ?? Position().Seconds;

    DopDecoder? OpenDsd(string path)
    {
        if (!dsdNative || !exclusive || Path.GetExtension(path).ToLowerInvariant() is not (".dsf" or ".dff") || DsdFile.TryOpen(path) is not { } f) return null;
        if (DopDecoder.Fits(f) && outputs.TakesDsd(deviceId, f.Rate / 16)) return new DopDecoder(f);
        f.Dispose();
        return null;
    }

    void Do(Action a) { try { commands.Add(a); } catch (InvalidOperationException) { /* 이미 닫힘 */ } }

    void Change(Action<PlayQueue> change) => Do(() =>
    {
        Sync();
        long? before = Queue.Current?.Id;
        change(Queue);
        QueueChanged?.Invoke();
        if (remoteId != null) { ChangedRemote(before); return; }
        if (live) { if (Queue.Current?.Id != before) Volatile.Write(ref musicAt, 0); return; }
        if (active == null && pending == null) { if (Queue.Current?.Id != before) resumeAt = 0; return; }
        if (Queue.Current is not { } now) { StopAll(); return; }
        if (now.Id != before) { if (playing) StartCurrent(); else { startedId = null; Prepare(0); } return; }
        if (pending != null) { Prepare(pending.StartSeconds); return; }

        following?.Dispose();
        following = null;
        while (active!.Current is { } c)
        {
            // 그 사이 다음 곡으로 넘어갔으면 대기열도 그 곡으로 맞춘 뒤 다시 한다.
            if (Queue.Find(c.Segment.Item.Id) is not { } cursor) { StartCurrent(); return; }
            Queue.MoveTo(cursor);
            if (active.Rollback(c.Segment.Item.Id, cursor)) break;
        }
    });

    // ── 엔진 스레드 ──────────────────────────────────────

    void Run()
    {
        while (!commands.IsCompleted)
        {
            try
            {
                if (commands.TryTake(out var a, 20)) { a(); UpdateStatus(); } // 이벤트를 받은 쪽이 옛 상태를 보지 않게 먼저 갱신한다
                Tick();
            }
            catch (Exception e)
            {
                if (remoteId != null) Rest(RemoteAt());
                playing = false;
                mixer.Paused = true;
                CloseOutput();
                DeviceFailed?.Invoke(e);
            }
            UpdateStatus();
        }
        StopAll();
        CloseRemote();
    }

    void StartCurrent(double seconds = 0)
    {
        if (Now.Current is not { } item) { StopAll(); return; }
        Now.ClearFailed(item);
        playing = true;
        startedId = null;
        resumeAt = 0;
        if (remoteId != null) wantStart = seconds; else Prepare(seconds);
    }

    void Prepare(double seconds)
    {
        resumeAt = 0;
        pending?.Dispose();
        following?.Dispose();
        following = null;
        pending = Now.CurrentCursor is { } c && Now.At(c) is { } item ? NewPipeline(c, item, seconds, null) : null;
    }

    Pipeline NewPipeline(Cursor c, QueueItem item, double seconds, Decoder? decoder) =>
        new(Now, open, (i, e) => failures.Enqueue((i, e)), c, item, seconds, decoder);

    void Tick()
    {
        while (failures.TryDequeue(out var f)) TrackFailed?.Invoke(f.Item, f.Error);
        if (remoteId != null) { TickRemote(); return; }

        if (output is { Stopped: true } dead)
        {
            playing = false;
            mixer.Paused = true;
            CloseOutput();
            DeviceFailed?.Invoke(dead.Error ?? new InvalidOperationException("소리 장치가 멈췄습니다."));
        }

        if (pending is { Ready: true } p)
        {
            pending = null;
            Activate(p);
        }
        else if (pending == null && active != null)
        {
            Sync();
            if (following == null && active.TakeHandOver() is { } h) following = NewPipeline(h.Cursor, h.Item, 0, h.Decoder);
            if (active.Finished && (output == null || Drained))
            {
                if (following == null) StopAll();
                else if (following.Ready && playing) { var f = following; following = null; Activate(f); }
            }
        }

        // 방송은 멈춰 둘 수 없다. 받기를 그만두고, 다시 누르면 그때의 방송을 새로 연다.
        if (live && !playing && (active != null || pending != null) && (active == null || output == null || Drained)) StopAll();

        // 일시 정지하면 장치를 놓아 다른 프로그램이 쓸 수 있게 한다.
        if (!playing && output != null && Drained) CloseOutput();
    }

    bool Drained => mixer.SilentFrames > (output?.BufferFrames ?? 0) * 3L;

    void Activate(Pipeline p)
    {
        active?.Dispose();
        active = p;
        if (p.SampleRate == 0) { StopAll(); return; } // 열린 곡이 하나도 없다
        if (output != null && outputKind == (p.SampleRate, p.Dsd)) mixer.Set(p, true, !playing);
        else
        {
            CloseOutput();
            mixer.Set(p, false, !playing);
        }
        if (playing) StartOutput();
        Sync();
    }

    void StartOutput()
    {
        if (active == null) return;
        mixer.Paused = false;
        if (output != null) return;
        var (rate, dsd) = outputKind = (active.SampleRate, active.Dsd);
        // 여는 사이에 윈도우 기본 장치가 바뀌었을 수 있다. 새 장치가 원본을 받지 못하면 PCM 으로 다시 연다.
        if (dsd && !outputs.TakesDsd(deviceId, rate)) { Prepare(Where()); return; }
        try { output = outputs.Open(deviceId, exclusive, rate, dsd ? b => mixer.ReadDsd(b, rate) : b => mixer.Read(b, rate), dsd); }
        catch (Exception e)
        {
            playing = false;
            mixer.Paused = true;
            DeviceFailed?.Invoke(e);
        }
    }

    void CloseOutput() { output?.Dispose(); output = null; }

    void StopAll()
    {
        StopRemote();
        playing = false;
        pending?.Dispose(); active?.Dispose(); following?.Dispose();
        pending = active = following = null;
        startedId = null;
        resumeAt = 0;
        CloseOutput();
        mixer.Set(null, false, true);
    }

    /// <summary>소리가 다음 곡으로 넘어갔으면 대기열의 현재 곡도 옮긴다.</summary>
    void Sync()
    {
        if (pending != null || active == null) return;
        foreach (var s in active.TakeEntered())
        {
            Now.MoveTo(s.Cursor);
            bool sameTrackMoved = s.Start == 0 && s.Item.Id == startedId;
            startedId = s.Item.Id;
            if (!sameTrackMoved) TrackStarted?.Invoke(s.Item);
        }
    }

    void ApplyVolume() => mixer.Volume = muted ? 0 : volume * volume * volume;

    (double Seconds, double Length) Position()
    {
        if (remoteId != null) return (RemoteAt(), onDevice?.Length ?? 0);
        if (active?.Current is not { } c) return (resumeAt, 0);
        double rate = active.SampleRate, late = output?.BufferFrames ?? 0; // 읽은 소리는 버퍼만큼 늦게 들린다
        return (Math.Max(c.Segment.StartFrame, c.Frame - late) / rate, c.Segment.Length / rate);
    }

    void UpdateStatus()
    {
        if (remoteId != null)
        {
            var (now, whole) = Position();
            status = new(Nothing ? PlayState.Stopped : playing ? PlayState.Playing : PlayState.Paused, Queue.Current, TimeSpan.FromSeconds(now), TimeSpan.FromSeconds(whole), 0,
                device?.Name, false, null, deviceVolume, deviceMuted, Remote: new(device != null, finding != null, onDevice?.Converted ?? false, device?.HasVolume ?? false));
            return;
        }
        var (at, length) = pending != null ? (pending.StartSeconds, pending.Current is { } c ? c.Segment.Length / (double)pending.SampleRate : 0) : Position();
        var state = active == null && pending == null ? PlayState.Stopped : playing ? PlayState.Playing : PlayState.Paused;
        status = new(state, Now.Current, TimeSpan.FromSeconds(at), TimeSpan.FromSeconds(length), active?.SampleRate ?? 0,
            output?.DeviceName, output?.Exclusive ?? false, output?.Format, volume, muted, active?.Dsd ?? false, live, live && playing && (pending != null || active is { Starving: true }));
    }

    public void Dispose()
    {
        commands.CompleteAdding();
        if (Thread.CurrentThread != thread) thread.Join();
    }
}
