namespace Music.Core.Playback;

/// <summary>
/// 전용 스레드가 미리 디코딩해 3초 버퍼를 채운다. 샘플레이트와 종류(PCM, DSD)가 같은 다음 곡은 같은 버퍼에
/// 바로 이어 붙이고, 다르면 연 디코더를 <see cref="TakeHandOver"/> 로 넘기고 멈춘다.
/// </summary>
sealed class Pipeline : IDisposable
{
    public sealed class Segment(QueueItem item, long start, long startFrame, long length)
    {
        public QueueItem Item => item;
        public Cursor Cursor;
        public long Start => start;           // 버퍼에 쓰인 전체 프레임 기준 시작점
        public long StartFrame => startFrame; // 곡 안에서의 시작점
        public long Length = length;
        public bool Done, Entered;
    }

    const double BufferSeconds = 3, ReadySeconds = 0.3, LiveSeconds = 1;

    readonly object gate = new();
    readonly PlayQueue queue;
    readonly Func<string, Decoder> open;
    readonly Action<QueueItem, Exception> onFailed;
    readonly List<Segment> segments = [];
    readonly Queue<Segment> entered = [];
    readonly double startSeconds;
    int[] ring = [];
    long written, read;
    int generation, rate;
    bool ended, ready, dsd, live, starving;
    Decoder? playing;
    volatile bool quit;
    Cursor last;
    (Cursor, QueueItem, Decoder?)? first;
    (Cursor, QueueItem, Decoder?)? handOver;

    public Pipeline(PlayQueue queue, Func<string, Decoder> open, Action<QueueItem, Exception> onFailed, Cursor cursor, QueueItem item, double startSeconds = 0, Decoder? decoder = null)
    {
        (this.queue, this.open, this.onFailed, this.startSeconds) = (queue, open, onFailed, startSeconds);
        first = (cursor, item, decoder);
        last = cursor;
        new Thread(Run) { IsBackground = true, Name = "디코딩", Priority = ThreadPriority.AboveNormal }.Start();
    }

    public double StartSeconds => startSeconds;
    public bool Ready { get { lock (gate) return ready; } }
    public int SampleRate { get { lock (gate) return rate; } }
    public bool Dsd { get { lock (gate) return dsd; } }

    /// <summary>방송이 늦게 와서 모일 때까지 소리를 멈추고 있다.</summary>
    public bool Starving { get { lock (gate) return starving; } }

    /// <summary>더 채울 것도, 남은 소리도 없다.</summary>
    public bool Finished { get { lock (gate) return ended && read == written; } }

    /// <summary>지금 소리가 나가는 곡과 그 안의 위치(프레임).</summary>
    public (Segment Segment, long Frame)? Current
    {
        get { lock (gate) return Find() is { } s ? (s, read - s.Start + s.StartFrame) : null; }
    }

    Segment? Find()
    {
        while (segments.Count > 0)
        {
            var s = segments[0];
            if (!s.Entered) { s.Entered = true; entered.Enqueue(s); }
            if (segments.Count == 1 || segments[1].Start > read) return s;
            segments.RemoveAt(0);
        }
        return null;
    }

    /// <summary>지난번 뒤로 소리가 나가기 시작한 곡들. 아주 짧은 곡도 빠뜨리지 않는다.</summary>
    public Segment[] TakeEntered()
    {
        lock (gate)
        {
            Find();
            var r = entered.ToArray();
            entered.Clear();
            return r;
        }
    }

    /// <summary>재생 스레드가 부른다. 복사만 하며, 채운 프레임 수를 돌려준다.</summary>
    public int Read(Span<int> buffer)
    {
        lock (gate)
        {
            if (rate == 0) return 0;
            // 방송은 바닥났을 때 오는 대로 내보내면 잘게 끊긴다. 조금 모은 뒤에 다시 시작한다.
            if (live && !ended && written - read < (starving ? rate * LiveSeconds : buffer.Length / 2)) { starving = true; return 0; }
            starving = false;
            int capacity = ring.Length / 2;
            int n = (int)Math.Min(written - read, buffer.Length / 2), at = (int)(read % capacity), a = Math.Min(n, capacity - at);
            ring.AsSpan(at * 2, a * 2).CopyTo(buffer);
            ring.AsSpan(0, (n - a) * 2).CopyTo(buffer[(a * 2)..]);
            read += n;
            return n;
        }
    }

