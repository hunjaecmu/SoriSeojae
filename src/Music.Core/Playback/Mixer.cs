namespace Music.Core.Playback;

/// <summary>재생 스레드가 부르는 마지막 단계. 음량, 일시 정지, 곡 바꾸기를 딱 소리 없이 처리한다.</summary>
sealed class Mixer
{
    readonly Lock gate = new();
    Pipeline? active, next;
    double gain, volume = 1;
    bool paused = true;
    long silent;
    int underruns;

    public double Volume { get { lock (gate) return volume; } set { lock (gate) volume = value; } }
    public bool Paused { get { lock (gate) return paused; } set { lock (gate) { paused = value; silent = 0; } } }
    public int Underruns { get { lock (gate) return underruns; } }

    /// <summary>연속으로 내보낸 무음 프레임. 장치 버퍼에 남은 소리가 다 나갔는지 판단하는 데 쓴다.</summary>
    public long SilentFrames { get { lock (gate) return silent; } }

    /// <summary>
    /// 소리가 나가는 중이면 짧게 줄였다가 바꾸고, 아니면 바로 바꾼다. 일시 정지 여부도 함께 바꿔야
    /// 그 틈에 재생 스레드가 새 곡의 첫머리를 줄여 버리지 않는다.
    /// </summary>
    public void Set(Pipeline? pipeline, bool fade, bool pause)
    {
        lock (gate)
        {
            silent = 0;
            paused = pause;
            if (fade && active != null && pipeline != null) next = pipeline;
            else { active = pipeline; next = null; gain = StartGain(pipeline); }
        }
    }

    /// <summary>곡의 처음부터면 첫 음을 깎지 않고, 중간부터면 0 에서 키워 딱 소리를 막는다.</summary>
    double StartGain(Pipeline? p) => p is { StartSeconds: 0 } && !paused ? volume : 0;

    int mark;

    /// <summary>
    /// DSD 원본(DoP)을 내보낸다. 값을 조금도 바꾸지 않으므로 음량은 켜고 끄기만 된다. 소리가 없는 동안에도 표시가 끊기면
    /// 장치가 PCM 으로 돌아가므로 DSD 의 무음을 계속 보낸다.
    /// </summary>
    public void ReadDsd(Span<int> buffer, int rate)
    {
        lock (gate)
        {
            int total = buffer.Length / 2, done = 0;
            if (next != null)
            {
                done = Math.Min(total, Math.Max(1, rate / 100)); // 곡을 바꾸는 사이에 짧은 무음을 둔다
                buffer[..(done * 2)].Fill(DopDecoder.Silence);
                (active, next) = (next, null);
            }
            var rest = buffer[(done * 2)..];
            int want = total - done, n = 0;
            if (paused) silent += want;
            else n = Take(rest, true);
            if (volume <= 0) n = 0; // 위치는 흘러가고 소리만 끈다
            rest[(n * 2)..].Fill(DopDecoder.Silence);
            for (int i = 0; i < buffer.Length; i += 2, mark ^= 1)
            {
                int m = mark == 0 ? 0x05 << 24 : unchecked((int)0xFA000000);
                buffer[i] |= m;
                buffer[i + 1] |= m;
            }
        }
    }

    public void Read(Span<int> buffer, int rate)
    {
        lock (gate)
        {
            int total = buffer.Length / 2, ramp = Math.Max(1, rate / 100), done = 0;
            if (next != null)
            {
                done = Math.Min(total, ramp);
                Play(buffer[..(done * 2)], 0, done, false);
                active = next;
                next = null;
                gain = StartGain(active);
            }
            var rest = buffer[(done * 2)..];
            if (!paused) Play(rest, volume, ramp, true);
            else
            {
                int fade = gain > 0 ? Math.Min(total - done, ramp) : 0;
                if (fade > 0) Play(rest[..(fade * 2)], 0, fade, false);
                rest[(fade * 2)..].Clear();
                gain = 0;
                silent += total - done - fade;
            }
        }
    }

    int Take(Span<int> buffer, bool count)
    {
        int want = buffer.Length / 2, n = active?.Read(buffer) ?? 0;
        if (n > 0) silent = 0;
        if (n < want)
        {
            if (active?.Finished ?? true) silent += want - n;
            else if (count) underruns++;
        }
        return n;
    }

    void Play(Span<int> buffer, double target, int ramp, bool count)
    {
        int n = Take(buffer, count);
        buffer[(n * 2)..].Clear();
        if (gain == 1 && target == 1) return; // 100% 에서는 샘플을 건드리지 않는다
        double from = gain;
        for (int i = 0; i < n; i++)
        {
            double g = i >= ramp ? target : from + (target - from) * (i + 1) / ramp;
            buffer[i * 2] = (int)(buffer[i * 2] * g);
            buffer[i * 2 + 1] = (int)(buffer[i * 2 + 1] * g);
        }
        if (n > 0) gain = n >= ramp ? target : from + (target - from) * n / ramp;
    }
}
