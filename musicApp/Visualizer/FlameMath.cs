using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace musicApp.Visualizer;

/// <summary>
/// The shapes a flame transform can bend space with, after the classic fractal flame variations (Draves and Reckase,
/// "The Fractal Flame Algorithm"). The numbers are shared with Fractal.hlsl: keep both in the same order. The last
/// two are ours: they bend space by the live waveform and spectrum.
/// </summary>
public enum FlameVariation
{
    Linear, Sinusoidal, Spherical, Swirl, Horseshoe, Polar, Handkerchief, Heart, Disc, Spiral, Hyperbolic, Diamond,
    Ex, Julia, Bent, Fisheye, Exponential, Power, Cosine, Rings, Eyefish, Bubble, Cylinder, Curl, Julian, Tangent,
    Cross, Hemisphere, Blur, WaveRing, SpectrumRing
}

/// <summary>One variation in a transform's blend. Param is the variation's one setting (Julian power, Rings
/// size, Curl strength, audio depth); the others ignore it.</summary>
public readonly record struct FlameVar(FlameVariation Kind, float Weight, float Param = 0f);

/// <summary>
/// One map of the iterated function system: affine, blend of variations, affine. Color is where on the palette the
/// map pulls a point's color, ColorSpeed how far each step. Spin (radians per second at full level) and Breath
/// (share of size on a kick) are how the music moves it; symmetry copies have neither.
/// </summary>
public sealed record FlameXform(Matrix3x2 Pre, Matrix3x2 Post, FlameVar[] Vars, float Weight, float Color,
    float ColorSpeed, float Opacity = 1f, float Spin = 0f, float Breath = 0f);

[InlineArray(FlameXformGpu.Slots)]
public struct FlameInts
{
    private int _first;
}

[InlineArray(FlameXformGpu.Slots)]
public struct FlameFloats
{
    private float _first;
}

/// <summary>A transform as Fractal.hlsl reads it (struct Xform, 160 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct FlameXformGpu
{
    public const int Slots = 8;

    public Vector4 Pre; // x' = X*x + Y*y + offset.x, y' = Z*x + W*y + offset.y
    public Vector4 PreOffset; // offset, color, color speed
    public Vector4 Post;
    public Vector4 PostOffset; // offset, opacity, running share of the total weight (picks the transform)
    public FlameInts Kinds;
    public FlameFloats Weights;
    public FlameFloats Params;

    public static FlameXformGpu Identity
    {
        get
        {
            var x = new FlameXformGpu
            {
                Pre = new Vector4(1f, 0f, 0f, 1f),
                Post = new Vector4(1f, 0f, 0f, 1f),
                PostOffset = new Vector4(0f, 0f, 1f, 1f)
            };
            x.Weights[0] = 1f; // Linear
            return x;
        }
    }

    public static Vector4 Linear(in Matrix3x2 m) => new(m.M11, m.M21, m.M12, m.M22);

    public static Vector2 Offset(in Matrix3x2 m) => new(m.M31, m.M32);
}

/// <summary>The variations on the CPU, for framing and sizing up a flame before it is shown. Mirrors
/// Fractal.hlsl; the audio variations act as Linear here (no sound in a test run).</summary>
public static class FlameMath
{
    private const float Eps = 1e-12f;

    public static Vector2 Apply(FlameXform xform, Vector2 p, Random random)
    {
        var q = Vector2.Transform(p, xform.Pre);
        var sum = Vector2.Zero;
        foreach (var v in xform.Vars)
            sum += v.Weight * Variation(v.Kind, q, v.Param, random);
        return Vector2.Transform(sum, xform.Post);
    }

    /// <summary>The same hop as Fractal.hlsl's Apply, from the transform as the GPU gets it.</summary>
    public static Vector2 Apply(in FlameXformGpu xform, Vector2 p, Random random)
    {
        var q = new Vector2(xform.Pre.X * p.X + xform.Pre.Y * p.Y + xform.PreOffset.X,
            xform.Pre.Z * p.X + xform.Pre.W * p.Y + xform.PreOffset.Y);
        var sum = Vector2.Zero;
        for (int i = 0; i < FlameXformGpu.Slots; i++)
            if (xform.Weights[i] != 0f)
                sum += xform.Weights[i] * Variation((FlameVariation)xform.Kinds[i], q, xform.Params[i], random);
        return new Vector2(xform.Post.X * sum.X + xform.Post.Y * sum.Y + xform.PostOffset.X,
            xform.Post.Z * sum.X + xform.Post.W * sum.Y + xform.PostOffset.Y);
    }

