using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Music.Core.Radio;

/// <summary>편성표의 한 프로그램. 시각은 한국 시각이다.</summary>
public sealed record Airing(DateTime Start, DateTime End, string Title);

/// <summary>방송국 누리집의 편성표. 한 편성표는 하루에 한 번만 받아 파일에 두고 쓴다.</summary>
public sealed class Schedules
{
    /// <param name="From">방송 날짜의 0시부터 센 분. 새벽 방송을 앞날에 이어 적는 곳이 많아 1440을 넘을 수 있다.</param>
    sealed record Entry(int From, string Title);

    sealed record Source(Func<DateOnly, string> Url, Func<string, DateOnly, Dictionary<DateOnly, List<Entry>>> Read);

    const string T = @"(?<t>\d\d:\d\d)", Gap = @"(?:(?!\d\d:\d\d).)*?";
    const string Cbs = $@"class=""time"">\s*{T}{Gap}class=""program[^>]*>(?<n>.*?)(?:<div|</div>)";
    const string Tbs = $@"<td>\s*(?:<a[^>]*>)?\s*{T}\s*(?:</a>)?\s*</td>\s*<td class=""tleft"">(?<n>.*?)</td>";

    static readonly Dictionary<string, Source> sources = new()
    {
        ["cbs-fm"] = new(d => $"https://www.cbs.co.kr/schedule?type=fm&date={d:yyyyMMdd}", Week(Cbs, @"data-fulldate=""(\d{8})"">\s*<ul")),
        ["cbs-joy4u"] = new(d => $"https://www.cbs.co.kr/schedule?type=joy4u&date={d:yyyyMMdd}", Week(Cbs, @"data-fulldate=""(\d{8})"">\s*<ul")),
        ["tbs-fm"] = new(d => $"https://tbs.seoul.kr/fm/schedule.do?onDate={d:yyyyMMdd}", Page(Tbs)),
        ["tbs-efm"] = new(d => $"https://tbs.seoul.kr/eFm/schedule.do?onDate={d:yyyyMMdd}", Page(Tbs, @"\s+\d+(?=\s*\(Rerun\)|$)")),
        ["ifm"] = new(d => $"https://www.ifm.kr/schedule?date={d:yyyy-MM-dd}", Page($@"class=""first time"">\s*{T}\s*</td>{Gap}class=""position-relative""[^>]*>(?<n>.*?)</div>")),
        ["obs"] = new(d => $"https://www.obs.co.kr/schedule/?type=radio&year={d:yyyy}&month={d:MM}&day={d:dd}", Page($@"class=""first time"">\s*{T}\s*</td>{Gap}class=""ft_01""[^>]*>\s*<div[^>]*>(?<n>.*?)</div>")),
    };

    public static IReadOnlyCollection<string> Sources => sources.Keys;

