namespace Music.Core.Playback;

/// <summary>재생 막대에 그릴 곡의 소리 크기</summary>
public static class Waveform
{
    public const int Points = 400;

    /// <summary>
    /// 곡을 400칸으로 나누어 칸마다 소리 크기(RMS)를 0~255 로 준다. 가장 큰 칸이 255 다.
    /// 요즘 음악은 순간 최댓값이 거의 모두 끝까지 차 있어 최댓값으로 그리면 모양이 보이지 않는다.
    /// </summary>
    public static byte[] Read(Decoder d, CancellationToken cancel = default)
    {
        var (sum, count) = (new double[Points], new long[Points]);
        var b = new int[16384];
        long length = Math.Max(1, d.Length), at = 0;
        for (int n; (n = d.Read(b)) > 0; at += n)
        {
            cancel.ThrowIfCancellationRequested();
            for (int i = 0; i < n;)
            {
                // 길이는 어림값일 수 있다. 재생 위치도 같은 길이로 재므로 넘치는 것은 마지막 칸에 넣는다.
                int p = (int)Math.Min((at + i) * Points / length, Points - 1);
                int end = p == Points - 1 ? n : (int)Math.Min(n, ((p + 1) * length + Points - 1) / Points - at);
                double s = 0;
                for (int k = i * 2; k < end * 2; k++) { double v = b[k] / 2147483648.0; s += v * v; }
                sum[p] += s;
                count[p] += end - i;
                i = end;
            }
        }
        var size = new double[Points];
        // 아주 짧은 곡은 비는 칸이 생긴다. 앞 칸과 같게 둔다.
        for (int i = 0; i < Points; i++) size[i] = count[i] > 0 ? Math.Sqrt(sum[i] / count[i]) : i > 0 && i * length / Points < at ? size[i - 1] : 0;
        double top = size.Max();
        return size.Select(v => top > 0 ? (byte)Math.Round(v / top * 255) : (byte)0).ToArray();
    }
}
