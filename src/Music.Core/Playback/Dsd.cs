using System.Buffers.Binary;

namespace Music.Core.Playback;

/// <summary>
/// DSF 와 DFF 파일. 채널마다 1비트 소리를 바이트로 준다. 어느 형식이든 앞선 소리가 바이트의 높은 비트에 오게 맞춘다.
/// 파일은 읽기만 한다.
/// </summary>
public sealed class DsdFile : IDisposable
{
    /// <summary>소리 없음을 뜻하는 되풀이 무늬. 0 과 1 이 반반이다.</summary>
    public const byte Silence = 0x69;
    const int Chunk = 64 * 4096; // 채널마다 한 번에 읽는 양

    static readonly byte[] flip = Enumerable.Range(0, 256).Select(i => (byte)Enumerable.Range(0, 8).Sum(b => (i >> b & 1) << 7 - b)).ToArray();

    readonly FileStream file;
    readonly bool blocks;   // DSF: 채널마다 묶어 번갈아 적음. DFF: 한 바이트씩 번갈아 적음
    readonly bool lowFirst;
    readonly int block;
    readonly long start;
    readonly byte[] raw;
    readonly (long Index, byte[] Data)[] cache;
    int recent;

    public int Rate { get; }
    public int Channels { get; }
    /// <summary>채널 하나의 바이트 수</summary>
    public long Length { get; }

    public static bool Is(ReadOnlySpan<byte> head) => head.StartsWith("DSD "u8) || head.StartsWith("FRM8"u8);

    /// <summary>DSD 파일이 아니면 null</summary>
    public static DsdFile? TryOpen(string path)
    {
        var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        try
        {
            Span<byte> head = stackalloc byte[4];
            if (f.ReadAtLeast(head, 4, false) == 4 && Is(head)) return new DsdFile(f);
        }
        catch { f.Dispose(); throw; }
        f.Dispose();
        return null;
    }

    DsdFile(FileStream f)
    {
        file = f;
        Span<byte> h = stackalloc byte[80];
        f.Position = 0;
        f.ReadExactly(h[..12]);
        long size;
        if (h.StartsWith("DSD "u8))
        {
            f.Position = BinaryPrimitives.ReadInt64LittleEndian(h[4..]);
            f.ReadExactly(h[..52]);
            if (!h.StartsWith("fmt "u8) || BinaryPrimitives.ReadInt32LittleEndian(h[16..]) != 0) throw new InvalidDataException("지원하지 않는 DSF 형식입니다.");
            Channels = BinaryPrimitives.ReadInt32LittleEndian(h[24..]);
            Rate = BinaryPrimitives.ReadInt32LittleEndian(h[28..]);
            lowFirst = BinaryPrimitives.ReadInt32LittleEndian(h[32..]) == 1;
            size = BinaryPrimitives.ReadInt64LittleEndian(h[36..]) / 8;
            block = BinaryPrimitives.ReadInt32LittleEndian(h[44..]);
            f.Position += BinaryPrimitives.ReadInt64LittleEndian(h[4..]) - 52;
            f.ReadExactly(h[..12]);
            if (!h.StartsWith("data"u8)) throw new InvalidDataException("지원하지 않는 DSF 형식입니다.");
            blocks = true;
            if (block is < 1 or > 1 << 20) throw new InvalidDataException("지원하지 않는 DSF 형식입니다.");
        }
        else
        {
            block = 1;
            size = -1;
            f.Position = 16;
            while (size < 0)
            {
                if (f.ReadAtLeast(h[..12], 12, false) < 12) throw new EndOfStreamException();
                long next = BinaryPrimitives.ReadInt64BigEndian(h[4..]), at = f.Position;
                if (next < 0) throw new InvalidDataException("손상된 DFF 파일입니다.");
                if (h.StartsWith("PROP"u8)) { f.Position += 4; continue; } // 안쪽 묶음으로 들어간다
                if (h.StartsWith("DST "u8)) throw new NotSupportedException("압축된 DSD(DST)는 지원하지 않습니다.");
                if (h.StartsWith("DSD "u8)) { size = next; break; }
                if (h.StartsWith("FS  "u8)) { f.ReadExactly(h[..4]); Rate = BinaryPrimitives.ReadInt32BigEndian(h); }
                else if (h.StartsWith("CHNL"u8)) { f.ReadExactly(h[..2]); Channels = BinaryPrimitives.ReadUInt16BigEndian(h); }
                else if (h.StartsWith("CMPR"u8))
                {
                    f.ReadExactly(h[..4]);
                    if (!h.StartsWith("DSD "u8)) throw new NotSupportedException("압축된 DSD(DST)는 지원하지 않습니다.");
                }
                f.Position = at + next + (next & 1);
            }
            size /= Math.Max(1, Channels);
        }
        if (Channels is < 1 or > 8 || Rate is < 2_000_000 or > 50_000_000) throw new InvalidDataException("지원하지 않는 DSD 형식입니다.");
        start = f.Position;
        // 중간에 잘린 파일은 있는 데까지만 재생한다.
        long there = Math.Max(0, f.Length - start);
        Length = Math.Clamp(size, 0, blocks ? there / ((long)block * Channels) * block : there / Channels);
        int unit = blocks ? Math.Max(1, Chunk / block) * block : Chunk;
        raw = new byte[unit * Channels];
        cache = [(-1, new byte[unit * Channels]), (-1, new byte[unit * Channels])];
    }

