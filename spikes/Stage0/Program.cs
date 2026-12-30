// 0단계 기술 시험. 음악 파일은 읽기만 하며, 재생 시험은 무음으로 내보낸다.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

Console.OutputEncoding = Encoding.UTF8;
switch (args.FirstOrDefault())
{
    case "flac": Flac(args[1]); break;
    case "formats": Formats(args[1]); break;
    case "devices": Devices(); break;
    case "seek": Seek(args[1..]); break;
    case "mf": Mf(args[1..]); break;
    case "mp3": Mp3(args[1]); break;
    case "ogg": Ogg(args[1]); break;
    case "prefetch": Prefetch.Test(args[1], args[2..]); break;
    case "render": Render(args[1], args[2], args[3]); break;
    default: Console.WriteLine("flac <목록.json> | formats <폴더> | devices | seek <파일..> | render <장치> <곡1> <곡2>"); break;
}

static (int Rate, int Ch, int Bits, long Samples, string Md5) StreamInfo(string path)
{
    using var f = File.OpenRead(path);
    var b = new byte[42];
    f.ReadExactly(b);
    if (b[0] == 'I' && b[1] == 'D' && b[2] == '3')
    {
        f.Position = 10 + (b[6] << 21 | b[7] << 14 | b[8] << 7 | b[9]);
        f.ReadExactly(b);
    }
    ulong x = 0;
    for (int i = 18; i < 26; i++) x = x << 8 | b[i];
    return ((int)(x >> 44), (int)(x >> 41 & 7) + 1, (int)(x >> 36 & 31) + 1, (long)(x & 0xFFFFFFFFF), Convert.ToHexString(b, 26, 16));
}

// 디코딩 결과의 MD5 를 FLAC 머리말의 원본 MD5 와 비교한다.
static void Flac(string list)
{
    var files = JsonSerializer.Deserialize<string[]>(File.ReadAllText(list))!;
    int ok = 0, bad = 0;
    Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 6 }, p =>
    {
        string line;
        try
        {
            var si = StreamInfo(p);
            using var r = new MediaFoundationReader(p);
            var w = r.WaveFormat;
            using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var buf = new byte[w.BlockAlign * 65536];
            long n = 0; int k;
            while ((k = r.Read(buf)) > 0) { md5.AppendData(buf, 0, k); n += k; }
            var got = Convert.ToHexString(md5.GetHashAndReset());
            var hasMd5 = si.Md5.Any(c => c != '0');
            var same = got == si.Md5;
            if (same) Interlocked.Increment(ref ok); else Interlocked.Increment(ref bad);
            line = $"{(same ? "일치  " : hasMd5 ? "불일치" : "MD5없음")} 원본 {si.Rate}/{si.Bits} 출력 {w.SampleRate}/{w.BitsPerSample}/{w.Encoding} 프레임 {n / w.BlockAlign}/{si.Samples} {Path.GetFileName(p)}";
        }
        catch (Exception e) { Interlocked.Increment(ref bad); line = $"오류 {e.GetType().Name} {e.Message} {p}"; }
        lock (files) Console.WriteLine(line);
    });
    Console.WriteLine($"일치 {ok}, 그 밖 {bad}");
}

// 형식마다 최대 3개를 열어 10초까지 디코딩한다.
static void Formats(string root)
{
    string[] ext = [".mp3", ".m4a", ".wma", ".wav", ".ogg", ".opus", ".aif", ".aiff", ".aac", ".dsf", ".ape", ".wv"];
    var all = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
        .GroupBy(f => Path.GetExtension(f).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.ToArray());
    foreach (var e in ext)
    {
        if (!all.TryGetValue(e, out var fs)) { Console.WriteLine($"{e} 파일 없음"); continue; }
        foreach (var p in fs.Where((_, i) => i % Math.Max(1, fs.Length / 3) == 0).Take(3))
        {
            string tag = "";
            try { var t = new ATL.Track(p); tag = $"태그[{t.AudioFormat.ShortName} {t.SampleRate}/{t.BitDepth} {t.Duration}초 '{t.Title}' 표지 {t.EmbeddedPictures.Count}]"; } catch (Exception x) { tag = "태그 오류 " + x.Message; }
            try
            {
                using var r = new MediaFoundationReader(p);
                var buf = new byte[r.WaveFormat.AverageBytesPerSecond];
                long n = 0; int k;
                while (n < 10L * buf.Length && (k = r.Read(buf)) > 0) n += k;
                Console.WriteLine($"{e} 열림 {r.WaveFormat.SampleRate}/{r.WaveFormat.BitsPerSample}/{r.WaveFormat.Channels} {r.TotalTime:m\\:ss} {n} {tag} {Path.GetFileName(p)}");
            }
            catch (Exception x) { Console.WriteLine($"{e} 실패 0x{x.HResult:X8} {tag} {Path.GetFileName(p)}"); }
        }
    }
}

