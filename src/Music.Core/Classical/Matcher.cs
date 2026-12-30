using System.Text.RegularExpressions;
using Music.Core.Library;

namespace Music.Core.Classical;

/// <summary>곡이 어느 작곡가의 어느 작품인지. 작품을 모르면 작곡가만 있다.</summary>
public readonly record struct Match(Composer Composer, Work? Work);

/// <summary>
/// 제목, 작곡가 태그, 앨범과 폴더 이름을 보고 곡을 작품에 잇는다.
/// 틀리게 잇는 것보다 못 잇는 편이 낫다. 확실하지 않으면 잇지 않는다.
/// </summary>
public sealed partial class Matcher
{
    sealed record Rule(string[] All, Work Work, bool Weak, bool Numbered, HashSet<string> Kinds);
    sealed record Known(Composer Composer, Rule[] Rules);

    readonly Known[] composers;
    readonly (Performer Performer, string[] Words)[] performers;

    public Matcher(Guide guide)
    {
        var works = guide.Works.ToLookup(w => w.Composer);
        composers = guide.Composers.Select(c => new Known(c, works[c.Key].SelectMany(w => w.Words.Select(x => new Rule(x.TrimStart('~').Split('+'), w, x.StartsWith('~'), Catalogue().IsMatch(x), Kinds(string.Join(" ", w.Words))))).ToArray())).ToArray();
        performers = guide.Performers.Select(p => (p, p.Words)).ToArray();
    }

    /// <param name="composer">작곡가 태그. 없으면 null</param>
    public Match? Find(string title, string? artist, string album, string? albumArtist, string path, string? composer)
    {
        string t = Words.Normalize(title.Contains(' ') ? title : Apart().Replace(Split(title), " ")), a = Words.Normalize(artist ?? ""), al = Words.Normalize(album), aa = Words.Normalize(albumArtist ?? ""), tag = Words.Normalize(composer ?? "");
        string folder = Words.Normalize(Split(Path.GetFileName(Path.GetDirectoryName(path)) ?? ""));

        // 목록에 없는 작곡가의 곡
        if (strangers.Any(x => t.StartsWith($" {x} ", StringComparison.Ordinal))) return null;

        var folderNames = Named(folder).Select(x => x.Known).ToArray();

        // 작품 번호가 주인을 말해 주면 앨범 이름보다 그것을 믿는다. "Bach - Vivaldi: Magnificat" 앨범의 RV 610 은 비발디의 곡이다.
        if (Owner(t) is { } owner) return new(owner.Composer, Best(owner, t) is { } its && Agrees(its.Work, t) ? its.Work : Placed([owner])?.Work);

        // 1. 누구의 곡인가. 믿을 만한 것부터 본다.
        var candidates = new List<Known>();
        void Add(IEnumerable<Known> some) { foreach (var k in some) if (!candidates.Contains(k)) candidates.Add(k); }
        // 제목이 "작곡가: 작품" 이면 그 사람이다. 하이든 주제에 의한 변주곡처럼 뒤에 다른 작곡가가 나와도 속지 않는다.
        var titled = Named(t).Where(x => x.At == 0).Select(x => x.Known).ToArray();
        if (titled.Length > 0 && Divider().IsMatch(title))
            return titled.Select(k => (k.Composer, Hit: Best(k, t))).FirstOrDefault(x => x.Hit != null) is { Hit: { } own } x ? new(x.Composer, own.Work) : Placed(titled) ?? new Match(titled[0].Composer, null);
        Add(titled);
        Add(Named(tag).Select(x => x.Known));
        Add(composers.Where(k => k.Composer.Words.Any(w => a == $" {w} " || aa == $" {w} ") || Full(k, a) || Full(k, aa)));
        // "Beethoven's 5 Secrets" 처럼 이름만 딴 곡은 그 사람의 곡으로 세지 않는다.
        bool sure = candidates.Any(k => !titled.Contains(k));
        var albumNames = Named(al);
        // 한 사람만 적힌 폴더나 앨범. 첫머리에 적혀 있어야 "브람스를 좋아하세요?" 같은 것을 거른다.
        if (folderNames.Length == 1) Add(folderNames);
        if (albumNames.Length == 1 && albumNames[0].At == 0) { Add([albumNames[0].Known]); sure = sure || Owned(al, albumNames[0].Known); }
        int known = candidates.Count;
        Add(albumNames.Select(x => x.Known));
        Add(Named(t).Select(x => x.Known));
        if (candidates.Count == 0) return null;
        // 앨범에만 이름이 있고 작품 번호와 갈래가 어긋나면 다른 사람의 곡이 함께 실린 것이다.
        if (titled.Length == 0 && Named(tag).Length == 0 && Clash(candidates[0], t)) return null;

        // 2. 제목에 작품이 적혀 있는가
        foreach (var k in candidates.Take(known)) if (Best(k, t) is { } hit) return new(k.Composer, hit.Work);
        // 여러 작곡가가 함께 적힌 앨범의 "Violin Concerto in D" 는 누구의 것인지 알 수 없다. 작품 번호가 맞는 것이 하나일 때만 잇는다.
        var hits = candidates.Skip(known).Select(k => (k.Composer, Hit: Best(k, t))).Where(x => x.Hit != null).ToArray();
        if (hits.Length > 1) hits = hits.Where(x => x.Hit!.Value.Numbered).ToArray();
        if (hits.Length == 1) return new(hits[0].Composer, hits[0].Hit!.Value.Work);

        // 3. 앨범이나 폴더가 한 작품만 가리키는가. 제목에 다른 작품이나 작곡가가 적혀 있으면 앨범 이름을 믿지 않는다.
        return Placed(candidates) ?? (sure ? new Match(candidates[0].Composer, null) : null);

        Match? Placed(IEnumerable<Known> some)
        {
            if (OtherWork(t)) return null;
            foreach (var k in some.Where(k => Named(t).All(x => x.Known == k)))
                foreach (string place in new[] { al, folder })
                {
                    if (Many().IsMatch(place)) break;
                    var works = k.Rules.Where(r => Place(r, place) >= 0).Select(r => r.Work).Distinct().Take(2).ToArray();
                    if (works.Length > 1) break; // 두 작품이 든 앨범
                    if (works.Length == 1 && Extra().Matches(place).Any(m => !works[0].Words.Any(w => w.Contains(m.Value)))) break; // 이름이 다 적히지 않은 다른 작품도 든 앨범
                    if (works.Length == 1 && Named(place).All(x => x.Known == k || folderNames.Contains(k))) return new(k.Composer, works[0]);
                }
            return null;
        }
    }

