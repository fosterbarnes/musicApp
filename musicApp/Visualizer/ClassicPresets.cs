using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// How the old picture moves, per second. Field units: 1 = field height, origin at the center, y down.
/// </summary>
public readonly record struct Flow(
    float Zoom, // positive pushes the picture outward, negative pulls it in
    float Rotate, // radians per second
    float Swirl, // extra radians per second per unit of distance from the center
    Vector2 Drift, // units per second
    Vector2 Ripple, // sway in units per second: x sways along y, y along x
    float RippleFrequency, // radians per unit
    float RippleSpeed, // radians per second the sway travels
    float Blur, // texels: old trails spread and soften by this much each frame
    float TrailSeconds) // a trail falls to about a third in this time
{
    public static Flow Lerp(in Flow a, in Flow b, float t) => new(
        a.Zoom + (b.Zoom - a.Zoom) * t,
        a.Rotate + (b.Rotate - a.Rotate) * t,
        a.Swirl + (b.Swirl - a.Swirl) * t,
        Vector2.Lerp(a.Drift, b.Drift, t),
        Vector2.Lerp(a.Ripple, b.Ripple, t),
        a.RippleFrequency + (b.RippleFrequency - a.RippleFrequency) * t,
        a.RippleSpeed + (b.RippleSpeed - a.RippleSpeed) * t,
        a.Blur + (b.Blur - a.Blur) * t,
        a.TrailSeconds + (b.TrailSeconds - a.TrailSeconds) * t);
}

public enum ShapeKind
{
    Line, // the wave across the center
    Ray, // the wave from the center out to one side
    Ring, // the wave wrapped around a circle
    Scope // the wave against a slightly later copy of itself: a tangled loop, like an oscilloscope in XY mode
}

/// <summary>
/// How the waveform is drawn into the picture, in field units. Size is a line's half length as a share of the
/// width, a ray's length, a ring's radius, or a scope's reach. Spin is radians per second at full loudness.
/// </summary>
public readonly record struct Shape(ShapeKind Kind, int Copies, float Size, float Amplitude, float Spin);

/// <summary>A color ramp: brightness 0 maps to the first stop, 1 to the last.</summary>
public readonly record struct PaletteStop(float At, Vector3 Color);

/// <summary>The pools a look is picked from: any flow with any shape and any palette.</summary>
public static class ClassicPresets
{
    public const int PaletteSize = 256;

    public static readonly Flow[] Flows =
    {
        // Burst: everything rushes outward and streaks.
        new(1.1f, 0f, 0f, Vector2.Zero, Vector2.Zero, 0f, 0f, 0.7f, 0.9f),
        // Whirlpool.
        new(0.25f, 0.5f, 2.2f, Vector2.Zero, Vector2.Zero, 0f, 0f, 0.6f, 1.2f),
        // Rising smoke with a sideways sway.
        new(0f, 0f, 0f, new Vector2(0f, -0.35f), new Vector2(0.3f, 0f), 10f, 3f, 0.8f, 1.4f),
        // Falling in: the picture is pulled toward the center and turns. Pulling in packs trails together, so they
        // fade faster and spread more, or the middle turns into a flat bright disk.
        new(-0.6f, 0.7f, 0f, Vector2.Zero, Vector2.Zero, 0f, 0f, 0.9f, 0.45f),
        // Crosswind.
        new(0f, 0f, 0f, new Vector2(0.45f, 0.08f), new Vector2(0f, 0.2f), 8f, 2.5f, 0.7f, 1.1f),
        // Hanging glow: barely moves, spreads into a haze.
        new(0.08f, 0f, 0f, Vector2.Zero, Vector2.Zero, 0f, 0f, 1.4f, 1.6f),
        // Spiral out against the turn.
        new(0.7f, -0.3f, -1.2f, Vector2.Zero, Vector2.Zero, 0f, 0f, 0.6f, 1.0f),
        // Rolling water.
        new(0.15f, 0f, 0f, Vector2.Zero, new Vector2(0.35f, 0.35f), 7f, 4f, 0.7f, 1.2f),
        // Sweep: the picture slides sideways with a vertical sway.
        new(0f, 0f, 0f, new Vector2(-0.5f, 0f), new Vector2(0f, 0.25f), 6f, 3f, 0.6f, 1.2f),
        // Spinning tunnel.
        new(0.4f, 1.2f, 0f, Vector2.Zero, Vector2.Zero, 0f, 0f, 0.5f, 1.1f),
        // Melt: drips downward and wobbles.
        new(0f, 0f, 0f, new Vector2(0f, 0.3f), new Vector2(0.2f, 0f), 14f, 2f, 1f, 1.5f),
        // Twister: a tight swirl that also pulls in.
        new(-0.2f, 0f, 3.5f, Vector2.Zero, Vector2.Zero, 0f, 0f, 0.8f, 0.6f),
    };

