using System.Buffers.Binary;
using System.Diagnostics;
using Music.Core.Library;
using Music.Core.Playback;

namespace Music.Tests;

public sealed class DsdTests : IDisposable
{
    const int R64 = 2822400;
    readonly string dir = Directory.CreateTempSubdirectory("music-test-").FullName;
    public void Dispose() => Directory.Delete(dir, true);
    string At(string n) => Path.Combine(dir, n);

    /// <summary>소리를 1비트로 바꾼다(2차 델타 시그마). 앞선 소리가 바이트의 높은 비트에 온다.</summary>
    static byte[] Bits(int rate, int bytes, double hz, double size)
    {
        var r = new byte[bytes];
        double a = 0, b = 0, y = 0;
        for (int i = 0; i < bytes * 8; i++)
        {
            double x = Math.Sin(2 * Math.PI * hz * i / rate) * size;
            a += x - y;
            b += a - 2 * y;
            y = b >= 0 ? 1 : -1;
            if (y > 0) r[i / 8] |= (byte)(0x80 >> i % 8);
        }
        return r;
    }

    static byte Flip(byte b) { int r = 0; for (int i = 0; i < 8; i++) r |= (b >> i & 1) << 7 - i; return (byte)r; }

    internal static string Dsf(string path, int rate, params byte[][] ch)
    {
        const int Block = 4096;
        int blocks = (ch[0].Length + Block - 1) / Block;
        var b = new byte[92 + blocks * Block * ch.Length];
        void I32(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v);
        void I64(int at, long v) => BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(at), v);
        "DSD "u8.CopyTo(b); I64(4, 28); I64(12, b.Length);
        "fmt "u8.CopyTo(b.AsSpan(28)); I64(32, 52); I32(40, 1); I32(48, ch.Length); I32(52, ch.Length); I32(56, rate); I32(60, 1); I64(64, ch[0].Length * 8L); I32(72, Block);
        "data"u8.CopyTo(b.AsSpan(80)); I64(84, b.Length - 80);
        for (int c = 0; c < ch.Length; c++)
            for (int i = 0; i < ch[c].Length; i++) b[92 + (i / Block * ch.Length + c) * Block + i % Block] = Flip(ch[c][i]);
        File.WriteAllBytes(path, b);
        return path;
    }

    static string Dff(string path, int rate, string pack, params byte[][] ch)
    {
        using var m = new MemoryStream();
        void Id(string s) => m.Write(System.Text.Encoding.ASCII.GetBytes(s));
        void Be(long v, int n) { for (int k = n - 1; k >= 0; k--) m.WriteByte((byte)(v >> 8 * k)); }
        int size = ch[0].Length * ch.Length;
        Id("FRM8"); Be(0, 8); Id("DSD ");
        Id("FVER"); Be(4, 8); Be(0x01050000, 4);
        Id("PROP"); Be(4 + 16 + 12 + 2 + 4 * ch.Length + 12 + 4 + 1 + 1, 8); Id("SND ");
        Id("FS  "); Be(4, 8); Be(rate, 4);
        Id("CHNL"); Be(2 + 4 * ch.Length, 8); Be(ch.Length, 2); foreach (var _ in ch) Id("SLFT");
        Id("CMPR"); Be(5, 8); Id(pack); m.WriteByte(0); m.WriteByte(0); // 홀수 길이 뒤에는 한 바이트를 채운다
        Id("DSD "); Be(size, 8);
        for (int i = 0; i < ch[0].Length; i++) foreach (var c in ch) m.WriteByte(c[i]);
        File.WriteAllBytes(path, m.ToArray());
        return path;
    }

    static int[] All(Decoder d, int chunk = 3000)
    {
        var r = new List<int>();
        var b = new int[chunk * 2];
        for (int n; (n = d.Read(b)) > 0;) r.AddRange(b.AsSpan(0, n * 2));
        return [.. r];
    }

    [Theory]
    [InlineData(1, 1000)] [InlineData(1, 19000)] [InlineData(2, 1000)] [InlineData(4, 5000)]
    public void DSD를_PCM으로_바꿔도_소리가_같다(int times, double hz)
    {
        int rate = R64 * times;
        using var d = Decoder.Open(Dsf(At("a.dsf"), rate, Bits(rate, 40000 * times, hz, 0.4), Bits(rate, 40000 * times, 500, 0.2)));
        Assert.Equal(88200, d.SampleRate);
        Assert.Equal(10000, d.Length);
        var a = All(d);
        Assert.Equal(20000, a.Length);
        Same(hz, 0.4, 0);
        Same(500, 0.2, 1);

        // 가장 잘 맞는 사인파를 찾아 크기와 늦어진 정도, 나머지(잡음과 찌그러짐)를 잰다.
        void Same(double f, double size, int channel)
        {
            double s = 0, c = 0, rest = 0, w = 2 * Math.PI * f / 88200;
            const int From = 200, N = 8820; // 모든 시험 소리가 딱 떨어지는 길이
            for (int i = From; i < From + N; i++) { double v = a[i * 2 + channel] / 2147483648.0; s += v * Math.Sin(w * i) * 2 / N; c += v * Math.Cos(w * i) * 2 / N; }
            for (int i = From; i < From + N; i++) rest = Math.Max(rest, Math.Abs(a[i * 2 + channel] / 2147483648.0 - s * Math.Sin(w * i) - c * Math.Cos(w * i)));
            Assert.Equal(size, Math.Sqrt(s * s + c * c), size * 0.003);
            Assert.InRange(-Math.Atan2(c, s) / (2 * Math.PI * f) * rate, -0.1, 2); // 시험용 1비트 변환이 한 비트쯤 늦다
            Assert.InRange(rest, 0, 0.003);
        }
    }

    [Fact]
    public void 위쪽_잡음은_걸러낸다()
    {
        // 60kHz 소리는 88.2kHz 로 바꾸면 28.2kHz 로 접혀 들어온다. 거르지 않으면 큰 소리로 남는다.
        using var d = Decoder.Open(Dsf(At("a.dsf"), R64, Bits(R64, 40000, 60000, 0.4)));
        Assert.All(All(d).Skip(400).SkipLast(400), v => Assert.InRange(v / 2147483648.0, -0.004, 0.004));
    }

    [Fact]
    public void DFF와_DSF는_같은_소리를_낸다()
    {
        byte[] l = Bits(R64, 300_001, 440, 0.4), r = Bits(R64, 300_001, 900, 0.3);
        using var a = Decoder.Open(Dsf(At("a.dsf"), R64, l, r));
        using var b = Decoder.Open(Dff(At("b.dff"), R64, "DSD ", l, r));
        Assert.Equal(All(a), All(b, 777));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(65535)] [InlineData(65536)] [InlineData(74000)]
    public void 위치_이동은_정확하다(int frame)
    {
        string p = Dsf(At("a.dsf"), R64, Bits(R64, 300_000, 440, 0.4), Bits(R64, 300_000, 900, 0.3));
        using var d = Decoder.Open(p);
        var all = All(d);
        d.Seek(frame);
        Assert.Equal(all.Skip(frame * 2), All(d));
        using var dop = new DopDecoder(DsdFile.TryOpen(p)!);
        all = All(dop);
        dop.Seek(frame * 2);
        Assert.Equal(all.Skip(frame * 4), All(dop));
    }

    [Fact]
    public void 한쪽_채널뿐이면_양쪽으로_낸다()
    {
        string p = Dsf(At("a.dsf"), R64, Bits(R64, 20000, 440, 0.4));
        using var d = Decoder.Open(p);
        using var dop = new DopDecoder(DsdFile.TryOpen(p)!);
        foreach (var a in new[] { All(d), All(dop) }) for (int i = 0; i < a.Length; i += 2) Assert.Equal(a[i], a[i + 1]);
    }

    [Fact]
    public void 잘렸거나_지원하지_않는_파일()
    {
        byte[] l = Bits(R64, 40960, 440, 0.4);
        string p = Dsf(At("a.dsf"), R64, l, l);
        using (var f = File.OpenWrite(p)) f.SetLength(92 + 4 * 8192 + 100);
        using (var d = Decoder.Open(p)) Assert.Equal(4 * 4096 / 4 * 2, All(d).Length);
        Assert.Contains("DST", Assert.Throws<NotSupportedException>(() => Decoder.Open(Dff(At("b.dff"), R64, "DST ", l, l))).Message);
        File.WriteAllBytes(At("c.dsf"), "DSD 짧음"u8.ToArray());
        Assert.ThrowsAny<Exception>(() => Decoder.Open(At("c.dsf")));
        File.WriteAllText(At("d.dff"), "이것은 음악이 아니다");
        Assert.ThrowsAny<Exception>(() => TagReader.Read(At("d.dff")));
    }

    [Fact]
    public void 태그와_음질()
    {
        byte[] l = Bits(R64, R64 / 8, 440, 0.4); // 1초
        Directory.CreateDirectory(At("어떤 앨범"));
        foreach (var t in new[] { TagReader.Read(Dsf(At("어떤 앨범/01 - 첫 곡.dsf"), R64, l, l)), TagReader.Read(Dff(At("어떤 앨범/01 - 첫 곡.dff"), R64, "DSD ", l, l)) })
        {
            Assert.Equal(("첫 곡", 1, "DSD", R64, 1, Quality.HiRes), (t.Title, t.Track, t.Codec, t.SampleRate, t.Bits, t.Quality));
            Assert.InRange(t.DurationMs, 990, 1010);
        }
        Assert.Equal("어떤 앨범", TagReader.Read(At("어떤 앨범/01 - 첫 곡.dff")).Album);
        Assert.True(TagReader.IsMusic("a.DSF") && TagReader.IsMusic("a.dff") && !TagReader.IsMusic("a.iso"));
    }

    // ── 재생 ─────────────────────────────────────────────

    static void Until(Func<bool> f, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(f))] string text = "")
    {
        var sw = Stopwatch.StartNew();
        while (!f()) { Assert.True(sw.Elapsed.TotalSeconds < 15, "시간 초과: " + text); Thread.Sleep(3); }
    }

    /// <summary>표시가 빠짐없이 번갈아 붙었는지 보고 담긴 16비트들을 준다.</summary>
    static int[] Payload(FakeOutput o)
    {
        var a = o.Left();
        for (int i = 0; i < a.Length; i++)
        {
            Assert.Equal(i % 2 == 0 ? 0x05 : 0xFA, (int)((uint)a[i] >> 24));
            Assert.Equal(0, a[i] & 0xFF);
        }
        return a.Select(v => v >> 8 & 0xFFFF).ToArray();
    }

    static int[] Words(byte[] b) => Enumerable.Range(0, b.Length / 2).Select(i => b[i * 2] << 8 | b[i * 2 + 1]).ToArray();
    static int Find(int[] all, int[] part) => all.AsSpan().IndexOf(part);

    [Fact]
    public void 원본은_음량과_상관없이_한_비트도_바뀌지_않고_이어진다()
    {
        byte[] one = Bits(R64, 100_000, 440, 0.4), two = Bits(R64, 60_000, 900, 0.3);
        string a = Dff(At("a.dff"), R64, "DSD ", one, one), b = Dff(At("b.dff"), R64, "DSD ", two, two);
        var outs = new FakeOutputs { Dop = true };
        using var player = new Player(outs);
        player.SetDsdNative(true);
        player.SetVolume(0.3);
        player.Play([a, b]);
        Until(() => player.Status.Dsd);
        Until(() => player.Status.State == PlayState.Stopped);
        var o = Assert.Single(outs.Opened);
        Assert.Equal(176400, o.Rate);
        Assert.NotEqual(-1, Find(Payload(o), [.. Words(one), .. Words(two)]));
    }

    [Fact]
    public void 멈추거나_소리를_끄면_DSD의_무음이_나간다()
    {
        byte[] l = Bits(R64, 3_000_000, 440, 0.4);
        string p = Dff(At("a.dff"), R64, "DSD ", l, l);
        var outs = new FakeOutputs { Dop = true };
        using var player = new Player(outs);
        player.SetDsdNative(true);
        player.SetMuted(true);
        player.Play([p]);
        Until(() => player.Status.Position.TotalSeconds > 0.3);
        player.Seek(TimeSpan.FromSeconds(1));
        Until(() => player.Status.Position.TotalSeconds > 1.2);
        player.Pause();
        Until(() => player.Status.Device == null);
        Assert.All(outs.Opened.SelectMany(Payload), v => Assert.Equal(0x6969, v));
    }

    [Theory]
    [InlineData(false, true, true)] [InlineData(true, false, true)] [InlineData(true, true, false)]
    public void 원본으로_보낼_수_없으면_PCM으로_바꾼다(bool device, bool exclusive, bool native)
    {
        byte[] l = Bits(R64, 200_000, 440, 0.4);
        var outs = new FakeOutputs { Dop = device };
        using var player = new Player(outs);
        player.SetOutput(null, exclusive);
        player.SetDsdNative(native);
        player.Play([Dsf(At("a.dsf"), R64, l, l)]);
        Until(() => player.Status.State == PlayState.Playing && outs.Last != null);
        Assert.Equal(88200, outs.Last!.Rate);
        Assert.False(player.Status.Dsd);
    }

    [Fact]
    public void 재생하는_중에_방법을_바꿔도_위치를_지킨다()
    {
        byte[] l = Bits(R64, 12_000_000, 440, 0.4);
        var outs = new FakeOutputs { Dop = true };
        using var player = new Player(outs);
        int started = 0;
        player.TrackStarted += _ => Interlocked.Increment(ref started);
        player.Play([Dff(At("a.dff"), R64, "DSD ", l, l)]);
        Until(() => player.Status.Position.TotalSeconds > 5);
        player.SetDsdNative(true);
        Until(() => outs.Last is { Rate: 176400 } && player.Status.Dsd);
        Assert.True(player.Status.Position.TotalSeconds > 4.5);
        player.SetOutput(null, false); // 독점 모드를 끄면 PCM 으로 돌아간다
        Until(() => outs.Last is { Rate: 88200, Exclusive: false } && !player.Status.Dsd);
        Assert.True(player.Status.Position.TotalSeconds > 4.5);
        player.SetOutput(null, true);
        Until(() => player.Status.Dsd && player.Status.Device != null);
        // 기본 장치가 원본을 받지 못하는 것으로 바뀌었다.
        player.Pause();
        Until(() => player.Status.Device == null);
        outs.Dop = false;
        player.Resume();
        Until(() => outs.Last is { Rate: 88200, Exclusive: true } && !player.Status.Dsd);
        Assert.Equal(1, started);
    }
}
