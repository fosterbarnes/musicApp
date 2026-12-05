using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// The newest stretch of the raw waveform, whole and split into its bass and its treble, each scaled by its own slow
/// auto-gain so quiet and loud recordings draw the same size, with both ends eased to zero so drawn shapes never end
/// in a jump. Turns it into line points for a <see cref="Shape"/>. No WPF: the test project links it.
/// </summary>
public sealed class WaveTrace
{
    public const int Points = 512;

    private const int SamplesPerPoint = 2; // ~21 ms of audio at 48 kHz
    private const int TaperPoints = 24;
    private const float MinPeak = 0.02f; // about -34 dBFS: quieter than this is not blown up to full size
    private const float PeakFallSeconds = 2f;
    private const float MaxValue = 1.5f; // a sudden hit may overshoot the auto-gain a little, not off screen
    private const int ScopeLag = Points / 8; // ~2.7 ms: a quarter period of mid notes, so they open into loops
    private const float ParallelGap = 0.6f; // between side-by-side copies, times the shape's size
    private const float StackGap = 0.7f; // between the stack's lines, times the shape's size

    // The split runs at an assumed 48 kHz; at 44.1 kHz the edges sit about 9% lower, which no one can see.
    private const float AssumedRate = 48000f;
    private const float LowHz = 160f; // kick and bass
    private const float HighHz = 2500f; // hats, cymbals, the top of voices
    private const int PreRoll = 512; // samples the filters run on before the drawn stretch, so it starts settled

    private static readonly WaveSource[] StackSources = { WaveSource.Low, WaveSource.Full, WaveSource.High };

    private readonly Channel _full = new(), _low = new(), _high = new();
    private readonly Biquad _lowPass = Biquad.LowPass(LowHz / AssumedRate);
    private readonly Biquad _highPass = Biquad.HighPass(HighHz / AssumedRate);
    private readonly float[] _lowSamples = new float[SamplesNeeded];
    private readonly float[] _highSamples = new float[SamplesNeeded];

    public static int SamplesNeeded => Points * SamplesPerPoint;

    /// <summary>The whole wave, -<see cref="MaxValue"/>..<see cref="MaxValue"/>, mostly within -1..1.</summary>
    public ReadOnlySpan<float> Values => _full.Values;

    /// <param name="samples">Mono samples, newest last; at least <see cref="SamplesNeeded"/>.</param>
    /// <param name="gain">Scales the auto-gained wave; 1 makes the recent peak 1.</param>
    public void Update(ReadOnlySpan<float> samples, float dt, float gain)
    {
        if (samples.Length < SamplesNeeded)
            throw new ArgumentException($"Need at least {SamplesNeeded} samples.", nameof(samples));

        int start = samples.Length - SamplesNeeded;
        _lowPass.Run(samples, start, Math.Max(0, start - PreRoll), _lowSamples);
        _highPass.Run(samples, start, Math.Max(0, start - PreRoll), _highSamples);
        _full.Update(samples[start..], dt, gain);
        _low.Update(_lowSamples, dt, gain);
        _high.Update(_highSamples, dt, gain);
    }

    /// <summary>
    /// Clip-space points of every copy of <paramref name="shape"/> at <paramref name="pose"/>,
    /// <see cref="Points"/> per copy, drawn as one line strip each.
    /// </summary>
    /// <param name="aspect">Width over height of the picture.</param>
    /// <returns>How many copies were written.</returns>
    public int Build(in Shape shape, in Pose pose, float aspect, Span<Vector2> points)
    {
        bool stack = shape.Kind == ShapeKind.Stack;
        int copies = stack ? StackSources.Length : Math.Max(1, shape.Copies);
        if (points.Length < copies * Points)
            throw new ArgumentException("Not enough room for every copy.", nameof(points));

        float size = shape.Size * pose.Scale, amplitude = shape.Amplitude * pose.Scale;
        var along = Around(pose.Angle);
        var across = new Vector2(-along.Y, along.X);
        if (stack)
        {
            // Bass below, treble above (y runs down, so "below" is +across when the stack lies flat).
            for (int copy = 0; copy < copies; copy++)
                Line(points.Slice(copy * Points, Points), Wave(StackSources[copy]),
                    pose.Anchor + across * (StackGap * size * (1 - copy)), along, across, size * aspect, amplitude);
        }
        else
        {
            // The first copy in field units, then the others moved from it.
            var first = points[..Points];
            var wave = Wave(shape.Source);
            for (int i = 0; i < Points; i++)
            {
                float t = (float)i / (Points - 1), offset = amplitude * wave[i];
                first[i] = pose.Anchor + shape.Kind switch
                {
                    ShapeKind.Line => along * (size * aspect * (2f * t - 1f)) + across * offset,
                    ShapeKind.Ray => along * (size * t) + across * offset,
                    ShapeKind.Scope => (along * wave[i] + across * wave[(i + ScopeLag) % Points]) * size,
                    _ => Around(pose.Angle + MathF.Tau * t) * (size + offset)
                };
            }
            for (int copy = 1; copy < copies; copy++)
            {
                var move = Arrange(shape, pose, across, copy, copies);
                var target = points.Slice(copy * Points, Points);
                for (int i = 0; i < Points; i++)
                    target[i] = Vector2.Transform(first[i], move);
            }
        }
        var toClip = new Vector2(2f / aspect, -2f);
        foreach (ref var point in points[..(copies * Points)])
            point *= toClip;
        return copies;
    }

