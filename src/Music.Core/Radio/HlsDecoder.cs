using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Music.Core.Playback;

namespace Music.Core.Radio;

/// <summary>HLS 방송(m3u8). 새로 올라오는 조각을 미리 받아 두고 차례로 이어 소리로 바꾼다.</summary>
sealed class HlsDecoder : Decoder
{
    sealed record Piece(byte[]? Header, byte[] Data);

    const double Ahead = 12;     // 이만큼 앞에서부터 시작해야 다음 조각이 올라올 때까지 끊기지 않는다
    const int Most = 64 << 20;   // 조각 하나가 이보다 클 수는 없다
    const int Patience = 20_000; // 목록을 이만큼 받지 못하면 끊긴 것으로 본다

    readonly HttpClient http;
    readonly CancellationTokenSource stop;
    readonly BlockingCollection<Piece> pieces = new(4);
    readonly Unwrap unwrap = new();
    readonly List<int> sound = [];
    AacDecoder? aac;
    (int Rate, int Channels) kind;
    int soundAt, rate;
    byte[]? header;
    bool ended;

    public HlsDecoder(HttpClient http, Uri url, string list, CancellationToken cancel)
    {
        this.http = http;
        stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        _ = Task.Run(() => Load(url, list));
        try { if (!Fill()) throw new InvalidDataException("소리가 없는 방송입니다."); }
        catch { Dispose(); throw; }
    }

    public override int SampleRate => rate;
    public override long Length => 0;
    public override bool Live => true;
    public override void Seek(long frame) { }
    public override void Cancel() => stop.Cancel();

    public override int Read(Span<int> buffer)
    {
        if (soundAt == sound.Count && !Fill()) return 0;
        int n = Math.Min(buffer.Length / 2, (sound.Count - soundAt) / 2);
        CollectionsMarshal.AsSpan(sound).Slice(soundAt, n * 2).CopyTo(buffer);
        soundAt += n * 2;
        return n;
    }

    /// <summary>다음 소리를 만든다. 방송이 끝났거나 샘플레이트가 바뀌었으면 false</summary>
    bool Fill()
    {
        if (ended) return false;
        sound.Clear();
        soundAt = 0;
        while (sound.Count == 0)
        {
            if (!unwrap.Next(out var frame))
            {
                if (!Take(out var piece)) return !(ended = true);
                if (piece.Header != null && piece.Header != header) unwrap.Begin(header = piece.Header);
                unwrap.Add(piece.Data);
                continue;
            }
            if (aac == null || kind != (unwrap.Rate, unwrap.Channels))
            {
                aac?.Dispose();
                kind = (unwrap.Rate, unwrap.Channels);
                aac = new AacDecoder(kind.Rate, kind.Channels == 7 ? 8 : Math.Max(1, kind.Channels));
            }
            try { aac.Decode(frame, sound); }
            catch (COMException) { aac.Dispose(); aac = null; sound.Clear(); } // 깨진 프레임은 버리고 다음부터 다시 잇는다
        }
        if (rate == 0) rate = aac!.SampleRate;
        if (rate == aac!.SampleRate) return true;
        sound.Clear();
        return !(ended = true);
    }

    bool Take(out Piece piece)
    {
        try { return pieces.TryTake(out piece!, Timeout.Infinite, stop.Token); }
        catch (OperationCanceledException) { piece = null!; if (failure != null) throw failure; return false; }
    }

    volatile Exception? failure;

    // ── 받는 쪽 ──────────────────────────────────────────

