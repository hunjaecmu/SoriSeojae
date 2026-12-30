using System.Collections.Concurrent;
using System.Diagnostics;
using Music.Core.Playback;

namespace Music.Tests;

public sealed class PlayerTests : IDisposable
{
    const int R = 8000;
    readonly FakeOutputs outs = new();
    readonly ConcurrentQueue<string> started = new(), failed = new();
    readonly Player player;
    int opened, disposed;
    Exception? deviceError;

    public PlayerTests()
    {
        // 경로 "번호:샘플레이트:프레임", 나머지는 열리지 않는 파일
        player = new Player(outs, p =>
        {
            var a = p.Split(':');
            if (a.Length != 3) throw new InvalidDataException(p);
            Interlocked.Increment(ref opened);
            return new NumberDecoder(int.Parse(a[0]), int.Parse(a[1]), int.Parse(a[2]), () => Interlocked.Increment(ref disposed));
        });
        player.TrackStarted += i => started.Enqueue(i.Path);
        player.TrackFailed += (i, _) => failed.Enqueue(i.Path);
        player.DeviceFailed += e => deviceError = e;
    }

    public void Dispose()
    {
        player.Dispose();
        Until(() => opened == disposed); // 디코더를 빠짐없이 닫는다
    }

    static void Until(Func<bool> f, string? what = null, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(f))] string text = "")
    {
        var sw = Stopwatch.StartNew();
        while (!f()) { Assert.True(sw.Elapsed.TotalSeconds < 15, "시간 초과: " + (what ?? text)); Thread.Sleep(3); }
    }

    void UntilStopped() => Until(() => player.Status.State == PlayState.Stopped && started.Count + failed.Count > 0);
    static IEnumerable<int> Song(int t, int n, int from = 0) => Enumerable.Range(from, n - from).Select(i => NumberDecoder.Value(t, i));

    [Fact]
    public void 같은_샘플레이트는_한_프레임도_빠짐없이_이어진다()
    {
        player.Play([$"1:{R}:30000", $"2:{R}:500", $"3:{R}:20001"]);
        UntilStopped();
        Assert.Equal(Song(1, 30000).Concat(Song(2, 500)).Concat(Song(3, 20001)), outs.Heard);
        Assert.Single(outs.Opened);
        var left = outs.Last!.Left();
        int first = Array.FindIndex(left, v => v != 0), last = Array.FindLastIndex(left, v => v != 0);
        Assert.Equal(50501, last - first + 1); // 사이에 무음도 없다
        Assert.Equal([$"1:{R}:30000", $"2:{R}:500", $"3:{R}:20001"], started);
        Assert.Equal(0, player.Underruns);
    }

    [Fact]
    public void 샘플레이트가_다르면_장치를_다시_열고_빠짐없이_재생한다()
    {
        player.Play(["1:8000:20000", "2:16000:20000", "3:16000:9000", "4:8000:5000"]);
        UntilStopped();
        Assert.Equal([8000, 16000, 8000], outs.Opened.Select(o => o.Rate));
        Assert.Equal(Song(1, 20000).Concat(Song(2, 20000)).Concat(Song(3, 9000)).Concat(Song(4, 5000)), outs.Heard);
    }

    [Fact]
    public void 안_열리는_곡은_알리고_건너뛴다()
    {
        player.Play(["깨짐1", $"1:{R}:5000", "깨짐2", $"2:{R}:0", $"3:{R}:5000", "깨짐3"]);
        UntilStopped();
        Assert.Equal(Song(1, 5000).Concat(Song(3, 5000)), outs.Heard);
        Assert.Equal(["깨짐1", "깨짐2", $"2:{R}:0", "깨짐3"], failed);
    }

    [Theory]
    [InlineData(RepeatMode.All)] [InlineData(RepeatMode.One)]
    public void 전부_안_열리면_반복이어도_멈춘다(RepeatMode m)
    {
        player.SetRepeat(m);
        player.Play(["깨짐1", $"1:{R}:0"]);
        Until(() => failed.Count >= (m == RepeatMode.One ? 1 : 2) && player.Status.State == PlayState.Stopped);
        Assert.Empty(outs.Heard);
    }

    [Fact]
    public void 미리_붙인_다음_곡도_대기열을_바꾸면_바뀐다()
    {
        // 1번 곡이 3초 버퍼보다 짧아 2번이 이미 붙은 상태에서 바꾼다.
        player.Play([$"1:{R}:20000", $"2:{R}:20000"]);
        Until(() => started.Count == 1);
        player.AddNext([$"3:{R}:20000"]);
        UntilStopped();
        Assert.Equal(Song(1, 20000).Concat(Song(3, 20000)).Concat(Song(2, 20000)), outs.Heard);
    }

    [Fact]
    public void 다른_샘플레이트로_넘어가기_직전에_바꿔도_된다()
    {
        player.Play(["1:8000:20000", "2:16000:9000"]);
        Until(() => started.Count == 1);
        player.AddNext(["3:8000:9000"]);
        UntilStopped();
        Assert.Equal(Song(1, 20000).Concat(Song(3, 9000)).Concat(Song(2, 9000)), outs.Heard);
    }

    [Fact]
    public void 끝까지_읽은_뒤_추가해도_이어진다()
    {
        player.Play([$"1:{R}:20000"]);
        Until(() => started.Count == 1);
        player.AddLast([$"2:{R}:9000"]);
        UntilStopped();
        Assert.Equal(Song(1, 20000).Concat(Song(2, 9000)), outs.Heard);
    }

    [Fact]
    public void 지금_곡을_빼면_다음_곡으로()
    {
        player.Play([$"1:{R}:900000", $"2:{R}:9000"]);
        Until(() => started.Count == 1);
        player.Remove(player.Queue.Current!.Id);
        UntilStopped();
        var h = outs.Heard;
        Assert.Equal(Song(2, 9000), h[^9000..]);
        Assert.True(h.Length < 900000);
    }

    [Fact]
    public void 비우면_멈춘다()
    {
        player.Play([$"1:{R}:900000"]);
        Until(() => started.Count == 1);
        player.ClearQueue();
        Until(() => player.Status is { State: PlayState.Stopped, Item: null });
        Assert.True(outs.Last!.Disposed);
    }

    [Fact]
    public void 일시정지는_장치를_놓고_다시_누르면_이어진다()
    {
        player.Play([$"1:{R}:400000"]);
        Until(() => player.Status.Position.TotalSeconds > 1);
        player.Pause();
        Until(() => outs.Last!.Disposed);
        Assert.Equal(PlayState.Paused, player.Status.State);
        var at = player.Status.Position;
        Thread.Sleep(100);
        Assert.Equal(at, player.Status.Position);
        int before = outs.Heard.Length;
        player.Resume();
        Until(() => outs.Opened.Count == 2 && outs.Heard.Length > before + 5000);
        // 페이드 구간(10ms)을 뺀 나머지는 바로 이어진다.
        var next = outs.Heard[before + 200];
        Assert.InRange((next >> 4 & 0xFFFFF) - before, 195, 210);
    }

    [Fact]
    public void 위치_이동()
    {
        player.Play([$"1:{R}:900000", $"2:{R}:9000"]);
        Until(() => started.Count == 1);
        player.Seek(TimeSpan.FromSeconds(110));
        UntilStopped();
        Assert.Equal(Song(1, 900000, 110 * R + 100).Concat(Song(2, 9000)), outs.Heard[^(20000 - 100 + 9000)..]);
        Assert.Single(outs.Opened); // 장치는 다시 열지 않는다
        Assert.Equal(2, started.Count); // 위치만 옮긴 것은 새 곡이 아니다
    }

    [Fact]
    public void 일시정지_직후_다른_곡을_눌러도_첫머리가_잘리지_않는다()
    {
        for (int i = 1; i <= 40; i++)
        {
            player.Play([$"{i}:{R}:900000"]);
            Until(() => outs.Heard.LastOrDefault() >> 24 == i);
            player.Pause();
            Thread.Sleep(i % 8);
            player.Play([$"{50 + i}:{R}:3000"]);
            Until(() => started.Last().StartsWith($"{50 + i}:") && player.Status.State == PlayState.Stopped);
            Assert.Equal(Song(50 + i, 3000), outs.Heard[^3000..]);
        }
    }

    [Fact]
    public void 멈춘_채로_위치를_옮기면_소리가_나지_않는다()
    {
        player.Play([$"1:{R}:900000"]);
        Until(() => started.Count == 1);
        player.Pause();
        Until(() => outs.Last!.Disposed);
        int n = outs.Heard.Length;
        player.Seek(TimeSpan.FromSeconds(50));
        Until(() => player.Status.Position.TotalSeconds == 50 && player.Status.Duration.TotalSeconds > 100);
        Thread.Sleep(100);
        Assert.Equal(PlayState.Paused, player.Status.State);
        Assert.Equal(n, outs.Heard.Length);
        player.Resume();
        Until(() => outs.Heard.Length > n + 1000);
        Assert.InRange(outs.Heard[n + 500] >> 4 & 0xFFFFF, 50 * R + 490, 50 * R + 520);
    }

    [Fact]
    public void 연속으로_누른_이동은_마지막_것만_남는다()
    {
        player.Play(Enumerable.Range(1, 30).Select(i => $"{i}:{R}:900000"));
        Until(() => started.Count == 1);
        for (int i = 0; i < 20; i++) player.Next();
        for (int i = 0; i < 50; i++) player.Seek(TimeSpan.FromSeconds(i));
        Until(() => player.Status.Item!.Path.StartsWith("21:") && player.Status.Position.TotalSeconds > 49);
        Until(() => (outs.Heard[^1] >> 24) == 21);
        Assert.Single(outs.Opened);
    }

    [Fact]
    public void 이전은_3초가_지났으면_처음으로_아니면_앞_곡으로()
    {
        player.Play([$"1:{R}:900000", $"2:{R}:900000"], 1);
        Until(() => player.Status.Position.TotalSeconds > 4);
        player.Previous();
        Until(() => player.Status.Position.TotalSeconds < 2);
        Assert.StartsWith("2:", player.Status.Item!.Path);
        player.Previous(); player.Previous();
        Until(() => player.Status.Item!.Path.StartsWith("1:"));
    }

    [Fact]
    public void 장치가_뽑히면_멈추고_다시_꽂으면_그_자리에서_이어진다()
    {
        player.Play([$"1:{R}:900000"]);
        Until(() => player.Status.Position.TotalSeconds > 5);
        outs.Missing = true;
        outs.Last!.Unplug();
        Until(() => deviceError != null && player.Status.State == PlayState.Paused);
        var at = player.Status.Position;
        Assert.True(at.TotalSeconds > 5);
        deviceError = null;
        player.Resume();
        Until(() => deviceError != null);
        Assert.Equal(PlayState.Paused, player.Status.State);
        Assert.Single(outs.Opened); // 다른 장치로 몰래 넘어가지 않는다
        outs.Missing = false;
        player.Resume();
        Until(() => outs.Opened.Count == 2 && player.Status.Position > at + TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void 장치와_모드를_재생_중에_바꾼다()
    {
        player.Play([$"1:{R}:900000"]);
        Until(() => started.Count == 1);
        Assert.True(outs.Last!.Exclusive);
        player.SetOutput("b", false);
        Until(() => outs.Opened.Count == 2 && player.Status is { State: PlayState.Playing, Device: "b", Exclusive: false });
        Assert.True(outs.Opened[0].Disposed);
    }

    [Fact]
    public void 음량과_음소거()
    {
        player.SetVolume(0.5);
        player.Play([$"1:{R}:900000"]);
        Until(() => outs.Heard.Length > 5000);
        Assert.Equal((int)(NumberDecoder.Value(1, 3000) * 0.125), outs.Heard[3000]);
        player.SetMuted(true);
        Until(() => outs.Last!.Left().TakeLast(1000).All(v => v == 0));
        var at = player.Status.Position;
        Until(() => player.Status.Position > at + TimeSpan.FromSeconds(1)); // 음소거 중에도 흘러간다
        Assert.Equal(PlayState.Playing, player.Status.State);
    }

    [Fact]
    public void 한곡_반복()
    {
        player.SetRepeat(RepeatMode.One);
        player.Play([$"1:{R}:9000", $"2:{R}:9000"]);
        Until(() => started.Count >= 4);
        player.SetRepeat(RepeatMode.Off);
        UntilStopped();
        var h = outs.Heard;
        Assert.Equal(Song(1, 9000).Concat(Song(1, 9000)).Concat(Song(1, 9000)), h[..27000]);
        Assert.Equal(Song(2, 9000), h[^9000..]);
    }

    [Fact]
    public void 마구_눌러도_죽지_않고_끝까지_간다()
    {
        var r = new Random(3);
        player.Play(Enumerable.Range(1, 20).Select(i => $"{i}:{(i % 3 == 0 ? 16000 : 8000)}:{r.Next(1, 40000)}"));
        for (int i = 0; i < 1500; i++)
        {
            var items = player.Queue.Items;
            var any = items.Count > 0 ? items[r.Next(items.Count)].Id : 0;
            switch (r.Next(14))
            {
                case 0: player.Next(); break;
                case 1: player.Previous(); break;
                case 2: player.Seek(TimeSpan.FromSeconds(r.NextDouble() * 5)); break;
                case 3: player.Pause(); break;
                case 4: case 5: player.Resume(); break;
                case 6: player.SetShuffle(r.Next(2) == 0); break;
                case 7: player.SetRepeat((RepeatMode)r.Next(3)); break;
                case 8: player.AddNext([$"{r.Next(1, 90)}:8000:{r.Next(1, 30000)}", "깨짐"]); break;
                case 9: player.Remove(any); break;
                case 10: player.Move(any, r.Next(20)); break;
                case 11: player.JumpTo(any); break;
                case 12: player.SetOutput(r.Next(2) == 0 ? "a" : "b", r.Next(2) == 0); break;
                case 13: player.PlayNow([$"{r.Next(1, 90)}:16000:{r.Next(1, 30000)}"]); break;
            }
            if (i % 4 == 0) Thread.Sleep(r.Next(6));
        }
        Assert.Null(deviceError);
        player.SetRepeat(RepeatMode.Off);
        player.Play([$"99:{R}:9000"]);
        Until(() => started.LastOrDefault()?.StartsWith("99:") == true && player.Status.State == PlayState.Stopped);
        Assert.Equal(Song(99, 9000), outs.Heard[^9000..]);
    }

    [Fact]
    public void 되살린_대기열은_누를_때까지_열지_않고_그_위치부터_이어진다()
    {
        player.Restore(new([$"1:{R}:20000", $"2:{R}:40000", $"3:{R}:5000"], [0, 1, 2], 1, 2, false, RepeatMode.Off));
        Until(() => player.Status.Item?.Path == $"2:{R}:40000");
        Assert.Equal((PlayState.Stopped, 2.0, 0), (player.Status.State, player.Status.Position.TotalSeconds, opened));
        player.AddLast([$"4:{R}:100"]); // 다른 것을 넣어도 위치를 잊지 않는다
        Until(() => player.Queue.Items.Count == 4);
        Assert.Equal(2, player.Save().Seconds);
        player.Resume();
        UntilStopped();
        Assert.Equal(Song(2, 40000, 2 * R + 80).Concat(Song(3, 5000)).Concat(Song(4, 100)), outs.Heard.Skip(80)); // 곡 중간에서 시작하면 10ms 동안 소리를 키운다
    }

    [Fact]
    public void 되살린_뒤_위치를_옮기거나_다음_곡으로_갈_수_있다()
    {
        QueueState s = new([$"1:{R}:20000", $"2:{R}:40000"], [0, 1], 0, 1, false, RepeatMode.Off);
        player.Restore(s);
        player.Seek(TimeSpan.FromSeconds(2));
        Until(() => player.Status.Position.TotalSeconds == 2);
        player.Next();
        UntilStopped();
        Assert.Equal(Song(2, 40000), outs.Heard);
    }
}
