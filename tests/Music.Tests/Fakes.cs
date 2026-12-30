using System.Buffers.Binary;
using Music.Core.Playback;

namespace Music.Tests;

/// <summary>소리를 내지 않고 실제보다 빠르게 데이터를 가져가 기록하는 장치.</summary>
sealed class FakeOutputs : IAudioOutputFactory
{
    public readonly List<FakeOutput> Opened = [];
    public bool Missing;
    public bool Dop; // DSD 원본을 받는 장치
    public bool TakesDsd(string? deviceId, int sampleRate) => Dop;
    public FakeOutput? Last { get { lock (Opened) return Opened.LastOrDefault(); } }
    public IReadOnlyList<AudioDevice> Devices() => [new("a", "가짜 A", true), new("b", "가짜 B", false)];

    public IAudioOutput Open(string? deviceId, bool exclusive, int sampleRate, AudioSource source, bool dsd = false)
    {
        if (Missing) throw new InvalidOperationException("장치 없음");
        var o = new FakeOutput(deviceId ?? "a", exclusive, sampleRate, source);
        lock (Opened) Opened.Add(o);
        return o;
    }

    /// <summary>모든 장치로 나간 소리에서 무음을 뺀 왼쪽 채널.</summary>
    public int[] Heard { get { lock (Opened) return Opened.SelectMany(o => o.Left()).Where(v => v != 0).ToArray(); } }
}

sealed class FakeOutput : IAudioOutput
{
    readonly Thread thread;
    readonly List<int> left = [];
    volatile bool quit;

    public FakeOutput(string name, bool exclusive, int rate, AudioSource source)
    {
        (DeviceName, Exclusive, Rate, BufferFrames) = (name, exclusive, rate, rate / 50);
        thread = new Thread(() =>
        {
            var b = new int[rate / 50 * 2];
            while (!quit)
            {
                for (int k = 0; k < 4 && !quit; k++) { source(b); lock (left) for (int i = 0; i < b.Length; i += 2) left.Add(b[i]); }
                Thread.Sleep(5);
            }
        }) { IsBackground = true };
        thread.Start();
    }

    public int Rate { get; }
    public string DeviceName { get; }
    public bool Exclusive { get; }
    public OutputFormat Format => OutputFormat.Int32;
    public int BufferFrames { get; }
    public bool Stopped { get; private set; }
    public Exception? Error { get; private set; }
    public bool Disposed { get; private set; }
    public int[] Left() { lock (left) return [.. left]; }
    public void Unplug() { quit = true; thread.Join(); Error = new IOException("뽑힘"); Stopped = true; }
    public void Dispose() { quit = true; thread.Join(); Disposed = true; }
}

/// <summary>프레임마다 값이 다른 곡. 값만 보면 어느 곡의 몇 번째 프레임인지 알 수 있다.</summary>
sealed class NumberDecoder(int track, int rate, int frames, Action? disposed = null) : Decoder
{
    int at;
    public static int Value(int track, int frame) => (track << 20 | frame + 1) << 4;
    public override int SampleRate => rate;
    public override long Length => frames;
    public override int Read(Span<int> b)
    {
        int n = Math.Min(b.Length / 2, frames - at);
        for (int i = 0; i < n; i++) b[i * 2] = b[i * 2 + 1] = Value(track, at + i);
        at += n;
        return n;
    }
    public override void Seek(long f) => at = (int)Math.Min(f, frames);
    public override void Dispose() => disposed?.Invoke();
}

static class Wav
{
    public static string Write(string path, int rate, int bits, int channels, int frames, Func<int, int, double> f, bool isFloat = false)
    {
        int size = bits / 8;
        var b = new byte[44 + frames * channels * size];
        void Text(int at, string s) { for (int i = 0; i < s.Length; i++) b[at + i] = (byte)s[i]; }
        void I32(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v);
        void I16(int at, int v) => BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(at), (short)v);
        Text(0, "RIFF"); I32(4, b.Length - 8); Text(8, "WAVEfmt "); I32(16, 16); I16(20, isFloat ? 3 : 1); I16(22, channels); I32(24, rate);
        I32(28, rate * channels * size); I16(32, channels * size); I16(34, bits); Text(36, "data"); I32(40, b.Length - 44);
        for (int i = 0, p = 44; i < frames; i++)
            for (int c = 0; c < channels; c++, p += size)
            {
                double v = f(i, c);
                if (isFloat) BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(p), (float)v);
                else if (bits == 8) b[p] = (byte)(128 + v * 127);
                else { int x = (int)Math.Round(v * ((1L << bits - 1) - 1)); for (int k = 0; k < size; k++) b[p + k] = (byte)(x >> 8 * k); }
            }
        File.WriteAllBytes(path, b);
        return path;
    }
}
