using musicApp.Playback;
using NAudio.Wave;
using Xunit;

namespace musicApp.Tests;

public class VisualizerAnalysisTests
{
    private const int Rate = 48000;

    private static float[] Sine(double hz, float amplitude, int length, int startFrame = 0)
    {
        var samples = new float[length];
        for (int i = 0; i < length; i++)
            samples[i] = amplitude * (float)Math.Sin(2 * Math.PI * hz * (startFrame + i) / Rate);
        return samples;
    }

    private static int LoudestBand(SpectrumAnalyzer analyzer)
    {
        int best = 0;
        for (int b = 1; b < analyzer.BandCount; b++)
            if (analyzer.BandDb[b] > analyzer.BandDb[best])
                best = b;
        return best;
    }

    [Fact]
    public void FullScaleSineLandsInItsBandAtMinusThreeDb()
    {
        var analyzer = new SpectrumAnalyzer();
        analyzer.Update(Sine(1000, 1f, analyzer.FftSize), Rate, 1 / 60.0);

        int band = LoudestBand(analyzer);
        Assert.InRange(analyzer.BandCenterHz(band), 890f, 1125f);
        Assert.InRange(analyzer.BandDb[band], -4f, -2f);
        Assert.Equal(analyzer.Levels[band], analyzer.Levels.ToArray().Max());
        Assert.InRange(analyzer.Levels[band], 0.45f, 1f); // the neighbour blur spreads a lone tone
    }

    [Fact]
    public void SilenceShowsNothing()
    {
        var analyzer = new SpectrumAnalyzer();
        analyzer.Update(new float[analyzer.FftSize], Rate, 1 / 60.0);

        Assert.All(analyzer.Levels.ToArray(), level => Assert.Equal(0f, level));
        Assert.Equal(0f, analyzer.Loudness);
        Assert.Equal(0f, analyzer.Flux);
    }

    [Fact]
    public void QuietAndLoudMastersReachTheSameLevelOnceAutoGainSettles()
    {
        var loud = new SpectrumAnalyzer();
        var quiet = new SpectrumAnalyzer();
        loud.Update(Sine(1000, 1f, loud.FftSize), Rate, 1 / 60.0);
        quiet.Update(Sine(1000, 0.03f, quiet.FftSize), Rate, 1 / 60.0); // about -30 dBFS

        int band = LoudestBand(loud);
        Assert.Equal(band, LoudestBand(quiet));
        Assert.Equal(loud.Levels[band], quiet.Levels[band], 0.02f);
    }

    [Fact]
    public void ReleaseLooksTheSameAt30And144Fps()
    {
        float Decay(int fps)
        {
            var analyzer = new SpectrumAnalyzer();
            analyzer.Update(Sine(1000, 1f, analyzer.FftSize), Rate, 1.0 / fps);
            int band = LoudestBand(analyzer);
            float start = analyzer.Levels[band];
            var silence = new float[analyzer.FftSize];
            for (int frame = 0; frame < fps / 2; frame++) // half a second of silence
                analyzer.Update(silence, Rate, 1.0 / fps);
            return analyzer.Levels[band] / start;
        }

        float at30 = Decay(30), at144 = Decay(144);
        Assert.InRange(at30, 0.1f, 0.2f); // exp(-0.5 / 0.25): still falling, not snapped to zero
        Assert.Equal(at30, at144, 0.01f);
    }

    [Fact]
    public void FluxSpikesOnAnOnsetOnly()
    {
        var analyzer = new SpectrumAnalyzer();
        var tone = Sine(1000, 1f, analyzer.FftSize);
        analyzer.Update(new float[analyzer.FftSize], Rate, 1 / 60.0);
        analyzer.Update(tone, Rate, 1 / 60.0);
        float onset = analyzer.Flux;
        analyzer.Update(tone, Rate, 1 / 60.0);

        Assert.True(onset > 0.01f);
        Assert.True(analyzer.Flux < onset / 10);
    }

    [Fact]
    public void TapPassesAudioThroughAndRingReadsTheMonoMixBehindTheWriter()
    {
        var ring = new SampleRing(1024);
        var source = new BufferedSource(new[] { 1f, 0f, 0.5f, 0.5f, -1f, 1f }); // L,R frames
        var tap = new VisualizerTap(source, ring);
        var buffer = new float[6];

        Assert.Equal(6, tap.Read(buffer, 0, 6));
        Assert.Equal(new[] { 1f, 0f, 0.5f, 0.5f, -1f, 1f }, buffer);
        Assert.Equal(3, ring.Written);

        var window = new float[4];
        Assert.True(ring.TryRead(ring.Written, window));
        Assert.Equal(new[] { 0f, 0.5f, 0.5f, 0f }, window); // frame -1 is silence, then (L+R)/2
        Assert.False(ring.TryRead(ring.Written + 1, window)); // ahead of the writer
    }

    [Fact]
    public void RingRefusesAWindowTheWriterAlreadyOverwrote()
    {
        var ring = new SampleRing(8);
        ring.Write(new float[20], 1, Rate);

        Assert.False(ring.TryRead(10, new float[4])); // frames 6..9 were overwritten by 12..19
        Assert.True(ring.TryRead(20, new float[8]));
        Assert.Equal(20, ring.PlayedFrame(TimeSpan.Zero));
        Assert.Equal(0, ring.PlayedFrame(TimeSpan.FromMilliseconds(50))); // 2400 frames of latency, only 20 written
    }

    private sealed class BufferedSource : ISampleProvider
    {
        private readonly float[] _data;
        private int _position;

        public BufferedSource(float[] data) => _data = data;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _data.Length - _position);
            Array.Copy(_data, _position, buffer, offset, n);
            _position += n;
            return n;
        }
    }
}