    /// <summary>
    /// 대기열이 바뀌었을 때 지금 곡 뒤에 미리 붙여 둔 것을 버리고 다음 곡을 다시 정하게 한다.
    /// 그 사이 다른 곡으로 넘어갔으면 아무것도 하지 않고 false 를 돌려준다.
    /// </summary>
    public bool Rollback(long itemId, Cursor cursor)
    {
        lock (gate)
        {
            if (Find() is not { } s || s.Item.Id != itemId) return false;
            s.Cursor = last = cursor;
            if (!s.Done) return true;
            if (segments.Count > 1)
            {
                written = segments[1].Start;
                segments.RemoveRange(1, segments.Count - 1);
            }
            handOver?.Item3?.Dispose();
            handOver = null;
            ended = false;
            generation++;
            Monitor.PulseAll(gate);
            return true;
        }
    }

    public (Cursor Cursor, QueueItem Item, Decoder? Decoder)? TakeHandOver()
    {
        lock (gate)
        {
            var h = handOver;
            handOver = null;
            return h;
        }
    }

    void Run()
    {
        Decoder? decoder = null;
        Segment? segment = null;
        int mine = 0;
        var chunk = new int[4096 * 2];
        while (!quit)
        {
            if (decoder == null)
            {
                (Cursor Cursor, QueueItem Item, Decoder? Decoder)? next;
                bool isFirst;
                lock (gate)
                {
                    mine = generation;
                    isFirst = first != null;
                    next = first ?? (queue.Next(last, true) is { } q ? (q.Cursor, q.Item, null) : null);
                    first = null;
                    if (next == null)
                    {
                        ended = ready = true;
                        while (!quit && mine == generation) Monitor.Wait(gate, 200);
                        continue;
                    }
                }
                var (cursor, item, _) = next.Value;
                long start = 0;
                try
                {
                    decoder = next.Value.Decoder ?? open(item.Path);
                    if (isFirst && startSeconds > 0)
                    {
                        start = Math.Min((long)(startSeconds * decoder.SampleRate), Math.Max(0, decoder.Length));
                        decoder.Seek(start);
                    }
                }
                catch (Exception e)
                {
                    decoder?.Dispose();
                    decoder = null;
                    lock (gate) { if (mine != generation) continue; last = cursor; }
                    Fail(item, e);
                    continue;
                }
                lock (gate)
                {
                    if (quit || mine != generation) { decoder.Dispose(); decoder = null; continue; }
                    last = cursor;
                    if (rate == 0)
                    {
                        (rate, dsd, live) = (decoder.SampleRate, decoder.Dsd, decoder.Live);
                        ring = new int[(int)(rate * BufferSeconds) * 2];
                    }
                    else if (decoder.SampleRate != rate || decoder.Dsd != dsd)
                    {
                        handOver = (cursor, item, decoder);
                        decoder = null;
                        ended = ready = true;
                        while (!quit && mine == generation) Monitor.Wait(gate, 200);
                        continue;
                    }
                    segments.Add(segment = new Segment(item, written, start, decoder.Length) { Cursor = cursor });
                    playing = decoder;
                }
            }

            int n;
            Exception? error = null;
            try { n = decoder.Read(chunk); }
            catch (Exception e) { n = 0; error = e; }
            lock (gate)
            {
                while (n > 0 && !quit && mine == generation && ring.Length / 2 - (written - read) < n)
                {
                    ready = true;
                    Monitor.Wait(gate, 10);
                }
                if (quit) break;
                if (mine != generation) { decoder.Dispose(); decoder = null; continue; }
                if (n > 0)
                {
                    int capacity = ring.Length / 2, at = (int)(written % capacity), a = Math.Min(n, capacity - at);
                    chunk.AsSpan(0, a * 2).CopyTo(ring.AsSpan(at * 2));
                    chunk.AsSpan(a * 2, (n - a) * 2).CopyTo(ring);
                    written += n;
                    if (written - read >= rate * (live ? LiveSeconds : ReadySeconds)) ready = true;
                    continue;
                }
                segment!.Done = true;
                segment.Length = written - segment.Start + segment.StartFrame;
            }
            decoder.Dispose();
            decoder = null;
            // 소리가 전혀 없는 곡은 반복 재생에서 끝없이 돌지 않도록 실패로 본다.
            if (error != null || segment.Length == 0) Fail(segment.Item, error ?? new InvalidDataException("소리가 없는 파일입니다."));
        }
        decoder?.Dispose();
        lock (gate)
        {
            handOver?.Item3?.Dispose();
            handOver = null;
            first?.Item3?.Dispose();
        }
    }

    void Fail(QueueItem item, Exception e)
    {
        if (quit) return;
        queue.MarkFailed(item);
        onFailed(item, e);
    }

    /// <summary>기다리지 않는다. 느린 파일을 읽던 중이어도 스레드가 스스로 정리하고 끝난다.</summary>
    public void Dispose()
    {
        lock (gate) { quit = true; playing?.Cancel(); Monitor.PulseAll(gate); }
    }
}
