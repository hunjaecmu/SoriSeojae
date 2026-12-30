using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Music.Core.Playback;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>32bit 왼쪽 정렬 2채널로 버퍼를 가득 채우는 함수.</summary>
public delegate void AudioSource(Span<int> buffer);

public interface IAudioOutput : IDisposable
{
    string DeviceName { get; }
    bool Exclusive { get; }
    OutputFormat Format { get; }
    int BufferFrames { get; }

    /// <summary>장치가 뽑히는 등 스스로 멈췄다.</summary>
    bool Stopped { get; }
    Exception? Error { get; }
}

public interface IAudioOutputFactory
{
    IReadOnlyList<AudioDevice> Devices();

    /// <param name="deviceId">null 이면 윈도우 기본 장치</param>
    /// <param name="dsd">DSD 원본(DoP). 값이 그대로 나가야 하므로 독점 모드의 24bit 이상으로만 연다.</param>
    IAudioOutput Open(string? deviceId, bool exclusive, int sampleRate, AudioSource source, bool dsd = false);

    /// <summary>
    /// DSD 원본을 실을 수 있는 독점 모드 형식을 장치가 받는지. 받은 것을 DSD 로 알아듣는지는 윈도우가 알려 주지 않는다.
    /// </summary>
    bool TakesDsd(string? deviceId, int sampleRate);
}

public sealed class WasapiOutputFactory : IAudioOutputFactory
{
    public IReadOnlyList<AudioDevice> Devices()
    {
        using var all = new MMDeviceEnumerator();
        string? main = all.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) ? all.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID : null;
        return all.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Select(d => new AudioDevice(d.ID, d.FriendlyName, d.ID == main)).ToArray();
    }

    public IAudioOutput Open(string? deviceId, bool exclusive, int sampleRate, AudioSource source, bool dsd = false)
    {
        using var all = new MMDeviceEnumerator();
        var device = Find(all, deviceId);
        if ((exclusive || dsd) && Pick(device, sampleRate, dsd) is { } pick)
            return new WasapiOutput(device, true, pick.Format, pick.Wave, source);
        if (dsd) throw new InvalidOperationException("이 소리 장치로 DSD 원본을 보낼 수 없습니다.");
        return new WasapiOutput(device, false, OutputFormat.Float32, WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2), source);
    }

    static MMDevice Find(MMDeviceEnumerator all, string? id)
    {
        var device = id == null ? all.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : all.GetDevice(id);
        return device.State == DeviceState.Active ? device : throw new InvalidOperationException("소리 장치가 연결되어 있지 않습니다.");
    }

    public bool TakesDsd(string? deviceId, int sampleRate)
    {
        try
        {
            using var all = new MMDeviceEnumerator();
            return Pick(Find(all, deviceId), sampleRate, true) != null;
        }
        catch (Exception) { return false; } // 장치가 없으면 재생할 때 알린다
    }

    /// <summary>16bit 곡도 24bit 로 보낸다. 값은 그대로이고 음량을 줄일 때 손실이 적다.</summary>
    static (OutputFormat Format, WaveFormat Wave)? Pick(MMDevice device, int rate, bool dsd = false)
    {
        (OutputFormat, WaveFormat)[] tries =
        [
            (OutputFormat.Int24, new WaveFormat(rate, 24, 2)), (OutputFormat.Int24, new WaveFormatExtensible(rate, 24, 2)),
            (OutputFormat.Int32, new WaveFormatExtensible(rate, 32, 2)), (OutputFormat.Int32, new WaveFormat(rate, 32, 2)),
            (OutputFormat.Int16, new WaveFormat(rate, 16, 2)), (OutputFormat.Int16, new WaveFormatExtensible(rate, 16, 2)),
        ];
        using var client = device.CreateAudioClient();
        foreach (var t in tries)
            if (!(dsd && t.Item1 == OutputFormat.Int16) && client.IsFormatSupported(AudioClientShareMode.Exclusive, t.Item2)) return t;
        return null;
    }
}

sealed class WasapiOutput : IAudioOutput, IWaveProvider
{
    const int LatencyMs = 60;
    readonly WasapiPlayer player;
    readonly AudioSource source;
    int[] temp = [];
    volatile bool stopped;
    volatile Exception? error;

    public WasapiOutput(MMDevice device, bool exclusive, OutputFormat format, WaveFormat wave, AudioSource source)
    {
        (DeviceName, Exclusive, Format, WaveFormat, this.source) = (device.FriendlyName, exclusive, format, wave, source);
        BufferFrames = wave.SampleRate * LatencyMs / 1000;
        var builder = new WasapiPlayerBuilder().WithDevice(device).WithEventSync().WithLatency(LatencyMs).WithMmcssThreadPriority("Pro Audio");
        player = (exclusive ? builder.WithExclusiveMode() : builder.WithSharedMode()).Build();
        try
        {
            player.PlaybackStopped += (_, e) => { error = e.Exception; stopped = true; };
            player.Init(this);
            player.Play();
        }
        catch { player.Dispose(); throw; }
    }

    public WaveFormat WaveFormat { get; }
    public string DeviceName { get; }
    public bool Exclusive { get; }
    public OutputFormat Format { get; }
    public int BufferFrames { get; }
    public bool Stopped => stopped;
    public Exception? Error => error;

    // 항상 가득 채운다. 0 을 돌려주면 NAudio 3.4.0 이 독점 모드에서 버퍼 오류를 낸다.
    public int Read(Span<byte> buffer)
    {
        int count = buffer.Length / Format.BytesPerSample();
        if (temp.Length < count) temp = new int[count];
        var span = temp.AsSpan(0, count);
        source(span);
        Samples.Write(span, Format, buffer);
        return buffer.Length;
    }

    public void Dispose() => player.Dispose();
}
