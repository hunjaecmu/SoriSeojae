using Music.Core.Playback;

namespace Music.Tests;

public class QueueTests
{
    static PlayQueue Make(int n, int start = 0, bool shuffle = false, RepeatMode repeat = RepeatMode.Off)
    {
        var q = new PlayQueue(new Random(7)) { Shuffle = shuffle, Repeat = repeat };
        q.Set(Enumerable.Range(0, n).Select(i => $"{i}"), start);
        return q;
    }

    static List<string> Walk(PlayQueue q, int max, bool auto = true)
    {
        var r = new List<string> { q.Current!.Path };
        while (r.Count < max && q.Next(q.CurrentCursor!.Value, auto) is { } n) { q.MoveTo(n.Cursor); r.Add(n.Item.Path); }
        return r;
    }

    [Fact] public void 순서대로_끝까지() => Assert.Equal(["2", "3", "4"], Walk(Make(5, 2), 99));
    [Fact] public void 전체_반복() => Assert.Equal(["1", "2", "0", "1", "2"], Walk(Make(3, 1, repeat: RepeatMode.All), 5));

    [Fact]
    public void 한곡_반복은_자동일_때만()
    {
        Assert.Equal(["0", "0", "0"], Walk(Make(3, repeat: RepeatMode.One), 3));
        Assert.Equal(["0", "1", "2", "0"], Walk(Make(3, repeat: RepeatMode.One), 4, false));
    }

    [Fact]
    public void 섞기는_고른_곡부터_모든_곡을_한번씩()
    {
        var w = Walk(Make(50, 30, true), 999);
        Assert.Equal("30", w[0]);
        Assert.Equal(50, w.Distinct().Count());
        Assert.Equal(50, w.Count);
        Assert.NotEqual(w.Skip(1).Order(), w.Skip(1));
    }

    [Fact]
    public void 섞기_반복은_바퀴마다_다시_섞고_같은_곡이_이어지지_않는다()
    {
        var w = Walk(Make(4, 0, true, RepeatMode.All), 400);
        foreach (var round in w.Chunk(4)) Assert.Equal(4, round.Distinct().Count());
        for (int i = 1; i < w.Count; i++) Assert.NotEqual(w[i - 1], w[i]);
        Assert.True(w.Chunk(4).Select(r => string.Join(",", r)).Distinct().Count() > 3);
    }

    [Fact]
    public void 섞기를_꺼도_지금_곡은_그대로()
    {
        var q = Make(10, 4, true);
        q.Shuffle = false;
        Assert.Equal(["4", "5", "6", "7", "8", "9"], Walk(q, 99));
    }

    [Fact]
    public void 다음에_추가와_끝에_추가()
    {
        var q = Make(3, 1);
        q.AddLast(["끝"]);
        q.AddNext(["가", "나"]);
        Assert.Equal(["1", "가", "나", "2", "끝"], Walk(q, 99));
    }

    [Fact]
    public void 빈_대기열에_추가하면_첫_곡이_지금_곡()
    {
        var q = new PlayQueue();
        Assert.Null(q.Current);
        q.AddNext(["가", "나"]);
        Assert.Equal(["가", "나"], Walk(q, 99));
    }

    [Fact]
    public void 빼기()
    {
        var q = Make(4, 2);
        q.Remove(q.Items[0].Id);
        Assert.Equal("2", q.Current!.Path);
        q.Remove(q.Current.Id);
        Assert.Equal("3", q.Current!.Path);
        q.Remove(q.Current.Id);
        Assert.Equal("1", q.Current!.Path);
        q.Remove(q.Current.Id);
        Assert.Null(q.Current);
    }

    [Fact]
    public void 자리_옮기기()
    {
        var q = Make(4, 1);
        q.Move(q.Items[3].Id, 0);
        Assert.Equal(["3", "0", "1", "2"], q.Items.Select(i => i.Path));
        Assert.Equal("1", q.Current!.Path);
        Assert.Equal(["1", "2"], Walk(q, 99));
    }

    [Fact]
    public void 이전_곡()
    {
        var q = Make(3);
        Assert.Null(q.Previous());
        q.Repeat = RepeatMode.All;
        q.MoveTo(q.Previous()!.Value);
        Assert.Equal("2", q.Current!.Path);
    }

    [Fact]
    public void 안_열리는_곡은_건너뛰고_전부_안_열리면_멈춘다()
    {
        var q = Make(3, repeat: RepeatMode.All);
        q.MarkFailed(q.Items[1]);
        Assert.Equal(["0", "2", "0"], Walk(q, 3));
        foreach (var i in q.Items) q.MarkFailed(i);
        Assert.Null(q.Next(q.CurrentCursor!.Value, true));
        q.Repeat = RepeatMode.One;
        Assert.Null(q.Next(q.CurrentCursor!.Value, true));
    }

    [Fact]
    public void 같은_곡을_두번_넣어도_따로_다룬다()
    {
        var q = new PlayQueue();
        q.Set(["가", "가", "나"]);
        q.Remove(q.Items[1].Id);
        Assert.Equal(["가", "나"], Walk(q, 99));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void 저장했다_되살리면_순서와_자리가_같다(bool shuffle)
    {
        var q = Make(20, 3, shuffle, RepeatMode.All);
        for (int i = 0; i < 5; i++) q.MoveTo(q.Next(q.CurrentCursor!.Value, false)!.Value.Cursor);
        q.AddNext(["끼움", "0"]); // 같은 곡이 두 번 있어도 된다
        var back = new PlayQueue();
        back.Restore(q.Save(q.Current!.Id, 12.5));
        Assert.Equal(q.Order.Select(x => x.Path), back.Order.Select(x => x.Path));
        Assert.Equal((q.Current.Path, q.CurrentCursor!.Value.Position, shuffle, RepeatMode.All), (back.Current!.Path, back.CurrentCursor!.Value.Position, back.Shuffle, back.Repeat));
        Assert.Equal(12.5, q.Save(q.Current.Id, 12.5).Seconds);
        Assert.Equal(0, q.Save(-1, 12.5).Seconds); // 다른 곡의 위치는 저장하지 않는다
        q.Shuffle = back.Shuffle = false;
        Assert.Equal(q.Order.Select(x => x.Path), back.Order.Select(x => x.Path)); // 섞기를 끄면 원래 순서
    }

    [Fact]
    public void 망가진_대기열도_되살린다()
    {
        var q = new PlayQueue();
        q.Restore(new(["a", "b"], [1, 1], 9, 0, true, RepeatMode.Off));
        Assert.Equal(["a", "b"], q.Order.Select(x => x.Path));
        Assert.Equal("b", q.Current!.Path);
        q.Restore(new([], [], 0, 5, false, RepeatMode.Off));
        Assert.Null(q.Current);
    }
}
