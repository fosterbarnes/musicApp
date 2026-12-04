using NAudio.Wave;

namespace musicApp.Playback;

/// <summary>Passes samples through unchanged and copies them into a <see cref="SampleRing"/>.</summary>
public sealed class VisualizerTap : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly SampleRing _ring;

    public VisualizerTap(ISampleProvider source, SampleRing ring)
    {
        _source = source;
        _ring = ring;
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read > 0)
            _ring.Write(buffer.AsSpan(offset, read), WaveFormat.Channels, WaveFormat.SampleRate);
        return read;
    }
}
