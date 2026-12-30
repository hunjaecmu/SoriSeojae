namespace Music.Core.Playback;

/// <summary>
/// 모든 디코더의 공통 모양. 채널은 항상 2개, 샘플은 32bit 에 왼쪽 정렬한 정수다.
/// 16·24bit 원본은 아래쪽 비트가 0 이므로 값이 그대로 보존된다.
/// </summary>
public abstract class Decoder : IDisposable
{
    public abstract int SampleRate { get; }

    /// <summary>샘플이 소리가 아니라 DSD 원본이다. <see cref="DopDecoder"/> 참고.</summary>
    public virtual bool Dsd => false;

    /// <summary>끝이 없는 인터넷 방송이다. 길이는 0 이고 위치를 옮길 수 없다.</summary>
    public virtual bool Live => false;

    /// <summary>다른 스레드에서 불러, 기다리고 있는 <see cref="Read"/> 를 곧 끝내게 한다.</summary>
    public virtual void Cancel() { }

    /// <summary>전체 길이(프레임). 압축 형식에서는 어림값일 수 있다.</summary>
    public abstract long Length { get; }

    /// <summary>좌우 교차 샘플을 채우고 채운 프레임 수를 돌려준다. 0 이면 끝이다.</summary>
    public abstract int Read(Span<int> buffer);

    public abstract void Seek(long frame);
    public abstract void Dispose();

    public static Decoder Open(string path)
    {
        if (Radio.RadioDecoder.Is(path)) return new Radio.RadioDecoder(path);
        Span<byte> head = stackalloc byte[4];
        using (var f = File.OpenRead(path)) f.ReadAtLeast(head, 4, false);
        if (head.SequenceEqual("OggS"u8)) return new OggDecoder(path);
        if (DsdFile.Is(head) && DsdFile.TryOpen(path) is { } dsd) return new DsdDecoder(dsd);

        var decoder = new MfDecoder(path);
        try
        {
            if (Mp3Gapless.Read(path) is { } g && g.Matches(decoder.Length)) return new TrimDecoder(decoder, g.Skip, g.Length);
            return decoder;
        }
        catch
        {
            decoder.Dispose();
            throw;
        }
    }
}

/// <summary>앞을 잘라 내고 정해진 길이까지만 읽는다.</summary>
public sealed class TrimDecoder(Decoder inner, long skip, long length) : Decoder
{
    long position;
    bool started;

    public override int SampleRate => inner.SampleRate;
    public override long Length => length;

    public override int Read(Span<int> buffer)
    {
        if (!started) Seek(0);
        int want = (int)Math.Min(buffer.Length / 2, length - position);
        if (want <= 0) return 0;
        int n = inner.Read(buffer[..(want * 2)]);
        position += n;
        return n;
    }

    public override void Seek(long frame)
    {
        position = Math.Clamp(frame, 0, length);
        if (!started && position < inner.SampleRate)
        {
            // 처음부터 세어 버리면 디코더의 위치 이동 오차를 피할 수 있다.
            var drop = new int[8192];
            for (long left = skip + position; left > 0;)
            {
                int n = inner.Read(drop.AsSpan(0, (int)Math.Min(drop.Length, left * 2)));
                if (n == 0) break;
                left -= n;
            }
        }
        else inner.Seek(skip + position);
        started = true;
    }

    public override void Dispose() => inner.Dispose();
}
