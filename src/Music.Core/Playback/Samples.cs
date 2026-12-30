using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Music.Core.Playback;

public enum OutputFormat { Int16, Int24, Int32, Float32 }

/// <summary>샘플 형식 변환. 엔진 안에서는 32bit 왼쪽 정렬 2채널만 쓴다.</summary>
public static class Samples
{
    public static int BytesPerSample(this OutputFormat f) => f switch { OutputFormat.Int16 => 2, OutputFormat.Int24 => 3, _ => 4 };

    static int Clip(double v) => v >= int.MaxValue ? int.MaxValue : v <= int.MinValue ? int.MinValue : (int)Math.Round(v);

    /// <summary>정수 PCM(8·16·24·32bit, 임의 채널)을 변환하고 프레임 수를 돌려준다.</summary>
    public static int FromPcm(ReadOnlySpan<byte> src, int bits, int channels, Span<int> dst)
    {
        int size = bits / 8, frames = src.Length / (size * channels);
        if (bits == 16 && channels == 2)
        {
            var s = MemoryMarshal.Cast<byte, short>(src);
            for (int i = 0; i < frames * 2; i++) dst[i] = s[i] << 16;
            return frames;
        }
        Span<int> one = stackalloc int[channels];
        for (int f = 0, p = 0; f < frames; f++)
        {
            for (int c = 0; c < channels; c++, p += size)
                one[c] = size switch
                {
                    1 => (src[p] - 128) << 24, // 8bit PCM 은 부호가 없다
                    2 => BinaryPrimitives.ReadInt16LittleEndian(src[p..]) << 16,
                    3 => src[p] << 8 | src[p + 1] << 16 | src[p + 2] << 24,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(src[p..]),
                };
            if (channels == 1) dst[f * 2] = dst[f * 2 + 1] = one[0];
            else if (channels == 2) { dst[f * 2] = one[0]; dst[f * 2 + 1] = one[1]; }
            else
            {
                double l = 0, r = 0;
                for (int c = 0; c < channels; c++) { var (a, b) = Mix(c, channels); l += one[c] * a; r += one[c] * b; }
                dst[f * 2] = Clip(l); dst[f * 2 + 1] = Clip(r);
            }
        }
        return frames;
    }

    public static void FromFloat(ReadOnlySpan<float> src, int channels, Span<int> dst)
    {
        for (int f = 0; f < src.Length / channels; f++)
        {
            double l = 0, r = 0;
            for (int c = 0; c < channels; c++) { var (a, b) = Mix(c, channels); double v = src[f * channels + c]; l += v * a; r += v * b; }
            dst[f * 2] = Clip(l * 2147483648.0); dst[f * 2 + 1] = Clip(r * 2147483648.0);
        }
    }

    /// <summary>윈도우 표준 채널 순서를 2채널로 섞는 비율. 합이 1 을 넘지 않게 해 찌그러짐을 막는다.</summary>
    static (double L, double R) Mix(int c, int channels)
    {
        const double h = 0.70710678;
        if (channels == 1) return (1, 1);
        if (channels == 2) return c == 0 ? (1, 0) : (0, 1);
        bool center = channels != 4, lfe = channels >= 6;
        int rest = channels - 2 - (center ? 1 : 0) - (lfe ? 1 : 0);
        double scale = 1 / (1 + (center ? h : 0) + (rest + 1) / 2 * h);
        if (c == 0) return (scale, 0);
        if (c == 1) return (0, scale);
        if (center && c == 2) return (h * scale, h * scale);
        if (lfe && c == 3) return (0, 0); // 저음 전용 채널은 뺀다
        int k = c - (channels - rest);
        return k % 2 == 0 ? (h * scale, 0) : (0, h * scale);
    }

    public static void Write(ReadOnlySpan<int> src, OutputFormat format, Span<byte> dst)
    {
        switch (format)
        {
            case OutputFormat.Int32: MemoryMarshal.AsBytes(src).CopyTo(dst); break;
            case OutputFormat.Float32:
                var f = MemoryMarshal.Cast<byte, float>(dst);
                for (int i = 0; i < src.Length; i++) f[i] = (float)(src[i] / 2147483648.0);
                break;
            case OutputFormat.Int24:
                for (int i = 0; i < src.Length; i++)
                {
                    int v = Round(src[i], 8);
                    dst[i * 3] = (byte)v; dst[i * 3 + 1] = (byte)(v >> 8); dst[i * 3 + 2] = (byte)(v >> 16);
                }
                break;
            default:
                var s = MemoryMarshal.Cast<byte, short>(dst);
                for (int i = 0; i < src.Length; i++) s[i] = (short)Round(src[i], 16);
                break;
        }
    }

    static int Round(int v, int shift) => (int)Math.Min((v + (1L << shift - 1)) >> shift, int.MaxValue >> shift);
}
