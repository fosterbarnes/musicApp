using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// The newest stretch of the raw waveform, scaled by a slow auto-gain so quiet and loud recordings draw the same
/// size, with both ends eased to zero so drawn shapes never end in a jump. Turns it into line points for a
/// <see cref="Shape"/>. No WPF: the test project links it.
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

    private readonly float[] _values = new float[Points];
    private float _peak = MinPeak;

    public static int SamplesNeeded => Points * SamplesPerPoint;

    /// <summary>-<see cref="MaxValue"/>..<see cref="MaxValue"/>, mostly within -1..1.</summary>
    public ReadOnlySpan<float> Values => _values;

    /// <param name="samples">Mono samples, newest last; at least <see cref="SamplesNeeded"/>.</param>
    /// <param name="gain">Scales the auto-gained wave; 1 makes the recent peak 1.</param>
    public void Update(ReadOnlySpan<float> samples, float dt, float gain)
    {
        if (samples.Length < SamplesNeeded)
            throw new ArgumentException($"Need at least {SamplesNeeded} samples.", nameof(samples));

        int start = samples.Length - SamplesNeeded;
        float peak = 0f;
        for (int i = 0; i < Points; i++)
        {
            int s = start + i * SamplesPerPoint;
            float value = 0.5f * (samples[s] + samples[s + 1]);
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

    /// <summary>
    /// Clip-space points of every copy of <paramref name="shape"/>, <see cref="Points"/> per copy, drawn as one
    /// line strip each.
    /// </summary>
    /// <param name="angle">Turn of the first copy, radians.</param>
    /// <param name="aspect">Width over height of the picture.</param>
    public void Build(in Shape shape, float angle, float aspect, Span<Vector2> points)
    {
        int copies = Math.Max(1, shape.Copies);
        if (points.Length < copies * Points)
            throw new ArgumentException("Not enough room for every copy.", nameof(points));

        // A line looks the same turned half way round, the others only after a full turn.
        float period = shape.Kind == ShapeKind.Line ? MathF.PI : MathF.Tau;
        var toClip = new Vector2(2f / aspect, -2f);
        for (int copy = 0; copy < copies; copy++)
        {
            float turn = angle + period * copy / copies;
            var along = new Vector2(MathF.Cos(turn), MathF.Sin(turn));
            var across = new Vector2(-along.Y, along.X);
            var target = points.Slice(copy * Points, Points);
            for (int i = 0; i < Points; i++)
            {
                float t = (float)i / (Points - 1);
                float offset = shape.Amplitude * _values[i];
                Vector2 p = shape.Kind switch
                {
                    ShapeKind.Line => along * (shape.Size * aspect * (2f * t - 1f)) + across * offset,
                    ShapeKind.Ray => along * (shape.Size * t) + across * offset,
                    ShapeKind.Scope => (along * _values[i] + across * _values[(i + ScopeLag) % Points]) * shape.Size,
                    _ => Around(turn + MathF.Tau * t) * (shape.Size + offset)
                };
                target[i] = p * toClip;
            }
        }
    }

    private static Vector2 Around(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
}