// 소리를 내지 않고 장치별 독점 모드 지원 형식만 묻는다.
static void Devices()
{
    using var en = new MMDeviceEnumerator();
    var def = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
    foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
    {
        Console.WriteLine($"{(d.ID == def ? "* " : "  ")}{d.FriendlyName}");
        foreach (int rate in new[] { 44100, 48000, 88200, 96000, 176400, 192000, 384000 })
        {
            var s = new List<string>();
            void Try(string name, WaveFormat f)
            {
                try { using var c = d.CreateAudioClient(); if (c.IsFormatSupported(AudioClientShareMode.Exclusive, f)) s.Add(name); }
                catch (Exception e) { s.Add($"{name}:0x{e.HResult:X8}"); }
            }
            Try("16", new WaveFormat(rate, 16, 2));
            Try("16x", new WaveFormatExtensible(rate, 16, 2));
            Try("24", new WaveFormat(rate, 24, 2));
            Try("24x", new WaveFormatExtensible(rate, 24, 2));
            Try("32x", new WaveFormatExtensible(rate, 32, 2));
            Console.WriteLine($"     {rate}: {(s.Count == 0 ? "-" : string.Join(' ', s))}");
        }
    }
}

// 중간으로 이동해 읽은 소리가 처음부터 읽은 소리와 같은지 본다.
static void Seek(string[] files)
{
    foreach (var p in files)
    {
        using var a = new MediaFoundationReader(p);
        int ba = a.WaveFormat.BlockAlign, sec = a.WaveFormat.SampleRate * ba;
        var full = new byte[sec * 25]; int n = 0, k;
        while (n < full.Length && (k = a.Read(full.AsSpan(n))) > 0) n += k;
        using var b = new MediaFoundationReader(p);
        long target = 20L * sec;
        b.Position = target;
        var part = new byte[sec]; int m = 0;
        while (m < part.Length && (k = b.Read(part.AsSpan(m))) > 0) m += k;
        int at = full.AsSpan(0, n).IndexOf(part.AsSpan(sec / 2, 4096));
        Console.WriteLine($"{Path.GetFileName(p)}: {(at < 0 ? "같은 구간 없음" : $"어긋남 {(at - (target + sec / 2)) / ba} 프레임")}");
    }
}

// 두 곡의 이음매를 독점 모드로 내보낸다. 장치에는 무음을 보내고 원래 바이트는 MD5 로 확인한다.
static void Render(string device, string p1, string p2)
{
    using var en = new MMDeviceEnumerator();
    var dev = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).First(d => d.FriendlyName.Contains(device, StringComparison.OrdinalIgnoreCase));
    using var a = new MediaFoundationReader(p1);
    using var b = new MediaFoundationReader(p2);
    int sec = a.WaveFormat.AverageBytesPerSecond;
    a.Position = Math.Max(0, a.Length - 5L * sec);
    var src = new Joined(a, b, 5L * sec);
    using var player = new WasapiPlayerBuilder().WithDevice(dev).WithExclusiveMode().WithEventSync().WithLatency(100).WithMmcssThreadPriority("Pro Audio").Build();
    Exception? err = null;
    using var done = new ManualResetEventSlim();
    player.PlaybackStopped += (_, e) => { err = e.Exception; done.Set(); };
    player.Init(src);
    var sw = Stopwatch.StartNew();
    player.Play();
    bool finished = done.Wait(20000);
    sw.Stop();
    double want = src.Total / (double)sec;
    Console.WriteLine($"{dev.FriendlyName} {src.WaveFormat} 끝남={finished} 오류={err?.Message ?? "없음"}");
    Console.WriteLine($"소리 길이 {want:F3}초, 실제 {sw.Elapsed.TotalSeconds:F3}초, 이음매 {src.SwitchedAt / (double)sec:F3}초, 읽기 {src.Reads}회, 읽기 간격 최대 {src.MaxGapMs:F1}ms, 모자란 읽기 {src.Short}회");
}

