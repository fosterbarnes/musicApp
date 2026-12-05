using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// Runs the show. A look is a flow, a shape, a dance and a palette from <see cref="ClassicPresets"/>; it changes on
/// the downbeat that starts a new phrase (8 bars, fewer for slow songs, more for fast ones), at once when the song
/// jumps louder or a build-up drops, and gently when it falls quiet. Without a clear beat it changes after 10-18 s
/// on a strong hit. Most changes swap only some of the four parts, so one look grows out of the last; picks match the
/// music's energy, with at most one wild part.
/// <para>On top of every look the groove moves the smear the same way, so the eye learns what each sound does: a
/// kick pushes the picture outward, the bar rocks it side to side, a snare twists it, hats make it shimmer, a
/// build-up draws it inward until the drop bursts it open, and loud passages leave longer trails.</para>
/// No WPF: the test project links it.
/// </summary>
public sealed class PresetDirector
{
    public const float MinHoldSeconds = 6f; // a look always stays at least this long,
    // unless the song jumps or drops; a jump right after one waits the full hold, since the level keeps climbing for a
    // few seconds after a drop
    public const float JumpHoldSeconds = 2f;
    public const int PhraseBars = 8;
    public const float ShortestPhraseSeconds = 9f; // phrases are doubled or halved to stay in this range
    public const float LongestPhraseSeconds = 24f;
    public const float MinPhraseSeconds = 10f; // without a beat: after this long a look changes on the next strong
    public const float MaxPhraseSeconds = 18f; // hit, or LateSeconds after its phrase regardless
    public const float LateSeconds = 4f;

    private const float SureBeat = 0.5f; // beat confidence at which phrases follow bars
    private const float BlendBeats = 4f; // a change takes a bar
    private const float JumpBlendBeats = 1f; // jumping louder or dropping: a beat
    private const float QuietBlendBeats = 8f; // falling quiet: two bars
    private const float NoBeatBlendSeconds = 2.5f;
    private const float StrongHit = 4f; // a kick or snare this strong ends a phrase when there is no beat

    // The groove, per second at the peak of each cue.
    private const float KickZoom = 0.9f;
    private const float Breath = 0.3f; // the picture draws in just before each beat, then the beat pushes it out
    private const float BreathShare = 0.15f; // the last share of the beat that breathes in
    private const float BarSway = 0.6f;
    private const float SnareTwist = 1.4f;
    private const float HatShimmer = 1.2f; // extra share of the flow's sway
    private const float TensionPull = 0.9f;
    private const float DropBurst = 3f;
    private const float DropFall = 0.5f; // seconds
    private const float QuietTrail = 0.55f; // share of the flow's trail length at the song's quietest,
    private const float LoudTrail = 0.5f; // plus this at its loudest

    private const float AlbumPaletteChance = 0.35f;
    private const int Candidates = 24;
    private const int RecentChanges = 4; // pool entries used this many changes ago or less are passed over
    private const int MaxKept = 1; // a part that survived this many changes in a row changes next time
    private const int AlbumPalette = -1;

    private readonly Random _random;
    private readonly Vector4[] _fromPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _toPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _palette = new Vector4[ClassicPresets.PaletteSize];
    private readonly int[] _flowUsed = Unused(ClassicPresets.Flows.Length);
    private readonly int[] _shapeUsed = Unused(ClassicPresets.Shapes.Length);
    private readonly int[] _motionUsed = Unused(ClassicPresets.Motions.Length);
    private Vector3[]? _albumColors;
    private Flow _fromFlow, _flow;
    private int _flowIndex, _shape, _motion, _paletteIndex;
    private int _flowKept, _shapeKept, _motionKept, _paletteKept;
    private float _held, _phrase, _blendSeconds = NoBeatBlendSeconds;
    private float _flowBlend = 1f, _shapeBlend = 1f, _paletteBlend = 1f;
    private float _drop, _swaySign;
    private bool _afterJump;
    private int _bars, _phraseBars = PhraseBars, _snares;
    private long _lastBar = long.MinValue;

