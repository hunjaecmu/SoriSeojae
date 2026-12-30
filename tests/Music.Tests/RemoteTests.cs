using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Music.Core.Network;
using Music.Core.Playback;

namespace Music.Tests;

/// <summary>네트워크 기기로 재생. 이 PC 안에 가짜 기기를 띄우고 실제 HTTP 로 주고받는다.</summary>
public sealed class RemoteTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("music-remote-").FullName;
    readonly FakeRenderer amp = new();
    readonly FakeOutputs outs = new();
    readonly ConcurrentQueue<string> started = new(), failed = new();
    readonly Player player;
    Exception? lost;
    double seconds = 100;

    public RemoteTests()
    {
        player = new Player(outs, p => p.EndsWith(".ape") ? new NumberDecoder(1, 8000, 20000) : p.Contains(':') ? new NumberDecoder(3, 8000, 8000 * 60) : throw new InvalidDataException(p),
            null, new Renderers(_ => Task.FromResult<IReadOnlyCollection<Uri>>([amp.Location]))) { Patience = TimeSpan.FromSeconds(1.5), Describe = p => new("제목 <&> " + Path.GetFileName(p), "가수", null, TimeSpan.FromSeconds(seconds)) };
        player.TrackStarted += i => started.Enqueue(Path.GetFileName(i.Path));
        player.TrackFailed += (i, _) => failed.Enqueue(Path.GetFileName(i.Path));
        player.DeviceFailed += e => lost = e;
    }

    public void Dispose() { player.Dispose(); amp.Dispose(); Directory.Delete(dir, true); }

    string Make(string name, int size = 300_000)
    {
        string p = Path.Combine(dir, name);
        var b = new byte[size];
        new Random(name.Length + name[0]).NextBytes(b);
        File.WriteAllBytes(p, b);
        return p;
    }

    static void Until(Func<bool> f, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(f))] string text = "")
    {
        var sw = Stopwatch.StartNew();
        while (!f()) { Assert.True(sw.Elapsed.TotalSeconds < 15, "시간 초과: " + text); Thread.Sleep(5); }
    }

    void Use() { player.SetOutput(amp.Id, false); Until(() => player.Status.Remote is { Connected: true }); }

    [Fact]
    public async Task 기기를_찾는다()
    {
        var d = Assert.Single(await player.RemoteDevices(TestContext.Current.CancellationToken));
        Assert.Equal((amp.Id, "가짜 앰프"), (d.Id, d.Name));
        Assert.Empty(amp.Did);
    }

    [Fact]
    public void 원본을_그대로_보내고_다음_곡을_미리_알려_잇는다()
    {
        string a = Make("a.flac"), b = Make("b.mp3"), c = Make("c.flac");
        Use();
        player.SetVolume(1);
        Until(() => amp.Volume == 100);
        amp.Volume = 17; // 기기의 손잡이를 돌렸다
        Until(() => player.Status.Volume == 0.17);
        player.Play([a, b, c]);
        Until(() => amp.Next != null && player.Status.State == PlayState.Playing);
        Assert.Equal(File.ReadAllBytes(a), amp.Fetch(amp.Uri!));
        Assert.Equal(File.ReadAllBytes(b), amp.Fetch(amp.Next!));
        Assert.EndsWith(".mp3", amp.Next);
        Assert.Contains("제목 &lt;&amp;&gt; a.flac", amp.About);
        Assert.Contains("http-get:*:audio/flac:", amp.About);
        Assert.Equal(["a.flac"], started);

        amp.Finish();
        Until(() => player.Queue.Current!.Path == b && amp.Next!.EndsWith(".flac"));
        Assert.Equal(["a.flac", "b.mp3"], started);
        Assert.Single(amp.Did, x => x == "SetAVTransportURI"); // 스스로 이었다
        amp.Finish();
        Until(() => started.Count == 3);
        seconds = 1;
        amp.At = 99;
        Until(() => player.Status.Position.TotalSeconds >= 98);
        amp.Finish();
        Until(() => player.Status.State == PlayState.Stopped);
        Assert.Null(lost);
        Assert.Empty(outs.Opened);
        Assert.Equal(17, amp.Volume);
    }

    [Fact]
    public void 멈춤과_위치와_음량을_주고받는다()
    {
        string a = Make("a.flac");
        Use();
        player.Play([a]);
        Until(() => started.Count == 1);
        player.Seek(TimeSpan.FromSeconds(42));
        Until(() => amp.At == 42 && player.Status.Position.TotalSeconds is >= 42 and < 44);
        player.Pause();
        Until(() => amp.State == "PAUSED_PLAYBACK" && player.Status.State == PlayState.Paused);
        player.Resume();
        Until(() => amp.State == "PLAYING" && player.Status.State == PlayState.Playing);
        player.SetVolume(0.3);
        player.SetMuted(true);
        Until(() => amp.Volume == 30 && amp.Muted && player.Status is { Volume: 0.3, Muted: true });

        Thread.Sleep(2100); // 방금 시킨 명령이 자리 잡는 동안은 기기가 말하는 상태를 믿지 않는다
        amp.State = "PAUSED_PLAYBACK";
        Until(() => player.Status.State == PlayState.Paused);
        amp.State = "PLAYING";
        Until(() => player.Status.State == PlayState.Playing);
        amp.At = 50;
        Until(() => player.Status.Position.TotalSeconds is >= 50 and < 52);
        amp.State = "STOPPED"; // 기기에서 정지를 눌렀다. 다음 곡으로 넘어가지 않고 자리를 지킨다
        Until(() => player.Status.State == PlayState.Stopped);
        Assert.InRange(player.Status.Position.TotalSeconds, 50, 53);
        player.Resume();
        Until(() => amp.Did.Count(x => x == "Seek") == 2 && amp.At is >= 50 and < 53);
        Assert.Single(started.Distinct());

        amp.Uri = "http://127.0.0.1/다른-앱"; // 다른 앱이 가로챘다
        Until(() => lost != null);
        Assert.Contains("다른 앱", lost!.Message);
        int did = amp.Did.Count(x => x is "Stop" or "Play");
        Thread.Sleep(700);
        Assert.Equal(did, amp.Did.Count(x => x is "Stop" or "Play")); // 빼앗지 않는다
    }

    [Fact]
    public void 대기열을_바꾸면_미리_알려_준_곡도_바꾼다()
    {
        string a = Make("a.flac"), b = Make("b.flac"), c = Make("c.flac");
        Use();
        player.Play([a, b]);
        Until(() => amp.Next != null);
        string first = amp.Next!;
        player.AddNext([c]);
        Until(() => amp.Next != first);
        Assert.Equal(File.ReadAllBytes(c), amp.Fetch(amp.Next!));
        foreach (var i in player.Queue.Upcoming) player.Remove(i.Id);
        Until(() => amp.Next == "");
        player.SetRepeat(RepeatMode.One);
        Until(() => amp.Next is { Length: > 0 });
        Assert.NotEqual(amp.Uri, amp.Next);
        amp.Finish();
        Until(() => started.Count == 2);
        Assert.Equal(["a.flac", "a.flac"], started);
        player.SetRepeat(RepeatMode.Off);
        player.Next(); // 하나뿐이라 끝난다
        Until(() => player.Status.State == PlayState.Stopped && amp.State == "STOPPED");
    }

    [Fact]
    public void 미리_받지_못하는_기기는_끝난_뒤에_다음_곡을_시킨다()
    {
        amp.Refuse.Add("SetNextAVTransportURI");
        seconds = 2;
        Use();
        player.Play([Make("a.flac"), Path.Combine(dir, "없음.flac"), Make("b.flac")]);
        Until(() => started.Count == 1);
        Thread.Sleep(2100);
        amp.Finish();
        Until(() => started.Count == 2);
        Assert.Equal(["a.flac", "b.flac"], started);
        Assert.Equal(["없음.flac"], failed);
    }

    [Fact]
    public void 모르는_형식은_WAV로_바꾸고_일부만_달라고_해도_맞게_준다()
    {
        string a = Make("a.ape");
        Use();
        player.Play([a]);
        Until(() => started.Count == 1);
        Assert.True(player.Status.Remote!.Converted);
        var all = amp.Fetch(amp.Uri!);
        Assert.Equal(44 + 20000 * 6, all.Length);
        string path = Path.Combine(dir, "받은.wav");
        File.WriteAllBytes(path, all);
        using (var w = new NAudio.Wave.WaveFileReader(path)) Assert.Equal((8000, 24, 2, 20000L), (w.WaveFormat.SampleRate, w.WaveFormat.BitsPerSample, w.WaveFormat.Channels, w.SampleCount));
        for (int i = 0; i < 20000; i++) Assert.Equal((NumberDecoder.Value(1, i) + 128) >> 8, all[44 + i * 6] | all[45 + i * 6] << 8 | all[46 + i * 6] << 16);
        foreach (var (f, t) in new (long?, long?)[] { (0, 9), (40, 50), (60001, 90000), (100000, null), (null, 77) })
        {
            long from = f ?? all.Length - t!.Value, to = f == null ? all.Length - 1 : t ?? all.Length - 1;
            Assert.Equal(all[(int)from..(int)(to + 1)], amp.Fetch(amp.Uri!, new(f, t)));
        }
    }

    [Fact]
    public void DSD는_받는다고_해도_늘_PCM으로_바꿔_보낸다()
    {
        var bits = new byte[5644800 / 8 / 4];
        new Random(1).NextBytes(bits);
        string a = DsdTests.Dsf(Path.Combine(dir, "a.dsf"), 5644800, bits, bits);
        outs.Dop = true;
        using var p = new Player(outs, null, null, new Renderers(_ => Task.FromResult<IReadOnlyCollection<Uri>>([amp.Location])));
        p.SetDsdNative(true); // 이 PC 의 DAC 에 쓰던 설정이 남아 있어도
        p.SetOutput(amp.Id, true);
        p.Play([a]);
        Until(() => amp.State == "PLAYING" && p.Status is { State: PlayState.Playing, Remote.Converted: true });
        Assert.EndsWith(".wav", amp.Uri);
        var got = amp.Fetch(amp.Uri!);
        using var d = Decoder.Open(a);
        Assert.InRange(d.SampleRate, 44100, 192000);
        Assert.Equal(d.SampleRate, BitConverter.ToInt32(got, 24));
        var want = new int[2000];
        int n = 0;
        while (n < want.Length && d.Read(want.AsSpan(n)) is > 0 and var k) n += k * 2;
        for (int i = 0; i < want.Length; i++) Assert.InRange((got[44 + i * 3] | got[45 + i * 3] << 8 | (sbyte)got[46 + i * 3] << 16) - (want[i] >> 8), 0, 1);
    }

    [Fact]
    public void 고른_기기와_내주기로_한_곡에만_답한다()
    {
        string a = Make("a.flac"), secret = Make("비밀.txt", 10);
        using var http = new HttpClient();
        HttpStatusCode Ask(string url, string method = "GET") { using var r = http.Send(new(new(method), url), TestContext.Current.CancellationToken); return r.StatusCode; }
        using var mine = new MediaServer(IPAddress.Loopback, IPAddress.Loopback, _ => throw new InvalidOperationException());
        string url = mine.Add(a, "audio/flac", false);
        Assert.Equal(HttpStatusCode.OK, Ask(url));
        Assert.Equal(HttpStatusCode.OK, Ask(url, "HEAD"));
        Assert.Equal(HttpStatusCode.NotFound, Ask(url, "POST"));
        Assert.Equal(HttpStatusCode.NotFound, Ask(url[..url.LastIndexOf('/')] + "/2.flac"));
        Assert.Equal(HttpStatusCode.NotFound, Ask(new Uri(new Uri(url), "/").ToString()));
        Assert.Equal(HttpStatusCode.NotFound, Ask(url + "/../" + Path.GetFileName(secret)));
        using var other = new MediaServer(IPAddress.Loopback, IPAddress.Parse("127.0.0.2"), _ => throw new InvalidOperationException());
        string closed = other.Add(a, "audio/flac", false);
        Assert.Equal(HttpStatusCode.NotFound, Ask(closed));
        Assert.False(other.Asked(closed));
    }

    [Fact]
    public void 가져가지_못하면_알리고_거절한_곡은_건너뛴다()
    {
        string a = Make("a.flac"), b = Make("b.flac");
        Use();
        amp.Blocked = true;
        player.Play([a, b]);
        Until(() => lost != null);
        Assert.Contains("방화벽", lost!.Message);
        Assert.Equal((PlayState.Stopped, a), (player.Status.State, player.Status.Item!.Path));
        Assert.Empty(failed);

        (lost, amp.Blocked) = (null, false);
        amp.RefuseOnce = "SetAVTransportURI";
        player.Resume();
        Until(() => started.Count == 1);
        Assert.Equal(["a.flac"], failed);
        Assert.Equal(["b.flac"], started);
        Assert.Null(lost);
    }

    [Fact]
    public void 자던_기기가_첫_명령을_버리면_한_번_더_시킨다()
    {
        amp.Asleep = true;
        Use();
        player.Play([Make("a.flac"), Make("b.flac")]);
        Until(() => started.Count == 1);
        Assert.Equal(["a.flac"], started);
        Assert.Equal(2, amp.Did.Count(x => x == "Play"));
        Assert.Empty(failed);
    }

    [Fact]
    public void 기기가_꺼지면_자리를_지키고_다시_켜지면_잇는다()
    {
        Use();
        player.Play([Make("a.flac")]);
        Until(() => started.Count == 1);
        amp.At = 30;
        Until(() => player.Status.Position.TotalSeconds >= 30);
        amp.Off = true;
        Until(() => lost != null);
        Assert.Contains("응답하지 않", lost!.Message);
        Assert.False(player.Status.Remote!.Connected);
        Assert.InRange(player.Status.Position.TotalSeconds, 30, 45);
        amp.Off = false;
        player.Resume();
        Until(() => player.Status.State == PlayState.Playing && amp.At >= 30);
    }

    [Fact]
    public void PC와_기기_사이를_옮겨도_듣던_자리에서_잇는다()
    {
        string a = "3:곡"; // 이 PC 의 가짜 디코더로만 열린다
        player.Play([a]);
        Until(() => player.Status is { State: PlayState.Playing } s && s.Position.TotalSeconds > 2);
        player.SetVolume(0.5);
        // 기기로 옮기면 파일이 없는 곡이라 건너뛰고 멈춘다. PC 의 소리는 끊긴다.
        Use();
        Until(() => failed.Count == 1 && player.Status.State == PlayState.Stopped);
        Assert.NotEqual(50, amp.Volume);

        string b = Make("b.ape");
        player.Play([b]);
        Until(() => started.Contains("b.ape"));
        amp.At = 1;
        Until(() => player.Status.Position.TotalSeconds >= 1);
        int n = started.Count;
        player.SetOutput("a", false);
        Until(() => player.Status is { State: PlayState.Playing, Remote: null } && outs.Last!.Exclusive == false);
        Assert.Equal("STOPPED", amp.State);
        Assert.Equal(0.5, player.Status.Volume);
        player.PlayRadio([]);
    }
}