    /// <summary>채널 하나의 바이트를 채운다. 파일의 앞뒤를 벗어난 곳은 끝에서 되비춘다. 뚝 끊긴 자리가 없어 이어지는 곡 사이에 딱 소리가 나지 않는다.</summary>
    public void Get(int channel, long from, Span<byte> to)
    {
        int unit = raw.Length / Channels;
        for (int i = 0; i < to.Length;)
        {
            long at = from + i;
            if (at < 0 || at >= Length)
            {
                long m = at < 0 ? -1 - at : 2 * Length - 1 - at;
                to[i++] = m >= 0 && m < Length ? flip[Load(m / unit)[channel * unit + (int)(m % unit)]] : Silence;
                continue;
            }
            int inside = (int)(at % unit), n = (int)Math.Min(Math.Min(unit - inside, to.Length - i), Length - at);
            Load(at / unit).AsSpan(channel * unit + inside, n).CopyTo(to[i..]);
            i += n;
        }
    }

    // 앞 조각과 지금 조각을 함께 들고 있어 경계를 넘나드는 필터가 같은 곳을 두 번 읽지 않는다.
    byte[] Load(long index)
    {
        for (int i = 0; i < 2; i++) if (cache[i].Index == index) { recent = i; return cache[i].Data; }
        recent = 1 - recent;
        var data = cache[recent].Data;
        cache[recent].Index = -1;
        int unit = raw.Length / Channels;
        file.Position = start + index * raw.Length;
        int got = file.ReadAtLeast(raw, raw.Length, false);
        raw.AsSpan(got).Fill(lowFirst ? flip[Silence] : Silence);
        if (blocks)
            for (int at = 0, b = 0; at < raw.Length; b++)
                for (int c = 0; c < Channels; c++, at += block) raw.AsSpan(at, block).CopyTo(data.AsSpan(c * unit + b * block));
        else
            for (int i = 0, at = 0; i < unit; i++)
                for (int c = 0; c < Channels; c++) data[c * unit + i] = raw[at++];
        if (lowFirst) for (int i = 0; i < data.Length; i++) data[i] = flip[data[i]];
        cache[recent].Index = index;
        return data;
    }

    public void Dispose() => file.Dispose();
}

/// <summary>
/// DSD 를 88.2kHz(48kHz 계열은 96kHz) PCM 으로 바꾼다. 24kHz 까지 그대로 두고, DSD 의 잡음이 몰린 44kHz 위는 걸러 낸다.
/// 크기는 바꾸지 않는다. DSD 는 최대의 절반을 기준으로 담는 것이 관례라 같은 녹음의 PCM 보다 6dB 쯤 작게 들리지만, 키우면 큰 소리가 찌그러질 수 있다.
/// </summary>
public sealed class DsdDecoder : Decoder
{
    const int Taps64 = 1152; // DSD64 에서의 필터 길이. 차단 120dB
    readonly DsdFile file;
    readonly int step, half; // 바이트 단위
    readonly double[] table;
    readonly float[] mixed;
    readonly byte[] window;
    long position;