    public PresetDirector(Random random)
    {
        _random = random;
        (_flowIndex, _shape, _motion) = Pick(true, true, true, 0.5f);
        _flowUsed[_flowIndex] = _shapeUsed[_shape] = _motionUsed[_motion] = 0;
        _paletteIndex = random.Next(ClassicPresets.PaletteCount);
        ClassicPresets.BuildPalette(_paletteIndex, _toPalette);
        _toPalette.CopyTo(_palette, 0);
        _flow = _fromFlow = Flow = ClassicPresets.Flows[_flowIndex];
        _swaySign = random.Next(2) == 0 ? -1f : 1f;
        Current = NewShape();
        _phrase = NextPhrase();
    }

    /// <summary>This frame's flow: the look's flow with the groove on top.</summary>
    public Flow Flow { get; private set; }

    /// <summary>The shape on screen; while a change morphs, the one it grows out of is
    /// <see cref="Previous"/>.</summary>
    public MovingShape Current { get; private set; }

    public MovingShape? Previous { get; private set; }

    /// <summary>0 right after a change (only <see cref="Previous"/> shows) to 1 (only <see cref="Current"/>),
    /// eased.</summary>
    public float ShapeBlend => Smooth(_shapeBlend);

    /// <summary>Where the flow zooms and turns around, in field units (follows the shape when the flow
    /// says so).</summary>
    public Vector2 FlowCenter
    {
        get
        {
            var center = Center(Current);
            if (Previous != null)
                center = Vector2.Lerp(Center(Previous), center, ShapeBlend);
            return center * Flow.Follow;
        }
    }

    public ReadOnlySpan<Vector4> Palette => _palette;

    /// <summary>How many times the look has changed.</summary>
    public int Changes { get; private set; }

    /// <summary>Joins the cover's colors to the palette pool, or takes them out (null). When the cover palette is
    /// on screen it fades over to the new cover.</summary>
    public void SetAlbumColors(Vector3[]? colors)
    {
        _albumColors = colors is { Length: > 0 } ? colors : null;
        if (_paletteIndex != AlbumPalette)
            return;
        _palette.CopyTo(_fromPalette, 0);
        if (_albumColors == null)
            ClassicPresets.BuildPalette(_paletteIndex = _random.Next(ClassicPresets.PaletteCount), _toPalette);
        else
            ClassicPresets.BuildAlbumPalette(_albumColors, _toPalette);
        _paletteBlend = 0f;
    }

    /// <param name="music">Already updated for this frame.</param>
    /// <param name="aspect">Width over height of the picture.</param>
    public void Update(float dt, MusicSense music, float aspect)
    {
        dt = Math.Max(0f, dt);
        _held += dt;
        bool sure = music.BeatConfidence >= SureBeat;
        long bar = (long)Math.Floor(music.Bars);
        bool downbeat = bar > _lastBar && _lastBar != long.MinValue;
        if (bar > _lastBar || _lastBar == long.MinValue || bar < _lastBar - 1)
            _lastBar = bar;
        if (downbeat)
            _bars++;

        bool burst = music.Drop || (music.Jump && music.Rising);
        bool fall = music.Jump && !music.Rising;
        float late = _held - _phrase - LateSeconds;
        bool phraseOver = sure
            ? downbeat && _bars >= _phraseBars
            : late >= 0f || (_held >= _phrase && Math.Max(music.Kick, music.Snare) >= StrongHit);
        float jumpHold = _afterJump ? MinHoldSeconds : JumpHoldSeconds;
        if ((_held >= jumpHold && (burst || fall)) || (_held >= MinHoldSeconds && phraseOver))
        {
            float beats = burst ? JumpBlendBeats : fall ? QuietBlendBeats : BlendBeats;
            _blendSeconds = sure ? Math.Clamp(beats * 60f / music.Bpm, 0.4f, 4f) : NoBeatBlendSeconds;
            // A late change keeps its overshoot, so frame rate cannot drift the timing.
            Switch(burst || fall, music, !sure && !burst && !fall ? Math.Max(0f, late) : 0f);
            _afterJump = burst || fall;
        }
        if (burst)
            _drop = 1f;
        _drop *= MathF.Exp(-dt / DropFall);

        Current.Update(dt, music, aspect);
        Previous?.Update(dt, music, aspect);

        float step = dt / _blendSeconds;
        if (_shapeBlend < 1f && (_shapeBlend = Math.Min(1f, _shapeBlend + step)) >= 1f)
            Previous = null;
        if (_flowBlend < 1f)
        {
            _flowBlend = Math.Min(1f, _flowBlend + step);
            _flow = Flow.Lerp(_fromFlow, ClassicPresets.Flows[_flowIndex], Smooth(_flowBlend));
        }
        if (_paletteBlend < 1f)
        {
            _paletteBlend = Math.Min(1f, _paletteBlend + step);
            float t = Smooth(_paletteBlend);
            for (int i = 0; i < _palette.Length; i++)
                _palette[i] = Vector4.Lerp(_fromPalette[i], _toPalette[i], t);
        }
        Flow = Groove(music);
    }

