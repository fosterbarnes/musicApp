using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// How the old picture moves, per second. Field units: 1 = field height, origin at the center, y down. Energy rates
/// how busy it looks: 0 calm, 1 lively, 2 wild.
/// </summary>
public readonly record struct Flow
{
    public Flow() { }

    public float Zoom { get; init; } // positive pushes the picture outward, negative pulls it in
    public float Rotate { get; init; } // radians per second
    public float Swirl { get; init; } // extra radians per second per unit of distance from the center
    public Vector2 Drift { get; init; } // units per second
    public Vector2 Ripple { get; init; } // sway in units per second: x sways along y, y along x
    public float RippleFrequency { get; init; } // radians per unit
    public float RippleSpeed { get; init; } // radians per second the sway travels
    public Vector2 Stretch { get; init; } // like zoom, per axis: x pushes the picture apart sideways, y up and down
    public float Follow { get; init; } // 0..1: how far the zoom and turn center follows the shape
    public int Mirror { get; init; } // 0 none, 1 left matches right, 2 also top matches bottom
    public float MirrorMix { get; init; } = 1f; // how strongly the mirrored side shows (fades a mirror in and out)
    public float Blur { get; init; } = 0.7f; // texels: old trails spread and soften by this much each frame
    public float TrailSeconds { get; init; } = 1.2f; // a trail falls to about a third in this time
    public int Energy { get; init; } = 1;

    /// <summary>Blends every amount. A mirror cannot blend into another kind of mirror, so the old one fades out over
    /// the first half and the new one fades in over the second.</summary>
    public static Flow Lerp(in Flow a, in Flow b, float t) => b with
    {
        Zoom = Lerp(a.Zoom, b.Zoom, t),
        Rotate = Lerp(a.Rotate, b.Rotate, t),
        Swirl = Lerp(a.Swirl, b.Swirl, t),
        Drift = Vector2.Lerp(a.Drift, b.Drift, t),
        Ripple = Vector2.Lerp(a.Ripple, b.Ripple, t),
        RippleFrequency = Lerp(a.RippleFrequency, b.RippleFrequency, t),
        RippleSpeed = Lerp(a.RippleSpeed, b.RippleSpeed, t),
        Stretch = Vector2.Lerp(a.Stretch, b.Stretch, t),
        Follow = Lerp(a.Follow, b.Follow, t),
        Mirror = a.Mirror == b.Mirror || t >= 0.5f ? b.Mirror : a.Mirror,
        MirrorMix = a.Mirror == b.Mirror ? Lerp(a.MirrorMix, b.MirrorMix, t)
            : t < 0.5f ? a.MirrorMix * (1f - 2f * t) : b.MirrorMix * (2f * t - 1f),
        Blur = Lerp(a.Blur, b.Blur, t),
        TrailSeconds = Lerp(a.TrailSeconds, b.TrailSeconds, t)
    };

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

public enum ShapeKind
{
    Line, // the wave along a straight line through the anchor
    Ray, // the wave from the anchor out to one side
    Ring, // the wave wrapped around a circle
    Scope, // the wave against a slightly later copy of itself: a tangled loop, like an oscilloscope in XY mode
    Stack // three parallel lines, one per register: bass below, the whole wave in the middle, treble above
}

/// <summary>Which part of the sound a shape draws.</summary>
public enum WaveSource
{
    Full, // the whole wave
    Low, // only the bass and kick: a slow, swelling curve
    High // only the treble: a fine fizz
}

/// <summary>Where the copies of a shape go.</summary>
public enum Arrangement
{
    Spokes, // turned around the shape's anchor, evenly through its symmetry
    Rotate, // turned around the middle of the picture
    Mirror, // reflected left to right (2 copies), then top to bottom (4)
    Parallel // side by side across the shape
}

/// <summary>
/// How the sound is drawn into the picture, in field units. Size is a line's half length as a share of the width, a
/// ray's length, a ring's radius, or a scope's reach. Amplitude is how far the wave swings off the shape.
/// </summary>
public readonly record struct Shape
{
    public Shape() { }

    public ShapeKind Kind { get; init; }
    public WaveSource Source { get; init; }
    public int Copies { get; init; } = 1;
    public Arrangement Arrangement { get; init; }
    public float Size { get; init; } = 0.3f;
    public float Amplitude { get; init; } = 0.1f;
    public int Energy { get; init; } = 1;
}

/// <summary>How a shape moves with the beat. Every move is timed by the beat clock so it lands on a beat (or the
/// downbeat), and shrinks away when the music has no clear beat.</summary>
public enum Dance
{
    Still, // holds its place and angle; only its accent moves it
    Pendulum, // rocks like a metronome, turning back on every beat
    Clock, // turns one step per bar, landing on the downbeat
    Bounce, // springs up and lands on every beat
    Step, // steps side to side, arriving on each beat
    Sweep, // slides across and back, reaching an end every other beat
    Orbit, // circles the middle once every two bars
    Turn // turns slowly, once every four bars
}

/// <summary>What a hit does to the shape, on top of its dance.</summary>
public enum Accent
{
    None,
    Pulse, // a kick swells it and it settles back
    Twist, // a snare flicks it round and it swings back
    Flip // a snare snaps it a quarter turn
}

/// <summary>
/// How a shape moves. Reach is how far from the middle the dance goes, 1 = the edge of the picture. Swing is the
/// pendulum's angle or the clock's step, radians.
/// </summary>
public readonly record struct Motion
{
    public Motion() { }

    public Dance Dance { get; init; }
    public float Reach { get; init; }
    public float Swing { get; init; }
    public Accent Accent { get; init; }
    public int Energy { get; init; } = 1;
}

/// <summary>A color ramp: brightness 0 maps to the first stop, 1 to the last.</summary>
public readonly record struct PaletteStop(float At, Vector3 Color);

/// <summary>The pools a look is picked from: any flow with any shape, motion and palette.</summary>
public static class ClassicPresets
{
    public const int PaletteSize = 256;

    public static readonly Flow[] Flows =
    {
        // Burst: everything rushes outward and streaks.
        new() { Zoom = 1.1f, Blur = 0.7f, TrailSeconds = 0.9f },
        // Whirlpool.
        new() { Zoom = 0.25f, Rotate = 0.5f, Swirl = 2.2f, Blur = 0.6f, TrailSeconds = 1.2f },
        // Rising smoke with a sideways sway.
        new() { Drift = new(0f, -0.35f), Ripple = new(0.3f, 0f), RippleFrequency = 10f, RippleSpeed = 3f, Blur = 0.8f,
            TrailSeconds = 1.4f, Energy = 0 },
        // Falling in: the picture is pulled toward the center and turns. Pulling in packs trails together, so they
        // fade faster and spread more, or the middle turns into a flat bright disk.
        new() { Zoom = -0.6f, Rotate = 0.7f, Blur = 0.9f, TrailSeconds = 0.45f },
        // Crosswind.
        new() { Drift = new(0.45f, 0.08f), Ripple = new(0f, 0.2f), RippleFrequency = 8f, RippleSpeed = 2.5f,
            Blur = 0.7f, TrailSeconds = 1.1f },
        // Hanging glow: barely moves, spreads into a haze.
        new() { Zoom = 0.08f, Blur = 1.4f, TrailSeconds = 1.6f, Energy = 0 },
        // Spiral out against the turn.
        new() { Zoom = 0.7f, Rotate = -0.3f, Swirl = -1.2f, Blur = 0.6f, TrailSeconds = 1.0f },
        // Rolling water.
        new() { Zoom = 0.15f, Ripple = new(0.35f, 0.35f), RippleFrequency = 7f, RippleSpeed = 4f, Blur = 0.7f,
            TrailSeconds = 1.2f },
        // Sweep: the picture slides sideways with a vertical sway.
        new() { Drift = new(-0.5f, 0f), Ripple = new(0f, 0.25f), RippleFrequency = 6f, RippleSpeed = 3f, Blur = 0.6f,
            TrailSeconds = 1.2f },
        // Spinning tunnel.
        new() { Zoom = 0.4f, Rotate = 1.2f, Blur = 0.5f, TrailSeconds = 1.1f, Energy = 2 },
        // Melt: drips downward and wobbles.
        new() { Drift = new(0f, 0.3f), Ripple = new(0.2f, 0f), RippleFrequency = 14f, RippleSpeed = 2f, Blur = 1f,
            TrailSeconds = 1.5f, Energy = 0 },
        // Twister: a tight swirl that also pulls in.
        new() { Zoom = -0.2f, Swirl = 3.5f, Blur = 0.8f, TrailSeconds = 0.6f, Energy = 2 },
        // Wake: trails stream away from wherever the shape is.
        new() { Zoom = 0.9f, Follow = 1f, Blur = 0.6f, TrailSeconds = 1.0f },
        // Comet: a wake that curls as it goes.
        new() { Zoom = 0.45f, Swirl = 1.8f, Follow = 1f, Blur = 0.7f, TrailSeconds = 1.1f, Energy = 2 },
        // Parting: the picture splits away from the middle line, up and down.
        new() { Stretch = new(0f, 0.9f), Blur = 0.7f, TrailSeconds = 1.1f },
        // Curtains: the picture parts sideways and sways.
        new() { Stretch = new(0.8f, 0f), Ripple = new(0f, 0.15f), RippleFrequency = 9f, RippleSpeed = 2.5f, Blur = 0.7f,
            TrailSeconds = 1.2f },
        // Mirrored smoke: rises and leans out to both sides at once. Reflections are a little dimmer each frame, or
        // they pile up into a flat glow.
        new() { Drift = new(0.25f, -0.25f), Ripple = new(0.2f, 0f), RippleFrequency = 8f, RippleSpeed = 2.5f,
            Mirror = 1, MirrorMix = 0.95f, Blur = 0.7f, TrailSeconds = 0.9f, Energy = 0 },
        // Inkblot: rolling water folded four ways. Four reflections pile up, so trails fade sooner.
        new() { Zoom = 0.2f, Ripple = new(0.3f, 0.3f), RippleFrequency = 7f, RippleSpeed = 3f, Mirror = 2,
            MirrorMix = 0.9f, Blur = 0.7f, TrailSeconds = 0.6f, Energy = 2 },
        // Cells: rushing outward through a fine sway that breaks trails into blobs.
        new() { Zoom = 0.8f, Ripple = new(0.25f, 0.25f), RippleFrequency = 22f, RippleSpeed = 5f, Blur = 0.6f,
            TrailSeconds = 1.0f, Energy = 2 },
    };

    public static readonly Shape[] Shapes =
    {
        new() { Kind = ShapeKind.Line, Size = 0.38f, Amplitude = 0.2f, Energy = 0 },
        new() { Kind = ShapeKind.Line, Source = WaveSource.Low, Size = 0.38f, Amplitude = 0.24f, Energy = 0 },
        new() { Kind = ShapeKind.Line, Copies = 2, Size = 0.3f, Amplitude = 0.16f },
        new() { Kind = ShapeKind.Line, Copies = 2, Arrangement = Arrangement.Mirror, Size = 0.2f, Amplitude = 0.12f },
        new() { Kind = ShapeKind.Stack, Copies = 3, Size = 0.36f, Amplitude = 0.08f },
        new() { Kind = ShapeKind.Ray, Copies = 3, Size = 0.6f, Amplitude = 0.07f },
        new() { Kind = ShapeKind.Ray, Copies = 4, Source = WaveSource.High, Size = 0.55f, Amplitude = 0.06f },
        new() { Kind = ShapeKind.Ray, Copies = 2, Arrangement = Arrangement.Rotate, Size = 0.5f, Amplitude = 0.07f },
        new() { Kind = ShapeKind.Ring, Size = 0.28f, Amplitude = 0.09f, Energy = 0 },
        new() { Kind = ShapeKind.Ring, Source = WaveSource.Low, Size = 0.24f, Amplitude = 0.12f, Energy = 0 },
        new() { Kind = ShapeKind.Ring, Copies = 2, Arrangement = Arrangement.Mirror, Size = 0.14f, Amplitude = 0.1f },
        new() { Kind = ShapeKind.Ring, Copies = 4, Arrangement = Arrangement.Rotate, Size = 0.1f, Amplitude = 0.08f,
            Energy = 2 },
        new() { Kind = ShapeKind.Scope, Size = 0.18f, Energy = 2 },
    };

    public static readonly Motion[] Motions =
    {
        new() { Dance = Dance.Still, Accent = Accent.Pulse, Energy = 0 },
        new() { Dance = Dance.Still, Accent = Accent.Twist },
        new() { Dance = Dance.Pendulum, Swing = 0.5f, Accent = Accent.Pulse },
        new() { Dance = Dance.Clock, Swing = MathF.PI / 4f, Accent = Accent.Pulse, Energy = 0 },
        new() { Dance = Dance.Clock, Swing = MathF.PI / 2f, Accent = Accent.Twist },
        new() { Dance = Dance.Bounce, Reach = 0.3f, Accent = Accent.Pulse },
        new() { Dance = Dance.Step, Reach = 0.45f, Accent = Accent.Flip, Energy = 2 },
        new() { Dance = Dance.Sweep, Reach = 0.8f },
        new() { Dance = Dance.Orbit, Reach = 0.5f, Accent = Accent.Pulse },
        new() { Dance = Dance.Turn, Accent = Accent.Pulse, Energy = 0 },
        new() { Dance = Dance.Turn, Accent = Accent.Flip, Energy = 2 },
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
