using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Decoder = Music.Core.Playback.Decoder;

namespace Music.Core.Network;

/// <summary>QR 코드로 등록한 휴대폰</summary>
/// <param name="Key">휴대폰이 가진 열쇠의 해시. 이 파일이 새어 나가도 열쇠는 알 수 없다.</param>
public sealed record Phone(string Name, string Key, DateTime Added, DateTime Seen);

/// <summary>휴대폰이 부탁한 일. 모르는 이름이면 null 을 돌려준다.</summary>
public delegate Task<object?> PhoneCall(string name, JsonElement args);

/// <summary>
/// 휴대폰 브라우저에 리모컨 화면을 보이고 곡을 내주는 서버. 같은 집 안의 네트워크에서, QR 코드로 등록한 휴대폰에만 답한다.
/// 음악 파일은 읽기만 하고, 라이브러리에 든 곡만 번호로 내준다.
/// </summary>
public sealed class PhoneServer : IDisposable
{
    const string Cookie = "music";
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly byte[] page = Resource("phone.html"), icon = Resource("phone.png");

    /// <summary>브라우저가 스스로 재생하는 형식. 못 하는 브라우저면 화면이 WAV 로 다시 달라고 한다.</summary>
    static readonly Dictionary<string, string> mimes = new() { [".flac"] = "audio/flac", [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".aac"] = "audio/aac", [".wav"] = "audio/wav", [".ogg"] = "audio/ogg" };

    readonly Lock gate = new();
    readonly string file, covers;
    readonly PhoneCall call;
    readonly Func<long, string?> song;
    readonly Func<string, Decoder> open;
    readonly Dictionary<string, DateTime> codes = [];
    readonly WebApplication app;
    List<Phone> phones;

