using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using Music.Core;
using Music.Core.Playback;
using Music.Core.Radio;
using NAudio.MediaFoundation;
using NAudio.Wave;
using Decoder = Music.Core.Playback.Decoder;
using Lib = Music.Core.Library.Library;

namespace Music.Tests;

/// <summary>인터넷에 나가지 않고 이 PC 안에 만든 가짜 방송국으로 시험한다.</summary>
public sealed class RadioTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("music-radio-").FullName;
    readonly HttpListener server = new();
    readonly string home;
    readonly ConcurrentDictionary<string, Func<(int Code, string Type, byte[] Body)>> pages = new();
    readonly ConcurrentQueue<string> asked = new();

    public RadioTests()
    {
        for (int port = 20000 + Random.Shared.Next(20000); ; port++)
        {
            home = $"http://localhost:{port}/";
            server.Prefixes.Clear();
            server.Prefixes.Add(home);
            try { server.Start(); break; } catch (HttpListenerException) { }
        }
        new Thread(() =>
        {
            while (server.IsListening)
            {
                HttpListenerContext c;
                try { c = server.GetContext(); } catch (Exception) { return; }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        string path = c.Request.Url!.AbsolutePath[1..];
                        asked.Enqueue(path);
                        var (code, type, body) = pages.TryGetValue(path, out var f) ? f() : (404, "text/plain", []);
                        bool half = code < 0; // 반만 보내고 멎으라는 표시
                        c.Response.StatusCode = code = Math.Abs(code);
                        if (code is >= 300 and < 400) c.Response.RedirectLocation = Encoding.UTF8.GetString(body);
                        else { c.Response.ContentType = type; c.Response.ContentLength64 = body.Length; if (half) { c.Response.OutputStream.Write(body, 0, body.Length / 2); c.Response.OutputStream.Flush(); Thread.Sleep(12000); } c.Response.OutputStream.Write(body); }
                        c.Response.Close();
                    }
                    catch (Exception) { /* 듣는 쪽이 먼저 끊었다 */ }
                });
            }
        }) { IsBackground = true }.Start();
    }

    public void Dispose() { server.Close(); Directory.Delete(dir, true); }

    void Page(string path, string text, string type = "application/vnd.apple.mpegurl") => pages[path] = () => (200, type, Encoding.UTF8.GetBytes(text));
    void Data(string path, byte[] data, string type = "video/mp2t") => pages[path] = () => (200, type, data);

    const double Step = 0.03;

    /// <summary>끊김을 알아볼 수 있는 고른 소리를 AAC 로 만들어 프레임(ADTS)으로 나눈다.</summary>
    byte[][] Aac(double seconds, double volume = 0.5)
    {
        string wav = Wav.Write(Path.Combine(dir, "a.wav"), 44100, 16, 2, (int)(44100 * seconds), (i, _) => Math.Sin(i * Step) * volume), aac = Path.Combine(dir, "a.aac");
        using (var r = new WaveFileReader(wav)) MediaFoundationEncoder.EncodeToAac(r, aac, 128000);
        var all = File.ReadAllBytes(aac);
        var frames = new List<byte[]>();
        for (int at = 0; at + 7 < all.Length;) { int n = (all[at + 3] & 3) << 11 | all[at + 4] << 3 | all[at + 5] >> 5; frames.Add(all[at..(at + n)]); at += n; }
        return [.. frames];
    }

    static byte[] Raw(IEnumerable<byte[]> frames) => frames.SelectMany(f => f).ToArray();

    static byte[] Transport(IEnumerable<byte[]> frames)
    {
        var o = new List<byte>();
        void Packet(int id, bool start, ReadOnlySpan<byte> data)
        {
            int pad = 184 - data.Length;
            o.AddRange([0x47, (byte)((start ? 0x40 : 0) | id >> 8), (byte)id, (byte)(pad > 0 ? 0x30 : 0x10)]);
            if (pad > 0) { o.Add((byte)(pad - 1)); if (pad > 1) { o.Add(0); o.AddRange(Enumerable.Repeat((byte)0xFF, pad - 2)); } }
            o.AddRange(data);
        }
        void Table(int id, byte[] section) => Packet(id, true, [0, .. section, .. Enumerable.Repeat((byte)0xFF, 183 - section.Length)]);
        Table(0, [0, 0xB0, 13, 0, 1, 0xC1, 0, 0, 0, 1, 0xE1, 0x00, 1, 2, 3, 4]);
        Table(0x100, [2, 0xB0, 23, 0, 1, 0xC1, 0, 0, 0xE1, 1, 0xF0, 0, 0x1B, 0xE1, 1, 0xF0, 0, 0x0F, 0xE1, 2, 0xF0, 0, 1, 2, 3, 4]); // 화면과 소리
        foreach (var group in frames.Chunk(5))
        {
            Packet(0x101, true, new byte[100]); // 화면은 버려야 한다
            byte[] pes = [0, 0, 1, 0xC0, 0, 0, 0x80, 0x80, 5, 0x21, 0, 1, 0, 1, .. Raw(group)];
            for (int i = 0; i < pes.Length; i += 184) Packet(0x102, i == 0, pes.AsSpan(i, Math.Min(184, pes.Length - i)));
        }
        return [.. o];
    }

    static byte[] Box(string name, params IEnumerable<byte>[] inside)
    {
        var body = inside.SelectMany(x => x).ToArray();
        return [.. Int(body.Length + 8), .. Encoding.ASCII.GetBytes(name), .. body];
    }
    static byte[] Int(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    static byte[] Mp4Head() => [.. Box("ftyp", "iso5"u8.ToArray(), new byte[4]), .. Box("moov", Box("mvhd", new byte[100]),
        Box("trak", Box("tkhd", new byte[12], Int(7), new byte[64]), Box("mdia", Box("minf", Box("stbl", Box("stsd", new byte[4], Int(1),
            Box("mp4a", new byte[28], Box("esds", new byte[4], [3, 0x80, 0x80, 0x80, 25, 0, 1, 0, 4, 0x80, 0x80, 0x80, 17, 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 5, 0x80, 0x80, 0x80, 2, 0x12, 0x10]))))))),
        Box("mvex", Box("trex", new byte[4], Int(7), Int(1), Int(1024), Int(0), Int(0))))];

    static byte[] Mp4(byte[][] frames)
    {
        var raw = frames.Select(f => f[7..]).ToArray();
        byte[] Head(int offset) => Box("moof", Box("mfhd", new byte[8]), Box("traf", Box("tfhd", Int(0x20000), Int(7)), Box("trun", Int(0x201), Int(raw.Length), Int(offset), raw.SelectMany(r => Int(r.Length)))));
        return [.. Box("styp", new byte[8]), .. Head(Head(0).Length + 8), .. Box("mdat", raw.SelectMany(r => r))];
    }

    static int[] Read(Decoder d, int frames)
    {
        var all = new int[frames * 2];
        var sw = Stopwatch.StartNew();
        for (int at = 0; at < all.Length;)
        {
            int n = d.Read(all.AsSpan(at, Math.Min(8192, all.Length - at)));
            Assert.True(n > 0, "소리가 끝남");
            Assert.True(sw.Elapsed.TotalSeconds < 25, "너무 오래 걸림");
            at += n * 2;
        }
        return all;
    }

    /// <summary>고른 소리가 이음매에서도 튀지 않는지 본다. 사인파는 앞뒤 두 값의 합이 가운데 값에 비례한다.</summary>
    static void Smooth(int[] sound, int from = 4096)
    {
        double k = 2 * Math.Cos(Step), top = 0, worst = 0;
        for (int i = from; i < sound.Length / 2 - 1; i++)
        {
            double a = sound[i * 2 - 2] / 2147483648.0, b = sound[i * 2] / 2147483648.0, c = sound[i * 2 + 2] / 2147483648.0;
            top = Math.Max(top, Math.Abs(b));
            worst = Math.Max(worst, Math.Abs(a + c - k * b));
        }
        Assert.InRange(top, 0.45, 0.56);
        Assert.True(worst < 0.01, $"튀는 곳이 있음: {worst:0.0000}");
    }

    [Theory]
    [InlineData("ts")] [InlineData("aac")] [InlineData("mp4")]
    public void 조각으로_오는_방송을_이음매_없이_잇는다(string kind)
    {
        var parts = Aac(9).Chunk(43).Where(p => p.Length == 43).ToArray(); // 한 조각이 약 1초
        for (int i = 0; i < parts.Length; i++) Data($"live/{i}.seg", kind switch { "ts" => Transport(parts[i]), "aac" => [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 3, 0xFF, 0xF1, 0x50, .. Raw(parts[i])], _ => Mp4(parts[i]) });
        Data("live/head.mp4", Mp4Head());
        int asks = 0;
        Page("master.m3u8", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=64000,CODECS=\"mp4a.40.2,avc1\"\nlive/list.m3u8\n");
        pages["live/list.m3u8"] = () =>
        {
            int first = Math.Min(asks++, parts.Length - 3); // 물어볼 때마다 한 조각씩 나아간다
            string list = $"#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-MEDIA-SEQUENCE:{first}\n{(kind == "mp4" ? "#EXT-X-MAP:URI=\"head.mp4\"\n" : "")}" + string.Concat(Enumerable.Range(first, 3).Select(i => $"#EXTINF:0.998,\n{i}.seg\n"));
            return (200, "application/x-mpegurl", Encoding.UTF8.GetBytes(list));
        };
        using var d = Decoder.Open(home + "master.m3u8");
        Assert.True(d.Live);
        Assert.Equal((44100, 0L), (d.SampleRate, d.Length));
        Smooth(Read(d, 44100 * 7));
    }

    [Fact]
    public void 낮은_샘플레이트의_방송은_처음부터_두_배로_연다()
    {
        // 소리가 없는 프레임은 샘플레이트를 바꿔 적어도 그대로 풀린다. HE-AAC 라는 표시가 아직 오지 않은 방송과 같다.
        var frames = Aac(4, 0);
        foreach (var f in frames) f[2] = (byte)(f[2] & 0b11000011 | 7 << 2);
        Data("a.aac", Raw(frames));
        Page("a.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\na.aac\n");
        using var d = Decoder.Open(home + "a.m3u8");
        Assert.Equal(44100, d.SampleRate);
        Read(d, 100000);
    }

    [Fact]
    public void 다른_주소를_적은_파일과_옮겨_간_주소를_따라간다()
    {
        Data("sound", Raw(Aac(3)), "audio/aac");
        Page("a.pls", $"[playlist]\nNumberOfEntries=1\nFile1={home}b.m3u\nTitle1=방송\n", "audio/x-scpls");
        Page("b.m3u", $"#EXTM3U\n#EXTINF:-1,방송\n{home}moved\n", "audio/x-mpegurl");
        pages["moved"] = () => (302, "", Encoding.UTF8.GetBytes(home + "sound"));
        using var d = Decoder.Open(home + "a.pls");
        Assert.True(d.Live);
        Smooth(Read(d, 80000));
    }

    [Fact]
    public void 끊기면_다시_잇고_돌아오지_않으면_알린다()
    {
        Data("sound", Raw(Aac(2)), "audio/aac");
        using var d = new RadioDecoder(home + "sound", TimeSpan.FromSeconds(1.2));
        Read(d, 44100 * 5); // 2초짜리가 끝날 때마다 다시 잇는다
        pages.Clear();
        var b = new int[8192];
        var e = Assert.Throws<HttpRequestException>(() => { while (d.Read(b) > 0) { } });
        Assert.Equal("방송 주소가 없어졌거나 바뀌었음", Errors.Text(e));
    }

    [Fact]
    public void 답이_멎은_요청은_곧_다시_묻는다()
    {
        byte[] sound = Raw(Aac(4));
        int lists = 0, parts = 0;
        using var over = new ManualResetEventSlim();
        pages["a.m3u8"] = () => { if (Interlocked.Increment(ref lists) == 1) over.Wait(TimeSpan.FromSeconds(20)); return (200, "application/x-mpegurl", Encoding.UTF8.GetBytes("#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\n0.aac\n")); };
        pages["0.aac"] = () => (Interlocked.Increment(ref parts) == 1 ? -200 : 200, "audio/aac", sound); // 처음에는 반만 보내고 멎는다
        var sw = Stopwatch.StartNew();
        using var d = Decoder.Open(home + "a.m3u8");
        Smooth(Read(d, 100000));
        Assert.InRange(sw.Elapsed.TotalSeconds, 5, 11);
        over.Set();
    }

    [Fact]
    public void 멈추면_기다리던_읽기가_곧_끝난다()
    {
        var frames = Aac(2);
        Data("0.aac", Raw(frames));
        Page("a.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:2,\n0.aac\n"); // 새 조각이 더는 올라오지 않는다
        using var d = Decoder.Open(home + "a.m3u8");
        var b = new int[8192];
        var reading = new Thread(() => { while (d.Read(b) > 0) { } }) { IsBackground = true };
        reading.Start();
        Assert.False(reading.Join(700));
        d.Cancel();
        Assert.True(reading.Join(2000));
    }

    [Fact]
    public void 들을_수_없는_주소는_까닭을_알린다()
    {
        Page("site", "<!DOCTYPE html><html></html>", "text/html");
        Page("empty.m3u", "#EXTM3U\n# 아무것도 없음\n");
        Page("locked.m3u8", "#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"k\"\n#EXTINF:2,\n0.ts\n");
        pages["busy"] = () => (503, "text/plain", []);
        string Why(string path) => Errors.Text(Assert.ThrowsAny<Exception>(() => Decoder.Open(home + path)));
        Assert.Equal("방송 주소가 아니라 웹 페이지입니다", Why("site"));
        Assert.Equal("방송 주소가 들어 있지 않은 파일입니다", Why("empty.m3u"));
        Assert.Equal("암호가 걸린 방송은 들을 수 없습니다", Why("locked.m3u8"));
        Assert.Equal("방송국 서버가 거절함 (503)", Why("busy"));
        Assert.Equal("방송 주소가 없어졌거나 바뀌었음", Why("none"));
    }

    [Theory]
    [InlineData(" http://a.kr/live ", "http://a.kr/live")] [InlineData("a.kr:8000/live", "http://a.kr:8000/live")] [InlineData("HTTPS://a.kr/방송", "https://a.kr/%EB%B0%A9%EC%86%A1")]
    [InlineData("", null)] [InlineData("ftp://a.kr/x", null)] [InlineData("C:\\음악\\a.mp3", null)] [InlineData("http://", null)] [InlineData("http://a.kr/a b", null)]
    public void 적은_주소를_다듬는다(string text, string? address) => Assert.Equal(address, Station.Address(text));

    [Fact]
    public void 방송_목록에는_확인한_주소만_있다()
    {
        Assert.Equal(22, Station.Known.Count);
        Assert.Equal(22, Station.Known.Select(s => s.Url).Distinct().Count());
        Assert.All(Station.Known, s => { Assert.Equal(s.Url, Station.Address(s.Url)); Assert.True(s.Name.Length > 0 && s.Group.Length > 0 && s.Id == null); });
    }

    [Fact]
    public void 직접_넣은_방송과_즐겨찾기를_저장한다()
    {
        using (var lib = new Lib(dir))
        {
            lib.AddStation("하나", "http://a/1");
            lib.AddStation("둘", "http://a/2");
            lib.AddStation("또 하나", "http://a/1"); // 같은 주소는 한 번만
            lib.SetRadioFavorite("http://a/1", true);
            lib.SetRadioFavorite("http://b/0", true);
            Assert.Equal(["둘", "하나"], lib.Stations().Select(s => s.Name));
            lib.EditStation(lib.Stations()[1].Id!.Value, "하나!", "http://a/11");
            lib.RemoveStation(lib.Stations()[0].Id!.Value);
        }
        using (var lib = new Lib(dir))
        {
            Assert.Equal(("하나!", "http://a/11"), (lib.Stations().Single().Name, lib.Stations().Single().Url));
            Assert.Equal(["http://b/0", "http://a/11"], lib.RadioFavorites()); // 주소를 고치면 하트도 따라간다
            lib.RemoveStation(lib.Stations()[0].Id!.Value);
            Assert.Equal(["http://b/0"], lib.RadioFavorites());
        }
    }

    // ── 재생 엔진 ────────────────────────────────────────

    /// <summary>끝없이 나오는 가짜 방송. 실제처럼 일정한 빠르기로 온다.</summary>
    sealed class FakeRadio(int value, Func<bool> open, Action closed) : Decoder
    {
        volatile bool stop;
        public override int SampleRate => 8000;
        public override long Length => 0;
        public override bool Live => true;
        public override int Read(Span<int> b)
        {
            while (!open() && !stop) Thread.Sleep(2);
            if (stop) return 0;
            b.Fill(value);
            return b.Length / 2;
        }
        public override void Seek(long f) { }
        public override void Cancel() => stop = true;
        public override void Dispose() => closed();
    }

    static void Until(Func<bool> f, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(f))] string text = "")
    {
        var sw = Stopwatch.StartNew();
        while (!f()) { Assert.True(sw.Elapsed.TotalSeconds < 10, "시간 초과: " + text); Thread.Sleep(3); }
    }

    [Fact]
    public void 라디오를_들어도_음악_대기열과_듣던_자리가_그대로다()
    {
        var outs = new FakeOutputs();
        int radios = 0;
        bool flowing = true;
        var failed = new ConcurrentQueue<string>();
        using var player = new Player(outs, p => p switch
        {
            "1" or "2" => new NumberDecoder(p[0] - '0', 8000, 8000 * 600),
            "http://x" => throw new InvalidDataException(),
            _ => Interlocked.Increment(ref radios) > 0 ? new FakeRadio(p[^1] << 8, () => flowing, () => Interlocked.Decrement(ref radios)) : null!,
        });
        player.TrackFailed += (i, _) => failed.Enqueue(i.Path);
        player.Play(["1", "2"], 1);
        player.Seek(TimeSpan.FromSeconds(200));
        Until(() => player.Status is { State: PlayState.Playing } s && s.Position.TotalSeconds > 201);

        player.PlayRadio(["http://a", "http://b", "http://x"]);
        Until(() => player.Status is { Live: true, Waiting: false } s && s.Position.TotalSeconds > 1);
        Assert.Equal(("http://a", 0), (player.Status.Item!.Path, (int)player.Status.Duration.TotalSeconds));
        Assert.Equal(["1", "2"], player.Queue.Items.Select(i => i.Path));
        var saved = player.Save();
        Assert.Equal(1, saved.Current);
        Assert.InRange(saved.Seconds, 201, 599);

        // 듣는 동안 대기열을 바꿔도 방송은 이어진다.
        player.AddLast(["1"]);
        player.Seek(TimeSpan.FromSeconds(5));
        Until(() => player.Queue.Items.Count == 3);
        Assert.Equal("http://a", player.Status.Item!.Path);
        player.Next();
        Until(() => player.Status is { Waiting: false } s && s.Item!.Path == "http://b");
        player.Previous();
        Until(() => player.Status is { Waiting: false } s && s.Item!.Path == "http://a");

        // 늦게 오면 모일 때까지 기다렸다가 다시 나온다.
        flowing = false;
        Until(() => player.Status.Waiting);
        flowing = true;
        Until(() => !player.Status.Waiting);

        // 멈추면 받기를 그만두고, 다시 누르면 새로 연다.
        player.Pause();
        Until(() => player.Status.State == PlayState.Stopped && radios == 0);
        Assert.Equal("http://a", player.Status.Item!.Path);
        player.Resume();
        Until(() => player.Status is { State: PlayState.Playing, Waiting: false });

        // 열리지 않는 방송은 알리고 멈춘다. 다른 방송으로 멋대로 넘어가지 않는다.
        player.PlayRadio(["http://x", "http://b"]);
        Until(() => player.Status.State == PlayState.Stopped);
        Assert.Equal(["http://x"], failed);

        // 듣던 곡으로 돌아오면 멈춘 자리에서 잇는다.
        player.JumpTo(player.Queue.Current!.Id);
        Until(() => player.Status is { State: PlayState.Playing, Live: false } s && s.Item!.Path == "2");
        Assert.InRange(player.Status.Position.TotalSeconds, saved.Seconds - 0.1, 599);
        Until(() => radios == 0);
    }
}
