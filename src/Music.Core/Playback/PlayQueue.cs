namespace Music.Core.Playback;

public enum RepeatMode { Off, All, One }

/// <summary>대기열의 한 자리. 같은 곡을 두 번 넣으면 Id 가 다른 두 자리가 된다.</summary>
public sealed record QueueItem(long Id, string Path);

/// <summary>재생 순서 안의 위치. 전체 반복에서는 한 바퀴가 끝날 때마다 Round 가 1 늘어난다.</summary>
public readonly record struct Cursor(int Round, int Position);

/// <summary>껐다 켤 때 되살릴 대기열. Order 는 재생 순서로 놓은 Paths 의 번호, Current 는 Order 안의 자리(없으면 -1)</summary>
public sealed record QueueState(IReadOnlyList<string> Paths, IReadOnlyList<int> Order, int Current, double Seconds, bool Shuffle, RepeatMode Repeat);

/// <summary>대기열과 섞기·반복 규칙. 여러 스레드에서 불러도 된다.</summary>
/// <param name="lastId">두 대기열을 함께 쓸 때 자리 번호가 겹치지 않게 한다.</param>
public sealed class PlayQueue(Random? random = null, long lastId = 0)
{
    readonly Lock gate = new();
    readonly Random random = random ?? new Random();
    readonly List<QueueItem> items = [];
    readonly List<List<QueueItem>> rounds = [[]]; // rounds[0] 이 지금 도는 바퀴
    readonly HashSet<long> failed = [];
    int firstRound, position = -1;
    long lastId = lastId;
    bool shuffle;
    RepeatMode repeat;

    public IReadOnlyList<QueueItem> Items { get { lock (gate) return items.ToArray(); } }

    /// <summary>지금 곡 다음부터 재생될 순서.</summary>
    public IReadOnlyList<QueueItem> Upcoming { get { lock (gate) return rounds[0].Skip(position + 1).ToArray(); } }

    /// <summary>이번 바퀴의 재생 순서 전체. 섞기 중이면 섞인 순서다. <see cref="Move"/> 의 자리는 이 순서를 따른다.</summary>
    public IReadOnlyList<QueueItem> Order { get { lock (gate) return rounds[0].ToArray(); } }

    public QueueItem? Current { get { lock (gate) return position < 0 ? null : rounds[0][position]; } }
    public Cursor? CurrentCursor { get { lock (gate) return position < 0 ? null : new Cursor(firstRound, position); } }

    public RepeatMode Repeat
    {
        get { lock (gate) return repeat; }
        set { lock (gate) { repeat = value; DropLater(); } }
    }

    public bool Shuffle
    {
        get { lock (gate) return shuffle; }
        set
        {
            lock (gate)
            {
                if (shuffle == value) return;
                shuffle = value;
                Reorder(position < 0 ? null : rounds[0][position]);
            }
        }
    }

    public void Set(IEnumerable<string> paths, int start = 0)
    {
        lock (gate)
        {
            items.Clear();
            failed.Clear();
            items.AddRange(paths.Select(Make));
            Reorder(items.Count == 0 ? null : items[Math.Clamp(start, 0, items.Count - 1)]);
        }
    }

    /// <summary>지금 곡 바로 다음에 넣는다. 넣은 첫 자리를 돌려준다.</summary>
    public QueueItem? AddNext(IEnumerable<string> paths)
    {
        lock (gate)
        {
            var add = paths.Select(Make).ToList();
            if (add.Count == 0) return null;
            int at = position < 0 ? -1 : items.IndexOf(rounds[0][position]);
            items.InsertRange(at + 1, add);
            rounds[0].InsertRange(position + 1, add);
            if (position < 0) position = 0;
            DropLater();
            return add[0];
        }
    }

    public QueueItem? AddLast(IEnumerable<string> paths)
    {
        lock (gate)
        {
            var add = paths.Select(Make).ToList();
            if (add.Count == 0) return null;
            items.AddRange(add);
            rounds[0].AddRange(add);
            if (position < 0) position = 0;
            DropLater();
            return add[0];
        }
    }

    /// <summary>한 자리를 뺀다. 지금 곡을 빼면 다음 곡이 지금 곡이 된다.</summary>
    public void Remove(long id)
    {
        lock (gate)
        {
            int i = rounds[0].FindIndex(x => x.Id == id);
            if (i < 0) return;
            items.RemoveAll(x => x.Id == id);
            rounds[0].RemoveAt(i);
            failed.Remove(id);
            if (i < position) position--;
            if (position >= rounds[0].Count) position = rounds[0].Count - 1;
            DropLater();
        }
    }

    public void Clear() => Set([]);

