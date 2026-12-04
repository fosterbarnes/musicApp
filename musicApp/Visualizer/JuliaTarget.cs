using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// One stop of the Julia zoom: the constant c of f(z) = z^2 + c, the repelling cycle on its Julia set the camera
/// dives into, and the box the whole set fits in. No WPF: the test project links it.
/// </summary>
public sealed class JuliaTarget
{
    public const int MaxPeriod = 6;
    public const double MinExpansion = 0.1; // below this the set barely repeats: endless near-identical spirals
    public const double MaxExpansion = 2.5;
    public const double MaxStepsPerExpansion = 22; // escape steps per e-fold of zoom: keeps the pixel loop short

    private const int Tries = 60;
    private const int CycleTries = 32;
    private const int SetSamples = 3000;
    private const int BoundarySteps = 400;

    private JuliaTarget(Complex c, JuliaCycle cycle, Complex center, Vector2 halfExtent, double radius, double slope)
    {
        C = c;
        Cycle = cycle;
        Center = center;
        HalfExtent = halfExtent;
        Radius = radius;
        Slope = slope;
    }

    public Complex C { get; }
    public JuliaCycle Cycle { get; }

    /// <summary>Middle of the box around the whole set.</summary>
    public Complex Center { get; }
    public Vector2 HalfExtent { get; }

    /// <summary>The farthest the set reaches from 0.</summary>
    public double Radius { get; }

    /// <summary>How fast the cycle's expansion changes with c: |d ln(multiplier) / dc|. Deep in the zoom, nudging c
    /// turns the view by about this times how many repeats deep the camera is.</summary>
    public double Slope { get; }

    /// <summary>Half the screen height, in set units, that shows the whole set at this aspect ratio.</summary>
    public double WideHalfHeight(float aspect) => 1.08 * Math.Max(HalfExtent.Y, HalfExtent.X / Math.Max(0.1f, aspect));

    /// <summary>
    /// A c near the edge of the Mandelbrot set (where Julia sets are most intricate), from one of three families:
    /// just around the main cardioid, just around the period-2 disk, or anywhere along the edge; then the most
    /// spiral-shaped usable cycle on its set.
    /// </summary>
    public static JuliaTarget Create(Random random)
    {
        var samples = new Complex[SetSamples];
        for (int attempt = 0; attempt < Tries; attempt++)
        {
            var c = PickC(random);
            JuliaMath.SampleSet(c, random, samples);
            var (center, half, radius) = Box(samples);
            if (Math.Max(half.X, half.Y) < 0.15 || radius > 2.5)
                continue;
            if (PickCycle(c, samples, random) is { } cycle)
                return new JuliaTarget(c, cycle, center, half, radius, MeasureSlope(c, cycle));
        }

        // Out of luck: a 3-armed spiral just outside the cardioid always works.
        var fallback = Cardioid(Complex.FromPolarCoordinates(1.08, Math.Tau / 3));
        JuliaMath.SampleSet(fallback, random, samples);
        var (fc, fh, fr) = Box(samples);
        var alpha = JuliaMath.Cycle(fallback, (1 - Complex.Sqrt(1 - 4 * fallback)) / 2, 1)!;
        return new JuliaTarget(fallback, alpha, fc, fh, fr, MeasureSlope(fallback, alpha));
    }

    // Around the cardioid and the period-2 disk, c comes from the multiplier m of the attracting fixed point or
    // 2-cycle: |m| just above 1 makes that point repelling with exactly multiplier m, a spiral with the turn of m.
    private static Complex PickC(Random random)
    {
        double turn = random.NextDouble() < 0.5 ? RationalTurn(random) : random.NextDouble();
        double r = 0.97 + 0.2 * random.NextDouble(); // mostly just outside: dendrites and dust fill the screen
        var m = Complex.FromPolarCoordinates(r, Math.Tau * turn);
        return random.Next(3) switch
        {
            0 => Cardioid(m),
            1 => -1 + m / 4,
            _ => Edge(Math.Tau * random.NextDouble()) * (1 + 0.01 * (random.NextDouble() - 0.2))
        };
    }

    private static Complex Cardioid(Complex m) => m / 2 - m * m / 4;

    // p/q with q up to 8, nudged off it a little: bulbs and the spirals between them.
    private static double RationalTurn(Random random)
    {
        int q = random.Next(2, 9);
        int p = random.Next(1, q);
        return (double)p / q + 0.02 * (random.NextDouble() - 0.5) / q;
    }

    // Where a ray from 0 leaves the Mandelbrot set (the first crossing found by bisection).
    private static Complex Edge(double angle)
    {
        double inside = 0, outside = 2;
        for (int i = 0; i < 24; i++)
        {
            double mid = 0.5 * (inside + outside);
            if (Escapes(Complex.FromPolarCoordinates(mid, angle)))
                outside = mid;
            else
                inside = mid;
        }
        return Complex.FromPolarCoordinates(outside, angle);
    }

    private static bool Escapes(Complex c)
    {
        var z = Complex.Zero;
        for (int i = 0; i < BoundarySteps; i++)
        {
            z = JuliaMath.Step(z, c);
            if (z.Real * z.Real + z.Imaginary * z.Imaginary > 4)
                return true;
        }
        return false;
    }

    private static (Complex Center, Vector2 Half, double Radius) Box(ReadOnlySpan<Complex> points)
    {
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        double radius = 0;
        foreach (var p in points)
        {
            (minX, maxX) = (Math.Min(minX, p.Real), Math.Max(maxX, p.Real));
            (minY, maxY) = (Math.Min(minY, p.Imaginary), Math.Max(maxY, p.Imaginary));
            radius = Math.Max(radius, p.Magnitude);
        }
        return (new Complex(0.5 * (minX + maxX), 0.5 * (minY + maxY)),
            new Vector2((float)(0.5 * (maxX - minX)), (float)(0.5 * (maxY - minY))), radius);
    }

    // Repelling cycles are dense in the set, so Newton from points on the set finds them. Spirals (multipliers that
    // turn) look best; short, quick-repeating cycles keep the pixel loop short.
    private static JuliaCycle? PickCycle(Complex c, ReadOnlySpan<Complex> samples, Random random)
    {
        JuliaCycle? best = null;
        double bestScore = 0;
        for (int i = 0; i < CycleTries; i++)
        {
            var cycle = JuliaMath.FindCycle(c, samples[random.Next(samples.Length)], random.Next(1, MaxPeriod + 1));
            if (cycle == null || !Usable(cycle))
                continue;
            double turn = Math.Abs(Math.Sin(cycle.Multiplier.Phase));
            double score = (0.3 + turn) * (0.5 + random.NextDouble()) / Math.Sqrt(cycle.Period);
            if (score > bestScore)
                (best, bestScore) = (cycle, score);
        }
        return best;
    }

    public static bool Usable(JuliaCycle cycle) =>
        cycle.Period <= MaxPeriod && cycle.Expansion is >= MinExpansion and <= MaxExpansion &&
        cycle.Period / cycle.Expansion <= MaxStepsPerExpansion;

    private static double MeasureSlope(Complex c, JuliaCycle cycle)
    {
        const double h = 1e-6;
        var moved = JuliaMath.FindCycle(c + h, cycle.Points[0], cycle.Period);
        if (moved == null || moved.Period != cycle.Period)
            return 50; // treat as touchy: the zoom then barely nudges c
        return Complex.Log(moved.Multiplier / cycle.Multiplier).Magnitude / h; // a ratio: no jump across -pi/pi
    }
}
