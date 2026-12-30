using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Music.Core.Network;

/// <summary>기기가 명령을 거절했다. 연결은 되어 있다.</summary>
public sealed class RefusedException(string action, string? code) : InvalidOperationException($"네트워크 기기가 받아들이지 않음 ({action}{(code == null ? "" : $" {code}")})");

/// <summary>기기가 답하지 않는다. 꺼졌거나 네트워크에서 사라졌다.</summary>
public sealed class LostException(string action, string why) : InvalidOperationException($"네트워크 기기가 응답하지 않음 ({action})") { public string Why => why; }

/// <summary>곡을 소개하는 말. 기기의 화면에 보인다.</summary>
public sealed record SongInfo(string Title, string? Artist, string? Album, TimeSpan Duration);

/// <param name="State">PLAYING, PAUSED_PLAYBACK, STOPPED, TRANSITIONING, NO_MEDIA_PRESENT</param>
public sealed record RemoteState(string State, string Uri, double Seconds, double Length);

/// <summary>같은 네트워크의 재생 기기를 찾는다.</summary>
/// <param name="locate">시험에서 네트워크를 뒤지는 대신 쓸 것. 기기 설명서의 주소들을 돌려준다.</param>
public sealed class Renderers(Func<CancellationToken, Task<IReadOnlyCollection<Uri>>>? locate = null)
{
    const string Wanted = "urn:schemas-upnp-org:device:MediaRenderer:1";

    public async Task<IReadOnlyList<Renderer>> Search(CancellationToken cancel = default)
    {
        var found = await Task.WhenAll((await (locate ?? Locate)(cancel).ConfigureAwait(false)).Select(async u =>
        {
            try { return await Renderer.Read(u, cancel).ConfigureAwait(false); }
            catch (Exception e) when (e is HttpRequestException or XmlException or OperationCanceledException or InvalidDataException or UriFormatException or SocketException) { return null; } // 기기가 아니거나 막 꺼졌다
        })).ConfigureAwait(false);
        return found.OfType<Renderer>().DistinctBy(r => r.Id).OrderBy(r => r.Name, StringComparer.CurrentCulture).ToArray();
    }

    public async Task<Renderer?> Find(string id, CancellationToken cancel = default)
    {
        for (int i = 0; i < 2; i++) // 묻는 말이 네트워크에서 사라질 때가 있다
            if ((await Search(cancel).ConfigureAwait(false)).FirstOrDefault(r => r.Id == id) is { } r) return r;
        return null;
    }

