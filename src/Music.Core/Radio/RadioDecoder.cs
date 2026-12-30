using System.Net;
using Music.Core.Playback;

namespace Music.Core.Radio;

/// <summary>인터넷 방송 하나. 끊기면 스스로 다시 잇는다.</summary>
public sealed class RadioDecoder : Decoder
{
    static readonly HttpClient http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8), PooledConnectionLifetime = TimeSpan.FromMinutes(5), AutomaticDecompression = DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestHeaders = { { "User-Agent", "SoriSeojae" } },
    };

    readonly string address;
    readonly CancellationTokenSource cancel = new();
    readonly TimeSpan patience;
    Decoder? inner;

    /// <summary>파일 경로가 아니라 방송 주소인지</summary>
    public static bool Is(string? path) => path != null && (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    /// <param name="patience">끊긴 뒤 이만큼 다시 이어 본다. 기본은 30초</param>
    public RadioDecoder(string address, TimeSpan? patience = null)
    {
        (this.address, this.patience) = (address, patience ?? TimeSpan.FromSeconds(30));
        inner = Connect(new Uri(address), cancel.Token).GetAwaiter().GetResult();
        SampleRate = inner.SampleRate;
    }

    public override int SampleRate { get; }
    public override long Length => 0;
    public override bool Live => true;
    public override void Seek(long frame) { } // 방송은 늘 지금부터다
    public override void Cancel() { cancel.Cancel(); }

    public override int Read(Span<int> buffer)
    {
        long since = 0;
        for (int wait = 500; ; wait = Math.Min(wait * 2, 5000))
        {
            Exception? error = null;
            try
            {
                if (inner == null)
                {
                    inner = Connect(new Uri(address), cancel.Token).GetAwaiter().GetResult();
                    if (inner.SampleRate != SampleRate) return 0; // 형식이 바뀌었다. 재생 엔진이 처음부터 다시 연다
                }
                if (inner.Read(buffer) is > 0 and var n) return n;
            }
            catch (Exception e) { error = e; }
            if (cancel.IsCancellationRequested) return 0;
            inner?.Dispose();
            inner = null;
            if (since == 0) since = Environment.TickCount64;
            else if (Environment.TickCount64 - since >= patience.TotalMilliseconds) throw error ?? new IOException("방송이 끊겼습니다.");
            if (cancel.Token.WaitHandle.WaitOne(wait)) return 0;
        }
    }

    public override void Dispose() { cancel.Cancel(); inner?.Dispose(); inner = null; }

    /// <summary>머리말까지 받는다. 어쩌다 한 번 답이 멎는 서버가 많아, 처음에는 조금만 기다리고 곧바로 다시 묻는다.</summary>
    internal static async Task<HttpResponseMessage> Ask(HttpClient http, Uri url, CancellationToken cancel)
    {
        using (var quick = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            quick.CancelAfter(TimeSpan.FromSeconds(3));
            try { return await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, quick.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
        }
        return await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
    }

    /// <summary>주소가 가리키는 것이 조각 목록인지, 다른 주소를 적은 파일인지, 소리 그대로인지 앞부분을 보고 정한다.</summary>
    static async Task<Decoder> Connect(Uri url, CancellationToken cancel)
    {
        for (int hops = 0; hops < 4; hops++)
        {
            string? list;
            try
            {
                using var r = await Ask(http, url, cancel).ConfigureAwait(false);
                // 옮겨 간 주소가 안전하지 않은 연결이면 저절로 따라가지 않는다.
                if ((int)r.StatusCode is >= 300 and < 400 && r.Headers.Location is { } to) { url = new Uri(url, to); continue; }
                r.EnsureSuccessStatusCode();
                url = r.RequestMessage!.RequestUri!;
                list = await Head(r, cancel).ConfigureAwait(false);
            }
            catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.InvalidResponse) { list = null; } // 옛 SHOUTcast 는 윈도우가 연다
            if (list == null) return new MfDecoder(url.ToString());
            if (list.Contains("#EXT-X-")) return new HlsDecoder(http, url, list, cancel);
            if (list.TrimStart().StartsWith('<')) throw new NotSupportedException("방송 주소가 아니라 웹 페이지입니다.");
            string? next = HlsList.Lines(list).Select(l => l.StartsWith("File", StringComparison.OrdinalIgnoreCase) && l.IndexOf('=') is > 0 and var i ? l[(i + 1)..].Trim() : l).FirstOrDefault(Is);
            url = new Uri(next ?? throw new NotSupportedException("방송 주소가 들어 있지 않은 파일입니다."));
        }
        throw new NotSupportedException("방송 주소가 다른 주소로 끝없이 이어집니다.");
    }

    /// <summary>글로 된 목록이면 그 내용, 소리이면 null</summary>
    static async Task<string?> Head(HttpResponseMessage r, CancellationToken cancel)
    {
        const int Most = 1 << 20;
        string kind = r.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(10)); // 머리말만 보내고 소리를 보내지 않는 곳도 있다
        await using var s = await r.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        var b = new byte[4096];
        int n = await s.ReadAtLeastAsync(b, 11, false, limit.Token).ConfigureAwait(false);
        string head = System.Text.Encoding.UTF8.GetString(b, 0, n).TrimStart('\uFEFF').TrimStart();
        if (!(kind.StartsWith("text/") || kind.Contains("mpegurl") || kind.Contains("scpls") || head.StartsWith("#EXTM3U") || head.StartsWith("[playlist]", StringComparison.OrdinalIgnoreCase) || head.StartsWith("http", StringComparison.OrdinalIgnoreCase))) return null;
        using var all = new MemoryStream();
        for (all.Write(b, 0, n); all.Length < Most && (n = await s.ReadAsync(b, limit.Token).ConfigureAwait(false)) > 0;) all.Write(b, 0, n);
        return System.Text.Encoding.UTF8.GetString(all.ToArray()).TrimStart('\uFEFF');
    }
}
