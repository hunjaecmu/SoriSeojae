using System.Net.Http;
using System.Text.Json;
using Music.Core.Popular;

namespace Music.Tests;

public sealed class PopularTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("music-bios-").FullName;
    readonly List<string> asked = [];
    DateTime now = new(2026, 12, 30, 12, 0, 0);

    public void Dispose() => Directory.Delete(folder, true);

    static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public sealed record Doc(string Lang, string Title, string About, string Text, string? Ko = null, bool Many = false, string? From = null);

    /// <summary>위키백과처럼 답한다.</summary>
    public static string Answer(string url, params Doc[] docs)
    {
        string lang = new Uri(url).Host[..2];
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
        var hit = docs.Where(d => d.Lang == lang && (query["titles"] is { } t ? t.Split('|').Any(x => x == d.Title || x == d.From) : query["gsrsearch"]!.Contains($"\"{d.Title.Split(" (")[0]}\""))).ToArray();
        return JsonSerializer.Serialize(new { query = new
        {
            redirects = hit.Where(d => d.From != null).Select(d => new { from = d.From, to = d.Title }),
            pages = hit.Select(d => new Dictionary<string, object?>
            {
                ["title"] = d.Title, ["description"] = d.About, ["extract"] = d.Text, ["revisions"] = new[] { new { revid = 7L } },
                ["pageprops"] = d.Many ? new Dictionary<string, string> { ["disambiguation"] = "" } : [], ["langlinks"] = d.Ko == null ? [] : new[] { new { lang = "ko", title = d.Ko } },
            }),
        } });
    }

    Bios Make(params Doc[] docs) => new(folder, (url, _) => { asked.Add(url); return Task.FromResult(Answer(url, docs)); }, () => now);

    [Fact]
    public void 담아_둔_갈래에는_글과_가수가_있다()
    {
        var g = PopGuide.Default.Genres;
        Assert.Equal(46, g.Length);
        Assert.Equal(["재즈", "팝", "록", "한국 대중음악", "그 밖의 갈래"], g.Select(x => x.Group).Distinct());
        Assert.Equal(g.Length, g.Select(x => x.Key).Distinct().Count());
        Assert.All(g, x => { Assert.True(x.Article?.Text.Length > 100, x.Name); Assert.True(x.Artists.Length >= 4, x.Name); });
        Assert.All(g.SelectMany(x => x.Artists), a => Assert.True(a.Ko != null || a.En != null, a.Name));
        // 이름이 통째로 같아야 한다. 갈래 둘을 대표하는 가수도 있다.
        Assert.Equal(["쿨 재즈", "모달 재즈"], PopGuide.Default.Find("MILES DAVIS").Select(x => x.Genre.Name));
        Assert.Equal("퀸", PopGuide.Default.Find("Queen").Single().Artist.Name);
        Assert.Equal("아이유", PopGuide.Default.Find("IU").Single().Artist.Name);
        Assert.Empty(PopGuide.Default.Find("Queensryche"));
    }

    [Fact]
    public async Task 한국어_글을_먼저_찾고_받은_것은_다시_묻지_않는다()
    {
        var b = Make(new("ko", "나무 (가수)", "대한민국의 가수", "나무(, 1980년 ~ )는  가수이다.\n\n\n노래를 부른다."), new("ko", "나무", "식물", "나무는 식물이다."));
        var a = await b.Find("나무", Cancel);
        Assert.Equal(("ko", "나무 (가수)", 7L, "나무(1980년 ~ )는 가수이다.\n노래를 부른다."), (a!.Lang, a.Title, a.Revision, a.Text));
        Assert.Single(asked);
        b = Make(); // 껐다 켬
        Assert.Equal(a, await b.Find(" 나무 ", Cancel));
        Assert.Single(asked);
    }

    [Fact]
    public async Task 음악_하는_사람이_아니면_쓰지_않는다()
    {
        var b = Make(new("ko", "사과", "과일", "사과는 과일이다."), new("en", "Apple", "Song by A", "Apple is a song."), new("en", "Pear", "", "Pear is a 1999 film about a singer."), new("ko", "감", "", "감은 여러 뜻이 있다. 가수도 있다.", Many: true));
        foreach (string n in new[] { "사과", "Apple", "Pear", "감" }) Assert.Null(await b.Find(n, Cancel));
        int before = asked.Count;
        Assert.Null(await b.Find("Apple", Cancel)); // 없다는 것도 한동안 기억한다
        Assert.Equal(before, asked.Count);
        now = now.AddDays(15);
        Assert.Null(await b.Find("Apple", Cancel));
        Assert.True(asked.Count > before);
    }

    [Theory]
    [InlineData("대한민국의 싱어송라이터", true)]
    [InlineData("미국의 록 밴드", true)]
    [InlineData("American singer (1963–2012)", true)]
    [InlineData("Australian worship band", true)]
    [InlineData("American composer of film scores", true)]
    [InlineData("아이유의 음반", false)]
    [InlineData("2017 studio album by IU", false)]
    [InlineData("Song by the band Queen", false)]
    [InlineData("음악 장르", false)]
    [InlineData("대한민국의 정치인", false)]
    [InlineData("", false)]
    public void 한_줄_설명으로_가려낸다(string about, bool musical) => Assert.Equal(musical, Bios.IsMusical(about));

    [Fact]
    public async Task 영어_이름은_한국어_문서로_잇고_없으면_영어_글을_보인다()
    {
        var b = Make(new("en", "Ann Lee", "American singer", "Ann Lee is an American singer.", Ko: "앤 리"), new("ko", "앤 리", "미국의 가수", "앤 리는 미국의 가수이다."), new("en", "Bob Kim", "American jazz pianist", "Bob Kim is a pianist."));
        Assert.Equal("앤 리는 미국의 가수이다.", (await b.Find("Ann Lee", Cancel))!.Text);
        Assert.Equal(("en", "Bob Kim"), (await b.Find("Bob Kim (밥 김)", Cancel)) is { } a ? (a.Lang, a.Title) : default);
    }

    [Fact]
    public async Task 이름이_같은_사람이_많은_한글_이름은_검색으로_찾는다()
    {
        var b = Make(new("ko", "김하나", "", "", Many: true), new("ko", "김하나 (1970년)", "대한민국의 가수", "김하나는 가수이다."));
        Assert.Equal("김하나 (1970년)", (await b.Find("김하나", Cancel))!.Title);
        Assert.All(asked, u => Assert.StartsWith("https://ko.", u));
    }

    [Fact]
    public async Task 아는_가수는_정해_둔_문서만_연다()
    {
        var b = Make(new("ko", "퀸 (밴드)", "영국의 록 밴드", "퀸은 영국의 록 밴드이다."), new("ko", "Queen", "미국의 가수", "다른 사람"));
        Assert.Equal("퀸 (밴드)", (await b.Find("Queen", Cancel))!.Title);
        Assert.Contains(Uri.EscapeDataString("퀸 (밴드)"), Assert.Single(asked));
        // 유럽 클래식에 담아 둔 연주자는 묻지 않는다.
        asked.Clear();
        Assert.NotNull(await b.Find("Claudio Abbado", Cancel) ?? await b.Find("클라우디오 아바도", Cancel));
        Assert.DoesNotContain(asked, u => u.Contains(Uri.EscapeDataString("클라우디오 아바도")));
    }

    [Fact]
    public async Task 숨긴_글은_되돌릴_때까지_보이지_않는다()
    {
        Doc d = new("ko", "나무", "가수", "나무는 가수이다.");
        var b = Make(d);
        Assert.NotNull(await b.Find("나무", Cancel));
        b.Hide("나무", true);
        b = Make(d);
        Assert.True(b.Hidden("나무"));
        now = now.AddDays(400);
        Assert.Null(await b.Find("나무", Cancel));
        b.Hide("나무", false);
        Assert.NotNull(await b.Find("나무", Cancel));
    }

    [Fact]
    public async Task 막히면_기다리라는_동안_묻지_않고_끊기면_낡은_글을_보인다()
    {
        Exception? trouble = new BusyException(TimeSpan.FromSeconds(40));
        int calls = 0;
        var b = new Bios(folder, (url, _) => { calls++; return trouble == null ? Task.FromResult(Answer(url, new Doc("ko", "나무", "가수", "나무는 가수이다."))) : Task.FromException<string>(trouble); }, () => now);
        await Assert.ThrowsAsync<BusyException>(() => b.Find("나무", Cancel));
        Assert.Equal(1, calls);
        now = now.AddSeconds(10);
        Assert.Equal(30, (await Assert.ThrowsAsync<BusyException>(() => b.Find("바다", Cancel))).Wait.TotalSeconds, 1.0);
        Assert.Equal(1, calls);
        now = now.AddSeconds(31);
        trouble = null;
        Assert.NotNull(await b.Find("나무", Cancel));
        trouble = new HttpRequestException("끊김");
        now = now.AddDays(100);
        Assert.NotNull(await b.Find("나무", Cancel));
        await Assert.ThrowsAsync<HttpRequestException>(() => b.Find("바다", Cancel)); // 실패는 기억하지 않는다
        trouble = null;
        Assert.Null(await b.Find("바다", Cancel));
    }
}
