using System.Buffers.Binary;

namespace Music.Core.Playback;

/// <summary>MP3 인코더가 앞뒤에 붙인 무음의 크기. LAME 방식 머리말이 있을 때만 알 수 있다.</summary>
/// <param name="Skip">Media Foundation 출력의 앞에서 버릴 프레임</param>
/// <param name="Length">실제 곡의 길이</param>
public readonly record struct Mp3Gapless(long Skip, long Length)
{
    /// <summary>머리말의 길이가 실제와 크게 다르면(여러 파일을 이어 붙인 경우 등) 믿지 않는다.</summary>
    public bool Matches(long decodedLength) => Math.Abs(decodedLength - Length) < 8 * 1152 + Length / 200;

    public static Mp3Gapless? Read(string path)
    {
        using var f = File.OpenRead(path);
        var b = new byte[10];
        if (f.ReadAtLeast(b, 10, false) < 10) return null;
        long offset = b.AsSpan(0, 3).SequenceEqual("ID3"u8) ? 10 + (b[6] << 21 | b[7] << 14 | b[8] << 7 | b[9]) : 0;
        f.Position = offset;
        var frame = new byte[4096];
        int n = f.ReadAtLeast(frame, frame.Length, false);
        return Parse(frame.AsSpan(0, n));
    }

    public static Mp3Gapless? Parse(ReadOnlySpan<byte> data)
    {
        // 태그 뒤에 0 이 채워진 파일이 있어 프레임 시작을 찾는다.
        int i = 0;
        while (i + 4 <= data.Length && data[i] == 0) i++;
        if (i + 200 > data.Length || data[i] != 0xFF || (data[i + 1] & 0xE6) != 0xE2) return null; // Layer III
        int version = data[i + 1] >> 3 & 3;
        bool mpeg1 = version == 3, mono = data[i + 3] >> 6 == 3;
        if (!mpeg1) return null; // MPEG-2 저샘플레이트는 확인하지 못했으므로 건드리지 않는다.
        int tag = i + 4 + (mono ? 17 : 32);
        var id = data.Slice(tag, 4);
        bool info = id.SequenceEqual("Info"u8), xing = id.SequenceEqual("Xing"u8);
        if (!info && !xing) return null;

        int flags = BinaryPrimitives.ReadInt32BigEndian(data[(tag + 4)..]), p = tag + 8;
        if ((flags & 1) == 0) return null;
        long frames = BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
        p += 4;
        if ((flags & 2) != 0) p += 4;
        if ((flags & 4) != 0) p += 100;
        if ((flags & 8) != 0) p += 4;
        if (p + 24 > data.Length) return null;
        int packed = data[p + 21] << 16 | data[p + 22] << 8 | data[p + 23];
        int delay = packed >> 12, padding = packed & 0xFFF;
        long length = frames * 1152 - delay - padding;
        if (delay == 0 || length <= 0) return null;

        // MP3 디코더는 본래 529 프레임 늦고 Media Foundation 은 그중 528 을 스스로 버린다.
        // 또 머리말이 "Info" 면 그 프레임까지 소리로 풀어 1152 프레임이 더 붙는다. (0단계 자료로 확인)
        return new Mp3Gapless(delay + 1 + (info ? 1152 : 0), length);
    }
}