    static async Task<IReadOnlyCollection<Uri>> Locate(CancellationToken cancel)
    {
        var found = new ConcurrentDictionary<Uri, bool>();
        var locals = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.SupportsMulticast)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray();
        await Task.WhenAll(locals.Select(async local =>
        {
            using var end = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            end.CancelAfter(2500);
            try
            {
                using var udp = new UdpClient(new IPEndPoint(local, 0));
                var ask = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {Wanted}\r\n\r\n");
                var to = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                await udp.SendAsync(ask, to, end.Token).ConfigureAwait(false);
                await udp.SendAsync(ask, to, end.Token).ConfigureAwait(false);
                while (true)
                {
                    var got = await udp.ReceiveAsync(end.Token).ConfigureAwait(false);
                    var m = Regex.Match(Encoding.ASCII.GetString(got.Buffer), @"^location:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                    // 답한 기기 자신의 주소만 믿는다.
                    if (m.Success && Uri.TryCreate(m.Groups[1].Value, UriKind.Absolute, out var u) && u.Scheme == "http" && u.Host == got.RemoteEndPoint.Address.ToString()) found[u] = true;
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException) { /* 다 기다렸거나 쓸 수 없는 연결 */ }
        })).ConfigureAwait(false);
        return [.. found.Keys];
    }
}

/// <summary>DLNA 재생 기기 하나. 명령은 답이 올 때까지 기다린다. 답이 없으면 <see cref="LostException"/>.</summary>
public sealed class Renderer
{
    public const string Prefix = "dlna:";
    public const string Features = "DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000";
    static readonly HttpClient http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(3) }) { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 1 << 20 };

    static readonly Dictionary<string, string[]> mimes = new()
    {
        [".flac"] = ["audio/flac", "audio/x-flac"], [".mp3"] = ["audio/mpeg", "audio/mp3"], [".m4a"] = ["audio/mp4", "audio/m4a", "audio/x-m4a"],
        [".wav"] = ["audio/wav", "audio/x-wav", "audio/wave"], [".wma"] = ["audio/x-ms-wma"], [".ogg"] = ["audio/ogg", "application/ogg", "audio/x-ogg"],
        // DSD 는 받는다고 하는 기기에도 그대로 보내지 않는다. Denon CEOL 은 DSD128 을 받다가 스스로 다시 켜졌다.
    };

    readonly Dictionary<string, (string Type, Uri Control, Uri Description)> services;
    HashSet<string>? takes;
    int volumeMax = 100;

    Renderer(string id, string name, IPAddress address, Dictionary<string, (string, Uri, Uri)> services) => (Id, Name, Address, this.services) = (id, name, address, services);

    public string Id { get; }
    public string Name { get; }
    public IPAddress Address { get; }

    static XDocument Parse(string xml)
    {
        using var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(r);
    }

    static string? Value(XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim();

    internal static async Task<Renderer?> Read(Uri location, CancellationToken cancel)
    {
        var doc = Parse(await http.GetStringAsync(location, cancel).ConfigureAwait(false));
        foreach (var d in doc.Descendants().Where(x => x.Name.LocalName == "device"))
        {
            var services = new Dictionary<string, (string, Uri, Uri)>();
            foreach (var s in d.Elements().Where(x => x.Name.LocalName == "serviceList").Elements())
                if (Value(s, "serviceType")?.Split(':') is { Length: 5 } type && Value(s, "controlURL") is { } c)
                {
                    Uri control = new(location, c), about = new(location, Value(s, "SCPDURL") ?? "");
                    if (control.Host == location.Host && about.Host == location.Host) services[type[3]] = (string.Join(':', type), control, about);
                }
            if (!services.ContainsKey("AVTransport") || Value(d, "UDN") is not { Length: > 0 } id) continue;
            return new(Prefix + id, Value(d, "friendlyName") is { Length: > 0 } n ? n : location.Host, IPAddress.Parse(location.Host), services);
        }
        return null;
    }

    /// <summary>받는 형식과 음량의 눈금을 묻는다. 쓰기 시작할 때 한 번 부른다.</summary>
    public void Prepare()
    {
        takes = [];
        if (services.ContainsKey("ConnectionManager"))
            try
            {
                foreach (var p in Call("ConnectionManager", "GetProtocolInfo").GetValueOrDefault("Sink", "").Split(','))
                    if (p.Trim().Split(':') is { Length: >= 3 } f && f[0] is "http-get" or "*") takes.Add(p.Trim().Split(':')[2].Split(';')[0].ToLowerInvariant());
            }
            catch (RefusedException) { /* 모르면 흔한 형식만 그대로 보낸다 */ }
        if (HasVolume)
            try
            {
                using var a = http.Send(new(HttpMethod.Get, services["RenderingControl"].Description));
                using var r = new StreamReader(a.Content.ReadAsStream());
                var v = Parse(r.ReadToEnd()).Descendants().FirstOrDefault(x => x.Name.LocalName == "stateVariable" && Value(x, "name") == "Volume");
                if (int.TryParse(v?.Descendants().FirstOrDefault(x => x.Name.LocalName == "maximum")?.Value, out int max) && max > 0) volumeMax = max;
            }
            catch (Exception e) when (e is HttpRequestException or XmlException or OperationCanceledException or IOException) { /* 100 으로 본다 */ }
    }

    /// <summary>파일을 그대로 보낼 때의 형식 이름. 기기가 받지 않으면 null 이고 WAV 로 바꿔 보낸다.</summary>
    public string? Takes(string path)
    {
        if (!mimes.TryGetValue(Path.GetExtension(path).ToLowerInvariant(), out var names)) return null;
        if (takes is not { Count: > 0 }) return names[0] is "audio/flac" or "audio/mpeg" or "audio/wav" ? names[0] : null;
        return names.FirstOrDefault(takes.Contains) ?? (takes.Contains("*") || takes.Contains("audio/*") ? names[0] : null);
    }

    public string Wav => mimes[".wav"].FirstOrDefault(m => takes?.Contains(m) == true) ?? "audio/wav";

    static readonly XNamespace didl = "urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/", dc = "http://purl.org/dc/elements/1.1/", upnp = "urn:schemas-upnp-org:metadata-1-0/upnp/";

    static string About(string uri, string mime, SongInfo s) => new XElement(didl + "DIDL-Lite", new XAttribute(XNamespace.Xmlns + "dc", dc), new XAttribute(XNamespace.Xmlns + "upnp", upnp),
        new XElement(didl + "item", new XAttribute("id", "1"), new XAttribute("parentID", "0"), new XAttribute("restricted", "1"),
            new XElement(dc + "title", Clean(s.Title)),
            s.Artist is { Length: > 0 } a ? new object[] { new XElement(dc + "creator", Clean(a)), new XElement(upnp + "artist", Clean(a)) } : null,
            s.Album is { Length: > 0 } l ? new XElement(upnp + "album", Clean(l)) : null,
            new XElement(upnp + "class", "object.item.audioItem.musicTrack"),
            new XElement(didl + "res", new XAttribute("protocolInfo", $"http-get:*:{mime}:{Features}"), s.Duration > TimeSpan.Zero ? new XAttribute("duration", Time(s.Duration) + ".000") : null, uri))).ToString(SaveOptions.DisableFormatting);

    static string Clean(string s) => string.Concat(s.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)));
    static string Time(TimeSpan t) => $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    static double Seconds(string? s) => TimeSpan.TryParse(s?.Trim().Split('.')[0], CultureInfo.InvariantCulture, out var t) && s!.Contains(':') ? t.TotalSeconds : 0;

    public void SetUri(string uri, string mime, SongInfo s) => Transport("SetAVTransportURI", ("CurrentURI", uri), ("CurrentURIMetaData", About(uri, mime, s)));
    /// <summary>지금 곡이 끝나면 쉬지 않고 이을 곡</summary>
    public void SetNext(string uri, string mime, SongInfo s) => Transport("SetNextAVTransportURI", ("NextURI", uri), ("NextURIMetaData", About(uri, mime, s)));
    public void ClearNext() => Transport("SetNextAVTransportURI", ("NextURI", ""), ("NextURIMetaData", ""));
    public void Play() => Transport("Play", ("Speed", "1"));
    public void Pause() => Transport("Pause");
    public void Stop() => Transport("Stop");
    public void Seek(double seconds) => Transport("Seek", ("Unit", "REL_TIME"), ("Target", Time(TimeSpan.FromSeconds(seconds))));

    public RemoteState Poll()
    {
        string state = Transport("GetTransportInfo").GetValueOrDefault("CurrentTransportState", "");
        var p = Transport("GetPositionInfo");
        return new(state, p.GetValueOrDefault("TrackURI", ""), Seconds(p.GetValueOrDefault("RelTime")), Seconds(p.GetValueOrDefault("TrackDuration")));
    }

    public bool HasVolume => services.ContainsKey("RenderingControl");
    /// <summary>0~1. 기기의 음량 눈금 그대로다.</summary>
    public (double Volume, bool Muted) Sound()
    {
        double v = int.TryParse(Call("RenderingControl", "GetVolume", ("InstanceID", "0"), ("Channel", "Master")).GetValueOrDefault("CurrentVolume"), out int n) ? Math.Clamp(n / (double)volumeMax, 0, 1) : 0;
        bool muted = false;
        try { muted = Call("RenderingControl", "GetMute", ("InstanceID", "0"), ("Channel", "Master")).GetValueOrDefault("CurrentMute") is "1" or "true"; } catch (RefusedException) { }
        return (v, muted);
    }
    public void SetVolume(double v) => Call("RenderingControl", "SetVolume", ("InstanceID", "0"), ("Channel", "Master"), ("DesiredVolume", $"{Math.Round(Math.Clamp(v, 0, 1) * volumeMax)}"));
    public void SetMuted(bool on) => Call("RenderingControl", "SetMute", ("InstanceID", "0"), ("Channel", "Master"), ("DesiredMute", on ? "1" : "0"));

    Dictionary<string, string> Transport(string action, params (string, string)[] args) => Call("AVTransport", action, [("InstanceID", "0"), .. args]);

    Dictionary<string, string> Call(string service, string action, params (string Name, string Value)[] args)
    {
        var (type, control, _) = services[service];
        XNamespace s = "http://schemas.xmlsoap.org/soap/envelope/", u = type;
        string body = "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + new XElement(s + "Envelope", new XAttribute(XNamespace.Xmlns + "s", s), new XAttribute(s + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(s + "Body", new XElement(u + action, new XAttribute(XNamespace.Xmlns + "u", u), args.Select(a => new XElement(a.Name, a.Value))))).ToString(SaveOptions.DisableFormatting);
        using var ask = new HttpRequestMessage(HttpMethod.Post, control) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
        ask.Headers.TryAddWithoutValidation("SOAPAction", $"\"{type}#{action}\"");
        XDocument? answer = null;
        bool good;
        try
        {
            using var r = http.Send(ask);
            good = r.IsSuccessStatusCode;
            using var text = new StreamReader(r.Content.ReadAsStream());
            try { answer = Parse(text.ReadToEnd()); } catch (XmlException) { /* 답이 비었다 */ }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { throw new LostException(action, e.Message); }
        if (!good) throw new RefusedException(action, answer?.Descendants().FirstOrDefault(x => x.Name.LocalName == "errorCode")?.Value);
        var map = new Dictionary<string, string>();
        foreach (var x in answer?.Descendants().FirstOrDefault(x => x.Name.LocalName == action + "Response")?.Elements() ?? []) map[x.Name.LocalName] = x.Value;
        return map;
    }
}