    public static Vector2 Variation(FlameVariation kind, Vector2 p, float param, Random random)
    {
        float x = p.X, y = p.Y;
        float r2 = x * x + y * y + Eps;
        float r = MathF.Sqrt(r2);
        float sa = x / r, ca = y / r; // sin and cos of theta = atan2(x, y), as flam3 measures it
        float theta = MathF.Atan2(x, y);
        float phi = MathF.Atan2(y, x);
        switch (kind)
        {
            case FlameVariation.Sinusoidal: return new(MathF.Sin(x), MathF.Sin(y));
            case FlameVariation.Spherical: return p / r2;
            case FlameVariation.Swirl:
            {
                float s = MathF.Sin(r2), c = MathF.Cos(r2);
                return new(x * s - y * c, x * c + y * s);
            }
            case FlameVariation.Horseshoe: return new Vector2((x - y) * (x + y), 2f * x * y) / r;
            case FlameVariation.Polar: return new(theta / MathF.PI, r - 1f);
            case FlameVariation.Handkerchief: return r * new Vector2(MathF.Sin(theta + r), MathF.Cos(theta - r));
            case FlameVariation.Heart: return r * new Vector2(MathF.Sin(theta * r), -MathF.Cos(theta * r));
            case FlameVariation.Disc:
                return theta / MathF.PI * new Vector2(MathF.Sin(MathF.PI * r), MathF.Cos(MathF.PI * r));
            case FlameVariation.Spiral: return new Vector2(ca + MathF.Sin(r), sa - MathF.Cos(r)) / r;
            case FlameVariation.Hyperbolic: return new(sa / r, ca * r);
            case FlameVariation.Diamond: return new(sa * MathF.Cos(r), ca * MathF.Sin(r));
            case FlameVariation.Ex:
            {
                float n0 = MathF.Sin(theta + r), n1 = MathF.Cos(theta - r);
                float m0 = n0 * n0 * n0, m1 = n1 * n1 * n1;
                return r * new Vector2(m0 + m1, m0 - m1);
            }
            case FlameVariation.Julia:
            {
                float a = theta * 0.5f + (random.Next(2) == 0 ? 0f : MathF.PI);
                return MathF.Sqrt(r) * new Vector2(MathF.Cos(a), MathF.Sin(a));
            }
            case FlameVariation.Bent: return new(x < 0f ? 2f * x : x, y < 0f ? y * 0.5f : y);
            case FlameVariation.Fisheye: return 2f / (r + 1f) * new Vector2(y, x);
            case FlameVariation.Exponential:
                return MathF.Exp(x - 1f) * new Vector2(MathF.Cos(MathF.PI * y), MathF.Sin(MathF.PI * y));
            case FlameVariation.Power: return MathF.Pow(r, sa) * new Vector2(ca, sa);
            case FlameVariation.Cosine:
                return new(MathF.Cos(MathF.PI * x) * MathF.Cosh(y), -MathF.Sin(MathF.PI * x) * MathF.Sinh(y));
            case FlameVariation.Rings:
            {
                float c2 = param * param + 1e-6f;
                float rr = r + c2 - 2f * c2 * MathF.Floor((r + c2) / (2f * c2)) + r * (1f - c2);
                return rr * new Vector2(ca, sa);
            }
            case FlameVariation.Eyefish: return 2f / (r + 1f) * p;
            case FlameVariation.Bubble: return 4f / (r2 + 4f) * p;
            case FlameVariation.Cylinder: return new(MathF.Sin(x), y);
            case FlameVariation.Curl:
            {
                float re = 1f + param * x, im = param * y;
                return new Vector2(x * re + y * im, y * re - x * im) / (re * re + im * im + Eps);
            }
            case FlameVariation.Julian:
            {
                float n = param == 0f ? 2f : param;
                float t = (phi + MathF.Tau * MathF.Floor(MathF.Abs(n) * (float)random.NextDouble())) / n;
                return MathF.Pow(r, 1f / n) * new Vector2(MathF.Cos(t), MathF.Sin(t));
            }
            case FlameVariation.Tangent: return new(MathF.Sin(x) / MathF.Cos(y), MathF.Tan(y));
            case FlameVariation.Cross:
            {
                float d = x * x - y * y;
                return p * MathF.Sqrt(1f / (d * d + Eps));
            }
            case FlameVariation.Hemisphere: return p / MathF.Sqrt(r2 + 1f);
            case FlameVariation.Blur:
            {
                float a = (float)random.NextDouble() * MathF.Tau;
                float g = (float)(random.NextDouble() + random.NextDouble() + random.NextDouble() +
                    random.NextDouble()) - 2f;
                return g * new Vector2(MathF.Cos(a), MathF.Sin(a));
            }
            default: return p; // Linear, WaveRing, SpectrumRing
        }
    }

    public static bool IsBad(Vector2 p) => !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.LengthSquared() > 1e10f;
}
