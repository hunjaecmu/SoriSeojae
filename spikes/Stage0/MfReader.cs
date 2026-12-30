using System.Runtime.InteropServices;

// Media Foundation 을 직접 부르는 최소 디코더. NAudio 는 HE-AAC 를 절반 샘플레이트로 열어서 따로 시험한다.
unsafe sealed class MfReader : IDisposable
{
    [DllImport("mfplat.dll")] static extern int MFStartup(int v, int f);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out nint t);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, nint attr, out nint r);
    const uint Audio = 0xFFFFFFFD, All = 0xFFFFFFFE;
    static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        AudioType = new("73647561-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"),
        RateK = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), ChK = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), BitsK = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    nint r;
    public int Rate, Ch, Bits, NativeRate, SetResult;

    static nint V(nint o, int i) => (*(nint**)o)[i];
    static void Ok(int hr) => Marshal.ThrowExceptionForHR(hr);
    static void Free(nint o) { if (o != 0) Marshal.Release(o); }
    static int U32(nint t, Guid k) { uint v; return ((delegate* unmanaged<nint, Guid*, uint*, int>)V(t, 7))(t, &k, &v) == 0 ? (int)v : 0; }

    public MfReader(string path, int rate = 0, int bits = 0)
    {
        Ok(MFStartup(0x20070, 0));
        Ok(MFCreateSourceReaderFromURL(path, 0, out r));
        ((delegate* unmanaged<nint, uint, int, int>)V(r, 4))(r, All, 0);
        Ok(((delegate* unmanaged<nint, uint, int, int>)V(r, 4))(r, Audio, 1));
        nint n; Ok(((delegate* unmanaged<nint, uint, uint, nint*, int>)V(r, 5))(r, Audio, 0, &n));
        NativeRate = U32(n, RateK); Free(n);
        Ok(MFCreateMediaType(out var t));
        void G(Guid k, Guid v) => Ok(((delegate* unmanaged<nint, Guid*, Guid*, int>)V(t, 24))(t, &k, &v));
        void I(Guid k, int v) { if (v != 0) Ok(((delegate* unmanaged<nint, Guid*, uint, int>)V(t, 21))(t, &k, (uint)v)); }
        G(Major, AudioType); G(Sub, Pcm); I(RateK, rate); I(BitsK, bits);
        SetResult = ((delegate* unmanaged<nint, uint, nint, nint, int>)V(r, 7))(r, Audio, 0, t);
        Free(t); Ok(SetResult);
        Ok(((delegate* unmanaged<nint, uint, nint*, int>)V(r, 6))(r, Audio, &n));
        Rate = U32(n, RateK); Ch = U32(n, ChK); Bits = U32(n, BitsK); Free(n);
    }

    public byte[]? Next()
    {
        while (true)
        {
            uint idx, flags; long ts; nint s;
            Ok(((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)V(r, 9))(r, Audio, 0, &idx, &flags, &ts, &s));
            if ((flags & 2) != 0) { Free(s); return null; }
            if (s == 0) continue;
            nint b; Ok(((delegate* unmanaged<nint, nint*, int>)V(s, 41))(s, &b));
            byte* p; uint max, len;
            Ok(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)V(b, 3))(b, &p, &max, &len));
            var a = new Span<byte>(p, (int)len).ToArray();
            ((delegate* unmanaged<nint, int>)V(b, 4))(b); Free(b); Free(s);
            return a;
        }
    }
    public void Dispose() { Free(r); r = 0; }
}
