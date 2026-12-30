using System.Runtime.InteropServices;

namespace Music.Core.Playback;

/// <summary>
/// 윈도우 내장 디코더(Media Foundation). NAudio 의 MediaFoundationReader 는 HE-AAC 를 절반
/// 샘플레이트로 열어 고음을 잃으므로, 샘플레이트를 지정하지 않고 직접 부른다.
/// </summary>
public sealed unsafe class MfDecoder : Decoder
{
    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out nint type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);

    const uint FirstAudio = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE, MediaSource = 0xFFFFFFFF;
    static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        Audio = new("73647561-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"), Float = new("00000003-0000-0010-8000-00aa00389b71"),
        RateKey = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), ChannelsKey = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"),
        BitsKey = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), DurationKey = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

    static readonly Lazy<bool> started = new(() => { Check(MFStartup(0x20070, 0)); return true; });

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public long Value; }

    readonly string path;
    nint reader;
    bool used;
    int rate, channels, bits;
    bool isFloat, ended;
    long duration;
    int[] pending = [];
    int pendingAt, pendingEnd;
    long seekTarget = -1;

    static void** Table(nint o) => *(void***)o;
    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    static void Free(nint o) { if (o != 0) Marshal.Release(o); }

    public MfDecoder(string path)
    {
        _ = started.Value;
        this.path = path;
        Open();
    }

    void Open()
    {
        Check(MFCreateSourceReaderFromURL(path, 0, out reader));
        try
        {
            Select(AllStreams, 0);
            Check(Select(FirstAudio, 1));
            isFloat = false;
            if (Request(Pcm) < 0) { Check(Request(Float)); isFloat = true; }
            ReadFormat();
            PropVariant v = default;
            Guid key = DurationKey;
            if (((delegate* unmanaged<nint, uint, Guid*, PropVariant*, int>)Table(reader)[12])(reader, MediaSource, &key, &v) >= 0) duration = v.Value;
        }
        catch { Dispose(); throw; }
    }

    int Select(uint stream, int on) => ((delegate* unmanaged<nint, uint, int, int>)Table(reader)[4])(reader, stream, on);

    int Request(Guid sub)
    {
        Check(MFCreateMediaType(out var type));
        try
        {
            SetGuid(type, MajorType, Audio);
            SetGuid(type, SubType, sub);
            return ((delegate* unmanaged<nint, uint, nint, nint, int>)Table(reader)[7])(reader, FirstAudio, 0, type);
        }
        finally { Free(type); }
    }

    static void SetGuid(nint o, Guid k, Guid v) => Check(((delegate* unmanaged<nint, Guid*, Guid*, int>)Table(o)[24])(o, &k, &v));
    static int GetInt(nint o, Guid k) { uint v; Check(((delegate* unmanaged<nint, Guid*, uint*, int>)Table(o)[7])(o, &k, &v)); return (int)v; }

    void ReadFormat()
    {
        nint type;
        Check(((delegate* unmanaged<nint, uint, nint*, int>)Table(reader)[6])(reader, FirstAudio, &type));
        try
        {
            int r = GetInt(type, RateKey);
            if (rate != 0 && r != rate) throw new NotSupportedException("곡 중간에 샘플레이트가 바뀌는 파일입니다.");
            rate = r; channels = GetInt(type, ChannelsKey); bits = GetInt(type, BitsKey);
        }
        finally { Free(type); }
        if (channels is < 1 or > 8 || bits is not (8 or 16 or 24 or 32)) throw new NotSupportedException($"지원하지 않는 소리 형식입니다 ({bits}bit, {channels}채널).");
    }

    public override int SampleRate => rate;
    public override long Length => (long)(((Int128)duration * rate + 5_000_000) / 10_000_000);

    public override int Read(Span<int> buffer)
    {
        while (pendingAt == pendingEnd)
            if (ended || !Next()) return 0;
        int n = Math.Min(buffer.Length / 2, pendingEnd - pendingAt);
        pending.AsSpan(pendingAt * 2, n * 2).CopyTo(buffer);
        pendingAt += n;
        return n;
    }

    bool Next()
    {
        used = true;
        uint index, flags; long time; nint sample;
        Check(((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)Table(reader)[9])(reader, FirstAudio, 0, &index, &flags, &time, &sample));
        try
        {
            if ((flags & 0x20) != 0) ReadFormat();
            if ((flags & 2) != 0) { ended = true; return false; }
            if ((flags & 1) != 0) throw new InvalidDataException("디코딩 중 오류가 났습니다.");
            pendingAt = pendingEnd = 0;
            if (sample == 0) return true;

            nint block;
            Check(((delegate* unmanaged<nint, nint*, int>)Table(sample)[41])(sample, &block));
            try
            {
                byte* p; uint max, size;
                Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)Table(block)[3])(block, &p, &max, &size));
                try
                {
                    var data = new ReadOnlySpan<byte>(p, (int)size);
                    int frames = data.Length / (bits / 8 * channels);
                    if (pending.Length < frames * 2) pending = new int[frames * 2];
                    if (isFloat) Samples.FromFloat(MemoryMarshal.Cast<byte, float>(data), channels, pending);
                    else Samples.FromPcm(data, bits, channels, pending);
                    pendingEnd = frames;
                }
                finally { ((delegate* unmanaged<nint, int>)Table(block)[4])(block); }
            }
            finally { Free(block); }

            if (seekTarget >= 0)
            {
                // 디코더는 목표보다 앞의 묶음부터 주므로 시각을 보고 남는 만큼 버린다.
                long at = (long)Math.Round(time * (double)rate / 10_000_000);
                long skip = Math.Max(0, seekTarget - at);
                if (skip >= pendingEnd) pendingAt = pendingEnd;
                else { pendingAt = (int)skip; seekTarget = -1; }
            }
            return true;
        }
        finally { Free(sample); }
    }

    public override void Seek(long frame)
    {
        frame = Math.Max(0, frame);
        if (used)
        {
            // 읽던 디코더로 이동하면 Media Foundation 이 가끔 엉뚱한 곳의 소리를 준다(FLAC 에서 확인). 새로 열면 정확하다.
            Dispose();
            Open();
            used = false;
        }
        var v = new PropVariant { Type = 20 /* VT_I8 */, Value = (long)((Int128)frame * 10_000_000 / rate) };
        Guid timeFormat = default;
        Check(((delegate* unmanaged<nint, Guid*, PropVariant*, int>)Table(reader)[8])(reader, &timeFormat, &v));
        pendingAt = pendingEnd = 0;
        ended = false;
        seekTarget = frame;
    }

    public override void Dispose() { Free(reader); reader = 0; }
}
