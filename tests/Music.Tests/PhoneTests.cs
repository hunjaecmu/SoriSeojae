using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Music.Core.Network;

namespace Music.Tests;

/// <summary>휴대폰용 서버. 등록하지 않은 기기에는 아무것도 내주지 않는지가 가장 중요하다.</summary>
public sealed class PhoneTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("music-phone-").FullName;
    readonly PhoneServer server;
    readonly List<string> asked = [];
    readonly byte[] flac = new byte[100_000];
    const string Cover = "0123456789abcdef0123456789abcdef01234567.jpg";

    public PhoneTests()
    {
        new Random(1).NextBytes(flac);
        File.WriteAllBytes(Path.Combine(dir, "a.flac"), flac);
        File.WriteAllBytes(Path.Combine(dir, "a.dsf"), flac);
        Directory.CreateDirectory(Path.Combine(dir, "covers"));
        File.WriteAllBytes(Path.Combine(dir, "covers", Cover), [1, 2, 3]);
        File.WriteAllText(Path.Combine(dir, "비밀.jpg"), "비밀");
        server = Open();
    }

    PhoneServer Open() => new(Path.Combine(dir, "phones.json"), Path.Combine(dir, "covers"), 0, (name, a) =>
    {
        lock (asked) asked.Add(name);
        return Task.FromResult<object?>(name == "state" ? new { Title = "꽃 <b>" } : name == "id" ? new { id = a.GetProperty("id").GetInt64() } : null);
    }, id => id switch { 1 => Path.Combine(dir, "a.flac"), 2 => Path.Combine(dir, "a.dsf"), 3 => Path.Combine(dir, "없음.mp3"), _ => null }, _ => new NumberDecoder(1, 8000, 5000), IPAddress.Loopback);

    public void Dispose() { server.Dispose(); Directory.Delete(dir, true); }

    static CancellationToken Cancel => TestContext.Current.CancellationToken;
    HttpClient Phone(PhoneServer? s = null) => new(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new($"http://127.0.0.1:{(s ?? server).Port}") };
    static Task<HttpResponseMessage> Post(HttpClient c, string path, string json, string mime = "application/json") => c.PostAsync(path, new StringContent(json, Encoding.UTF8, mime), Cancel);
    async Task<HttpClient> Paired() { var c = Phone(); Assert.Equal(HttpStatusCode.OK, (await Post(c, "/pair", $"{{\"code\":\"{server.NewCode()}\"}}")).StatusCode); return c; }

    [Fact]
    public async Task 등록하지_않으면_화면만_보인다()
    {
        using var c = Phone();
        var page = await c.GetAsync("/", Cancel);
        Assert.Equal((HttpStatusCode.OK, "text/html"), (page.StatusCode, page.Content.Headers.ContentType!.MediaType));
        Assert.Contains("default-src 'none'", page.Headers.GetValues("Content-Security-Policy").Single());
        foreach (string path in new[] { "/song/1", "/song/2?wav=1", "/cover/" + Cover, "/api/state" }) Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(path, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(c, "/api/state", "{}")).StatusCode);
        c.DefaultRequestHeaders.Add("Cookie", "music=" + new string('A', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(c, "/api/state", "{}")).StatusCode);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task 코드는_한_번만_쓰고_등록은_다시_켜도_남고_지우면_끝난다()
    {
        string code = server.NewCode();
        Phone? added = null;
        server.Added += p => added = p;
        using var c = Phone();
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X)");
        foreach (string bad in new[] { "{}", "{\"code\":null}", "{\"code\":\"\"}", "{\"code\":\"000000000000000000000000\"}", "엉망" }) Assert.Equal(HttpStatusCode.Forbidden, (await Post(c, "/pair", bad)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(c, "/pair", $"{{\"code\":\"{code}\"}}", "text/plain")).StatusCode); // 다른 누리집의 양식으로는 못 보낸다
        var r = await Post(c, "/pair", $"{{\"code\":\"{code}\"}}");
        string cookie = r.Headers.GetValues("Set-Cookie").Single();
        Assert.Contains("httponly", cookie); Assert.Contains("samesite=strict", cookie);
        Assert.Equal("{\"title\":\"꽃 <b>\"}", await (await Post(c, "/api/state", "{}")).Content.ReadAsStringAsync(Cancel));
        for (int i = 0; added == null && i < 100; i++) await Task.Delay(10, Cancel);
        Assert.Equal("iPhone", added!.Name);
        using var other = Phone();
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(other, "/pair", $"{{\"code\":\"{code}\"}}")).StatusCode);

        string token = cookie.Split('=', ';')[1];
        Assert.DoesNotContain(token, File.ReadAllText(Path.Combine(dir, "phones.json")));
        using (var again = Open())
        {
            using var same = Phone(again);
            same.DefaultRequestHeaders.Add("Cookie", "music=" + token);
            Assert.Equal(HttpStatusCode.OK, (await Post(same, "/api/state", "{}")).StatusCode);
        }
        server.Remove(server.Phones.Single());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(c, "/api/state", "{}")).StatusCode);
        Assert.Equal("[]", File.ReadAllText(Path.Combine(dir, "phones.json")));
    }

    [Fact]
    public async Task 이름으로_된_주소와_양식으로_온_부탁은_듣지_않는다()
    {
        using var c = await Paired();
        using (var ask = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { Host = "evil.example" } }) Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(ask, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(c, "/api/state", "{}", "text/plain")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/state", Cancel)).StatusCode);
        Assert.Empty(asked);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(c, "/api/모름", "{}")).StatusCode);
        foreach (string bad in new[] { "엉망", "{}", "{\"id\":\"하나\"}", "[]" }) Assert.Equal(HttpStatusCode.BadRequest, (await Post(c, "/api/id", bad)).StatusCode);
    }

    [Theory]
    [InlineData("192.168.0.7", true), InlineData("10.1.2.3", true), InlineData("172.16.0.1", true), InlineData("172.31.9.9", true), InlineData("::ffff:192.168.0.7", true), InlineData("127.0.0.1", true)]
    [InlineData("172.32.0.1", false), InlineData("8.8.8.8", false), InlineData("100.100.1.1", false), InlineData("192.169.0.1", false), InlineData("2001:db8::1", false)]
    public void 집_안의_주소만_받는다(string address, bool home) => Assert.Equal(home, PhoneServer.Home(IPAddress.Parse(address)));

    [Fact]
    public async Task 곡은_원본으로_내주고_브라우저가_모르는_형식은_WAV로_바꾼다()
    {
        using var c = await Paired();
        var r = await c.GetAsync("/song/1", Cancel);
        Assert.Equal("audio/flac", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal(flac, await r.Content.ReadAsByteArrayAsync(Cancel));
        using (var ask = new HttpRequestMessage(HttpMethod.Get, "/song/1") { Headers = { Range = new RangeHeaderValue(500, 999) } })
        {
            r = await c.SendAsync(ask, Cancel);
            Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
            Assert.Equal(flac[500..1000], await r.Content.ReadAsByteArrayAsync(Cancel));
        }
        foreach (string path in new[] { "/song/1?wav=1", "/song/2" })
        {
            r = await c.GetAsync(path, Cancel);
            var b = await r.Content.ReadAsByteArrayAsync(Cancel);
            Assert.Equal(("audio/wav", 44 + 5000 * 6), (r.Content.Headers.ContentType!.MediaType, b.Length));
            Assert.Equal("RIFF"u8, b.AsSpan(0, 4));
        }
        foreach (string path in new[] { "/song/3", "/song/4", "/song/a", "/song/..%2f비밀.jpg", "/cover/..%2f비밀.jpg", "/cover/../비밀.jpg", "/cover/" + Cover.Replace('0', 'z'), "/cover/", "/phones.json" }) Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(path, Cancel)).StatusCode);
        Assert.Equal([1, 2, 3], await c.GetByteArrayAsync("/cover/" + Cover, Cancel));
    }
}