    public static readonly Shape[] Shapes =
    {
        new(ShapeKind.Line, 1, 0.38f, 0.2f, 0f),
        new(ShapeKind.Line, 1, 0.4f, 0.22f, 0.25f),
        new(ShapeKind.Line, 2, 0.3f, 0.16f, 0.35f),
        new(ShapeKind.Ray, 1, 0.9f, 0.09f, 0.9f),
        new(ShapeKind.Ray, 3, 0.6f, 0.07f, 0.5f),
        new(ShapeKind.Ring, 1, 0.28f, 0.09f, 0.4f),
        new(ShapeKind.Ring, 1, 0.14f, 0.14f, -0.6f),
        new(ShapeKind.Ray, 2, 0.7f, 0.08f, -0.7f),
        new(ShapeKind.Line, 3, 0.28f, 0.12f, 0.4f),
        new(ShapeKind.Scope, 1, 0.32f, 0f, 0.2f),
    };

    private static readonly PaletteStop[][] Ramps =
    {
        Ramp((0f, 0f, 0f, 0f), (0.25f, 0.35f, 0.02f, 0f), (0.55f, 0.85f, 0.3f, 0f), (0.8f, 1f, 0.7f, 0.1f),
            (1f, 1f, 0.95f, 0.6f)), // ember
        Ramp((0f, 0f, 0f, 0f), (0.3f, 0.08f, 0.05f, 0.4f), (0.6f, 0.1f, 0.6f, 0.9f), (0.85f, 0.5f, 1f, 0.6f),
            (1f, 0.95f, 1f, 0.95f)), // glacier
        Ramp((0f, 0f, 0f, 0f), (0.15f, 0f, 0.4f, 0.25f), (0.3f, 0.9f, 0.45f, 0.05f), (0.45f, 0.4f, 0.05f, 0f),
            (0.6f, 0.05f, 0.8f, 0.55f), (0.8f, 0.9f, 0.9f, 0.3f), (1f, 1f, 1f, 1f)), // bands
        Ramp((0f, 0f, 0f, 0f), (0.35f, 0.3f, 0f, 0.5f), (0.6f, 0f, 0.9f, 0.9f), (0.85f, 0.7f, 0.3f, 1f),
            (1f, 1f, 1f, 1f)), // neon
        Ramp((0f, 0.12f, 0.12f, 0.35f), (0.4f, 0.35f, 0.35f, 0.85f), (0.75f, 0.6f, 0.65f, 1f),
            (1f, 1f, 1f, 1f)), // periwinkle, never fully dark
        Ramp((0f, 0.25f, 0.1f, 0f), (0.4f, 0.75f, 0.4f, 0f), (0.75f, 1f, 0.8f, 0.2f),
            (1f, 1f, 1f, 0.8f)), // amber, never fully dark
        Ramp((0f, 0f, 0f, 0f), (0.3f, 0.05f, 0.2f, 0f), (0.6f, 0.4f, 0.9f, 0f), (0.85f, 0.9f, 1f, 0.3f),
            (1f, 1f, 1f, 1f)), // toxic
        Ramp((0f, 0f, 0f, 0f), (0.3f, 0.4f, 0f, 0.15f), (0.6f, 1f, 0.3f, 0.4f), (0.85f, 1f, 0.75f, 0.5f),
            (1f, 1f, 1f, 0.95f)), // rose
        Ramp((0f, 0f, 0f, 0f), (0.35f, 0f, 0.1f, 0.4f), (0.65f, 0f, 0.6f, 0.7f), (0.9f, 0.6f, 1f, 0.95f),
            (1f, 1f, 1f, 1f)), // ocean
        Ramp((0f, 0f, 0f, 0f), (0.25f, 0.5f, 0f, 0f), (0.5f, 1f, 0.45f, 0f), (0.75f, 0.2f, 0.8f, 1f),
            (1f, 0.9f, 1f, 1f)), // fire and ice
        Ramp((0f, 0f, 0.02f, 0f), (0.4f, 0f, 0.35f, 0.05f), (0.8f, 0.3f, 1f, 0.3f),
            (1f, 0.85f, 1f, 0.8f)), // phosphor
        Ramp((0f, 0f, 0f, 0f), (0.25f, 0.25f, 0f, 0.35f), (0.5f, 0.8f, 0.1f, 0.5f), (0.75f, 1f, 0.5f, 0.1f),
            (1f, 1f, 0.95f, 0.5f)), // sunset
    };