    /// <summary>아티스트와 앨범에 적힌 연주자. 적힌 순서대로</summary>
    public IReadOnlyList<Performer> Performers(params IEnumerable<string?> texts)
    {
        string s = Words.Normalize(string.Join(" / ", texts));
        return performers.Select(p => (p.Performer, At: p.Words.Select(w => Words.At(s, w)).Where(i => i >= 0).DefaultIfEmpty(-1).Min())).Where(x => x.At >= 0).OrderBy(x => x.At).Select(x => x.Performer).ToArray();
    }

    // 앨범에 함께 실리곤 하지만 목록에는 없는 작곡가
    static readonly string[] strangers = ["durufle", "vieuxtemps", "kreisler", "szymanowski", "gounod", "popper", "wieniawski", "ysaye", "hindemith", "poulenc", "messiaen", "britten", "barber", "gershwin", "scriabin", "czerny", "clementi", "pergolesi", "porpora", "rameau", "couperin", "buxtehude", "c p e bach", "j c bach", "nielsen", "grainger", "higdon", "tartini", "locatelli", "geminiani", "piazzolla", "korngold", "ginastera", "lutoslawski", "webern", "clara schumann", "fanny mendelssohn"];

    static string Split(string folder) => Regex.Replace(folder, @"(?<=\p{Ll})(?=[\p{Lu}\d_])|_", " "); // "BeethovenV-Heifetz", "Bruch_Vieuxtemps"

