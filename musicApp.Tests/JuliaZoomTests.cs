using System.Numerics;
using musicApp.Visualizer;
using Xunit;

namespace musicApp.Tests;

public class JuliaZoomTests
{
    private static readonly float[] Levels = Enumerable.Repeat(0.4f, 28).ToArray();

    [Fact]
    public void TargetsDiveIntoRealRepellingCycles()
    {
        for (int seed = 0; seed < 16; seed++)
        {
            var target = JuliaTarget.Create(new Random(seed));
            var cycle = target.Cycle;
            Assert.True(JuliaTarget.Usable(cycle), $"seed {seed}: period {cycle.Period}, expansion {cycle.Expansion}");
            var z = cycle.Points[0];
            for (int k = 0; k < cycle.Period; k++)
                z = JuliaMath.Step(z, target.C);
            Assert.True((z - cycle.Points[0]).Magnitude < 1e-9, $"seed {seed}: cycle does not close");
            Assert.InRange(target.Radius, 0.1, 2.5);
        }
    }

    // The infinite zoom rests on this: one repeat deeper (scale times the multiplier) shows the same picture with
    // every escape count moved on by the period. Checked through the same float loop the shader runs.
    [Fact]
    public void OneRepeatDeeperLooksTheSame()
    {
        for (int seed = 0; seed < 8; seed++)
        {
            var target = JuliaTarget.Create(new Random(seed));
            var cycle = target.Cycle;
            var reference = cycle.Points.Select(JuliaMath.ToVector).ToArray();
            var c = JuliaMath.ToVector(target.C);
            var scale = Complex.FromPolarCoordinates(JuliaDirector.WrapDepth * target.WideHalfHeight(16f / 9f), 0.7);
            var grown = JuliaMath.ToVector(scale * cycle.Multiplier);
            // Points right on the set's edge are chaotic (any shift changes their count a lot): most points, not all.
            int compared = 0, matched = 0;
            for (int i = 0; i < 400; i++)
            {
                var u = new Vector2((i % 20 - 9.5f) / 10f * 1.6f, (i / 20 - 9.5f) / 10f);
                float deep = JuliaMath.SmoothCount(c, reference[0], reference, Vector2.Zero, JuliaMath.ToVector(scale),
                    u, 4000);
                float shallow = JuliaMath.SmoothCount(c, reference[0], reference, Vector2.Zero, grown, u, 4000);
                if (!float.IsFinite(deep) || !float.IsFinite(shallow))
                    continue;
                compared++;
                if (MathF.Abs(deep - cycle.Period - shallow) < 0.01f)
                    matched++;
            }
            Assert.True(compared >= 100, $"seed {seed}: only {compared} points escaped");
            Assert.True(matched >= compared * 0.9, $"seed {seed}: {matched} of {compared} matched");
        }
    }

    [Fact]
    public void ZoomStaysFiniteAndWrapsThroughWholeShows()
    {
        var director = new JuliaDirector(new Random(5));
        var random = new Random(6);
        for (int frame = 0; frame < 60 * 150; frame++)
        {
            director.Update(1f / 60, Levels, (float)random.NextDouble(), (float)random.NextDouble() * 0.05f, 16f / 9f);
            Assert.True(float.IsFinite(director.Scale.X) && float.IsFinite(director.Scale.Y));
            Assert.True(director.Scale.Length() > 1e-7f, $"scale {director.Scale.Length()} at frame {frame}");
            Assert.True(float.IsFinite(director.Offset.X) && float.IsFinite(director.ReprojectShift.X));
            Assert.InRange(director.PaletteShift, 0f, 1f);
            Assert.InRange(director.Period, 0, JuliaMath.MaxPeriod);
        }
        Assert.True(director.Dives >= 1);
        Assert.True(director.Wraps >= 1);
    }

    [Fact]
    public void StagesChangeAtTheSameTimesAtAnyFrameRate()
    {
        var target = JuliaTarget.Create(new Random(2));
        int Dives(int fps)
        {
            var director = new JuliaDirector(new Random(9), _ => target);
            for (int frame = 0; frame < fps * 150; frame++)
                director.Update(1f / fps, Levels, 0.5f, 0.01f, 16f / 9f);
            return director.Dives;
        }

        Assert.Equal(Dives(30), Dives(144));
    }
}
