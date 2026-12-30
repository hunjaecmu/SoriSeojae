using Music.Core.Playback;

namespace Music.Tests;

public sealed class DecoderTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("music-test-").FullName;
    public void Dispose() => Directory.Delete(dir, true);
    string File_(string n) => Path.Combine(dir, n);

    static List<int> All(Decoder d, int chunk = 5000)
    {
        var r = new List<int>();
        var b = new int[chunk * 2];
        for (int n; (n = d.Read(b)) > 0;) r.AddRange(b.AsSpan(0, n * 2));
        return r;
    }

    static double Tone(int i, int c) => Math.Sin(i * (0.01 + c * 0.007)) * 0.8;

    [Theory]
    [InlineData(16, 2, 44100)] [InlineData(24, 2, 96000)] [InlineData(24, 2, 192000)]
    public void WAV는_원본_값_그대로(int bits, int ch, int rate)
    {
        using var d = Decoder.Open(Wav.Write(File_("100% #1 한글.wav"), rate, bits, ch, 20000, Tone));
        var a = All(d);
        Assert.Equal(rate, d.SampleRate);
        Assert.Equal(20000, d.Length);
        Assert.Equal(40000, a.Count);
        for (int i = 0; i < 20000; i++)
            for (int c = 0; c < 2; c++) Assert.Equal((int)Math.Round(Tone(i, c) * ((1L << bits - 1) - 1)) << 32 - bits, a[i * 2 + c]);
    }

    [Theory]
    [InlineData(8, 2, false)] [InlineData(16, 1, false)] [InlineData(32, 2, false)] [InlineData(32, 2, true)] [InlineData(32, 1, true)]
    public void 그밖의_WAV도_열린다(int bits, int ch, bool isFloat)
    {
        using var d = Decoder.Open(Wav.Write(File_("a.wav"), 44100, bits, ch, 9000, Tone, isFloat));
        var a = All(d);
        Assert.Equal(18000, a.Count);
        for (int i = 0; i < 9000; i += 7) Assert.Equal(Tone(i, 0), a[i * 2] / 2147483648.0, bits == 8 ? 0.02 : 0.0002);
        if (ch == 1) Assert.Equal(a[1000], a[1001]);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(12345)] [InlineData(29999)]
    public void 위치_이동은_정확하다(int frame)
    {
        using var d = Decoder.Open(Wav.Write(File_("a.wav"), 44100, 24, 2, 30000, Tone));
        var all = All(d);
        d.Seek(frame);
        Assert.Equal(all.Skip(frame * 2), All(d));
    }

    [Fact]
    public void 파형은_소리_크기를_따른다()
    {
        // 앞 절반은 작게, 뒤 절반은 두 배로 크게
        using var d = Decoder.Open(Wav.Write(File_("a.wav"), 44100, 16, 2, 100_003, (i, _) => Math.Sin(i * 0.3) * (i < 50_001 ? 0.3 : 0.6)));
        var w = Waveform.Read(d, TestContext.Current.CancellationToken);
        Assert.Equal(Waveform.Points, w.Length);
        Assert.All(w[..199], v => Assert.InRange(v, 118, 137));
        Assert.All(w[201..], v => Assert.InRange(v, 240, 255));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(150)] [InlineData(401)]
    public void 짧거나_조용한_곡도_파형을_만든다(int frames)
    {
        using var loud = Decoder.Open(Wav.Write(File_("a.wav"), 44100, 16, 2, Math.Max(1, frames), (_, _) => 0.5));
        Assert.All(Waveform.Read(loud, TestContext.Current.CancellationToken), v => Assert.Equal(255, v));
        using var quiet = Decoder.Open(Wav.Write(File_("b.wav"), 44100, 16, 2, Math.Max(1, frames), (_, _) => 0));
        Assert.All(Waveform.Read(quiet, TestContext.Current.CancellationToken), v => Assert.Equal(0, v));
        // 어림한 길이와 실제 길이가 다를 때
        using var longer = new TrimDecoder(new NumberDecoder(1, 8000, frames), 0, 1000);
        Assert.Equal(Waveform.Points, Waveform.Read(longer, TestContext.Current.CancellationToken).Length);
    }

    [Fact]
    public void 소리_파일이_아니면_예외()
    {
        File.WriteAllText(File_("x.flac"), new string('x', 5000));
        Assert.ThrowsAny<Exception>(() => Decoder.Open(File_("x.flac")));
        File.WriteAllBytes(File_("0.mp3"), []);
        Assert.ThrowsAny<Exception>(() => Decoder.Open(File_("0.mp3")));
        Assert.ThrowsAny<Exception>(() => Decoder.Open(File_("없음.mp3")));
    }

    [Fact]
    public void 자르기()
    {
        using var d = new TrimDecoder(new NumberDecoder(1, 1000, 5000), 100, 3000);
        var a = All(d);
        Assert.Equal(6000, a.Count);
        Assert.Equal(NumberDecoder.Value(1, 100), a[0]);
        foreach (int to in new[] { 0, 10, 2500 }) { d.Seek(to); Assert.Equal(a.Skip(to * 2), All(d)); }
        using var e = new TrimDecoder(new NumberDecoder(1, 1000, 5000), 100, 3000);
        e.Seek(50);
        Assert.Equal(a.Skip(100), All(e));
    }

    static byte[] Lame(string id, int frames, int delay, int pad)
    {
        var b = new byte[600];
        b[0] = 0xFF; b[1] = 0xFB; b[2] = 0x90; b[3] = 0x44;
        for (int i = 0; i < 4; i++) b[36 + i] = (byte)id[i];
        b[43] = 0xF;
        b[46] = (byte)(frames >> 8); b[47] = (byte)frames;
        int p = 36 + 120, v = delay << 12 | pad;
        b[p + 21] = (byte)(v >> 16); b[p + 22] = (byte)(v >> 8); b[p + 23] = (byte)v;
        return b;
    }

    [Fact]
    public void MP3_머리말()
    {
        Assert.Equal(new Mp3Gapless(577 + 1152, 1000 * 1152 - 576 - 1000), Mp3Gapless.Parse(Lame("Info", 1000, 576, 1000)));
        Assert.Equal(new Mp3Gapless(577, 1000 * 1152 - 576 - 1000), Mp3Gapless.Parse(Lame("Xing", 1000, 576, 1000)));
        Assert.Null(Mp3Gapless.Parse(Lame("Info", 1000, 0, 0)));
        Assert.Null(Mp3Gapless.Parse(Lame("abcd", 1000, 576, 1000)));
        Assert.Null(Mp3Gapless.Parse([]));
        Assert.False(new Mp3Gapless(577, 15_611_400).Matches(124_551_408)); // 여러 파일을 이어 붙인 실제 사례
        Assert.True(new Mp3Gapless(1729, 8_474_727).Matches(8_477_040));
    }

    [Theory]
    [InlineData(OutputFormat.Int16, 16)] [InlineData(OutputFormat.Int24, 24)] [InlineData(OutputFormat.Int32, 32)]
    public void 출력_변환은_왕복해도_같다(OutputFormat f, int bits)
    {
        int[] v = [0, 1 << 32 - bits, -1 << 32 - bits, int.MinValue, int.MaxValue >> 32 - bits << 32 - bits, 123456 << 32 - bits];
        var b = new byte[v.Length * f.BytesPerSample()];
        Samples.Write(v, f, b);
        var back = new int[v.Length];
        Samples.FromPcm(b, bits, 2, back);
        Assert.Equal(v, back);
    }

    [Fact]
    public void 반올림이_넘치지_않는다()
    {
        var b = new byte[2];
        Samples.Write([int.MaxValue], OutputFormat.Int16, b);
        Assert.Equal(short.MaxValue, BitConverter.ToInt16(b));
    }

    [Theory]
    [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(8)]
    public void 여러_채널을_섞어도_찌그러지지_않고_좌우가_같다(int ch)
    {
        var src = Enumerable.Repeat(1f, ch).ToArray();
        var d = new int[2];
        Samples.FromFloat(src, ch, d);
        Assert.InRange(d[0] / 2147483648.0, 0.8, 1.0);
        Assert.Equal(d[0] / 2147483648.0, d[1] / 2147483648.0, 1e-6);
    }
}