    private Flow Groove(MusicSense music)
    {
        float sway = Smooth(Math.Clamp((music.BeatConfidence - 0.3f) / 0.4f, 0f, 1f));
        float breathe = sway * Smooth(Math.Clamp((music.BeatPhase - (1f - BreathShare)) / BreathShare, 0f, 1f));
        if (music.Backbeat > 0f)
            _snares++;
        float twist = SnareTwist * music.BackbeatEnvelope * (_snares % 2 == 0 ? 1f : -1f);
        float rock = BarSway * sway * _swaySign * MathF.Sin(MathF.Tau * (float)(music.Bars - Math.Floor(music.Bars)));
        return _flow with
        {
            Zoom = _flow.Zoom + KickZoom * music.KickEnvelope - Breath * breathe - TensionPull * music.Tension +
                   DropBurst * _drop,
            Rotate = _flow.Rotate * (1f + music.Tension) + rock + twist,
            Ripple = _flow.Ripple * (1f + HatShimmer * music.HatEnvelope),
            TrailSeconds = _flow.TrailSeconds * (QuietTrail + LoudTrail * music.Loud)
        };
    }

    private void Switch(bool jump, MusicSense music, float held)
    {
        Changes++;
        (_held, _phrase, _bars) = (held, NextPhrase(), 0);
        float phraseSeconds = PhraseBars * MusicSense.BeatsPerBar * 60f / Math.Max(1f, music.Bpm);
        _phraseBars = phraseSeconds < ShortestPhraseSeconds ? 2 * PhraseBars
            : phraseSeconds > LongestPhraseSeconds ? PhraseBars / 2 : PhraseBars;

        // A shape or a motion always changes, since that is what the eye follows; the flow and palette only some of
        // the time, so the picture keeps a thread from the last look. A jump in the song changes everything, and no
        // part outstays MaxKept changes.
        bool shape = jump || _shapeKept >= MaxKept || Chance(0.6);
        bool motion = jump || _motionKept >= MaxKept || !shape || Chance(0.5);
        bool flow = jump || _flowKept >= MaxKept || Chance(0.5);
        bool palette = jump || _paletteKept >= MaxKept || Chance(0.4);
        _shapeKept = shape ? 0 : _shapeKept + 1;
        _motionKept = motion ? 0 : _motionKept + 1;
        _flowKept = flow ? 0 : _flowKept + 1;
        _paletteKept = palette ? 0 : _paletteKept + 1;

        (int f, _shape, _motion) = Pick(flow, shape, motion, music.Energy);
        if (flow)
        {
            (_fromFlow, _flowIndex, _flowBlend) = (_flow, f, 0f);
            _flowUsed[f] = Changes;
        }
        _shapeUsed[_shape] = _motionUsed[_motion] = Changes;
        (Previous, Current, _shapeBlend) = (Current, NewShape(), 0f);
        if (palette)
            NextPalette();
    }