    // "Johann Sebastian Bach", "Bach, Johann Sebastian" 처럼 이름만 온전히 적힌 것
    static bool Full(Known k, string s) => s.Length > 2 && k.Composer.Words.Any(w => Words.Has(s, w)) && k.Composer.Not.All(w => !Words.Has(s, w)) && Article(k) is { } full && Same(s, full);
    static string? Article(Known k) => k.Composer.Words.Length > 0 ? Names.GetValueOrDefault(k.Composer.Key) : null;
    static bool Same(string s, string full) { var has = s.Split(' ', StringSplitOptions.RemoveEmptyEntries); var name = full.Split(' '); return has.All(name.Contains) && has.Length > 1; }

    // 앨범 제목이 "Beethoven: …" 처럼 작곡가 이름으로 시작하고 이름 뒤에 작품을 가리키는 말이 오는가
    bool Owned(string album, Known k) => album.Trim() is var x && (k.Composer.Words.Contains(x) || k.Rules.Any(r => r.All.All(w => Words.Has(album, w))) || works.Any(w => Words.Has(album, w)));
    static readonly string[] works = ["symphonies", "symphony", "pianosonata", "pianoconcertos", "pianoconcerto", "violinconcertos", "concertos", "sonatas", "piano sonatas", "arias", "overtures", "piano works", "complete", "preludes", "string quartets", "lieder"];

    (Known Known, int At)[] Named(string s) => s.Length <= 2 ? [] :
        composers.Select(k => (k, At: k.Composer.Not.Any(w => Words.Has(s, w)) ? -1 : k.Composer.Words.Select(w => Words.At(s, w)).Where(i => i >= 0).DefaultIfEmpty(-1).Min())).Where(x => x.At >= 0).OrderBy(x => x.At).ToArray();

    static (Work Work, bool Numbered)? Best(Known k, string s)
    {
        var kinds = Kinds(s);
        (int At, int Length, Work Work, bool Numbered)? best = null;
        foreach (bool weak in new[] { false, true })
        {
            foreach (var r in k.Rules)
            {
                if (r.Weak != weak) continue;
                int at = Place(r, s);
                if (at < 0) continue;
                // 별명은 같아도 갈래가 다르면 다른 작품이다. "Piano Sonata No. 15 'Pastorale'" 은 교향곡 6번이 아니다.
                if (!r.Numbered && kinds.Count > 0 && r.Kinds.Count > 0 && !kinds.Overlaps(r.Kinds)) continue;
                if (best == null || at < best.Value.At || at == best.Value.At && r.All[0].Length > best.Value.Length) best = (at, r.All[0].Length, r.Work, r.Numbered);
            }
            if (best != null) return (best.Value.Work, best.Value.Numbered || k.Rules.Any(r => r.Work == best.Value.Work && r.Numbered && Place(r, s) >= 0));
        }
        return null;
    }

    // 작품 번호 앞에 주인이 하나뿐인 약호가 있으면 그 작곡가. K 와 D 처럼 여럿이 쓰는 것은 보지 않는다.
    // 리스트가 편곡한 바흐(S. 462)는 리스트의 곡으로 둔다.
    Known? Owner(string t) => OwnCatalogue().Match(t) is { Success: true } m && !Transcribed().IsMatch(t) ? composers.FirstOrDefault(k => k.Composer.Key == owners[m.Groups[1].Value]) : null;
    static readonly Dictionary<string, string> owners = new() { ["bwv"] = "bach", ["rv"] = "vivaldi", ["hob"] = "haydn", ["wab"] = "bruckner", ["trv"] = "rstrauss", ["wwv"] = "wagner", ["hwv"] = "handel", ["mwv"] = "mendelssohn", ["fwv"] = "franck" };

    // 마니피카트(RV 610)의 악장 "Gloria Patri" 는 글로리아(RV 589)가 아니다. 번호를 아는 작품이면 번호도 맞아야 한다.
    static bool Agrees(Work w, string t)
    {
        string own = OwnCatalogue().Match(t).Groups[1].Value;
        var numbers = w.Words.Where(x => x.StartsWith(own, StringComparison.Ordinal) && x.Length > own.Length && char.IsDigit(x[own.Length])).ToArray();
        return numbers.Length == 0 || w.Words.Any(x => Catalogue().IsMatch(x) && Words.Has(t, x)); // Op. 3 처럼 다른 번호가 맞아도 된다
    }

