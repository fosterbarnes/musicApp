using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>Where a shape is and which way it points this frame. Field units: 1 = field height, origin at the
/// center, y down. Scale multiplies the shape's size.</summary>
public readonly record struct Pose(Vector2 Anchor, float Angle, float Scale);

/// <summary>
/// One shape and its dance. Every move is read off the beat clock, so it lands on a beat or downbeat instead of
/// drifting on its own time: a bounce hits the floor on the beat, a step arrives on the beat, a clock hand reaches
/// its next mark on the downbeat. Dances shrink away when the music has no clear beat, and hits add accents on top.
/// Loudness sets the size. No WPF: the test project links it.
/// </summary>
public sealed class MovingShape
{
    private const float LeadSeconds = 0.03f; // moves land this much ahead of the beat clock, making up for the easing
    private const float SettleSeconds = 0.03f; // the pose eases toward the dance (beat clock corrections never jump)
    private const float PulseFall = 0.25f; // time constants, seconds
    private const float TwistFall = 0.2f;
    private const float FlipEase = 0.06f;
    private const float PulseGrowth = 0.35f;
    private const float TwistAngle = 0.35f; // radians
    private const float ShrinkPerReach = 0.4f; // shapes that travel are drawn smaller so they stay in view
    private const float SafeArea = 0.8f; // dances stay within this share of the picture
    private const float QuietSize = 0.8f; // size at the song's quietest; its loudest adds LoudSize on top
    private const float LoudSize = 0.3f;
    private const float StepShare = 0.4f; // a step moves during the last 40% of the beat before it
    private const float ClockShare = 0.25f; // a clock hand moves during the last beat of the bar

    private static readonly float[] Angles = { 0f, MathF.PI / 2f, MathF.PI / 4f, -MathF.PI / 4f };

    private readonly float _reach, _baseAngle, _sign;
    private readonly Vector2 _axis; // which way a sweep or a step goes
    private float _clock, _travel, _pulse, _twist, _flip, _flipShown;
    private double _lastBars = double.NaN, _lastBeats = double.NaN;
    private int _hits;
    private Vector2 _anchor;
    private float _angle;
    private bool _started;

    public MovingShape(in Shape shape, in Motion motion, Random random)
    {
        Shape = shape;
        Motion = motion;
        _reach = Math.Clamp(motion.Reach, 0f, 1f);
        _sign = random.Next(2) == 0 ? -1f : 1f;
        _axis = random.Next(2) == 0 ? Vector2.UnitX : Vector2.UnitY;
        _baseAngle = motion.Dance switch
        {
            Dance.Sweep or Dance.Step => MathF.Atan2(_axis.Y, _axis.X) + MathF.PI / 2f, // across the way it moves
            Dance.Orbit => random.Next(2) * MathF.PI / 2f, // pointing out from the middle or along the circle
            _ => Angles[random.Next(Angles.Length)]
        };
        _travel = (float)(random.NextDouble() * MathF.Tau);
    }

    public Shape Shape { get; }
    public Motion Motion { get; }
    public Pose Pose { get; private set; }