/// <summary>DLNA 앰프 흉내. 재생을 시키면 곡을 가지러 간다. 곡의 끝과 위치는 시험이 정한다.</summary>
sealed class FakeRenderer : IDisposable
{
    readonly HttpListener listener = new();
    readonly HttpClient http = new(new SocketsHttpHandler { UseProxy = false });
    readonly string root;
    public readonly ConcurrentQueue<string> Did = new();
    public readonly HashSet<string> Refuse = [];
    public volatile string? RefuseOnce, Uri, Next, About;
    public volatile string State = "NO_MEDIA_PRESENT";
    public volatile bool Muted, Blocked, Off, Asleep;
    public volatile int Volume = 12;
    public double At;

    public FakeRenderer()
    {
        for (int port = Random.Shared.Next(20000, 40000); ; port++)
            try { listener.Prefixes.Clear(); listener.Prefixes.Add(root = $"http://127.0.0.1:{port}/"); listener.Start(); break; }
            catch (HttpListenerException) { }
        _ = Task.Run(async () => { try { while (true) { var c = await listener.GetContextAsync(); try { Answer(c); } catch (Exception e) when (e is HttpListenerException or InvalidOperationException) { } } } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { } });
    }

    public Uri Location => new(root + "about.xml");
    public string Id => Renderer.Prefix + "uuid:1234";
    public void Dispose() => listener.Close();