    static readonly HttpClient http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(8) })
    {
        Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 << 20,
        DefaultRequestHeaders = { { "User-Agent", "SoriSeojae" } },
    };

    static readonly TimeSpan Again = TimeSpan.FromMinutes(30); // 받지 못한 편성표는 이만큼 지나야 다시 묻는다

    readonly string file;
    readonly Func<string, CancellationToken, Task<string>> get;
    readonly Func<DateTime> clock;
    readonly TimeSpan pause;
    readonly ConcurrentDictionary<string, List<Entry>> days = new();
    readonly ConcurrentDictionary<string, DateTime> failed = new();
    Task running = Task.CompletedTask;

    /// <param name="get">시험에서 인터넷 대신 쓸 것</param>
    /// <param name="pause">같은 누리집에 잇달아 물을 때 쉬는 시간</param>
    public Schedules(string folder, Func<string, CancellationToken, Task<string>>? get = null, Func<DateTime>? clock = null, TimeSpan? pause = null)
    {
        file = Path.Combine(folder, "schedule.json");
        this.get = get ?? http.GetStringAsync;
        this.clock = clock ?? (() => DateTime.UtcNow.AddHours(9));
        this.pause = pause ?? TimeSpan.FromSeconds(5);
        try { foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, List<Entry>>>(File.ReadAllText(file))!) days[k] = v; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException) { /* 없거나 깨졌으면 다시 받는다 */ }
    }

    public DateTime Now => clock();

    static string Key(string source, DateOnly day) => $"{source} {day:yyyy-MM-dd}";

    /// <summary>오늘 0시부터 24시까지 걸친 방송. 받지 못했으면 비어 있다.</summary>
    public IReadOnlyList<Airing> Today(string source)
    {
        var today = DateOnly.FromDateTime(Now);
        var all = new[] { today.AddDays(-1), today }.SelectMany(d => days.GetValueOrDefault(Key(source, d), []).Select(e => (Start: At(d, e.From), e.Title))).OrderBy(x => x.Start).ToArray();
        DateTime from = At(today, 0), until = At(today, 1440);
        var result = new List<Airing>();
        for (int i = 0; i < all.Length; i++)
        {
            var next = i + 1 < all.Length ? all[i + 1].Start : (DateTime?)null;
            // 끝나는 시각은 적혀 있지 않아 다음 방송까지로 본다. 다음도 없으면 그날의 끝까지다. 앞날의 마지막 방송이 오늘까지 이어진다고 넘겨짚지 않는다.
            var end = next ?? At(DateOnly.FromDateTime(all[i].Start), 1440);
            if (end > from && all[i].Start < until && end > all[i].Start) result.Add(new(all[i].Start, end, all[i].Title));
        }
        // 오늘 것을 받지 못했으면 앞날의 새벽 방송만 남는데, 그것을 오늘 편성표라고 보이지 않는다.
        return days.ContainsKey(Key(source, today)) ? result : [];
    }

    static DateTime At(DateOnly d, int minutes) => d.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes);

    /// <summary>아직 없는 오늘의 편성표를 받는다. 하나를 받을 때마다 알린다(다른 스레드에서).</summary>
    public Task Refresh(Action changed, CancellationToken cancel = default) => running.IsCompleted ? running = Task.Run(() => Load(changed, cancel), CancellationToken.None) : running;

    async Task Load(Action changed, CancellationToken cancel)
    {
        var today = DateOnly.FromDateTime(Now);
        var want = sources.Select(s => (Name: s.Key, Source: s.Value, Day: today))
            .Where(x => !days.ContainsKey(Key(x.Name, x.Day)) && !(failed.TryGetValue(Key(x.Name, x.Day), out var at) && Now - at < Again)).ToArray();
        if (want.Length == 0) return;
        await Task.WhenAll(want.GroupBy(x => new Uri(x.Source.Url(x.Day)).Host).Select(async host =>
        {
            bool first = true;
            foreach (var (name, source, day) in host)
            {
                if (days.ContainsKey(Key(name, day))) continue; // 앞서 받은 한 주치에 들어 있었다
                try
                {
                    if (!first) await Task.Delay(pause, cancel).ConfigureAwait(false);
                    first = false;
                    var read = source.Read(await get(source.Url(day), cancel).ConfigureAwait(false), day);
                    // 앞날의 것은 바뀔 수 있으니 그날 다시 받는다.
                    foreach (var (d, list) in read) if (d <= today && d >= today.AddDays(-1) && list.Count >= 5) days[Key(name, d)] = list;
                    if (!days.ContainsKey(Key(name, day))) throw new InvalidDataException("편성표를 읽지 못함");
                    changed();
                }
                catch (Exception) when (!cancel.IsCancellationRequested) { failed[Key(name, day)] = Now; } // 누리집이 바뀌었거나 닿지 않는다. 비워 둔다
                catch (OperationCanceledException) { return; }
            }
        })).ConfigureAwait(false);
        Save(today);
    }

    void Save(DateOnly today)
    {
        foreach (var k in days.Keys) if (string.CompareOrdinal(k[^10..], today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) < 0) days.TryRemove(k, out _);
        try
        {
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(days.ToDictionary()));
            File.Move(file + ".new", file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 다음에 켤 때 다시 받으면 된다 */ }
    }

    // ── 읽기 ─────────────────────────────────────────────

    static Func<string, DateOnly, Dictionary<DateOnly, List<Entry>>> Page(string item, string? tail = null) => (text, day) => new() { [day] = Items(Bare(text), item, tail) };

    /// <summary>한 주치가 날짜를 단 묶음으로 들어 있는 곳</summary>
    static Func<string, DateOnly, Dictionary<DateOnly, List<Entry>>> Week(string item, string head) => (text, _) =>
    {
        text = Bare(text);
        var heads = Regex.Matches(text, head);
        var r = new Dictionary<DateOnly, List<Entry>>();
        for (int i = 0; i < heads.Count; i++)
            if (DateOnly.TryParseExact(heads[i].Groups[1].Value, "yyyyMMdd", out var d)) r[d] = Items(text[heads[i].Index..(i + 1 < heads.Count ? heads[i + 1].Index : text.Length)], item, null);
        return r;
    };

    static string Bare(string html) => Regex.Replace(html, @"<!--.*?-->|<script.*?</script>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);

    static List<Entry> Items(string html, string item, string? tail) => Tidy(Regex.Matches(html, item, RegexOptions.Singleline).Select(m => (Minutes(m.Groups["t"].Value), m.Groups["n"].Value)), tail);

    static int Minutes(string s) { s = s.Replace(":", ""); return int.Parse(s[..2]) * 60 + int.Parse(s[2..4]); }

    /// <summary>자정을 넘긴 시각을 이어 세고, "1부, 2부"로 나뉜 방송을 하나로 합친다.</summary>
    static List<Entry> Tidy(IEnumerable<(int From, string Title)> items, string? tail)
    {
        var r = new List<Entry>();
        int add = 0, before = -1;
        foreach (var (f, raw) in items)
        {
            int from = f + add;
            if (from < before) { add += 1440; from += 1440; }
            before = from;
            string title = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(raw, "<[^>]+>", " ")), @"\s+", " ").Trim();
            string whole = Regex.Replace(title, @"\s*\d+(\s*,\s*\d+)*\s*부(\s*,\s*\d+\s*부)*$|(?<=^뉴스)\(\d\d:\d\d\)$", "");
            if (tail != null) whole = Regex.Replace(whole, tail, "");
            if (whole.Length > 0) title = whole;
            if (title.Length == 0) continue;
            if (r.Count == 0 || r[^1].Title != title) r.Add(new(from, title));
        }
        return r;
    }
}