    /// <param name="aspect">Width over height of the picture.</param>
    public void Update(float dt, MusicSense music, float aspect)
    {
        dt = Math.Max(0f, dt);
        double lead = LeadSeconds * music.Bpm / 60f;
        double beats = music.Beats + lead, bars = music.Bars + lead / MusicSense.BeatsPerBar;
        float sway = BeatWeight(music.BeatConfidence);

        // Clock-like dances advance with the bars and beats that passed this frame, so they freeze when the beat is
        // lost and never jump when the downbeat guess moves.
        float barStep = Advance(ref _lastBars, bars), beatStep = Advance(ref _lastBeats, beats);
        float onward = Math.Max(sway, 0.25f); // turning keeps going slowly without a clear beat

        var half = new Vector2(0.5f * aspect, 0.5f) * (SafeArea * _reach);
        var anchor = Vector2.Zero;
        float angle = _baseAngle;
        switch (Motion.Dance)
        {
            case Dance.Pendulum:
                angle += Motion.Swing * sway * MathF.Cos(MathF.Tau * (float)Frac(beats / 2)); // turns back on each beat
                break;
            case Dance.Clock:
                if (sway > 0.5f && barStep > 0f)
                    _clock += Stepped(bars, barStep, ClockShare);
                angle += Motion.Swing * _clock * _sign;
                break;
            case Dance.Bounce:
                // An arc between beats: fastest falling into each beat, like a ball landing on it.
                anchor.Y = -half.Y * sway * MathF.Abs(MathF.Sin(MathF.PI * (float)Frac(beats)));
                break;
            case Dance.Step:
                anchor = _axis * half * sway * StepSide(beats);
                break;
            case Dance.Sweep:
                anchor = _axis * half * sway * MathF.Cos(MathF.Tau * (float)Frac(beats / 4)); // an end every 2 beats
                break;
            case Dance.Orbit:
                _travel += _sign * MathF.PI * barStep * onward; // a full circle every two bars
                anchor = new Vector2(MathF.Cos(_travel) * Math.Min(half.X, half.Y * 1.3f), MathF.Sin(_travel) * half.Y);
                angle += _travel;
                break;
            case Dance.Turn:
                _travel += _sign * MathF.Tau / 16f * beatStep * onward; // a full turn every four bars
                angle += _travel;
                break;
        }

        Answer(music);
        _pulse *= MathF.Exp(-dt / PulseFall);
        _twist *= MathF.Exp(-dt / TwistFall);
        _flipShown += (_flip - _flipShown) * Ease(dt, FlipEase);
        angle += _twist + _flipShown;

        // Ease toward the dance, so beat clock corrections and downbeat changes glide instead of jumping.
        if (!_started)
            (_anchor, _angle, _started) = (anchor, angle, true);
        float settle = Ease(dt, SettleSeconds);
        _anchor += (anchor - _anchor) * settle;
        _angle += Wrap(angle - _angle) * settle;

        float scale = (1f - ShrinkPerReach * _reach) * (QuietSize + LoudSize * music.Loud) * (1f + PulseGrowth * _pulse);
        Pose = new Pose(_anchor, _angle, scale);
    }

    // Hits: kicks swell, snares flick or snap (turning the other way each time, like call and response).
    private void Answer(MusicSense music)
    {
        switch (Motion.Accent)
        {
            case Accent.Pulse when music.Kick > 0f:
                _pulse = Math.Max(_pulse, music.KickEnvelope);
                break;
            case Accent.Twist when music.Backbeat > 0f:
                _twist = TwistAngle * (++_hits % 2 == 0 ? 1f : -1f);
                break;
            case Accent.Flip when music.Backbeat > 0f:
                _flip += MathF.PI / 2f * (++_hits % 2 == 0 ? 1f : -1f) * _sign;
                break;
        }
    }

    // How strongly dances move: none without a beat, fully once the beat is clear.
    private static float BeatWeight(float confidence) => Smooth(Math.Clamp((confidence - 0.3f) / 0.4f, 0f, 1f));

    // How far a clock moved since last frame, or 0 when it jumped (a new downbeat guess, a tempo correction).
    private static float Advance(ref double last, double now)
    {
        double step = double.IsNaN(last) ? 0 : now - last;
        last = now;
        return step is > 0 and < 0.5 ? (float)step : 0f;
    }

    // The share of this frame's progress that falls inside the moving part of each bar (the last `share` of it),
    // eased: a clock hand that rests most of the bar and swings onto its next mark at the downbeat.
    private static float Stepped(double bars, float step, float share)
    {
        float now = Moving(Frac(bars), share), before = Moving(Frac(bars - step), share);
        return now >= before ? now - before : now + (1f - before);
    }

    private static float Moving(double frac, float share) =>
        Smooth(Math.Clamp(((float)frac - (1f - share)) / share, 0f, 1f));

    // -1 or 1, alternating each beat; the change happens late in the beat and arrives on the next one.
    private static float StepSide(double beats)
    {
        long beat = (long)Math.Floor(beats);
        float from = beat % 2 == 0 ? -1f : 1f;
        return from + (-2f * from) * Moving(Frac(beats), StepShare);
    }

    private static double Frac(double value) => value - Math.Floor(value);

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static float Ease(float dt, float seconds) => 1f - MathF.Exp(-dt / seconds);

    private static float Wrap(float angle) => MathF.IEEERemainder(angle, MathF.Tau);
}