    async Task Load(Uri url, string list)
    {
        try
        {
            if (Choose(url, list) is { } inner)
            {
                url = inner;
                (url, list) = await Text(url);
            }
            long next = -1, lastGood = Environment.TickCount64;
            Uri? map = null;
            byte[]? mapData = null;
            while (true)
            {
                var p = new HlsList(url, list);
                if (p.Items.Count > 0)
                {
                    // 처음이거나, 너무 늦어 지나갔거나, 방송이 번호를 새로 매겼으면 끝 가까이에서 시작한다.
                    long first = p.Items[0].Number, last = p.Items[^1].Number;
                    if (next < 0 || next < first || next > last + 1)
                    {
                        int i = p.Items.Count - 1;
                        for (double s = p.Items[i].Seconds; i > 0 && (s < Ahead || i > p.Items.Count - 2); s += p.Items[i].Seconds) i--;
                        next = p.Ended ? first : p.Items[i].Number;
                    }
                    foreach (var item in p.Items.Where(x => x.Number >= next))
                    {
                        if (item.Map != map) { mapData = item.Map == null ? null : await Bytes(item.Map); map = item.Map; }
                        try { pieces.Add(new(mapData, await Bytes(item.Url)), stop.Token); }
                        catch (Exception e) when (!stop.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException) { /* 받지 못한 조각은 건너뛴다 */ }
                        next = item.Number + 1;
                    }
                }
                if (p.Ended) { pieces.CompleteAdding(); return; }
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(p.Target / 2, 1, 5)), stop.Token);
                for (int wait = 500; ; wait *= 2)
                {
                    try { (url, list) = await Text(url); lastGood = Environment.TickCount64; break; }
                    catch (Exception e) when (!stop.IsCancellationRequested && Environment.TickCount64 - lastGood < Patience && e is HttpRequestException or IOException or OperationCanceledException) { await Task.Delay(wait, stop.Token); }
                }
            }
        }
        catch (Exception e)
        {
            if (!stop.IsCancellationRequested) failure = e;
            try { stop.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    async Task<(Uri, string)> Text(Uri url)
    {
        var (at, data) = await Get(url);
        return (at, System.Text.Encoding.UTF8.GetString(data).TrimStart('\uFEFF'));
    }

    async Task<byte[]> Bytes(Uri url) => (await Get(url)).Data;

    /// <summary>끝까지 받는다. 보내다가 도중에 멎는 서버가 있어, 한동안 아무것도 오지 않으면 처음부터 한 번 더 받는다.</summary>
    async Task<(Uri At, byte[] Data)> Get(Uri url)
    {
        for (int tries = 0; ; tries++)
        {
            var quiet = TimeSpan.FromSeconds(tries == 0 ? 3 : 8);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            limit.CancelAfter(quiet);
            try
            {
                using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                r.EnsureSuccessStatusCode();
                await using var s = await r.Content.ReadAsStreamAsync(limit.Token);
                using var all = new MemoryStream();
                var b = new byte[32768];
                for (int n; (n = await s.ReadAsync(b, limit.Token)) > 0; limit.CancelAfter(quiet))
                {
                    all.Write(b, 0, n);
                    if (all.Length > Most) throw new NotSupportedException("지원하지 않는 형식의 방송입니다."); // 목록에 끝없는 소리를 적어 둔 곳
                }
                return (r.RequestMessage!.RequestUri!, all.ToArray());
            }
            catch (Exception e) when (tries == 0 && !stop.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException) { if (e is not OperationCanceledException) await Task.Delay(700, stop.Token); }
        }
    }

    /// <summary>음질별 목록이면 그 가운데 하나를 고른다. 화면이 함께 오는 방송이면 자료가 가장 적은 것, 소리뿐이면 가장 좋은 것</summary>
    public static Uri? Choose(Uri at, string list)
    {
        var all = new List<(Uri Url, long Rate, bool Video, string? Sound)>();
        var sounds = new Dictionary<string, Uri>();
        string? info = null;
        foreach (var line in HlsList.Lines(list))
        {
            if (line.StartsWith("#EXT-X-MEDIA:") && HlsList.Attribute(line, "TYPE") == "AUDIO" && HlsList.Attribute(line, "URI") is { } u) sounds.TryAdd(HlsList.Attribute(line, "GROUP-ID") ?? "", new Uri(at, u));
            else if (line.StartsWith("#EXT-X-STREAM-INF:")) info = line;
            else if (line[0] != '#' && info != null)
            {
                _ = long.TryParse(HlsList.Attribute(info, "BANDWIDTH"), out long rate);
                all.Add((new Uri(at, line), rate, HlsList.Attribute(info, "RESOLUTION") != null, HlsList.Attribute(info, "AUDIO")));
                info = null;
            }
        }
        if (all.Count == 0) return null;
        var pick = all.Any(x => !x.Video) ? all.Where(x => !x.Video).MaxBy(x => x.Rate) : all.MinBy(x => x.Rate);
        return pick.Sound != null && sounds.TryGetValue(pick.Sound, out var only) ? only : pick.Url;
    }

    public override void Dispose()
    {
        stop.Cancel();
        aac?.Dispose();
        aac = null;
    }
}

/// <summary>조각 목록 한 장</summary>
sealed class HlsList
{
    public sealed record Item(long Number, double Seconds, Uri Url, Uri? Map);

    public List<Item> Items { get; } = [];
    public double Target { get; } = 6;
    public bool Ended { get; }

    public HlsList(Uri at, string text)
    {
        long number = 0;
        double seconds = 0;
        Uri? map = null;
        foreach (var line in Lines(text))
        {
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:")) _ = long.TryParse(line[22..], out number);
            else if (line.StartsWith("#EXT-X-TARGETDURATION:")) Target = Number(line[22..], 6);
            else if (line.StartsWith("#EXTINF:")) seconds = Number(line[8..].Split(',')[0], Target);
            else if (line.StartsWith("#EXT-X-MAP:")) map = Attribute(line, "URI") is { } u ? new Uri(at, u) : null;
            else if (line.StartsWith("#EXT-X-KEY:") && Attribute(line, "METHOD") is not (null or "NONE")) throw new NotSupportedException("암호가 걸린 방송은 들을 수 없습니다.");
            else if (line.StartsWith("#EXT-X-BYTERANGE:")) throw new NotSupportedException("지원하지 않는 형식의 방송입니다.");
            else if (line == "#EXT-X-ENDLIST") Ended = true;
            else if (line[0] != '#') Items.Add(new(number++, seconds, new Uri(at, line), map));
        }
    }

    static double Number(string s, double other) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : other;

    public static IEnumerable<string> Lines(string text) => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

    /// <summary>이름=값 이나 이름="값". 따옴표 안의 쉼표는 값에 든 것이다.</summary>
    public static string? Attribute(string line, string name)
    {
        for (int i = line.IndexOf(':') + 1; i > 0 && i < line.Length;)
        {
            int eq = line.IndexOf('=', i);
            if (eq < 0) return null;
            bool quoted = eq + 1 < line.Length && line[eq + 1] == '"';
            int from = quoted ? eq + 2 : eq + 1, to = line.IndexOf(quoted ? '"' : ',', Math.Min(from, line.Length));
            if (to < 0) to = line.Length;
            if (line[i..eq].Trim() == name) return line[from..to];
            i = line.IndexOf(',', Math.Min(to, line.Length)) + 1;
        }
        return null;
    }
}
