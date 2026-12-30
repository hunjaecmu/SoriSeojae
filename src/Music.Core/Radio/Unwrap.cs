using System.Buffers.Binary;

namespace Music.Core.Radio;

/// <summary>방송 조각(MPEG-TS, fMP4, ADTS)에서 AAC 프레임을 꺼낸다.</summary>
sealed class Unwrap
{
    public static readonly int[] Rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    readonly MemoryStream found = new();
    byte[] left = [];
    int at;
    int program = -1, audio = -1; // TS 안에서 목차와 소리의 번호
    int track, defaultSize;       // fMP4 의 소리 트랙
    byte[]? header;

    public int Rate { get; private set; }
    public int Channels { get; private set; }

    /// <summary>조각 하나를 더한다.</summary>
    public void Add(ReadOnlySpan<byte> data)
    {
        found.SetLength(0);
        found.Write(left.AsSpan(at));
        if (data.Length > 188 && data[0] == 0x47 && data[188] == 0x47) Transport(data);
        else if (data.Length > 8 && header != null && Name(data, "moof", "styp", "sidx", "emsg", "prft")) Fragments(data);
        else
        {
            if (data.Length > 10 && data[..3].SequenceEqual("ID3"u8)) data = data[Math.Min(data.Length, 10 + (data[6] << 21 | data[7] << 14 | data[8] << 7 | data[9]))..];
            if (data.Length < 2 || data[0] != 0xFF || (data[1] & 0xF6) != 0xF0) throw new NotSupportedException("지원하지 않는 형식의 방송입니다.");
            found.Write(data);
        }
        (left, at) = (found.ToArray(), 0);
    }

    /// <summary>머리말을 뗀 온전한 다음 프레임. 깨진 곳은 건너뛴다.</summary>
    public bool Next(out ReadOnlySpan<byte> frame)
    {
        for (frame = default; at + 7 <= left.Length; at++)
        {
            var h = left.AsSpan(at);
            int rate = h[2] >> 2 & 15, size = (h[3] & 3) << 11 | h[4] << 3 | h[5] >> 5;
            if (!Sync(h) || rate >= Rates.Length || size < 8) continue;
            if (h.Length < size) return false; // 나머지는 다음 조각에 있다
            if (h.Length >= size + 2 && !Sync(h[size..])) continue;
            (Rate, Channels) = (Rates[rate], (h[2] & 1) << 2 | h[3] >> 6);
            frame = h[Math.Min(size, (h[1] & 1) != 0 ? 7 : 9)..size];
            at += size;
            return true;
        }
        return false;
    }

    static bool Sync(ReadOnlySpan<byte> h) => h[0] == 0xFF && (h[1] & 0xF6) == 0xF0;

    // ── MPEG-TS ──────────────────────────────────────────

    void Transport(ReadOnlySpan<byte> data)
    {
        for (; data.Length >= 188; data = data[188..])
        {
            var p = data[..188];
            if (p[0] != 0x47) throw new InvalidDataException("방송 조각이 손상되었습니다.");
            int id = (p[1] & 31) << 8 | p[2], skip = 4 + ((p[3] & 0x20) != 0 ? p[4] + 1 : 0);
            if ((p[3] & 0x10) == 0 || skip >= 188) continue;
            bool start = (p[1] & 0x40) != 0;
            p = p[skip..];
            if (id == 0 && start && Section(p) is { Length: >= 12 } pat)
            {
                for (int i = 8; i + 4 <= pat.Length; i += 4) if ((pat[i] << 8 | pat[i + 1]) != 0) { program = (pat[i + 2] & 31) << 8 | pat[i + 3]; break; }
            }
            else if (id == program && start && Section(p) is { Length: >= 12 } pmt)
            {
                audio = -1;
                for (int i = 12 + ((pmt[10] & 15) << 8 | pmt[11]); i + 5 <= pmt.Length; i += 5 + ((pmt[i + 3] & 15) << 8 | pmt[i + 4]))
                    if (pmt[i] == 0x0F) { audio = (pmt[i + 1] & 31) << 8 | pmt[i + 2]; break; }
                if (audio < 0) throw new NotSupportedException("지원하지 않는 형식의 방송입니다.");
            }
            else if (id == audio)
            {
                if (start) p = p.Length > 9 ? p[Math.Min(p.Length, 9 + p[8])..] : [];
                found.Write(p);
            }
        }
    }

    /// <summary>목차 한 벌에서 끝의 검사값을 뺀 것</summary>
    static ReadOnlySpan<byte> Section(ReadOnlySpan<byte> p)
    {
        int at = 1 + p[0];
        if (at + 3 > p.Length) return [];
        p = p[at..];
        return p[..Math.Clamp(3 + ((p[1] & 15) << 8 | p[2]) - 4, 0, p.Length)];
    }

    // ── fMP4 ─────────────────────────────────────────────

