using System.Numerics;
using musicApp.Playback;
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

    private const float Wide = 16f / 9f;
    private const int Rate = 48000;

    // Plays a generated sound through the real analyzer at a fixed frame rate, the way the renderer does, and hands
    // each frame's analysis on.
    private static void Play(Func<int, float> sample, int fps, double seconds, Action<double, MusicSense> frame)
    {
        var analyzer = new SpectrumAnalyzer();
        var centers = new float[analyzer.BandCount];
        for (int b = 0; b < centers.Length; b++)
            centers[b] = analyzer.BandCenterHz(b);
        var music = new MusicSense(centers);
        var window = new float[analyzer.FftSize];
        for (int f = 1; f <= fps * seconds; f++)
        {
            int end = (int)((long)f * Rate / fps);
            for (int i = 0; i < window.Length; i++)
                window[i] = end - window.Length + i >= 0 ? sample(end - window.Length + i) : 0f;
            analyzer.Update(window, Rate, 1.0 / fps);
            music.Update(1f / fps, analyzer.BandDb, analyzer.LevelDb);
            frame((double)f / fps, music);
        }
    }

    // A steady tone at a given level: no beat, no hits.
    private static Func<int, float> Tone(Func<double, float> levelDb) =>
        i => MathF.Pow(10f, levelDb((double)i / Rate) / 20f) * 1.41f * MathF.Sin(MathF.Tau * 220f * i / Rate);

    // A kick on every beat at 120 BPM (a falling 55 Hz thump) over quiet noise-free hum.
    private static float Kicks(int i)
    {
        double t = (double)i / Rate, sinceBeat = t % 0.5;
        float kick = (float)(Math.Exp(-sinceBeat / 0.06) * Math.Sin(Math.Tau * 55 * sinceBeat));
        return 0.6f * kick + 0.02f * MathF.Sin(MathF.Tau * 330f * i / Rate);
    }

    private static List<double> Changes(int fps, double seconds, Func<int, float> sample)
    {
        var director = new PresetDirector(new Random(7));
        var changes = new List<double>();
        Play(sample, fps, seconds, (time, music) =>
        {
            int before = director.Changes;
            director.Update(1f / fps, music, Wide);
            if (director.Changes != before)
                changes.Add(time);
        });
        return changes;
    }

    [Fact]
    public void LooksChangeAtTheSameTimesAtAnyFrameRate()
    {
        var slow = Changes(30, 90, Tone(_ => -20f));
        var fast = Changes(144, 90, Tone(_ => -20f));

        // No beat and no jumps: every look lasts its phrase plus the late allowance.
        float shortest = PresetDirector.MinPhraseSeconds + PresetDirector.LateSeconds;
        float longest = PresetDirector.MaxPhraseSeconds + PresetDirector.LateSeconds;
        Assert.InRange(slow.Count, (int)(90 / longest), (int)(90 / shortest));
        Assert.Equal(slow.Count, fast.Count);
        for (int i = 0; i < slow.Count; i++)
            Assert.Equal(slow[i], fast[i], 0.05);
    }

    [Fact]
    public void SongJumpingLouderChangesTheLookAtOnce()
    {
        // Quiet for 3 s, then 18 dB louder for good.
        var changes = Changes(60, 30, Tone(t => t < 3 ? -30f : -12f));

        Assert.InRange(changes[0], 3.0, 3.6);
        // The new level is the new normal: no second jump, the next change waits for its phrase.
        Assert.True(changes.Count < 2 || changes[1] - changes[0] >= PresetDirector.MinPhraseSeconds);
    }

    [Fact]
    public void BeatClockLocksOntoAKickTrack()
    {
        float bpm = 0f, confidence = 0f;
        double phaseError = 0;
        int samples = 0;
        Play(Kicks, 60, 20, (time, music) =>
        {
            (bpm, confidence) = (music.Bpm, music.BeatConfidence);
            if (time > 10 && music.Kick > 0f)
            {
                // How far the clock is from a whole beat when the kick is heard, in beats (kicks are found a frame or
                // two after they start).
                double off = music.Beats - Math.Round(music.Beats);
                phaseError += Math.Abs(off);
                samples++;
            }
        });

        Assert.InRange(bpm, 118f, 122f);
        Assert.True(confidence > 0.6f);
        Assert.True(samples > 10);
        Assert.True(phaseError / samples < 0.1, $"Kicks land {phaseError / samples:F3} beats off the clock.");
    }

    [Fact]
    public void EveryShapeAndDanceStaysInViewAndFinite()
    {
        var wave = new WaveTrace();
        var audio = new float[WaveTrace.SamplesNeeded * 2];
        for (int i = 0; i < audio.Length; i++)
            audio[i] = Kicks(i) + 0.2f * MathF.Sin(MathF.Tau * 4000f * i / Rate);
        wave.Update(audio, 1f / 60, 1.4f);
        var points = new Vector2[ClassicPresets.Shapes.Max(s => s.Copies) * WaveTrace.Points];
        var shapes = new List<MovingShape>();
        foreach (var shape in ClassicPresets.Shapes)
            foreach (var motion in ClassicPresets.Motions)
                shapes.Add(new MovingShape(shape, motion, new Random(3)));

        Play(Kicks, 60, 20, (_, music) =>
        {
            foreach (var moving in shapes)
            {
                moving.Update(1f / 60, music, Wide);
                var pose = moving.Pose;
                Assert.InRange(MathF.Abs(pose.Anchor.X), 0f, Wide / 2f);
                Assert.InRange(MathF.Abs(pose.Anchor.Y), 0f, 0.5f);
                Assert.True(float.IsFinite(pose.Angle) && float.IsFinite(pose.Scale));
            }
        });
        foreach (var moving in shapes)
        {
            int copies = wave.Build(moving.Shape, moving.Pose, Wide, points);
            foreach (var point in points.AsSpan(0, copies * WaveTrace.Points))
                Assert.True(float.IsFinite(point.X) && float.IsFinite(point.Y), $"{moving.Shape.Kind} broke a point.");
        }
    }
}