    public static int PaletteCount => Ramps.Length;

    public static void BuildPalette(int index, Span<Vector4> palette) => Fill(Ramps[index], palette);

    /// <summary>
    /// Black, the cover's first color in shadow, its colors at full strength, then near white, so cover colors
    /// get the same dark-to-bright travel as the built-in ramps.
    /// </summary>
    public static void BuildAlbumPalette(ReadOnlySpan<Vector3> coverColors, Span<Vector4> palette)
    {
        if (coverColors.Length == 0)
            throw new ArgumentException("At least one color is needed.", nameof(coverColors));
        int count = Math.Min(coverColors.Length, 3);
        var stops = new PaletteStop[count + 3];
        stops[0] = new PaletteStop(0f, Vector3.Zero);
        stops[1] = new PaletteStop(0.25f, coverColors[0] * 0.35f);
        for (int i = 0; i < count; i++)
            stops[i + 2] = new PaletteStop(0.45f + 0.4f * i / Math.Max(1, count - 1), coverColors[i]);
        stops[^1] = new PaletteStop(1f, Vector3.Lerp(coverColors[count - 1], Vector3.One, 0.85f));
        Fill(stops, palette);
    }

    /// <summary>
    /// <paramref name="ramp"/> from <paramref name="from"/> (the share of its dark end left out) up to its bright
    /// end and back down, so a palette indexed by a rolling position loops without a seam.
    /// </summary>
    public static void MirrorLoop(ReadOnlySpan<Vector4> ramp, Span<Vector4> target, float from)
    {
        int last = ramp.Length - 1;
        for (int i = 0; i < target.Length; i++)
        {
            float u = (float)i / target.Length;
            float along = from + (1f - from) * (1f - MathF.Abs(2f * u - 1f));
            target[i] = ramp[(int)MathF.Round(along * last)];
        }
    }

    private static PaletteStop[] Ramp(params (float At, float R, float G, float B)[] stops) =>
        Array.ConvertAll(stops, s => new PaletteStop(s.At, new Vector3(s.R, s.G, s.B)));

    private static void Fill(ReadOnlySpan<PaletteStop> stops, Span<Vector4> palette)
    {
        int last = palette.Length - 1;
        int s = 0;
        for (int i = 0; i <= last; i++)
        {
            float at = last == 0 ? 0f : (float)i / last;
            while (s < stops.Length - 2 && at > stops[s + 1].At)
                s++;
            var a = stops[s];
            var b = stops[Math.Min(s + 1, stops.Length - 1)];
            float t = b.At > a.At ? Math.Clamp((at - a.At) / (b.At - a.At), 0f, 1f) : 0f;
            palette[i] = new Vector4(Vector3.Lerp(a.Color, b.Color, t), 1f);
        }
    }
}
