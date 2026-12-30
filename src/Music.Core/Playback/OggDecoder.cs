using NVorbis;

namespace Music.Core.Playback;

public sealed class OggDecoder : Decoder
{
    readonly VorbisReader reader;
    readonly int channels;
    float[] temp = [];

    public OggDecoder(string path)
    {
        reader = new VorbisReader(path);
        channels = reader.Channels;
    }

    public override int SampleRate => reader.SampleRate;
    public override long Length => reader.TotalSamples;

    public override int Read(Span<int> buffer)
    {
        int need = buffer.Length / 2 * channels;
        if (temp.Length < need) temp = new float[need];
        int n = reader.ReadSamples(temp, 0, need) / channels;
        Samples.FromFloat(temp.AsSpan(0, n * channels), channels, buffer);
        return n;
    }

    public override void Seek(long frame) => reader.SeekTo(Math.Clamp(frame, 0, Math.Max(0, Length - 1)));
    public override void Dispose() => reader.Dispose();
}
