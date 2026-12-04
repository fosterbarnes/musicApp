using System;
using System.Threading;
using musicApp.Helpers;

namespace musicApp.Playback;

/// <summary>
/// Mono copy of what the mixer produced, for visualizers. One writer (the audio thread) and one reader; neither
/// locks. The reader names the frame its window ends at, so it can stay behind the speaker by the output latency.
/// </summary>
public sealed class SampleRing
{
    private readonly float[] _buffer;
    private readonly int _mask;
    private long _written;
    private int _sampleRate = PlaybackResampler.DefaultOutputSampleRateHz;

    public SampleRing(int capacity = 1 << 16)
    {
        if (capacity <= 0 || (capacity & (capacity - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be a power of two.");
        _buffer = new float[capacity];
        _mask = capacity - 1;
    }

    public int Capacity => _buffer.Length;
    public long Written => Volatile.Read(ref _written);
    public int SampleRate => Volatile.Read(ref _sampleRate);

    /// <summary>The frame the speaker is playing now: everything after it is still in the output buffer.</summary>
    public long PlayedFrame(TimeSpan outputLatency) =>
        Math.Max(0, Written - (long)(outputLatency.TotalSeconds * SampleRate));

    /// <summary>Audio thread only. Mixes interleaved frames down to mono.</summary>
    public void Write(ReadOnlySpan<float> interleaved, int channels, int sampleRate)
    {
        Volatile.Write(ref _sampleRate, sampleRate);
        long written = _written;
        int frames = interleaved.Length / channels;
        float scale = 1f / channels;
        for (int frame = 0; frame < frames; frame++)
        {
            float sum = 0f;
            int first = frame * channels;
            for (int channel = 0; channel < channels; channel++)
                sum += interleaved[first + channel];
            _buffer[(int)((written + frame) & _mask)] = sum * scale;
        }
        Volatile.Write(ref _written, written + frames);
    }

    /// <summary>
    /// Copies the frames that end at <paramref name="end"/>; frames before the first write read as silence.
    /// False when <paramref name="end"/> is ahead of the writer or the writer overwrote part of the window.
    /// </summary>
    public bool TryRead(long end, Span<float> destination)
    {
        if (destination.Length > _buffer.Length)
            throw new ArgumentException("Window is larger than the ring.", nameof(destination));

        long start = end - destination.Length;
        long written = Written;
        if (end > written || start < written - _buffer.Length)
            return false;

        for (int i = 0; i < destination.Length; i++)
        {
            long frame = start + i;
            destination[i] = frame < 0 ? 0f : _buffer[(int)(frame & _mask)];
        }

        // The writer may have lapped the window while it was being copied.
        return start >= Written - _buffer.Length;
    }
}
