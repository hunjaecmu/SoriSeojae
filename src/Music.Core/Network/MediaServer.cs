using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Music.Core.Playback;

namespace Music.Core.Network;

/// <summary>
/// 네트워크 기기가 곡을 가져가는 작은 서버. 재생하는 동안에만 열고, 고른 기기의 주소에서 온 요청과
/// 지금 내주기로 한 곡의 주소에만 답한다. 음악 파일은 읽기만 한다.
/// </summary>
public sealed class MediaServer : IDisposable
{
    sealed record Song(string Path, string Mime, bool Convert) { public volatile bool Asked; }

    const int Keep = 100; // 기기가 앞뒤 곡을 다시 물을 때까지는 답한다
    readonly ConcurrentDictionary<string, Song> songs = new();
    readonly Queue<string> order = new();
    readonly WebApplication app;
    readonly string root;
    int serial;

    /// <param name="local">기기와 이어진 이 PC 의 주소. 다른 네트워크에는 열지 않는다.</param>
    /// <param name="open">형식을 바꿔 보낼 곡을 여는 함수</param>
    public MediaServer(IPAddress local, IPAddress device, Func<string, Decoder> open)
    {
        var b = WebApplication.CreateEmptyBuilder(new());
        b.WebHost.UseKestrelCore().ConfigureKestrel(o => { o.AddServerHeader = false; o.Limits.MinResponseDataRate = null; /* 멈춰 둔 기기는 오래 받지 않는다 */ o.Listen(local, 0); });
        app = b.Build();
        app.Run(c => Answer(c, device, open));
        app.StartAsync().GetAwaiter().GetResult();
        // 남이 주소를 짐작할 수 없게 한다.
        root = $"{app.Urls.First()}/{Convert.ToHexString(RandomNumberGenerator.GetBytes(12))}/";
    }

    /// <summary>곡을 내주기 시작하고 그 주소를 돌려준다. 같은 곡이라도 부를 때마다 주소가 다르다.</summary>
    public string Add(string path, string mime, bool convert)
    {
        string url = $"{root}{++serial}{(convert ? ".wav" : Path.GetExtension(path).ToLowerInvariant())}";
        songs[url] = new(path, mime, convert);
        order.Enqueue(url);
        if (order.Count > Keep) songs.TryRemove(order.Dequeue(), out _);
        return url;
    }

    /// <summary>기기가 이 곡을 가지러 온 적이 있는지</summary>
    public bool Asked(string url) => songs.TryGetValue(url, out var s) && s.Asked;
    public bool Owns(string url) => url.StartsWith(root, StringComparison.Ordinal);

    async Task Answer(HttpContext c, IPAddress device, Func<string, Decoder> open)
    {
        c.Response.StatusCode = 404;
        var from = c.Connection.RemoteIpAddress;
        if (from is { IsIPv4MappedToIPv6: true }) from = from.MapToIPv4();
        if (!device.Equals(from) || !(HttpMethods.IsGet(c.Request.Method) || HttpMethods.IsHead(c.Request.Method))) return;
        if (!songs.TryGetValue($"{c.Request.Scheme}://{c.Request.Host}{c.Request.Path}", out var song)) return;
        song.Asked = true;
        Stream body;
        try { body = song.Convert ? new WavStream(open(song.Path)) : new FileStream(song.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, true); }
        catch (Exception) { return; } // 없어졌거나 열 수 없는 파일. 기기가 멈추면 재생 엔진이 알린다
        c.Response.StatusCode = 200;
        c.Response.Headers["transferMode.dlna.org"] = "Streaming";
        c.Response.Headers["contentFeatures.dlna.org"] = Renderer.Features;
        await Send(c, body, song.Mime);
    }

