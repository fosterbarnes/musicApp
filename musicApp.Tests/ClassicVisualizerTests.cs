using musicApp.Visualizer;
using Xunit;

namespace musicApp.Tests;

public class ClassicVisualizerTests
{
    private static float[] Sine(float amplitude, int length = 4096, float hz = 220f, int rate = 48000)
    {
        var samples = new float[length];
        for (int i = 0; i < length; i++)
            samples[i] = amplitude * MathF.Sin(MathF.Tau * hz * i / rate);
        return samples;
    }

    private static float Peak(WaveTrace wave)
    {
        float peak = 0f;
        foreach (float v in wave.Values)
            peak = Math.Max(peak, Math.Abs(v));
        return peak;
    }

    [Fact]
    public void QuietAndLoudRecordingsDrawTheSameSize()
    {
        var quiet = new WaveTrace();
        var loud = new WaveTrace();
        for (int frame = 0; frame < 300; frame++) // 5 s at 60 fps: the loud trace's peak memory has caught up
        {
            quiet.Update(Sine(0.03f), 1f / 60, 1f);
            loud.Update(Sine(0.6f), 1f / 60, 1f);
        }

        Assert.Equal(1f, Peak(quiet), 1);
        Assert.Equal(Peak(loud), Peak(quiet), 2);
    }

    [Fact]
    public void SilenceAndHissStayFlat()
    {
        var wave = new WaveTrace();
        var hiss = new float[4096];
        var random = new Random(1);
        for (int i = 0; i < hiss.Length; i++)
            hiss[i] = (float)(random.NextDouble() - 0.5) * 2e-4f; // about -80 dBFS
        for (int frame = 0; frame < 300; frame++)
            wave.Update(hiss, 1f / 60, 1f);

        Assert.True(Peak(wave) < 0.01f);
    }

    [Fact]
    public void WaveEndsAtZeroSoRingsClose()
    {
        var wave = new WaveTrace();
        wave.Update(Sine(0.5f, hz: 1000f), 1f / 60, 1f);

        Assert.Equal(0f, wave.Values[0]);
        Assert.Equal(0f, wave.Values[^1]);
    }

    [Fact]
    public void LooksChangeAtTheSameTimesAtAnyFrameRate()
    {
        static List<double> Changes(int fps)
        {
            var director = new PresetDirector(new Random(7));
            var changes = new List<double>();
            float last = director.Blend;
            for (int frame = 1; frame <= fps * 90; frame++)
            {
                director.Update(1f / fps, 0.5f);
                if (director.Blend < last)
                    changes.Add((double)frame / fps);
                last = director.Blend;
            }
            return changes;
        }

        var slow = Changes(30);
        var fast = Changes(144);
        Assert.InRange(slow.Count, (int)(90 / PresetDirector.MaxHoldSeconds), (int)(90 / PresetDirector.MinHoldSeconds));
        Assert.Equal(slow.Count, fast.Count);
        for (int i = 0; i < slow.Count; i++)
            Assert.Equal(slow[i], fast[i], 0.05);
    }
}