    /// <summary>
    /// Blends two built shapes point by point into <paramref name="output"/>, so one bends into the other. When the
    /// copy counts differ, copies are matched round robin: one ring splits into three, or three rays merge into one.
    /// </summary>
    /// <param name="t">0 = all <paramref name="from"/>, 1 = all <paramref name="to"/>.</param>
    /// <returns>How many copies were written.</returns>
    public static int Morph(ReadOnlySpan<Vector2> from, int fromCopies, ReadOnlySpan<Vector2> to, int toCopies,
        float t, Span<Vector2> output)
    {
        int copies = Math.Max(fromCopies, toCopies);
        if (output.Length < copies * Points)
            throw new ArgumentException("Not enough room for every copy.", nameof(output));
        for (int copy = 0; copy < copies; copy++)
        {
            var a = from.Slice(copy % fromCopies * Points, Points);
            var b = to.Slice(copy % toCopies * Points, Points);
            var target = output.Slice(copy * Points, Points);
            for (int i = 0; i < Points; i++)
                target[i] = Vector2.Lerp(a[i], b[i], t);
        }
        return copies;
    }

    private ReadOnlySpan<float> Wave(WaveSource source) => source switch
    {
        WaveSource.Low => _low.Values,
        WaveSource.High => _high.Values,
        _ => _full.Values
    };

    private static void Line(Span<Vector2> target, ReadOnlySpan<float> wave, Vector2 center, Vector2 along,
        Vector2 across, float halfLength, float amplitude)
    {
        for (int i = 0; i < Points; i++)
            target[i] = center + along * (halfLength * (2f * i / (Points - 1) - 1f)) + across * (amplitude * wave[i]);
    }

    private static Matrix3x2 Arrange(in Shape shape, in Pose pose, Vector2 across, int copy, int copies) =>
        shape.Arrangement switch
        {
            Arrangement.Rotate => Matrix3x2.CreateRotation(MathF.Tau * copy / copies),
            Arrangement.Mirror => Matrix3x2.CreateScale(copy % 2 == 1 ? -1f : 1f, copy >= 2 ? -1f : 1f),
            // Outward from the first copy in turn: one side, the other side, then further out.
            Arrangement.Parallel => Matrix3x2.CreateTranslation(across * (ParallelGap * shape.Size * pose.Scale *
                ((copy + 1) / 2) * (copy % 2 == 1 ? 1f : -1f))),
            // A line looks the same turned half way round, the others only after a full turn.
            _ => Matrix3x2.CreateRotation((shape.Kind == ShapeKind.Line ? MathF.PI : MathF.Tau) * copy / copies,
                pose.Anchor)
        };

    private static Vector2 Around(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));

    // One wave: averaged down to Points, auto-gained against its own falling peak, ends tapered.
    private sealed class Channel
    {
        private readonly float[] _values = new float[Points];
        private float _peak = MinPeak;

        public ReadOnlySpan<float> Values => _values;

        public void Update(ReadOnlySpan<float> samples, float dt, float gain)
        {
            float peak = 0f;
            for (int i = 0; i < Points; i++)
            {
                float value = 0.5f * (samples[i * SamplesPerPoint] + samples[i * SamplesPerPoint + 1]);
                _values[i] = value;
                peak = Math.Max(peak, Math.Abs(value));
            }
            _peak = Math.Max(Math.Max(peak, MinPeak), _peak * MathF.Exp(-Math.Max(0f, dt) / PeakFallSeconds));

            float scale = gain / _peak;
            for (int i = 0; i < Points; i++)
            {
                int fromEnd = Math.Min(i, Points - 1 - i);
                float taper = fromEnd >= TaperPoints ? 1f : MathF.Sin(MathF.PI / 2f * fromEnd / TaperPoints);
                _values[i] = Math.Clamp(_values[i] * scale, -MaxValue, MaxValue) * taper;
            }
        }
    }

    // A two-pole Butterworth filter (RBJ cookbook), rerun from rest over each window.
    private sealed class Biquad(float b0, float b1, float b2, float a1, float a2)
    {
        public static Biquad LowPass(float cycles) => Make(cycles, low: true);

        public static Biquad HighPass(float cycles) => Make(cycles, low: false);

        /// <summary>Filters samples[from..], keeping what falls at or after <paramref name="start"/>.</summary>
        public void Run(ReadOnlySpan<float> samples, int start, int from, Span<float> output)
        {
            float x1 = 0f, x2 = 0f, y1 = 0f, y2 = 0f;
            for (int i = from; i < samples.Length; i++)
            {
                float x = samples[i];
                float y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                (x2, x1, y2, y1) = (x1, x, y1, y);
                if (i >= start)
                    output[i - start] = y;
            }
        }

        private static Biquad Make(float cycles, bool low)
        {
            float w = MathF.Tau * cycles, cos = MathF.Cos(w), alpha = MathF.Sin(w) / (2f * MathF.Sqrt(0.5f));
            float a0 = 1f + alpha, edge = low ? (1f - cos) / 2f : (1f + cos) / 2f;
            return new Biquad(edge / a0, (low ? 2f : -2f) * edge / a0, edge / a0, -2f * cos / a0, (1f - alpha) / a0);
        }
    }
}