    /// <param name="playing">Seconds 가 이 곡의 위치일 때만 저장한다</param>
    public QueueState Save(long? playing, double seconds)
    {
        lock (gate)
        {
            var index = items.Select((x, i) => (x.Id, i)).ToDictionary(x => x.Id, x => x.i);
            return new(items.Select(x => x.Path).ToArray(), rounds[0].Select(x => index[x.Id]).ToArray(), position,
                position >= 0 && rounds[0][position].Id == playing ? seconds : 0, shuffle, repeat);
        }
    }

    public void Restore(QueueState s)
    {
        lock (gate)
        {
            items.Clear();
            failed.Clear();
            items.AddRange(s.Paths.Select(Make));
            (shuffle, repeat) = (s.Shuffle, s.Repeat);
            rounds.Clear();
            firstRound++;
            bool good = s.Order.Order().SequenceEqual(Enumerable.Range(0, items.Count));
            rounds.Add(good ? s.Order.Select(i => items[i]).ToList() : [.. items]);
            position = items.Count == 0 ? -1 : Math.Clamp(s.Current, -1, items.Count - 1);
        }
    }

    /// <summary>대기열 목록에서 자리를 옮긴다. 섞기 중에는 재생될 순서를 옮긴다.</summary>
    public void Move(long id, int to)
    {
        lock (gate)
        {
            var current = position < 0 ? null : rounds[0][position];
            var list = shuffle ? rounds[0] : items;
            int from = list.FindIndex(x => x.Id == id);
            if (from < 0) return;
            var item = list[from];
            list.RemoveAt(from);
            list.Insert(Math.Clamp(to, 0, list.Count), item);
            if (!shuffle) rounds[0] = [.. items];
            position = rounds[0].IndexOf(current!);
            DropLater();
        }
    }

    /// <summary>다음 위치. 자동으로 넘어갈 때만 한 곡 반복을 따른다. 열리지 않은 곡은 건너뛴다.</summary>
    public (Cursor Cursor, QueueItem Item)? Next(Cursor from, bool automatic)
    {
        lock (gate)
        {
            int r = from.Round - firstRound, p = from.Position;
            if (r < 0 || r >= rounds.Count || p < 0 || p >= rounds[r].Count) return null;
            if (automatic && repeat == RepeatMode.One)
                return failed.Contains(rounds[r][p].Id) ? null : (from, rounds[r][p]);
            for (int tries = 0; tries < items.Count; tries++)
            {
                if (++p >= rounds[r].Count)
                {
                    if (repeat == RepeatMode.Off) return null;
                    if (++r == rounds.Count) rounds.Add(NewRound(rounds[^1][^1]));
                    p = 0;
                }
                if (!failed.Contains(rounds[r][p].Id)) return (new Cursor(firstRound + r, p), rounds[r][p]);
            }
            return null;
        }
    }

    public Cursor? Previous()
    {
        lock (gate)
        {
            int p = position;
            for (int tries = 0; tries < rounds[0].Count; tries++)
            {
                if (--p < 0)
                {
                    if (repeat == RepeatMode.Off) return null;
                    p = rounds[0].Count - 1;
                }
                if (!failed.Contains(rounds[0][p].Id)) return new Cursor(firstRound, p);
            }
            return null;
        }
    }

    public QueueItem? At(Cursor c)
    {
        lock (gate)
        {
            int r = c.Round - firstRound;
            return r >= 0 && r < rounds.Count && c.Position >= 0 && c.Position < rounds[r].Count ? rounds[r][c.Position] : null;
        }
    }

    public void MoveTo(Cursor c)
    {
        lock (gate)
        {
            if (At(c) is null) return;
            rounds.RemoveRange(0, c.Round - firstRound);
            firstRound = c.Round;
            position = c.Position;
        }
    }

    public Cursor? Find(long id)
    {
        lock (gate)
        {
            int i = rounds[0].FindIndex(x => x.Id == id);
            return i < 0 ? null : new Cursor(firstRound, i);
        }
    }

    public void MarkFailed(QueueItem item) { lock (gate) failed.Add(item.Id); }
    public void ClearFailed(QueueItem item) { lock (gate) failed.Remove(item.Id); }

    QueueItem Make(string path) => new(++lastId, path);

    void DropLater() => rounds.RemoveRange(1, rounds.Count - 1);

    void Reorder(QueueItem? current)
    {
        rounds.Clear();
        firstRound++;
        var order = new List<QueueItem>(items);
        if (shuffle)
        {
            random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(order));
            if (current != null) { order.Remove(current); order.Insert(0, current); } // 지금 곡부터 시작해야 모든 곡이 한 번씩 나온다
        }
        rounds.Add(order);
        position = current == null ? -1 : order.IndexOf(current);
    }

    List<QueueItem> NewRound(QueueItem last)
    {
        var order = new List<QueueItem>(items);
        if (!shuffle) return order;
        random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(order));
        if (order.Count > 1 && order[0] == last) (order[0], order[^1]) = (order[^1], order[0]); // 같은 곡이 이어지지 않게
        return order;
    }
}