    /// <summary>
    /// The best of a few random looks that change the asked parts: near the music's energy in busyness, not
    /// recently seen, and with no more than one wild part, so there is always something calm to hold the eye. The
    /// aim wanders a little around the energy, so a loud song still gets a calm look now and then.
    /// </summary>
    private (int Flow, int Shape, int Motion) Pick(bool flow, bool shape, bool motion, float energy)
    {
        float target = 0.5f + 4f * energy + ((float)_random.NextDouble() - 0.5f) * 1.5f; // a look is 0..6
        var best = (_flowIndex, _shape, _motion);
        float bestScore = float.MaxValue;
        for (int c = 0; c < Candidates; c++)
        {
            int f = flow ? Other(_flowIndex, ClassicPresets.Flows.Length) : _flowIndex;
            int s = shape ? Other(_shape, ClassicPresets.Shapes.Length) : _shape;
            int m = motion ? Other(_motion, ClassicPresets.Motions.Length) : _motion;
            var newShape = ClassicPresets.Shapes[s];
            var newMotion = ClassicPresets.Motions[m];
            int ef = ClassicPresets.Flows[f].Energy, es = newShape.Energy, em = newMotion.Energy;
            int wild = (ef == 2 ? 1 : 0) + (es == 2 ? 1 : 0) + (em == 2 ? 1 : 0);
            float score = MathF.Abs(ef + es + em - target) + (wild > 1 ? 2f : 0f) +
                (Fits(newShape, newMotion) ? 0f : 10f) + (float)_random.NextDouble() * 0.75f;
            if (flow)
                score += Recent(_flowUsed, f);
            if (shape)
                score += Recent(_shapeUsed, s) + (newShape.Kind == ClassicPresets.Shapes[_shape].Kind ? 1.5f : 0f);
            if (motion)
                score += Recent(_motionUsed, m) + (newMotion.Dance == ClassicPresets.Motions[_motion].Dance ? 1.5f : 0f);
            if (score < bestScore)
                (best, bestScore) = ((f, s, m), score);
        }
        return best;
    }

    private void NextPalette()
    {
        _palette.CopyTo(_fromPalette, 0);
        if (_albumColors != null && _paletteIndex != AlbumPalette && Chance(AlbumPaletteChance))
        {
            _paletteIndex = AlbumPalette;
            ClassicPresets.BuildAlbumPalette(_albumColors, _toPalette);
        }
        else
        {
            _paletteIndex = Other(_paletteIndex, ClassicPresets.PaletteCount);
            ClassicPresets.BuildPalette(_paletteIndex, _toPalette);
        }
        _paletteBlend = 0f;
    }

    private MovingShape NewShape() =>
        new(ClassicPresets.Shapes[_shape], ClassicPresets.Motions[_motion], new Random(_random.Next()));

    // Copies turned or mirrored around the middle all land on one spot unless the dance carries the shape away from
    // it, and a lone ring looks the same however it turns, so it needs a dance that moves it or a kick that swells it.
    private static bool Fits(in Shape shape, in Motion motion)
    {
        bool travels = motion.Dance is Dance.Step or Dance.Sweep or Dance.Orbit;
        if (shape.Arrangement is Arrangement.Rotate or Arrangement.Mirror)
            return travels;
        return shape.Kind != ShapeKind.Ring || travels || motion.Dance == Dance.Bounce || motion.Accent == Accent.Pulse;
    }

    // Shapes copied around the middle of the picture have no single spot for the flow to follow.
    private static Vector2 Center(MovingShape shape) =>
        shape.Shape.Arrangement is Arrangement.Spokes or Arrangement.Parallel ? shape.Pose.Anchor : Vector2.Zero;

    private float Recent(int[] used, int index) => Changes - used[index] <= RecentChanges ? 2f : 0f;

    // Any index but the current one (the album palette counts as none of them).
    private int Other(int current, int count)
    {
        int next = _random.Next(current >= 0 ? count - 1 : count);
        return current >= 0 && next >= current ? next + 1 : next;
    }

    private bool Chance(double odds) => _random.NextDouble() < odds;

    private float NextPhrase() =>
        MinPhraseSeconds + (float)_random.NextDouble() * (MaxPhraseSeconds - MinPhraseSeconds);

    private static int[] Unused(int count)
    {
        var used = new int[count];
        Array.Fill(used, int.MinValue / 2);
        return used;
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);
}