    static int Int(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadInt32BigEndian(b);
    static bool Name(ReadOnlySpan<byte> b, params ReadOnlySpan<string> names) { foreach (var n in names) if (System.Text.Encoding.ASCII.GetString(b.Slice(4, 4)) == n) return true; return false; }

    /// <summary>상자 하나를 떼어 낸다. 남은 것이 없거나 길이가 이상하면 끝낸다.</summary>
    static bool Box(scoped ref ReadOnlySpan<byte> data, out ReadOnlySpan<byte> box)
    {
        box = default;
        if (data.Length < 8) return false;
        int size = Int(data);
        if (size < 8 || size > data.Length) return false;
        box = data[..size];
        data = data[size..];
        return true;
    }

    static ReadOnlySpan<byte> Inside(ReadOnlySpan<byte> box, string path)
    {
        foreach (var name in path.Split('/'))
        {
            var rest = box[8..];
            bool hit = false;
            while (!hit && Box(ref rest, out var b)) if (Name(b, name)) { box = b; hit = true; }
            if (!hit) return [];
        }
        return box;
    }

    /// <summary>fMP4 방송의 머리말. 여기서 소리 형식을 알아 프레임마다 ADTS 머리말을 붙인다.</summary>
    public void Begin(ReadOnlySpan<byte> init)
    {
        header = null;
        while (Box(ref init, out var movie))
        {
            if (!Name(movie, "moov")) continue;
            var rest = movie[8..];
            while (Box(ref rest, out var trak))
            {
                if (!Name(trak, "trak") || Inside(trak, "mdia/minf/stbl/stsd") is not { Length: > 16 } types) continue;
                var entry = types[16..];
                if (!Box(ref entry, out var mp4a) || !Name(mp4a, "mp4a") || mp4a.IndexOf("esds"u8) is not (> 0 and var e)) continue;
                var tkhd = Inside(trak, "tkhd");
                track = Int(tkhd[(tkhd[8] == 1 ? 28 : 20)..]);
                var config = Config(mp4a[(e + 8)..]);
                int bits = config[0] << 8 | config[1], kind = bits >> 11, rate = bits >> 7 & 15, channels = bits >> 3 & 15;
                if (kind is not (2 or 5 or 29) || rate >= Rates.Length || channels is < 1 or > 7) break;
                header = [0xFF, 0xF1, (byte)(1 << 6 | rate << 2 | channels >> 2), (byte)((channels & 3) << 6), 0, 0x1F, 0xFC];
            }
            var extend = Inside(movie, "mvex");
            if (extend.Length > 8) for (rest = extend[8..]; Box(ref rest, out var trex);) if (Name(trex, "trex") && Int(trex[12..]) == track) defaultSize = Int(trex[24..]);
        }
        if (header == null) throw new NotSupportedException("지원하지 않는 형식의 방송입니다.");
    }

    /// <summary>설명 상자 안에서 소리 형식(AudioSpecificConfig)을 찾는다.</summary>
    static ReadOnlySpan<byte> Config(ReadOnlySpan<byte> d)
    {
        while (d.Length > 4)
        {
            int tag = d[0], i = 1, size = 0;
            do size = size << 7 | d[i] & 127; while ((d[i++] & 128) != 0 && i < 5);
            d = d[i..];
            if (tag == 3) d = d[3..];
            else if (tag == 4) d = d[13..];
            else if (tag == 5 && size >= 2) return d;
            else d = d[size..];
        }
        throw new NotSupportedException("지원하지 않는 형식의 방송입니다.");
    }

    void Fragments(ReadOnlySpan<byte> data)
    {
        var all = data;
        int start = 0;
        for (; Box(ref data, out var moof); start += moof.Length)
        {
            if (!Name(moof, "moof")) continue;
            var parts = moof[8..];
            while (Box(ref parts, out var traf))
            {
                if (!Name(traf, "traf")) continue;
                var tfhd = Inside(traf, "tfhd");
                if (tfhd.Length < 16 || Int(tfhd[12..]) != track) continue;
                int flags = Int(tfhd[8..]), size = defaultSize;
                if ((flags & 0x10) != 0) size = Int(tfhd[(16 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0) + ((flags & 8) != 0 ? 4 : 0))..]);
                int place = -1;
                var runs = traf[8..];
                while (Box(ref runs, out var trun))
                {
                    if (!Name(trun, "trun")) continue;
                    int f = Int(trun[8..]), count = Int(trun[12..]), i = 16;
                    if ((f & 1) != 0) { place = start + Int(trun[i..]); i += 4; }
                    if (place < 0) place = start + moof.Length + 8;
                    if ((f & 4) != 0) i += 4;
                    for (; count > 0; count--)
                    {
                        if ((f & 0x100) != 0) i += 4;
                        int n = size;
                        if ((f & 0x200) != 0) { n = Int(trun[i..]); i += 4; }
                        if ((f & 0x400) != 0) i += 4;
                        if ((f & 0x800) != 0) i += 4;
                        if (n < 0 || place < 0 || place + n > all.Length) throw new InvalidDataException("방송 조각이 손상되었습니다.");
                        Frame(all.Slice(place, n));
                        place += n;
                    }
                }
            }
        }
    }

    void Frame(ReadOnlySpan<byte> raw)
    {
        int size = raw.Length + 7;
        if (raw.Length == 0 || size > 8191) return;
        Span<byte> h = stackalloc byte[7];
        header.CopyTo(h);
        h[3] |= (byte)(size >> 11);
        h[4] = (byte)(size >> 3);
        h[5] |= (byte)(size << 5);
        found.Write(h);
        found.Write(raw);
    }
}