    public DsdDecoder(DsdFile file)
    {
        this.file = file;
        int times = Math.Max(1, (int)Math.Round(file.Rate / 2_900_000.0)); // DSD64 1배, DSD128 2배, DSD256 4배
        (step, SampleRate) = (4 * times, file.Rate / (32 * times));
        int taps = Taps64 * times;
        half = taps / 16;
        table = Table(taps, 34_300.0 / 88_200 / (32 * times));
        window = new byte[half * 2 + 2048 * step];
        mixed = new float[2048 * file.Channels];
    }

    public override int SampleRate { get; }
    public override long Length => file.Length / step;

    /// <summary>필터 계수 여덟 개와 바이트 하나를 곱해 더한 값을 미리 모두 구해 둔다.</summary>
    static double[] Table(int taps, double cut)
    {
        static double Bessel(double x) { double sum = 1, term = 1; for (int k = 1; term > sum * 1e-17; k++) sum += term *= x * x / (4.0 * k * k); return sum; }
        const double Beta = 12.27;
        var h = new double[taps];
        for (int i = 0; i < taps; i++)
        {
            double x = i - (taps - 1) / 2.0, r = 2 * x / taps;
            h[i] = Math.Sin(2 * Math.PI * cut * x) / (Math.PI * x) * Bessel(Beta * Math.Sqrt(1 - r * r));
        }
        double all = h.Sum();
        var t = new double[taps / 8 * 256];
        for (int k = 0; k < taps / 8; k++)
            for (int b = 0; b < 256; b++)
                for (int j = 0; j < 8; j++) t[k * 256 + b] += (b >> 7 - j & 1) == 1 ? h[k * 8 + j] / all : -h[k * 8 + j] / all;
        return t;
    }

    public override int Read(Span<int> buffer)
    {
        int n = (int)Math.Min(Math.Min(buffer.Length / 2, 2048), Length - position);
        if (n <= 0) return 0;
        var w = window.AsSpan(0, half * 2 + n * step);
        for (int c = 0; c < file.Channels; c++)
        {
            file.Get(c, position * step - half, w);
            for (int i = 0; i < n; i++)
            {
                var part = w.Slice(i * step, half * 2);
                ReadOnlySpan<double> t = table;
                double a = 0, b = 0;
                for (int k = 0; k + 1 < part.Length; k += 2) { a += t[k * 256 + part[k]]; b += t[(k + 1) * 256 + part[k + 1]]; }
                mixed[i * file.Channels + c] = (float)(a + b);
            }
        }
        Samples.FromFloat(mixed.AsSpan(0, n * file.Channels), file.Channels, buffer);
        position += n;
        return n;
    }

    public override void Seek(long frame) => position = Math.Clamp(frame, 0, Length);
    public override void Dispose() => file.Dispose();
}

/// <summary>
/// DSD 를 바꾸지 않고 24bit PCM 모양에 16비트씩 담는다(DoP). 맨 위 8비트의 표시는 장치로 나가기 직전에 <see cref="Mixer"/> 가 붙인다.
/// 값이 조금이라도 바뀌면 잡음이 되므로 음량 조절이나 섞기를 거치면 안 된다.
/// </summary>
public sealed class DopDecoder(DsdFile file) : Decoder
{
    public const int Silence = DsdFile.Silence << 16 | DsdFile.Silence << 8;

    readonly byte[] bytes = new byte[8192];
    long position;

    public static bool Fits(DsdFile f) => f.Channels <= 2 && f.Rate % 16 == 0;
    public override bool Dsd => true;
    public override int SampleRate => file.Rate / 16;
    public override long Length => file.Length / 2;

    public override int Read(Span<int> buffer)
    {
        int n = (int)Math.Min(Math.Min(buffer.Length / 2, bytes.Length / 2), Length - position);
        if (n <= 0) return 0;
        for (int c = 0; c < 2; c++)
        {
            file.Get(Math.Min(c, file.Channels - 1), position * 2, bytes.AsSpan(0, n * 2));
            for (int i = 0; i < n; i++) buffer[i * 2 + c] = bytes[i * 2] << 16 | bytes[i * 2 + 1] << 8;
        }
        position += n;
        return n;
    }

    public override void Seek(long frame) => position = Math.Clamp(frame, 0, Length);
    public override void Dispose() => file.Dispose();
}