    /// <param name="file">등록한 휴대폰을 적어 두는 파일</param>
    /// <param name="covers">표지가 든 폴더</param>
    /// <param name="song">곡 번호로 파일을 찾는다. 없으면 null</param>
    /// <param name="local">시험할 때 이 PC 안에서만 열 주소</param>
    /// <exception cref="IOException">포트를 다른 프로그램이 쓰고 있다</exception>
    public PhoneServer(string file, string covers, int port, PhoneCall call, Func<long, string?> song, Func<string, Decoder>? open = null, IPAddress? local = null)
    {
        (this.file, this.covers, this.call, this.song, this.open) = (file, covers, call, song, open ?? Decoder.Open);
        phones = Load(file);
        var b = WebApplication.CreateEmptyBuilder(new());
        b.WebHost.UseKestrelCore().ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MinResponseDataRate = null; // 멈춰 둔 휴대폰은 오래 받지 않는다
            o.Limits.MaxRequestBodySize = 1 << 20;
            o.Listen(local ?? IPAddress.Any, port);
        });
        app = b.Build();
        app.Run(Answer);
        try { app.StartAsync().GetAwaiter().GetResult(); }
        catch { ((IDisposable)app).Dispose(); throw; }
        Port = new Uri(app.Urls.First().Replace("0.0.0.0", "127.0.0.1")).Port;
    }

    public int Port { get; }
    public IReadOnlyList<Phone> Phones { get { lock (gate) return phones.ToArray(); } }
    /// <summary>휴대폰을 등록했다. 서버의 스레드에서 온다.</summary>
    public event Action<Phone>? Added;

    static byte[] Resource(string name)
    {
        using var s = typeof(PhoneServer).Assembly.GetManifestResourceStream(name)!;
        var b = new byte[s.Length];
        s.ReadExactly(b);
        return b;
    }

    static List<Phone> Load(string file)
    {
        try { return JsonSerializer.Deserialize<List<Phone>>(File.ReadAllText(file), json) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    void Save()
    {
        try { File.WriteAllText(file + ".new", JsonSerializer.Serialize(phones, json)); File.Move(file + ".new", file, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 다음에 켤 때 다시 등록하면 된다 */ }
    }

    /// <summary>휴대폰 하나를 등록할 수 있는 번호. 한 번 쓰거나 10분이 지나면 못 쓴다.</summary>
    public string NewCode()
    {
        string code = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        lock (gate)
        {
            foreach (var old in codes.Where(c => DateTime.UtcNow - c.Value > CodeLife).Select(c => c.Key).ToArray()) codes.Remove(old);
            codes[code] = DateTime.UtcNow;
        }
        return code;
    }

    /// <summary>등록을 지운다. 그 휴대폰은 곧바로 쓸 수 없게 된다.</summary>
    public void Remove(Phone p) { lock (gate) { phones.RemoveAll(x => x.Key == p.Key); Save(); } }

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>집 안 네트워크의 주소인지. 공유기 밖에서 온 요청에는 답하지 않는다.</summary>
    public static bool Home(IPAddress? a)
    {
        if (a == null) return false;
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        return a.AddressFamily == AddressFamily.InterNetwork && a.GetAddressBytes() is var b && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 169 && b[1] == 254);
    }

    /// <summary>휴대폰에서 이 PC 로 들어올 주소. 공유기에 이어진 연결을 고른다. 없으면 null</summary>
    public static IPAddress? Here() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(n => n.GetIPProperties()).Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
        .SelectMany(p => p.UnicastAddresses).Select(u => u.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && Home(a));

    bool Known(HttpContext c)
    {
        if (!c.Request.Cookies.TryGetValue(Cookie, out var token) || token.Length is 0 or > 200) return false;
        string key = Hash(token);
        lock (gate)
        {
            int i = phones.FindIndex(p => p.Key == key);
            if (i < 0) return false;
            if (DateTime.Now - phones[i].Seen > TimeSpan.FromHours(1)) { phones[i] = phones[i] with { Seen = DateTime.Now }; Save(); }
            return true;
        }
    }

    static string Kind(string agent) => agent.Contains("iPhone") ? "iPhone" : agent.Contains("iPad") ? "iPad" : agent.Contains("Android") ? agent.Contains("Mobile") ? "안드로이드 휴대폰" : "안드로이드 태블릿" : agent.Contains("Macintosh") ? "Mac이나 iPad" : agent.Contains("Windows") ? "윈도우 PC" : "다른 기기";

    async Task Answer(HttpContext c)
    {
        var (q, r) = (c.Request, c.Response);
        r.StatusCode = 404;
        // 다른 누리집이 이름을 이 PC 로 돌려 브라우저에게 대신 묻게 하는 것을 막는다. 화면은 늘 숫자 주소로 연다.
        if (!Home(c.Connection.RemoteIpAddress) || !(IPAddress.TryParse(q.Host.Host, out _) || q.Host.Host == "localhost")) return;
        r.Headers.XContentTypeOptions = "nosniff";
        string path = q.Path.Value ?? "";
        bool get = HttpMethods.IsGet(q.Method) || HttpMethods.IsHead(q.Method);
        if (get && path == "/")
        {
            r.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src 'self' data:; media-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            r.Headers.CacheControl = "no-cache";
            r.Headers["Referrer-Policy"] = "no-referrer";
            await Bytes(c, page, "text/html; charset=utf-8");
            return;
        }
        if (get && path is "/icon.png" or "/favicon.ico" or "/apple-touch-icon.png") { await Bytes(c, icon, "image/png"); return; }
        if (path == "/pair" && HttpMethods.IsPost(q.Method)) { await Pair(c); return; }
        if (!Known(c)) { r.StatusCode = 401; return; }

        if (get && path.StartsWith("/cover/")) await Cover(c, path[7..]);
        else if (get && path.StartsWith("/song/")) await Song(c, path[6..]);
        else if (HttpMethods.IsPost(q.Method) && path.StartsWith("/api/") && q.HasJsonContentType())
        {
            object? answer;
            try { using var d = await JsonDocument.ParseAsync(q.Body, default, c.RequestAborted); answer = await call(path[5..], d.RootElement).WaitAsync(c.RequestAborted); }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException) { r.StatusCode = 400; return; }
            catch (OperationCanceledException) { r.StatusCode = 503; return; } // 프로그램을 끄는 중이거나 휴대폰이 그만 기다린다
            if (answer == null) return;
            r.Headers.CacheControl = "no-store";
            await Bytes(c, JsonSerializer.SerializeToUtf8Bytes(answer, json), "application/json; charset=utf-8");
        }
    }

    static async Task Bytes(HttpContext c, byte[] data, string mime)
    {
        (c.Response.StatusCode, c.Response.ContentType, c.Response.ContentLength) = (200, mime, data.Length);
        if (!HttpMethods.IsHead(c.Request.Method)) await c.Response.Body.WriteAsync(data, c.RequestAborted);
    }

    async Task Pair(HttpContext c)
    {
        string? code = null;
        if (c.Request.HasJsonContentType())
            try { using var d = await JsonDocument.ParseAsync(c.Request.Body); code = d.RootElement.GetProperty("code").GetString(); }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var phone = new Phone(Kind(c.Request.Headers.UserAgent.ToString()), Hash(token), DateTime.Now, DateTime.Now);
        lock (gate)
        {
            if (code == null || !codes.Remove(code, out var made) || DateTime.UtcNow - made > CodeLife) { c.Response.StatusCode = 403; return; }
            phones.Add(phone);
            Save();
        }
        c.Response.Cookies.Append(Cookie, token, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromDays(400), Path = "/" });
        await Bytes(c, "{}"u8.ToArray(), "application/json");
        Added?.Invoke(phone);
    }

    async Task Cover(HttpContext c, string name)
    {
        // 이름은 그림의 해시다. 다른 글자가 든 것은 폴더 밖을 가리킬 수 있어 받지 않는다.
        if (name.Length != 44 || !name.EndsWith(".jpg") || !name.AsSpan(0, 40).ContainsOnlyHex()) return;
        byte[] b;
        try { b = await File.ReadAllBytesAsync(Path.Combine(covers, name), c.RequestAborted); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        c.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
        await Bytes(c, b, "image/jpeg");
    }

    async Task Song(HttpContext c, string id)
    {
        if (!long.TryParse(id, out long n) || song(n) is not { } path) return;
        bool direct = mimes.TryGetValue(Path.GetExtension(path).ToLowerInvariant(), out var mime) && !c.Request.Query.ContainsKey("wav");
        Stream body;
        try { body = direct ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, true) : new WavStream(open(path)); }
        catch (Exception) { return; } // 없어졌거나 열 수 없는 파일. 화면이 다음 곡으로 넘어간다
        c.Response.StatusCode = 200;
        c.Response.Headers.CacheControl = "private, max-age=3600";
        await MediaServer.Send(c, body, direct ? mime! : "audio/wav");
    }

    public void Dispose() => MediaServer.Stop(app);
}

static class Hex
{
    public static bool ContainsOnlyHex(this ReadOnlySpan<char> s) { foreach (char c in s) if (!char.IsAsciiHexDigit(c)) return false; return true; }
}