    internal static async Task Send(HttpContext c, Stream body, string mime)
    {
        await using var _ = body;
        long size = body.Length, from = 0, to = size - 1;
        c.Response.ContentType = mime;
        c.Response.Headers.AcceptRanges = "bytes";
        if (c.Request.GetTypedHeaders().Range is { Unit.Value: "bytes", Ranges.Count: 1 } r)
        {
            var one = r.Ranges.First();
            (from, to) = one.From is { } f ? (f, Math.Min(one.To ?? to, to)) : (Math.Max(0, size - one.To!.Value), to);
            if (from > to) { c.Response.StatusCode = 416; c.Response.Headers.ContentRange = $"bytes */{size}"; return; }
            c.Response.StatusCode = 206;
            c.Response.Headers.ContentRange = $"bytes {from}-{to}/{size}";
        }
        c.Response.ContentLength = to - from + 1;
        if (HttpMethods.IsHead(c.Request.Method)) return;
        body.Position = from;
        var buffer = new byte[1 << 16];
        try
        {
            for (long left = to - from + 1; left > 0;)
            {
                int n = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), c.RequestAborted);
                if (n == 0) { c.Abort(); return; } // 그 사이 파일이 줄었다
                await c.Response.Body.WriteAsync(buffer.AsMemory(0, n), c.RequestAborted);
                left -= n;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { c.Abort(); } // 기기가 다른 곡으로 넘어갔다
    }

    /// <summary>서버를 닫는다. 화면의 스레드에서 불러도, 닫는 일이 그 스레드를 기다리다 서로 막히지 않게 한다.</summary>
    internal static void Stop(WebApplication app) => Task.Run(async () =>
    {
        using var soon = new CancellationTokenSource(500);
        try { await app.StopAsync(soon.Token); } catch (OperationCanceledException) { }
        await app.DisposeAsync();
    }).GetAwaiter().GetResult();

    public void Dispose()
    {
        songs.Clear();
        Stop(app);
    }
}

/// <summary>디코더의 소리를 24bit WAV 파일처럼 읽는다. 기기가 모르는 형식의 곡에 쓴다.</summary>
public sealed class WavStream : Stream
{
    const int Head = 44, Block = 6;
    readonly Decoder decoder;
    readonly byte[] head = new byte[Head];
    readonly int[] samples = new int[8192];
    readonly byte[] bytes = new byte[8192 * 3];
    long first = -1, count; // bytes 에 든 프레임
    long at;                // 디코더가 다음에 줄 프레임

    public WavStream(Decoder decoder)
    {
        this.decoder = decoder;
        Length = Head + decoder.Length * Block;
        "RIFF"u8.CopyTo(head); "WAVEfmt "u8.CopyTo(head.AsSpan(8)); "data"u8.CopyTo(head.AsSpan(36));
        void I32(int p, long v) => BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(p), (uint)Math.Min(v, uint.MaxValue));
        I32(4, Length - 8); I32(16, 16); I32(20, 2 << 16 | 1); I32(24, decoder.SampleRate); I32(28, decoder.SampleRate * Block); I32(32, 24 << 16 | Block); I32(40, Length - Head);
    }

    public override long Length { get; }
    public override long Position { get; set; }
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;

    public override int Read(byte[] buffer, int offset, int size) => Read(buffer.AsSpan(offset, size));

    public override int Read(Span<byte> buffer)
    {
        int n = (int)Math.Min(buffer.Length, Length - Position);
        if (n <= 0) return 0;
        if (Position < Head)
        {
            n = Math.Min(n, Head - (int)Position);
            head.AsSpan((int)Position, n).CopyTo(buffer);
            Position += n;
            return n;
        }
        long frame = (Position - Head) / Block;
        if (first < 0 || frame < first || frame >= first + count) Fill(frame);
        int skip = (int)(Position - Head - first * Block);
        n = (int)Math.Min(n, count * Block - skip);
        bytes.AsSpan(skip, n).CopyTo(buffer);
        Position += n;
        return n;
    }

    void Fill(long frame)
    {
        if (frame != at) { decoder.Seek(frame); at = frame; }
        int n = decoder.Read(samples);
        // 압축 파일의 길이는 어림값일 수 있다. 약속한 길이보다 일찍 끝나면 무음으로 채운다.
        if (n == 0) { samples.AsSpan().Clear(); n = samples.Length / 2; }
        Samples.Write(samples.AsSpan(0, n * 2), OutputFormat.Int24, bytes);
        (first, count) = (frame, n);
        at += n;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => Length + offset };
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int size) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) decoder.Dispose(); base.Dispose(disposing); }
}
