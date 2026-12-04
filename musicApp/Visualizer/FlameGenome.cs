using System;
using System.Collections.Generic;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// One complete flame: its transforms, an optional final transform (applied only to the plotted copy), where it
/// sits (Center, Extent in flame units), how it is tone mapped, and how the picture flows between frames. Extent is
/// the size of the box holding most points, so the camera can fit it to any window shape; Coverage is the share of
/// that box the points fill, which sets the exposure.
/// </summary>
public sealed record FlameGenome(
    FlameXform[] Xforms,
    FlameXform? Final,
    Vector2 Center,
    Vector2 Extent,
    float Gamma,
    float Vibrancy,
    float Highlight,
    float FlowZoom, // per second; positive streams the old picture outward
    float FlowTurn, // radians per second
    float TrailSeconds,
    float CameraSpin, // radians per second at full loudness
    float Coverage = 0.3f)
{
    public const int MaxXforms = 12; // own transforms plus symmetry copies

    private const int Tries = 40;
    private const int FuseSteps = 24;
    private const int SampleSteps = 6000;
    private const int Grid = 48;
    private const float MinCoverage = 0.07f; // fewer cells than this: a few dots or one thin curve
    private const float MaxCoverage = 0.7f; // more: a shapeless haze
    private const float GoodCoverage = 0.3f;
    private const float MaxBadShare = 0.03f;

    // Variations a random transform picks from, with how often. The audio variations are added separately.
    private static readonly (FlameVariation Kind, int Odds)[] Pool =
    {
        (FlameVariation.Linear, 3), (FlameVariation.Sinusoidal, 2), (FlameVariation.Spherical, 3),
        (FlameVariation.Swirl, 3), (FlameVariation.Horseshoe, 1), (FlameVariation.Polar, 1),
        (FlameVariation.Handkerchief, 1), (FlameVariation.Heart, 1), (FlameVariation.Disc, 2),
        (FlameVariation.Spiral, 2), (FlameVariation.Hyperbolic, 1), (FlameVariation.Diamond, 1),
        (FlameVariation.Ex, 1), (FlameVariation.Julia, 3), (FlameVariation.Bent, 1), (FlameVariation.Fisheye, 1),
        (FlameVariation.Exponential, 2), (FlameVariation.Power, 1), (FlameVariation.Cosine, 1),
        (FlameVariation.Rings, 1), (FlameVariation.Eyefish, 1), (FlameVariation.Bubble, 2),
        (FlameVariation.Cylinder, 1), (FlameVariation.Curl, 2), (FlameVariation.Julian, 3),
        (FlameVariation.Tangent, 1), (FlameVariation.Cross, 1), (FlameVariation.Hemisphere, 1)
    };

    private static readonly int PoolOdds = SumOdds();

    /// <summary>The best looking of a batch of random flames: spread out, not a haze, not flying apart.</summary>
    public static FlameGenome Create(Random random)
    {
        FlameGenome? best = null;
        float bestScore = float.NegativeInfinity;
        for (int i = 0; i < Tries; i++)
        {
            var candidate = Random(random);
            if (Measure(candidate, random) is not { } measured)
                continue;
            float score = -MathF.Abs(measured.Coverage - GoodCoverage);
            if (score > bestScore)
                (best, bestScore) = (candidate with
                {
                    Center = measured.Center, Extent = measured.Extent, Coverage = measured.Coverage
                }, score);
            if (MathF.Abs(measured.Coverage - GoodCoverage) < 0.1f)
                break;
        }
        return best ?? Sierpinski();
    }

    /// <summary>A random flame before framing (Center 0, Extent 2).</summary>
    public static FlameGenome Random(Random random)
    {
        int count = Pick(random, 2, 3, 3, 3, 4, 4, 5);
        var xforms = new List<FlameXform>(MaxXforms);
        for (int i = 0; i < count; i++)
            xforms.Add(RandomXform(random, count == 1 ? 0.5f : (float)i / (count - 1)));

        if (random.NextDouble() < 0.6)
        {
            // The live waveform rides on one transform, so it repeats at every scale of the flame.
            int k = random.Next(count);
            var x = xforms[k];
            float depth = 0.2f + 0.25f * (float)random.NextDouble();
            var vars = Array.ConvertAll(x.Vars, v => v with { Weight = v.Weight * (1f - depth) });
            xforms[k] = x with { Vars = [.. vars, new FlameVar(FlameVariation.WaveRing, depth, 1f)] };
        }

        if (random.NextDouble() < 0.35)
        {
            // Rotational symmetry: copies turned by 1/n of a circle that keep a point's color.
            int n = Pick(random, 2, 3, 4, 5, 6);
            float weight = 0f;
            foreach (var x in xforms)
                weight += x.Weight;
            weight /= count;
            for (int k = 1; k < n && xforms.Count < MaxXforms; k++)
                xforms.Add(new FlameXform(Matrix3x2.CreateRotation(MathF.Tau * k / n), Matrix3x2.Identity,
                    [new FlameVar(FlameVariation.Linear, 1f)], weight, 0f, 0f));
        }

        return new FlameGenome([.. xforms], RandomFinal(random), Vector2.Zero, new Vector2(2f, 2f),
            Gamma: Range(random, 2.4f, 4f),
            Vibrancy: Range(random, 0.65f, 1f),
            Highlight: Range(random, 0.3f, 1f),
            FlowZoom: Pick(random, 0f, 0f, 0.04f, 0.08f, -0.04f),
            FlowTurn: Pick(random, 0f, 0f, 0.05f, -0.05f, 0.1f),
            TrailSeconds: Range(random, 0.08f, 0.25f),
            CameraSpin: (random.Next(2) == 0 ? -1f : 1f) * Range(random, 0.02f, 0.1f));
    }

    /// <summary>Where most of the flame's points land and how much of that box they fill. Null when too many
    /// points fly off, the box is degenerate, or the points make dots or haze rather than a shape.</summary>
    public static (Vector2 Center, Vector2 Extent, float Coverage)? Measure(FlameGenome genome, Random random)
    {
        var cumulative = Cumulative(genome.Xforms);
        var final = genome.Final;
        var result = Sample(p => FlameMath.Apply(genome.Xforms[PickXform(cumulative, random)], p, random),
            final == null ? null : p => FlameMath.Apply(final, p, random), random, SampleSteps);
        return result is { } r && r.Coverage >= MinCoverage && r.Coverage <= MaxCoverage ? r : null;
    }

    /// <summary>Plays the chaos game on the CPU for <paramref name="steps"/> hops: the box holding most shown
    /// points and the share of it they fill. Null when too many points fly off or the box is degenerate.</summary>
    /// <param name="step">One hop through a randomly picked transform.</param>
    /// <param name="final">The final transform, applied only to the shown copy.</param>
    public static (Vector2 Center, Vector2 Extent, float Coverage)? Sample(Func<Vector2, Vector2> step,
        Func<Vector2, Vector2>? final, Random random, int steps)
    {
        var xs = new float[steps];
        var ys = new float[steps];
        int kept = 0, bad = 0;
        var p = new Vector2((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f);
        for (int i = -FuseSteps; i < steps; i++)
        {
            p = step(p);
            if (FlameMath.IsBad(p))
            {
                bad++;
                p = new Vector2((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f);
                continue;
            }
            var shown = final == null ? p : final(p);
            if (i < 0 || FlameMath.IsBad(shown))
                continue;
            (xs[kept], ys[kept]) = (shown.X, shown.Y);
            kept++;
        }
        if (bad > MaxBadShare * steps || kept < steps / 2)
            return null;

        var (x0, x1) = Spread(xs.AsSpan(0, kept));
        var (y0, y1) = Spread(ys.AsSpan(0, kept));
        var extent = new Vector2(x1 - x0, y1 - y0);
        if (!(extent.X > 1e-3f && extent.Y > 1e-3f && extent.X < 1e3f && extent.Y < 1e3f))
            return null;

        var cells = new bool[Grid * Grid];
        int filled = 0;
        for (int i = 0; i < kept; i++)
        {
            int cx = (int)((xs[i] - x0) / extent.X * Grid), cy = (int)((ys[i] - y0) / extent.Y * Grid);
            if (cx < 0 || cy < 0 || cx >= Grid || cy >= Grid || cells[cy * Grid + cx])
                continue;
            cells[cy * Grid + cx] = true;
            filled++;
        }
        return (new Vector2(x0 + x1, y0 + y1) * 0.5f, extent, (float)filled / (Grid * Grid));
    }

    /// <summary>Running share of the total weight per transform, ending at 1.</summary>
    public static float[] Cumulative(FlameXform[] xforms)
    {
        var result = new float[xforms.Length];
        float total = 0f;
        foreach (var x in xforms)
            total += Math.Max(0f, x.Weight);
        float run = 0f;
        for (int i = 0; i < xforms.Length; i++)
        {
            run += Math.Max(0f, xforms[i].Weight);
            result[i] = total > 0f ? run / total : (i + 1f) / xforms.Length;
        }
        result[^1] = 1f;
        return result;
    }

    private static int PickXform(float[] cumulative, Random random)
    {
        float u = (float)random.NextDouble();
        for (int i = 0; i < cumulative.Length - 1; i++)
            if (u < cumulative[i])
                return i;
        return cumulative.Length - 1;
    }

    private static FlameXform RandomXform(Random random, float color)
    {
        // Rotate, squash and shear a contracting square: big enough to show structure, small enough to settle.
        float scale = Range(random, 0.35f, 0.92f);
        float aspect = Range(random, 0.65f, 1.15f);
        var linear = Matrix3x2.CreateScale(scale, Math.Min(0.95f, scale * aspect)) *
            Matrix3x2.CreateSkew(Range(random, -0.3f, 0.3f), 0f) *
            Matrix3x2.CreateRotation(Range(random, 0f, MathF.Tau));
        linear.Translation = new Vector2(Range(random, -0.9f, 0.9f), Range(random, -0.9f, 0.9f));
        var post = random.NextDouble() < 0.3 ? Matrix3x2.CreateRotation(Range(random, -0.8f, 0.8f)) : Matrix3x2.Identity;

        var first = RandomVar(random, 1f);
        FlameVar[] vars;
        if (random.NextDouble() < 0.45)
        {
            float split = Range(random, 0.2f, 0.6f);
            vars = [first with { Weight = 1f - split }, RandomVar(random, split)];
        }
        else
            vars = [first];
        if (random.NextDouble() < 0.15)
            vars = [.. vars, new FlameVar(FlameVariation.Blur, Range(random, 0.03f, 0.12f))];

        return new FlameXform(linear, post, vars, Range(random, 0.4f, 1.5f),
            Math.Clamp(color + Range(random, -0.1f, 0.1f), 0f, 1f), Range(random, 0.3f, 0.8f),
            Spin: (random.Next(2) == 0 ? -1f : 1f) * Range(random, 0.03f, 0.18f),
            Breath: Range(random, 0.03f, 0.08f));
    }

    private static FlameVar RandomVar(Random random, float weight)
    {
        int roll = random.Next(PoolOdds);
        foreach (var (kind, odds) in Pool)
        {
            if (roll < odds)
                return new FlameVar(kind, weight, kind switch
                {
                    FlameVariation.Julian => Pick(random, 2f, 3f, 4f, 5f, -2f, -3f),
                    FlameVariation.Rings => Range(random, 0.3f, 0.9f),
                    FlameVariation.Curl => Range(random, -0.6f, 0.6f),
                    _ => 0f
                });
            roll -= odds;
        }
        return new FlameVar(FlameVariation.Linear, weight);
    }

    // The final transform shapes only what is shown: the audio rings make the whole flame ring with the music.
    private static FlameXform? RandomFinal(Random random)
    {
        FlameVar[]? vars = random.NextDouble() switch
        {
            < 0.4 => null,
            < 0.65 => [new FlameVar(FlameVariation.WaveRing, 1f, 1f)],
            < 0.8 => [new FlameVar(FlameVariation.SpectrumRing, 1f, 1f)],
            < 0.9 => [new FlameVar(FlameVariation.Julian, 1f, Pick(random, 2f, 3f, 4f))],
            _ => [new FlameVar(FlameVariation.Linear, 0.6f), new FlameVar(FlameVariation.Swirl, 0.4f)]
        };
        return vars == null ? null : new FlameXform(Matrix3x2.Identity, Matrix3x2.Identity, vars, 1f, 0f, 0f);
    }

    // Three corners of a triangle: always settles. Only used if every random try failed.
    private static FlameGenome Sierpinski()
    {
        FlameXform Corner(float x, float y, float color) => new(
            Matrix3x2.CreateScale(0.5f) * Matrix3x2.CreateTranslation(x, y), Matrix3x2.Identity,
            [new FlameVar(FlameVariation.Linear, 1f)], 1f, color, 0.5f, Spin: 0.1f, Breath: 0.04f);
        return new FlameGenome([Corner(0f, -0.5f, 0f), Corner(-0.5f, 0.5f, 0.5f), Corner(0.5f, 0.5f, 1f)], null,
            new Vector2(0f, 0.25f), new Vector2(2f, 2f), 3f, 0.9f, 0.6f, 0f, 0f, 0.3f, 0.05f);
    }

    // The 3rd to 97th percentile: a few far strays do not shrink the picture.
    private static (float Low, float High) Spread(ReadOnlySpan<float> values)
    {
        var sorted = values.ToArray(); // the caller's order pairs x with y
        Array.Sort(sorted);
        return (sorted[(int)(sorted.Length * 0.03f)], sorted[(int)(sorted.Length * 0.97f)]);
    }

    private static int SumOdds()
    {
        int sum = 0;
        foreach (var (_, odds) in Pool)
            sum += odds;
        return sum;
    }

    private static float Range(Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);

    private static T Pick<T>(Random random, params T[] options) => options[random.Next(options.Length)];
}
