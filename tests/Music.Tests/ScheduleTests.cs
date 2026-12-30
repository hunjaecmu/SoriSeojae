using System.Collections.Concurrent;
using System.Net.Http;
using Music.Core.Radio;

namespace Music.Tests;

/// <summary>편성표. 누리집의 모양을 줄여 적은 것으로 시험하고 인터넷에는 나가지 않는다.</summary>
public sealed class ScheduleTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("music-schedule-").FullName;
    readonly ConcurrentQueue<string> asked = new();
    DateTime now = new(2026, 12, 30, 13, 10, 0);
    public void Dispose() => Directory.Delete(dir, true);

    Schedules Make(Func<string, string?> page) => new(dir, (url, _) => { asked.Enqueue(url); return page(url) is { } s ? Task.FromResult(s) : Task.FromException<string>(new HttpRequestException("404")); }, () => now, TimeSpan.Zero);

    static string Text(IEnumerable<Airing> day) => string.Join(" | ", day.Select(a => $"{a.Start:dd HH:mm}-{a.End:HH:mm} {a.Title}"));

    /// <summary>TBS 의 편성표. 24시가 넘은 방송은 다음 날 새벽에 나온다.</summary>
    static string Tbs(string late) => string.Concat(new[] { ("05:00", "문 여는 말 "), ("05:05", "아침"), ("13:00", "뉴스(13:00)"), ("13:05", "낮 &amp; 밤"), ("24:00", late), ("26:00", "끝") }.Select(x => $"<tr><td>{x.Item1}</td><td class=\"tleft\">{x.Item2}</td></tr>"));

    [Fact]
    public async Task 하루에_한_번만_받고_날이_바뀌면_다시_받는다()
    {
        var s = Make(u => u.Contains("tbs.seoul.kr/fm/") ? Tbs("새벽") : null);
        int changed = 0;
        await s.Refresh(() => Interlocked.Increment(ref changed), TestContext.Current.CancellationToken);
        Assert.Equal(1, changed);
        Assert.Equal("30 05:00-05:05 문 여는 말 | 30 05:05-13:00 아침 | 30 13:00-13:05 뉴스 | 30 13:05-00:00 낮 & 밤", Text(s.Today("tbs-fm")));
        Assert.Empty(s.Today("obs"));

        // 다시 켜도 받지 않는다. 받지 못한 것도 한동안 묻지 않는다.
        asked.Clear();
        await s.Refresh(() => { }, TestContext.Current.CancellationToken);
        Assert.Empty(asked);
        now = now.AddMinutes(31);
        s = Make(_ => null);
        Assert.Equal(4, s.Today("tbs-fm").Count);
        await s.Refresh(() => Assert.Fail("받은 것이 없다"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(asked, u => u.Contains("tbs.seoul.kr/fm/"));
        Assert.NotEmpty(asked);

        // 날이 바뀌면 어제 것을 오늘 것이라고 보이지 않고, 오늘 것만 더 받는다. 어제 적힌 새벽 방송은 이어 보인다.
        now = new(2026, 12, 31, 0, 30, 0);
        Assert.Empty(s.Today("tbs-fm"));
        asked.Clear();
        s = Make(u => u.Contains("tbs.seoul.kr/fm/") ? Tbs("내일 새벽") : null);
        await s.Refresh(() => { }, TestContext.Current.CancellationToken);
        Assert.Equal("20261231", Assert.Single(asked, u => u.Contains("tbs.seoul.kr/fm/")).Split("onDate=")[1]);
        Assert.Equal("새벽", s.Today("tbs-fm").Single(a => a.Start <= now && now < a.End).Title);
    }

    static string Rows(Func<string, string, string> row) => string.Concat(new[] { ("05:00", "하나 1부"), ("06:00", "하나 2부"), ("12:00", "<a href='x'>둘 1부, 2부</a>"), ("13:00", "<b>셋</b>"), ("20:00", "넷"), ("23:00", "다섯"), ("24:00", "여섯") }.Select(x => row(x.Item1, x.Item2)));

    [Fact]
    public async Task 누리집마다_다른_모양을_읽는다()
    {
        string Cbs() => string.Concat(new[] { "20261229", "20261230", "20261231" }.Select(d => $"<i data-fulldate=\"{d}\" style=\"\">x</i>")) + string.Concat(new[] { "20261229", "20261230", "20261231" }.Select(d => $"<div class=\"swiper-slide\" data-fulldate=\"{d}\">\n <ul class=\"time-table\">" +
            Rows((t, n) => $"<li><div class=\"time\">{t}</div><span></span><div class=\"program text-gray\">{(d == "20261230" ? "" : "다른 날 ")}{n}<div class=\"mc\">진행자</div></div></li>") + "</ul></div>"));
        var s = Make(u => new Uri(u).Host switch
        {
            "www.cbs.co.kr" => Cbs(),
            "tbs.seoul.kr" => "<em>월-일 06:00-08:00</em><!-- <td>01:00</td><td class=\"tleft\">숨긴 것</td> -->" + Rows((t, n) => $"<tr><td> <a href=\"p\">{t}</a>\n</td> <td class=\"tleft\">{n}</td></tr>"),
            "www.ifm.kr" => Rows((t, n) => $"<tr><td class=\"first time\">{t}</td><td><img></td><td class=\"first ft_01\"><div class=\"position-relative\" style=\"\"> {n} </div><div>1부, 2부</div></td></tr>"),
            "www.obs.co.kr" => Rows((t, n) => $"<tr><td class=\"first time\">{t}</td><td class=\"\"><img></td><td class=\"ft_01\" style=\"\"> <div style=\"\">{n}</div></td></tr>"),
            _ => null,
        });
        await s.Refresh(() => { }, TestContext.Current.CancellationToken);
        foreach (var name in Schedules.Sources)
        {
            var day = s.Today(name).Where(a => a.Start >= now.Date.AddHours(5)).ToArray();
            Assert.True("30 05:00-12:00 하나 | 30 12:00-13:00 둘 | 30 13:00-20:00 셋 | 30 20:00-23:00 넷 | 30 23:00-00:00 다섯" == Text(day), $"{name}: {Text(day)}");
        }
    }

    [Fact]
    public async Task 알아볼_수_없는_페이지면_비워_둔다()
    {
        File.WriteAllText(Path.Combine(dir, "schedule.json"), "{깨짐");
        var s = Make(_ => "<html>누리집을 새로 꾸몄습니다 12:00</html>");
        await s.Refresh(() => Assert.Fail("읽은 것이 없다"), TestContext.Current.CancellationToken);
        Assert.All(Schedules.Sources, n => Assert.Empty(s.Today(n)));
    }

    [Fact]
    public void 방송_목록의_편성표_이름이_모두_있다()
    {
        var with = Station.Known.Where(s => s.Schedule != null).ToArray();
        Assert.Equal(6, with.Length);
        Assert.All(with, s => Assert.Contains(s.Schedule, Schedules.Sources));
        Assert.All(Schedules.Sources, n => Assert.Contains(with, s => s.Schedule == n));
    }
}
