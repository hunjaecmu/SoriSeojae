using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Music.Core.Classical;
using Music.Core.Library;

namespace Music.Core.Popular;

/// <summary>위키백과가 잠시 쉬어 달라고 했다.</summary>
public sealed class BusyException(TimeSpan wait) : HttpRequestException("위키백과가 잠시 쉬어 달라고 함") { public TimeSpan Wait => wait; }

/// <summary>
/// 가수의 소개. 한국어 위키백과의 도입부를 받고, 없으면 영어 위키백과의 것을 받는다. 받은 것은 bios.json 에 두고 다시 받지 않는다.
/// 이름만으로 찾으므로, 음악 하는 사람이라고 적힌 문서만 쓴다.
/// </summary>
public sealed partial class Bios
{
    /// <param name="Article">없으면 찾지 못한 것</param>
    /// <param name="Hidden">다른 사람의 글이라 사용자가 숨겼다.</param>
    sealed record Entry(Article? Article, DateTime Got, bool Hidden = false);

    static readonly TimeSpan Keep = TimeSpan.FromDays(90), KeepNone = TimeSpan.FromDays(14);
    const int Limit = 1300;

    static readonly HttpClient http = new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(8) })
    {
        Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 8 << 20,
        DefaultRequestHeaders = { { "User-Agent", "SoriSeojae" } },
    };

    readonly string file;
    readonly Func<string, CancellationToken, Task<string>> get;
    readonly Func<DateTime> clock;
    readonly ConcurrentDictionary<string, Entry> have = new();
    readonly SemaphoreSlim one = new(1, 1); // 한 번에 하나씩 묻는다
    readonly Lock saving = new();

    /// <param name="get">시험에서 인터넷 대신 쓸 것</param>
    public Bios(string folder, Func<string, CancellationToken, Task<string>>? get = null, Func<DateTime>? clock = null)
    {
        file = Path.Combine(folder, "bios.json");
        this.get = get ?? Get;
        this.clock = clock ?? (() => DateTime.UtcNow);
        try { foreach (var (k, v) in JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file))!) have[k] = v; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException) { /* 없거나 깨졌으면 다시 받는다 */ }
    }

    static async Task<string> Get(string url, CancellationToken cancel)
    {
        using var r = await http.GetAsync(url, cancel).ConfigureAwait(false);
        if (r.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable)
            throw new BusyException(TimeSpan.FromSeconds(Math.Clamp(r.Headers.RetryAfter?.Delta?.TotalSeconds ?? 60, 5, 600)));
        return await r.EnsureSuccessStatusCode().Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
    }

    DateTime rest; // 이때까지는 묻지 않는다

    public bool Hidden(string name) => have.TryGetValue(TextTools.Key(name), out var e) && e.Hidden;

    /// <summary>글을 숨기거나, 숨긴 것을 되돌려 다시 찾게 한다.</summary>
    public void Hide(string name, bool hide)
    {
        if (hide) have[TextTools.Key(name)] = new(null, clock(), true);
        else have.TryRemove(TextTools.Key(name), out _);
        Save();
    }

    /// <summary>묻지 않고 알 수 있으면 참. 글이 없다는 것을 아는 때에도 참이고 article 은 null 이다.</summary>
    public bool Known(string name, out Article? article)
    {
        article = null;
        string key = TextTools.Key(name);
        have.TryGetValue(key, out var e);
        if (e is { Hidden: true }) return true;
        if (Performers.Value.TryGetValue(key, out article)) return true;
        if (e == null || clock() - e.Got > (e.Article == null ? KeepNone : Keep)) return false;
        article = e.Article;
        return true;
    }

    /// <summary>유럽 클래식에 담아 둔 작곡가와 연주자의 글</summary>
    static readonly Lazy<Dictionary<string, Article>> Performers = new(() => Guide.Default.Composers.Select(c => (c.Name, c.Article)).Concat(Guide.Default.Performers.Select(p => (p.Name, p.Article))).Where(x => x.Article != null)
        .SelectMany(x => new[] { x.Name, x.Article!.Title }.Select(n => (Key: TextTools.Key(n), x.Article))).GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First().Article!));

    public static bool Bundled(Article a) => Performers.Value.ContainsValue(a);

    /// <returns>없으면 null. 인터넷에 닿지 않으면 HttpRequestException 이나 시간 초과를 던진다.</returns>
    public async Task<Article?> Find(string name, CancellationToken cancel = default)
    {
        if (Known(name, out var known)) return known;
        string key = TextTools.Key(name);
        await one.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (Known(name, out known)) return known;
            if (rest > clock()) throw new BusyException(rest - clock());
            var found = await Ask(name, cancel).ConfigureAwait(false);
            if (Hidden(name)) return null; // 받는 사이에 숨겼다
            have[key] = new(found, clock());
            Save();
            return found;
        }
        catch (BusyException e) when (Resting(e)) { throw; }
        catch (Exception e) when (Failed(e) && !cancel.IsCancellationRequested && have.TryGetValue(key, out var old) && old.Article != null) { return old.Article; } // 낡은 것이라도 보인다
        finally { one.Release(); }
    }

    bool Resting(BusyException e) { if (rest <= clock()) rest = clock() + e.Wait; return false; }

    /// <summary>인터넷이나 위키백과의 문제로 받지 못한 것</summary>
    public static bool Failed(Exception e) => e is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidDataException;

    async Task<Article?> Ask(string name, CancellationToken cancel)
    {
        var sure = PopGuide.Default.Find(name).Select(x => x.Artist).FirstOrDefault();
        // "마커스워십 (Markers)" 처럼 다른 표기를 덧붙인 이름은 그것을 떼고도 찾는다.
        string bare = Trailing().Replace(name, "").Trim();
        string[] names = bare.Length > 0 && bare != name ? [name, bare] : [name];
        foreach (string lang in new[] { "ko", "en" })
        {
            string? exact = lang == "ko" ? sure?.Ko : sure?.En;
            if (sure != null && exact == null) continue;
            string[] titles = exact != null ? [exact] : [.. names.SelectMany(n => (lang == "ko" ? new[] { "가수", "음악 그룹", "밴드", "음악가" } : ["musician", "singer", "band", "group"]).Select(s => $"{n} ({s})").Append(n))];
            // 한글 이름은 영어판에 없다. 그 대신 "이은미 (1966년)" 처럼 다른 말을 붙여 가른 문서를 찾는다.
            if (lang == "en" && exact == null && names[^1].Any(c => c is >= '가' and <= '힣'))
            {
                string wanted = TextTools.Key(names[^1]);
                var some = await Read("ko", $"generator=search&gsrlimit=8&gsrsearch={Uri.EscapeDataString($"intitle:\"{names[^1].Replace("\"", "")}\" 가수")}", cancel).ConfigureAwait(false);
                return some.Pages.Values.FirstOrDefault(p => p.Musical && p.Text.Length > 0 && TextTools.Key(p.Title.Split(" (")[0]) == wanted) is { } f ? new("ko", f.Title, f.Revision, f.Text) : null;
            }
            var pages = await Pages(lang, titles, cancel).ConfigureAwait(false);
            if (titles.Select(t => pages.GetValueOrDefault(t)).FirstOrDefault(p => p != null && (exact != null || p.Musical)) is not { } page) continue;
            // 영어 이름으로만 찾은 가수도 한국어 문서가 있으면 그것을 보인다.
            if (lang == "en" && page.Korean is { } ko && (await Pages("ko", [ko], cancel).ConfigureAwait(false)).GetValueOrDefault(ko) is { Text.Length: > 0 } k) return new("ko", k.Title, k.Revision, k.Text);
            if (page.Text.Length > 0) return new(lang, page.Title, page.Revision, page.Text);
        }
        return null;
    }

    sealed record Page(string Title, long Revision, string Text, string About, string? Korean) { public bool Musical => IsMusical(About); }

    /// <summary>이름마다 그 이름으로 열리는 문서. 동음이의 문서는 뺀다.</summary>
    async Task<Dictionary<string, Page>> Pages(string lang, string[] titles, CancellationToken cancel)
    {
        string[] fit = [.. titles.Where(t => t.Length is > 0 and < 200 && t.IndexOfAny(['|', '#', '<', '>', '[', ']', '{', '}']) < 0).Distinct()];
        var r = new Dictionary<string, Page>();
        if (fit.Length == 0) return r;
        var (by, to) = await Read(lang, $"redirects=1&titles={Uri.EscapeDataString(string.Join('|', fit))}", cancel).ConfigureAwait(false);
        foreach (string t in fit)
        {
            string n = t;
            for (int i = 0; i < 4 && to.TryGetValue(n, out var next); i++) n = next;
            if (by.TryGetValue(n, out var page)) r[t] = page;
        }
        return r;
    }

    async Task<(Dictionary<string, Page> Pages, Dictionary<string, string> To)> Read(string lang, string which, CancellationToken cancel)
    {
        string url = $"https://{lang}.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&prop=extracts%7Cpageprops%7Cdescription%7Crevisions%7Clanglinks&exintro=1&explaintext=1&exlimit=20&ppprop=disambiguation&rvprop=ids&lllang=ko&lllimit=50&{which}";
        using var doc = JsonDocument.Parse(await get(url, cancel).ConfigureAwait(false));
        var (by, to) = (new Dictionary<string, Page>(), new Dictionary<string, string>());
        if (doc.RootElement.TryGetProperty("error", out _)) throw new InvalidDataException("위키백과의 답을 읽지 못함");
        if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages)) return (by, to); // 찾은 것이 없다
        foreach (string kind in new[] { "normalized", "redirects" })
            if (q.TryGetProperty(kind, out var list)) foreach (var x in list.EnumerateArray()) to[x.GetProperty("from").GetString()!] = x.GetProperty("to").GetString()!;
        foreach (var p in pages.EnumerateArray().OrderBy(p => p.TryGetProperty("index", out var rank) ? rank.GetInt32() : 0)) // 검색은 잘 맞는 차례로
        {
            if (p.TryGetProperty("missing", out _) || p.TryGetProperty("invalid", out _) || p.TryGetProperty("pageprops", out var props) && props.TryGetProperty("disambiguation", out _) || !p.TryGetProperty("revisions", out var rev)) continue;
            string text = p.TryGetProperty("extract", out var x) ? Clean(x.GetString() ?? "") : "";
            string? ko = p.TryGetProperty("langlinks", out var links) ? links.EnumerateArray().Select(l => l.GetProperty("title").GetString()).FirstOrDefault() : null;
            string about = p.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            string title = p.GetProperty("title").GetString()!;
            by[title] = new(title, rev[0].GetProperty("revid").GetInt64(), text, about.Length > 0 ? about : Sentence(text), ko);
        }
        return (by, to);
    }

    static string Sentence(string text) => FirstSentence().Match(text).Value;

    /// <summary>문서를 한 줄로 이른 말이 음악 하는 사람이나 모임인가. 노래, 음반, 영화는 아니다.</summary>
    public static bool IsMusical(string about) => Musician().IsMatch(about) && !Thing().IsMatch(about);

    static string Clean(string s)
    {
        s = Sound().Replace(s, "");
        s = Empty().Replace(s, ""); // 발음이나 소리 파일을 빼면서 남은 빈 괄호
        s = Opening().Replace(s, "(");
        s = Spaces().Replace(s, " ");
        s = Lines().Replace(s, "\n").Trim();
        if (s.Length <= Limit) return s;
        int cut = s.LastIndexOfAny(['\n'], Limit) is var line && line > Limit / 2 ? line : s.LastIndexOf(". ", Limit, StringComparison.Ordinal) + 1;
        return s[..(cut > 200 ? cut : Limit)].Trim();
    }

    void Save()
    {
        lock (saving)
        {
            try
            {
                File.WriteAllText(file + ".new", JsonSerializer.Serialize(have.ToDictionary()));
                File.Move(file + ".new", file, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 다음에 다시 받으면 된다 */ }
        }
    }

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*[\)\]]\s*$")] private static partial Regex Trailing();
    [GeneratedRegex(@"^.*?(?:다\.|(?<![A-Z]|\b(?:Jr|Sr|St|Mr|Ms|Dr))\.(?=\s|$)|$)", RegexOptions.Singleline)] private static partial Regex FirstSentence();
    [GeneratedRegex(@"가수|밴드|음악|래퍼|싱어|듀오|걸 ?그룹|보이 ?그룹|작곡|작사|연주|피아니스트|기타리스트|바이올리니스트|첼리스트|드러머|베이시스트|보컬|합창|중창|악단|악기|관현악|오케스트라|교향|지휘|성악|소프라노|테너|바리톤|색소폰|트럼펫|디스크 자키|DJ|\b(?:sing(?:er|ers|ing)|songwriters?|bands?|music(?:ian|ians|al group)?|rapp?ers?|duo|trio|quartet|quintet|composers?|pianists?|guitarists?|violinists?|cellists?|drummers?|bassists?|vocalists?|saxophonists?|trumpeters?|flautists?|flutists?|organists?|harpists?|conductors?|orchestras?|choirs?|ensembles?|sopranos?|tenors?|baritones?|disc jockeys?|DJs?|record producers?|boy group|girl group|instrumentalists?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Musician();
    [GeneratedRegex(@"(?:노래|음반|앨범|싱글|영화|드라마|소설|만화|장르|갈래|사운드트랙|시상식|축제|잡지|프로그램|방송|회사|레이블|학교)(?:이다\.?|입니다\.?|이며.*|로,?.*)?\s*$|\b(?:songs?|albums?|singles?|EP|films?|movie|soundtracks?|series|novel|genre|festival|magazine|label|company|school|award|fictional)\b(?:\s+(?:by|about|starring|featuring|directed|from|of|in|recorded|released)\b|\s*\(|\s*$|,)|^\d{4}\s.*\b(?:songs?|albums?|singles?|films?)\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Thing();
    [GeneratedRegex(@"[,;]?\s*[^\s,;()]*ˈ[^,;()\n]*")] private static partial Regex Sound(); // 발음 기호
    [GeneratedRegex(@"\s*\(\s*[,;:·\s]*\)")] private static partial Regex Empty();
    [GeneratedRegex(@"\(\s*[,;:]\s*")] private static partial Regex Opening();
    [GeneratedRegex(@"[ \t\u00A0]+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\s*\n\s*")] private static partial Regex Lines();
}
