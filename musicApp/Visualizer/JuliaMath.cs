using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// A repelling cycle of f(z) = z^2 + c: f maps each point to the next and the last back to the first. Near it the
/// Julia set repeats itself, scaled and turned by <see cref="Multiplier"/>, all the way down: that is what the zoom
/// dives into.
/// </summary>
public sealed record JuliaCycle(Complex[] Points, Complex Multiplier)
{
    public int Period => Points.Length;

    /// <summary>How far (natural log of the scale) the camera zooms between two identical-looking views.</summary>
    public double Expansion => Math.Log(Multiplier.Magnitude);
}

/// <summary>
/// Julia set math for the Julia zoom on the CPU: finding cycles to dive into, sampling the set for framing, and a
/// float copy of the per-pixel escape loop in Julia.hlsl (keep both in step). No WPF: the test project links it.
/// </summary>
public static class JuliaMath
{
    public const int MaxPeriod = 8; // reference points the shader holds
    public const float EscapeRadius2 = 1e6f; // large, so the smooth count has no visible steps
    public const float SwitchRadius2 = 1e-4f; // offsets past 0.01 from the cycle continue as plain points

    private const int NewtonSteps = 60;

    public static Complex Step(Complex z, Complex c) => z * z + c;

    /// <summary>
    /// Newton's method on f^period(z) - z from <paramref name="start"/>. Returns the cycle at its true (smallest)
    /// period, or null when Newton does not settle.
    /// </summary>
    public static JuliaCycle? FindCycle(Complex c, Complex start, int period)
    {
        var z = start;
        for (int i = 0; i < NewtonSteps; i++)
        {
            Complex w = z, slope = Complex.One;
            for (int k = 0; k < period; k++)
            {
                slope *= 2 * w;
                w = Step(w, c);
            }
            var step = (w - z) / (slope - Complex.One);
            if (!IsFinite(step))
                return null;
            z -= step;
            if (step.Magnitude < 1e-12 * (1 + z.Magnitude))
                return Cycle(c, z, period);
        }
        return null;
    }

    /// <summary>The cycle through <paramref name="z"/>, cut to its smallest period; null when z is not on one.</summary>
    public static JuliaCycle? Cycle(Complex c, Complex z, int period)
    {
        var w = z;
        for (int q = 1; q <= period; q++)
        {
            w = Step(w, c);
            if (period % q != 0 || (w - z).Magnitude > 1e-9 * (1 + z.Magnitude))
                continue;
            var points = new Complex[q];
            var multiplier = Complex.One;
            points[0] = z;
            for (int k = 1; k < q; k++)
                points[k] = Step(points[k - 1], c);
            foreach (var p in points)
                multiplier *= 2 * p;
            return IsFinite(multiplier) ? new JuliaCycle(points, multiplier) : null;
        }
        return null;
    }

    /// <summary>
    /// Points spread over the Julia set by running f backwards (each point has two square-root pasts; pick one at
    /// random). Works for connected sets and for dust.
    /// </summary>
    public static void SampleSet(Complex c, Random random, Span<Complex> output)
    {
        var z = new Complex(1, 0.5);
        for (int i = -24; i < output.Length; i++) // the first steps are still on their way to the set
        {
            z = Complex.Sqrt(z - c);
            if (random.Next(2) == 0)
                z = -z;
            if (i >= 0)
                output[i] = z;
        }
    }

    /// <summary>
    /// Float copy of JuliaPS's escape loop: the smooth escape count of screen point <paramref name="u"/>, or
    /// infinity when it has not escaped after <paramref name="maxIterations"/>. Points start at
    /// reference[0] + offset + scale * u; while they are within <see cref="SwitchRadius2"/> of the cycle, only their
    /// small offset from it is followed, which keeps full precision however deep the camera is.
    /// </summary>
    /// <param name="reference">The cycle's points; empty to follow every point as a plain point from
    /// <paramref name="anchor"/>.</param>
    public static float SmoothCount(Vector2 c, Vector2 anchor, ReadOnlySpan<Vector2> reference, Vector2 offset,
        Vector2 scale, Vector2 u, int maxIterations)
    {
        var d = offset + Mul(scale, u);
        int n = 0, k = 0, period = reference.Length;
        Vector2 z;
        if (period > 0 && d.LengthSquared() < SwitchRadius2)
        {
            while (n < maxIterations && d.LengthSquared() < SwitchRadius2)
            {
                d = 2f * Mul(reference[k], d) + Mul(d, d);
                k = k + 1 == period ? 0 : k + 1;
                n++;
            }
            z = reference[k] + d;
        }
        else
            z = (period > 0 ? reference[0] : anchor) + d;

        while (n < maxIterations && z.LengthSquared() <= EscapeRadius2)
        {
            z = Mul(z, z) + c;
            n++;
        }
        float r2 = z.LengthSquared();
        return r2 > EscapeRadius2 ? n + 1f - MathF.Log2(0.5f * MathF.Log(r2)) : float.PositiveInfinity;
    }

    public static Vector2 Mul(Vector2 a, Vector2 b) => new(a.X * b.X - a.Y * b.Y, a.X * b.Y + a.Y * b.X);

    public static Vector2 ToVector(Complex z) => new((float)z.Real, (float)z.Imaginary);

    public static bool IsFinite(Complex z) => double.IsFinite(z.Real) && double.IsFinite(z.Imaginary);
}