    public byte[] Fetch(string url, RangeItemHeaderValue? range = null)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, url);
        if (range != null) ask.Headers.Range = new RangeHeaderValue(range.From, range.To);
        using var r = http.Send(ask);
        Assert.Equal(range == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent, r.StatusCode);
        return r.Content.ReadAsByteArrayAsync().Result;
    }

    /// <summary>지금 곡이 끝났다.</summary>
    public void Finish()
    {
        At = 0;
        if (Next is { Length: > 0 } n) { Uri = n; Next = null; } else State = "STOPPED";
    }

    void Answer(HttpListenerContext c)
    {
        if (Off) { c.Response.Abort(); return; }
        string Service(string n) => $"<service><serviceType>urn:schemas-upnp-org:service:{n}:1</serviceType><controlURL>/{n}</controlURL><SCPDURL>/{n}.xml</SCPDURL></service>";
        string path = c.Request.Url!.AbsolutePath, answer;
        int code = 200;
        if (path == "/about.xml") answer = $"<root xmlns=\"urn:schemas-upnp-org:device-1-0\"><device><UDN>uuid:겉</UDN><deviceList><device><friendlyName>가짜 앰프</friendlyName><UDN>uuid:1234</UDN><serviceList>{Service("AVTransport")}{Service("RenderingControl")}{Service("ConnectionManager")}</serviceList></device></deviceList></device></root>";
        else if (path == "/RenderingControl.xml") answer = "<scpd><stateVariable><name>Volume</name><allowedValueRange><minimum>0</minimum><maximum>100</maximum></allowedValueRange></stateVariable></scpd>";
        else
        {
            string action = Regex.Match(c.Request.Headers["SOAPAction"]!, "#(\\w+)").Groups[1].Value;
            var body = System.Xml.Linq.XDocument.Load(c.Request.InputStream).Descendants().Where(x => !x.HasElements).ToDictionary(x => x.Name.LocalName, x => x.Value);
            string result = "";
            if (Refuse.Contains(action) || RefuseOnce == action) { RefuseOnce = RefuseOnce == action ? null : RefuseOnce; code = 500; }
            else
            {
                if (!action.StartsWith("Get")) Did.Enqueue(action);
                switch (action)
                {
                    case "GetProtocolInfo": result = "<Source/><Sink>http-get:*:audio/mpeg:*,http-get:*:audio/flac:*,http-get:*:audio/wav:*,http-get:*:audio/x-dsf:*</Sink>"; break;
                    case "SetAVTransportURI": (Uri, About, Next, At, State) = (body["CurrentURI"], body["CurrentURIMetaData"], null, 0, "STOPPED"); break;
                    case "SetNextAVTransportURI": Next = body["NextURI"]; break;
                    case "Play": if (Asleep) Asleep = false; else if (Blocked) State = "TRANSITIONING"; else { Fetch(Uri!, new(0, 99)); State = "PLAYING"; } break;
                    case "Pause": State = "PAUSED_PLAYBACK"; break;
                    case "Stop": State = "STOPPED"; break;
                    case "Seek": At = TimeSpan.Parse(body["Target"]).TotalSeconds; break;
                    case "GetTransportInfo": result = $"<CurrentTransportState>{State}</CurrentTransportState>"; break;
                    case "GetPositionInfo": result = $"<TrackURI>{Uri}</TrackURI><RelTime>{TimeSpan.FromSeconds(At):hh\\:mm\\:ss}</RelTime><TrackDuration>NOT_IMPLEMENTED</TrackDuration>"; break;
                    case "GetVolume": result = $"<CurrentVolume>{Volume}</CurrentVolume>"; break;
                    case "GetMute": result = $"<CurrentMute>{(Muted ? 1 : 0)}</CurrentMute>"; break;
                    case "SetVolume": Volume = int.Parse(body["DesiredVolume"]); break;
                    case "SetMute": Muted = body["DesiredMute"] == "1"; break;
                }
            }
            answer = $"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body>{(code == 200 ? $"<u:{action}Response xmlns:u=\"x\">{result}</u:{action}Response>" : "<s:Fault><detail><UPnPError><errorCode>714</errorCode></UPnPError></detail></s:Fault>")}</s:Body></s:Envelope>";
        }
        var b = System.Text.Encoding.UTF8.GetBytes(answer);
        c.Response.StatusCode = code;
        c.Response.OutputStream.Write(b);
        c.Response.Close();
    }
}
