using System.Diagnostics;
using System.Security.Cryptography;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// 별도 스레드가 미리 디코딩해 링 버퍼에 채우고, 재생 스레드는 복사만 한다.
// 끝난 뒤에는 0을 돌려주지 않고 무음을 준다(NAudio 3.4.0 독점 모드의 끝 오류 회피). 멈추는 것은 앱이 한다.
sealed class Prefetch : IWaveProvider, IDisposable
{
    readonly byte[] ring; long w, r; volatile bool ended, quit; readonly Thread t; readonly Func<int, WaveStream?> open; readonly long limit;
    readonly IncrementalHash made = IncrementalHash.CreateHash(HashAlgorithmName.MD5), used = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    public readonly ManualResetEventSlim Ready = new(), Drained = new();
    public WaveFormat WaveFormat { get; }
    public int Underruns; public double MaxDecodeMs, MaxReadMs; public long MinFill = long.MaxValue, Total;
    public string Made => Convert.ToHexString(made.GetCurrentHash()); public string Used => Convert.ToHexString(used.GetCurrentHash());

    public Prefetch(Func<int, WaveStream?> open, double seconds, double perTrack)
    {
        this.open = open; var first = open(0)!; WaveFormat = first.WaveFormat;
        int ba = WaveFormat.BlockAlign;
        ring = new byte[(int)(WaveFormat.SampleRate * seconds) * ba]; limit = (long)(WaveFormat.SampleRate * perTrack) * ba;
        t = new Thread(() => Fill(first)) { IsBackground = true }; t.Start();
    }
    void Fill(WaveStream s)
    {
        var buf = new byte[WaveFormat.BlockAlign * 4096]; int i = 0; long n = 0;
        while (!quit)
        {
            long a = Stopwatch.GetTimestamp();
            int k = s.Read(buf.AsSpan(0, (int)Math.Min(buf.Length, limit - n)));
            if (k == 0) { s.Dispose(); if (open(++i) is not { } next) break; s = next; n = 0; }
            MaxDecodeMs = Math.Max(MaxDecodeMs, Stopwatch.GetElapsedTime(a).TotalMilliseconds);
            if (k == 0) continue;
            n += k; made.AppendData(buf, 0, k);
            while (!quit && ring.Length - (Volatile.Read(ref w) - Volatile.Read(ref r)) < k) { Ready.Set(); Thread.Sleep(2); }
            int p = (int)(w % ring.Length), c = Math.Min(k, ring.Length - p);
            buf.AsSpan(0, c).CopyTo(ring.AsSpan(p)); buf.AsSpan(c, k - c).CopyTo(ring);
            Volatile.Write(ref w, w + k);
        }
        ended = true; Ready.Set();
    }
    public int Read(Span<byte> b)
    {
        long a = Stopwatch.GetTimestamp(); bool e = ended; long have = Volatile.Read(ref w) - r;
        if (!e) MinFill = Math.Min(MinFill, have);
        int k = (int)Math.Min(have, b.Length), p = (int)(r % ring.Length), c = Math.Min(k, ring.Length - p);
        ring.AsSpan(p, c).CopyTo(b); ring.AsSpan(0, k - c).CopyTo(b[c..]);
        used.AppendData(b[..k]); Total += k; Volatile.Write(ref r, r + k);
        if (k < b.Length) { if (!e) Underruns++; else if (k == 0) Drained.Set(); }
        b.Clear(); // 시험 중에는 무음
        MaxReadMs = Math.Max(MaxReadMs, Stopwatch.GetElapsedTime(a).TotalMilliseconds);
        return b.Length;
    }
    public void Dispose() { quit = true; t.Join(); }

    public static void Test(string device, string[] files)
    {
        using var en = new MMDeviceEnumerator();
        var dev = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).First(d => d.FriendlyName.Contains(device, StringComparison.OrdinalIgnoreCase));
        for (int f = 0; f + 1 < files.Length; f += 2)
        {
            var pair = files[f..(f + 2)];
            // 앞 곡은 마지막 5초, 뒤 곡은 처음 5초
            WaveStream? Open(int i) { if (i > 1) return null; var m = new MediaFoundationReader(pair[i]); if (i == 0) m.Position = Math.Max(0, m.Length - 5L * m.WaveFormat.AverageBytesPerSecond); return m; }
            using var src = new Prefetch(Open, 3, 8);
            src.Ready.Wait(15000);
            var sw = Stopwatch.StartNew();
            using var pl = new WasapiPlayerBuilder().WithDevice(dev).WithExclusiveMode().WithEventSync().WithLatency(100).WithMmcssThreadPriority("Pro Audio").Build();
            Exception? err = null; pl.PlaybackStopped += (_, e) => err = e.Exception;
            pl.Init(src); double init = sw.Elapsed.TotalMilliseconds;
            sw.Restart(); pl.Play();
            bool done = src.Drained.Wait(30000); double played = sw.Elapsed.TotalSeconds; pl.Stop();
            pl.Dispose();
            double want = src.Total / (double)src.WaveFormat.AverageBytesPerSecond;
            Console.WriteLine($"{src.WaveFormat.SampleRate}/{src.WaveFormat.BitsPerSample} 끝남={done} 오류={err?.Message ?? "없음"} 장치 열기 {init:F0}ms 소리 {want:F2}초 걸림 {played:F2}초 버퍼 바닥 {src.Underruns}회 최소 잔량 {src.MinFill / (double)src.WaveFormat.AverageBytesPerSecond:F2}초 디코딩 최대 {src.MaxDecodeMs:F0}ms 재생 읽기 최대 {src.MaxReadMs:F1}ms 내용 {(src.Made == src.Used ? "일치" : "불일치")}");
        }
    }
}