    // "6 Morceaux, Op. 19" 는 라흐마니노프의 첼로 소나타(Op. 19)가 아니다.
    static bool Clash(Known k, string s) => Pieces().IsMatch(s) && k.Rules.Where(r => r.Numbered && Place(r, s) >= 0).Select(r => r.Work).FirstOrDefault() is { } w && !Pieces().Matches(s).Any(m => w.Words.Any(x => x.Contains(m.Value))) && Best(k, s) is { Numbered: true } hit && hit.Work == w && !k.Rules.Any(r => r.Work == w && !r.Numbered && Place(r, s) >= 0);

    static HashSet<string> Kinds(string s) => [.. KindWord().Matches(s).Select(m => m.Value.TrimEnd('s'))];

    static int Place(Rule r, string s) => r.All.All(w => Words.Has(s, w)) ? Words.At(s, r.All[0]) : -1;

    // 제목에 작품 번호나 갈래가 따로 적혀 있으면 앨범 이름의 작품이 아니다.
    [GeneratedRegex(@"\b(?:symphony|symphonies|(?:piano|violin|cello)(?:concerto|sonata)s?|cellosuites?|stringquartet)\b")] private static partial Regex KindWord();
    [GeneratedRegex(@"^~?(?:op|bwv|kv?|d|rv|s|wab|fwv|woo)\d")] private static partial Regex Catalogue();
    // "Piano Concerto No. 1 & 2"
    [GeneratedRegex(@" (?:symphony|(?:piano|violin|cello)(?:concerto|sonata)|stringquartet) \d+ (?:and |und |et )?\d{1,2} ")] private static partial Regex Many();
    [GeneratedRegex(@"\b(?:morceaux|romances|lieder|songs|melodies)\b")] private static partial Regex Pieces();
    [GeneratedRegex(@"\b(?:rhapsod(?:y|ie)|overtures?|ouverturen?|motet(?:s|ten)?|psalm)\b")] private static partial Regex Extra();
    [GeneratedRegex(@" (bwv|rv|hob|wab|trv|wwv|hwv|mwv|fwv) ?(?:[ivx]+[ab]? |[a-z] ?)?\d")] private static partial Regex OwnCatalogue();
    [GeneratedRegex(@" s\d")] private static partial Regex Transcribed();
    [GeneratedRegex(@"[:：/|]| ?[-–—] ")] private static partial Regex Divider();
    [GeneratedRegex(@"(?<=\d)(?=\p{L})")] private static partial Regex Apart();

    static bool OtherWork(string t) => Regex.IsMatch(t, @" (?:furiant|l amoroso|wq anh|hob [ivx]+[ab]?|(?:op|bwv|k|rv|wab|woo|[lsdmb]|sz|hwv|twv|wq|trv|th) ?\d+[a-z]?|(?:symphony|pianoconcerto|violinconcerto|celloconcerto|pianosonata|violinsonata|cellosonata|stringquartet)(?: \d+)?) ");

    /// <summary>아티스트 칸에 이름만 적힌 작곡가를 알아보는 데 쓰는 온전한 이름</summary>
    static readonly Dictionary<string, string> Names = new()
    {
        ["bach"] = "johann sebastian bach j s", ["beethoven"] = "ludwig van beethoven l", ["mozart"] = "wolfgang amadeus mozart w a", ["vivaldi"] = "antonio vivaldi", ["schubert"] = "franz schubert", ["chopin"] = "frederic fryderyk chopin",
        ["rachmaninoff"] = "sergei sergey rachmaninoff rachmaninov", ["tchaikovsky"] = "peter pyotr ilyich ilich tchaikovsky", ["brahms"] = "johannes brahms", ["rstrauss"] = "richard strauss", ["haydn"] = "joseph franz haydn", ["handel"] = "george frideric handel",
        ["mahler"] = "gustav mahler", ["schumann"] = "robert schumann", ["liszt"] = "franz liszt", ["mendelssohn"] = "felix mendelssohn bartholdy", ["dvorak"] = "antonin dvorak", ["debussy"] = "claude debussy", ["ravel"] = "maurice ravel",
    };
}