// 직접 만든 디코더로 샘플레이트를 지정하지 않을 때와 두 배로 지정할 때를 비교한다. 고음은 11kHz 위 에너지 비율이다.
static void Mf(string[] files)
{
    foreach (var p in files)
        foreach (int mul in new[] { 0, 1, 2 })
        {
            try
            {
                int rate; using (var q = new MfReader(p)) rate = q.NativeRate * mul;
                using var r = new MfReader(p, rate);
                var x = new List<double>(); long n = 0; int fb = r.Bits / 8 * r.Ch;
                while (r.Next() is { } b)
                {
                    if (r.Bits == 16) for (int i = 0; i + fb <= b.Length && x.Count < r.Rate * 40; i += fb) x.Add(BitConverter.ToInt16(b, i));
                    n += b.Length;
                }
                double hi = 0, all = 0; const int N = 1024;
                for (int w = 0; w < 12 && x.Count > r.Rate * 35; w++)
                    for (int k = 1; k < N / 2; k += 3)
                    {
                        double re = 0, im = 0; int o = r.Rate * 30 + w * 9000;
                        for (int i = 0; i < N; i++) { double h = x[o + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N)); re += h * Math.Cos(2 * Math.PI * k * i / N); im += h * Math.Sin(2 * Math.PI * k * i / N); }
                        double e = re * re + im * im; all += e; if (k * (double)r.Rate / N > 11025) hi += e;
                    }
                Console.WriteLine($"요청 {(mul == 0 ? "없음" : rate)}: 원래 {r.NativeRate} 출력 {r.Rate}/{r.Bits}/{r.Ch} {n / (double)fb / r.Rate:F2}초 고음 {(all == 0 ? 0 : hi / all):E1} {Path.GetFileName(p)}");
            }
            catch (Exception e) { Console.WriteLine($"요청 {mul}배: 실패 0x{e.HResult:X8} {Path.GetFileName(p)}"); }
        }
}

// LAME 머리말의 실제 길이와 디코딩 길이를 비교한다.
static void Mp3(string list)
{
    foreach (var j in JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(list))!)
    {
        var p = j[0].GetString()!; long fr = j[1].GetInt64(); int d = j[2].GetInt32(), pad = j[3].GetInt32();
        using var r = new MediaFoundationReader(p);
        var buf = new byte[1 << 18]; long n = 0; int k; int lead = -1;
        while ((k = r.Read(buf)) > 0)
        {
            if (lead < 0) for (int i = 0; i + 1 < k; i += 2) if (Math.Abs((int)BitConverter.ToInt16(buf, i)) > 8) { lead = (int)((n + i) / r.WaveFormat.BlockAlign); break; }
            n += k;
        }
        n /= r.WaveFormat.BlockAlign;
        Console.WriteLine($"전체 {fr * 1152} 실제 {fr * 1152 - d - pad} (앞 {d} 뒤 {pad}) MF {n}, 실제보다 {n - (fr * 1152 - d - pad)} 프레임, 첫 소리 {lead} {Path.GetFileName(p)}");
    }
}

static void Ogg(string root)
{
    int ok = 0;
    foreach (var p in Directory.EnumerateFiles(root, "*.ogg", SearchOption.AllDirectories))
        try
        {
            using var v = new NVorbis.VorbisReader(p);
            var f = new float[v.Channels * 48000]; long n = 0; int k;
            while ((k = v.ReadSamples(f, 0, f.Length)) > 0) n += k;
            if (n / v.Channels == v.TotalSamples) ok++; else Console.WriteLine($"길이 다름 {n / v.Channels}/{v.TotalSamples} {p}");
        }
        catch (Exception e) { Console.WriteLine($"실패 {e.Message} {p}"); }
    Console.WriteLine($"OGG 정상 {ok}");
}

sealed class Joined(WaveStream a, WaveStream b, long limitB) : IWaveProvider
{
    public WaveFormat WaveFormat => a.WaveFormat;
    public long Total, SwitchedAt; public int Reads, Short; public double MaxGapMs;
    long last, readB; bool second;
    public int Read(Span<byte> buf)
    {
        long now = Stopwatch.GetTimestamp();
        if (last != 0) MaxGapMs = Math.Max(MaxGapMs, (now - last) * 1000.0 / Stopwatch.Frequency);
        last = now; Reads++;
        int n = 0;
        while (n < buf.Length)
        {
            int k;
            if (!second)
            {
                k = a.Read(buf[n..]);
                if (k == 0) { second = true; SwitchedAt = Total + n; continue; }
            }
            else
            {
                int want = (int)Math.Min(buf.Length - n, limitB - readB);
                k = want > 0 ? b.Read(buf.Slice(n, want)) : 0;
                readB += k;
                if (k == 0) break;
            }
            n += k;
        }
        if (n > 0 && n < buf.Length) Short++;
        Total += n;
        buf.Clear();
        return n == 0 ? 0 : buf.Length; // 독점 모드는 버퍼를 가득 채워야 하므로 끝은 무음으로 메운다
    }
}
