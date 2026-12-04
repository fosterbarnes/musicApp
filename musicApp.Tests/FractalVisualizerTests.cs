using System.Numerics;
using musicApp.Visualizer;
using Xunit;

namespace musicApp.Tests;

public class FractalVisualizerTests
{
    private static readonly float[] Levels = Enumerable.Repeat(0.4f, 28).ToArray();

    [Fact]
    public void RandomFlamesAreFramedOnScreen()
    {
        for (int seed = 0; seed < 20; seed++)
        {
            var genome = FlameGenome.Create(new Random(seed));
            Assert.InRange(genome.Xforms.Length, 1, FlameGenome.MaxXforms);
            Assert.True(float.IsFinite(genome.Center.X) && float.IsFinite(genome.Center.Y));
            Assert.InRange(genome.Extent.X, 1e-3f, 1e3f);
            Assert.InRange(genome.Extent.Y, 1e-3f, 1e3f);
            Assert.All(genome.Xforms, x => Assert.InRange(x.Vars.Length, 1, FlameXformGpu.Slots / 2));
        }
    }

    [Fact]
    public void TransformPicksCoverEveryWalkerThroughAMorph()
    {
        var director = new FractalDirector(new Random(3));
        var random = new Random(4);
        for (int frame = 0; frame < 60 * 40; frame++) // 40 s at 60 fps: at least one morph
        {
            director.Update(1f / 60, Levels, (float)random.NextDouble(), 0.01f);
            var xforms = director.Xforms;
            Assert.Equal(director.XformCount + 1, xforms.Length);
            float previous = 0f;
            for (int k = 0; k < director.XformCount; k++)
            {
                float share = xforms[k].PostOffset.W;
                Assert.True(float.IsFinite(share) && share >= previous, $"share {share} after {previous}");
                previous = share;
                Assert.True(float.IsFinite(xforms[k].Pre.X) && float.IsFinite(xforms[k].PreOffset.X));
            }
            Assert.Equal(1f, previous);
            Assert.True(float.IsFinite(director.Extent.X) && director.Extent.X > 0f);
        }
        Assert.True(director.FlameChanges >= 1);
    }

    [Fact]
    public void FlameChangesHappenAtTheSameTimesAtAnyFrameRate()
    {
        int Changes(int fps)
        {
            var director = new FractalDirector(new Random(9), Fixed);
            for (int frame = 0; frame < fps * 90; frame++)
                director.Update(1f / fps, Levels, 0.5f, 0.01f);
            return director.FlameChanges;
        }

        Assert.Equal(Changes(30), Changes(144));
    }

    [Fact]
    public void ABigHitBringsTheNextFlameEarlyButNotTooSoon()
    {
        var director = new FractalDirector(new Random(1), Fixed);
        for (int frame = 0; frame < 60 * 2; frame++)
            director.Update(1f / 60, Levels, 0.5f, 0.01f);
        director.Update(1f / 60, Levels, 0.5f, 0.5f); // 50x the average, 2 s in
        Assert.Equal(0, director.FlameChanges);

        for (int frame = 0; frame < 60 * 8; frame++) // now past the early hold, and the average has settled again
            director.Update(1f / 60, Levels, 0.5f, 0.01f);
        Assert.Equal(0, director.FlameChanges);
        director.Update(1f / 60, Levels, 0.5f, 0.5f);
        Assert.Equal(1, director.FlameChanges);
    }

    [Fact]
    public void SteadyFluxIsNotAHit()
    {
        var onsets = new OnsetDetector();
        for (int frame = 0; frame < 120; frame++)
            onsets.Update(0.05f, 1f / 60);
        float hits = 0f;
        for (int frame = 0; frame < 600; frame++)
            hits += onsets.Update(0.05f, 1f / 60);
        Assert.Equal(0f, hits);
        Assert.True(onsets.Update(0.5f, 1f / 60) > 0f);
    }

    // A quick flame so timing tests do not spend their time building random ones.
    private static FlameGenome Fixed(Random random) => new(
        [new FlameXform(Matrix3x2.CreateScale(0.5f), Matrix3x2.Identity, [new FlameVar(FlameVariation.Linear, 1f)],
            1f, 0f, 0.5f, Spin: 0.2f, Breath: 0.05f),
         new FlameXform(Matrix3x2.CreateScale(0.5f) * Matrix3x2.CreateTranslation(0.5f, 0f), Matrix3x2.Identity,
            [new FlameVar(FlameVariation.Swirl, 1f)], 1f, 1f, 0.5f)],
        null, Vector2.Zero, new Vector2(2f, 2f), 3f, 0.9f, 0.5f, 0f, 0f, 0.3f, 0.05f);
}
