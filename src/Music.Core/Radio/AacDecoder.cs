using System.Runtime.InteropServices;
using Music.Core.Playback;

namespace Music.Core.Radio;

/// <summary>
/// 윈도우의 AAC 디코더에 프레임을 하나씩 넣어 소리를 꺼낸다. 방송 조각마다 디코더를 새로 열면 이음매에서
/// 딱 소리가 나므로 하나로 끝까지 이어 쓴다. HE-AAC 는 고음의 정보가 몇 초 뒤에야 오기도 해서, 그대로 두면 디코더가
/// 낮은 샘플레이트로 시작했다가 중간에 바꾼다. 낮은 샘플레이트의 방송은 처음부터 HE-AAC 라고 알려 두 배로 고정한다.
/// </summary>
sealed unsafe class AacDecoder : IDisposable
{
    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out nint type);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out nint sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out nint buffer);
    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, nint outer, int context, in Guid iid, out nint o);

    const int NeedMoreInput = unchecked((int)0xC00D6D72), StreamChange = unchecked((int)0xC00D6D61);
    static readonly Guid Class = new("32d186a7-218f-4c75-8876-dd77273a8999"), Transform = new("bf94c121-5b05-4e6f-8000-ba598961414d"),
        MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        Audio = new("73647561-0000-0010-8000-00aa00389b71"), Aac = new("00001610-0000-0010-8000-00aa00389b71"), Float = new("00000003-0000-0010-8000-00aa00389b71"),
        RateKey = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), ChannelsKey = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"),
        PayloadKey = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188"), UserDataKey = new("b6bc765f-4c3b-40a4-bd51-2535b66fe09d");

    [StructLayout(LayoutKind.Sequential)]
    struct OutputBuffer { public uint Stream; public nint Sample; public uint Status; public nint Events; }

    static readonly Lazy<bool> started = new(() => { Check(MFStartup(0x20070, 0)); return true; });

    nint transform;
    int channels, outputSize;

    static void** Table(nint o) => *(void***)o;
    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    static void Free(nint o) { if (o != 0) Marshal.Release(o); }

    /// <param name="rate">프레임 머리말에 적힌 값. 24000 이하이면 실제 소리는 두 배로 나온다.</param>
    public AacDecoder(int rate, int channels)
    {
        _ = started.Value;
        Check(CoCreateInstance(Class, 0, 1, Transform, out transform));
        try
        {
            Check(MFCreateMediaType(out var type));
            try
            {
                SetGuid(type, MajorType, Audio);
                SetGuid(type, SubType, Aac);
                SetInt(type, RateKey, rate);
                SetInt(type, ChannelsKey, channels);
                SetInt(type, PayloadKey, 0); // 머리말을 뗀 프레임
                Guid key = UserDataKey;
                var data = stackalloc byte[17]; // HEAACWAVEINFO 의 뒷부분 12바이트와 AudioSpecificConfig
                new Span<byte>(data, 17).Clear();
                data[2] = 0xFE;
                int index = Array.IndexOf(Unwrap.Rates, rate), count = rate <= 24000 ? 5 : 2;
                long config = (2L << 35) | ((long)index << 31) | ((long)(channels == 8 ? 7 : channels) << 27); // 40비트의 앞 16비트
                if (count == 5) config |= (0x2B7L << 13) | (5 << 8) | (1 << 7) | ((long)Array.IndexOf(Unwrap.Rates, rate * 2) << 3);
                for (int i = 0; i < count; i++) data[12 + i] = (byte)(config >> 32 - i * 8);
                Check(((delegate* unmanaged<nint, Guid*, byte*, uint, int>)Table(type)[26])(type, &key, data, (uint)(12 + count)));
                Check(((delegate* unmanaged<nint, uint, nint, uint, int>)Table(transform)[15])(transform, 0, type, 0));
            }
            finally { Free(type); }
            ChooseOutput();
        }
        catch { Dispose(); throw; }
    }

    /// <summary>실제로 나오는 소리의 샘플레이트. 첫 소리가 나온 뒤에 확정된다.</summary>
    public int SampleRate { get; private set; }

    static void SetGuid(nint o, Guid k, Guid v) => Check(((delegate* unmanaged<nint, Guid*, Guid*, int>)Table(o)[24])(o, &k, &v));
    static void SetInt(nint o, Guid k, int v) => Check(((delegate* unmanaged<nint, Guid*, uint, int>)Table(o)[21])(o, &k, (uint)v));
    static int GetInt(nint o, Guid k) { uint v; Check(((delegate* unmanaged<nint, Guid*, uint*, int>)Table(o)[7])(o, &k, &v)); return (int)v; }

    void ChooseOutput()
    {
        for (uint i = 0; ; i++)
        {
            nint type;
            Check(((delegate* unmanaged<nint, uint, uint, nint*, int>)Table(transform)[14])(transform, 0, i, &type));
            try
            {
                Guid key = SubType, sub;
                Check(((delegate* unmanaged<nint, Guid*, Guid*, int>)Table(type)[10])(type, &key, &sub));
                if (sub != Float) continue;
                Check(((delegate* unmanaged<nint, uint, nint, uint, int>)Table(transform)[16])(transform, 0, type, 0));
                (SampleRate, channels) = (GetInt(type, RateKey), GetInt(type, ChannelsKey));
                break;
            }
            finally { Free(type); }
        }
        var info = stackalloc uint[3];
        Check(((delegate* unmanaged<nint, uint, uint*, int>)Table(transform)[7])(transform, 0, info));
        outputSize = Math.Max((int)info[1], 1 << 16);
    }

    /// <summary>머리말을 뗀 프레임 하나를 넣고 나온 소리를 뒤에 붙인다.</summary>
    public void Decode(ReadOnlySpan<byte> frame, List<int> sound)
    {
        var input = Sample(frame.Length, frame);
        try { Check(((delegate* unmanaged<nint, uint, nint, uint, int>)Table(transform)[24])(transform, 0, input, 0)); }
        finally { Free(input); }
        while (Take(sound)) { }
    }

    static nint Sample(int size, ReadOnlySpan<byte> data)
    {
        Check(MFCreateMemoryBuffer(size, out var buffer));
        try
        {
            if (data.Length > 0)
            {
                byte* p; uint max, now;
                Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)Table(buffer)[3])(buffer, &p, &max, &now));
                data.CopyTo(new Span<byte>(p, size));
                ((delegate* unmanaged<nint, int>)Table(buffer)[4])(buffer);
                Check(((delegate* unmanaged<nint, uint, int>)Table(buffer)[6])(buffer, (uint)data.Length));
            }
            Check(MFCreateSample(out var sample));
            int hr = ((delegate* unmanaged<nint, nint, int>)Table(sample)[42])(sample, buffer);
            if (hr < 0) { Free(sample); Check(hr); }
            return sample;
        }
        finally { Free(buffer); }
    }

    bool Take(List<int> sound)
    {
        var o = new OutputBuffer { Sample = Sample(outputSize, default) };
        try
        {
            uint status;
            int hr = ((delegate* unmanaged<nint, uint, uint, OutputBuffer*, uint*, int>)Table(transform)[25])(transform, 0, 1, &o, &status);
            if (hr == NeedMoreInput) return false;
            if (hr == StreamChange) { ChooseOutput(); return true; }
            Check(hr);
            nint block;
            Check(((delegate* unmanaged<nint, nint*, int>)Table(o.Sample)[41])(o.Sample, &block));
            try
            {
                byte* p; uint max, size;
                Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)Table(block)[3])(block, &p, &max, &size));
                try
                {
                    var data = new ReadOnlySpan<float>(p, (int)size / 4);
                    int frames = data.Length / channels, at = sound.Count;
                    CollectionsMarshal.SetCount(sound, at + frames * 2);
                    Samples.FromFloat(data, channels, CollectionsMarshal.AsSpan(sound)[at..]);
                }
                finally { ((delegate* unmanaged<nint, int>)Table(block)[4])(block); }
            }
            finally { Free(block); }
            return true;
        }
        finally { Free(o.Sample); Free(o.Events); }
    }

    public void Dispose() { Free(transform); transform = 0; }
}
