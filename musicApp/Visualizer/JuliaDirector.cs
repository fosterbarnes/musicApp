using System;
using System.Numerics;
using System.Threading.Tasks;

namespace musicApp.Visualizer;

/// <summary>
/// Runs the Julia zoom's show, three stages on a loop: Surface (the whole set on screen while c glides to the next
/// target), Dive (the camera zooms into the target's repelling cycle, for as long as it likes) and Rise (back out to
/// the whole set). The dive never runs out of precision: near the cycle the set repeats itself each time the camera
/// zooms by the cycle's multiplier, so once the scale is that much smaller it is grown back by the multiplier and
/// the picture is exactly the same; the palette moves on by the cycle's period so the colors do not jump either.
/// Music: loudness and bass drive the zoom, hits surge it and send shock rings in toward the set, the mids turn the
/// camera, the treble rolls the palette, and bass bends c (a set near the Mandelbrot edge shatters into dust on hits
/// while it is whole on screen; deep in the dive only as much as keeps the view steady). No WPF: the test project
/// links it.
/// </summary>
public sealed class JuliaDirector
{
    public enum Stage
    {
        Surface,
        Dive,
        Rise
    }

    public const float FirstSurfaceSeconds = 3f;
    public const float SurfaceSeconds = 5f;
    public const float MinDiveSeconds = 24f;
    public const float MaxDiveSeconds = 40f;
    public const float EarlyRiseSeconds = 20f; // a big hit after this long in the dive heads back up early
    // The scale stays above this share of the whole-set view while diving. The repeat is exact only in the limit;
    // its error shrinks with the scale, and at 1e-6 the seam moves a point by about 1/500 of an escape step.
    public const double WrapDepth = 1e-6;
    public const int MaxFronts = 4;

    private const int BassBands = 6; // below ~100 Hz
    private const int TrebleFrom = 18; // above ~2 kHz
    private const float KickRelease = 0.25f;
    private const float BigHit = 3f; // flux this many times its average
    private const float AlbumPaletteChance = 0.35f;
    private const int AlbumPalette = -1;
    private const float PaletteBlendSeconds = 2f;
    private const float PaletteFrom = 0.15f; // keep a little of the ramps' dark end: dark bands give depth
    private const double LoopExpansion = 1.2; // e-folds of zoom per palette loop while diving
    private const float DiveRampSeconds = 2.5f;
    private const float RiseRampSeconds = 1.5f;
    private const float RiseSpeed = 2.6f; // e-folds per second
    private const double SurfaceWobble = 0.025; // how far bass bends c while the whole set shows
    // Radians the deep view may turn (and e-folds it may scale) when bass bends c. Kept small: the trails cannot
    // follow that change, so more smears the picture.
    private const double MaxWobbleTurn = 0.03;
    private const double CenteredBefore = 3; // e-folds before the wrap depth by which the cycle is mid-screen
    private const float FrontSpeed = 2.5f; // e-folds per second shock rings travel in
    private const float FrontSeconds = 2f;
    private const float WideStepsPerExpansion = 2f; // escape steps per e-fold out on the whole set, roughly
    private const int EdgeIterations = 2000;

    private readonly Random _random;
    private readonly Func<Random, JuliaTarget> _create;
    private readonly OnsetDetector _onsets = new();
    private readonly Vector2[] _reference = new Vector2[JuliaMath.MaxPeriod];
    private readonly float[] _fronts = new float[MaxFronts];
    private readonly float[] _frontAges = new float[MaxFronts];
    private readonly float[] _frontStrengths = new float[MaxFronts];
    private readonly Vector4[] _fromPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _toPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _palette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _ramp = new Vector4[ClassicPresets.PaletteSize];
    private JuliaTarget _from;
    private JuliaTarget _to;
    private Task<JuliaTarget> _next;
    private Vector3[]? _albumColors;
    private int _paletteIndex;
    private float _paletteBlend = 1f;
    private float _stageTime, _stageSeconds;
    private Complex _scale, _shownC;
    private JuliaCycle _cycle;
    private readonly double _spin;
    private double _wobblePhase, _roll, _wrapPhase, _density;
    private float _edge;
    private int _frontCount;
    private Complex _prevScale, _prevCenter, _prevAnchor;
    private bool _prevAnchored, _hasPrev;

    /// <param name="create">Makes a new target; runs off the render thread. Defaults to <see cref="JuliaTarget.Create"/>.</param>
    public JuliaDirector(Random random, Func<Random, JuliaTarget>? create = null)
    {
        _random = random;
        _create = create ?? JuliaTarget.Create;
        _from = _to = _create(random);
        _next = Prepare();
        _cycle = _to.Cycle;
        _shownC = _to.C;
        _scale = Complex.FromPolarCoordinates(1, Math.Tau * random.NextDouble());
        _spin = random.Next(2) == 0 ? -1 : 1;
        _density = Density(_to);
        (CurrentStage, _stageSeconds) = (Stage.Surface, FirstSurfaceSeconds);
        _paletteIndex = random.Next(ClassicPresets.PaletteCount);
        BuildPalette(_paletteIndex, _toPalette);
        _toPalette.CopyTo(_palette, 0);
    }

    public Stage CurrentStage { get; private set; }
    public int Dives { get; private set; }
    public int Wraps { get; private set; }

    /// <summary>The c of f(z) = z^2 + c being drawn.</summary>
    public Vector2 C { get; private set; }

    /// <summary>0 = no cycle: every point is followed plainly from <see cref="Reference"/>[0].</summary>
    public int Period { get; private set; }

    /// <summary>The cycle's points while diving or rising, else just the view's anchor.</summary>
    public ReadOnlySpan<Vector2> Reference => _reference.AsSpan(0, Math.Max(1, Period));

    /// <summary>View center minus <see cref="Reference"/>[0].</summary>
    public Vector2 Offset { get; private set; }

    /// <summary>Screen units (half the height = 1) to set units, as a complex number: zoom and turn.</summary>
    public Vector2 Scale { get; private set; }

    /// <summary>Where this frame's screen point u was last frame: ratio * u + shift (complex).</summary>
    public Vector2 ReprojectRatio { get; private set; } = Vector2.UnitX;
    public Vector2 ReprojectShift { get; private set; }

    /// <summary>Palette loops per escape step, and where the loop starts.</summary>
    public float PaletteDensity { get; private set; }
    public float PaletteShift { get; private set; }
    public ReadOnlySpan<Vector4> Palette => _palette;

    /// <summary>The smallest escape count on the screen's edge: where shock rings start.</summary>
    public float EdgeCount => _edge;
    public Vector4 Fronts { get; private set; }
    public Vector4 FrontStrengths { get; private set; }

    /// <summary>How far the whole set reaches from 0, eased between targets.</summary>
    public float SetRadius { get; private set; }
    public float Kick { get; private set; }
    public float Loudness { get; private set; }
    public float Bass { get; private set; }

    /// <summary>Joins the cover's colors to the palette pool, or takes them out (null).</summary>
    public void SetAlbumColors(Vector3[]? colors)
    {
        _albumColors = colors is { Length: > 0 } ? colors : null;
        if (_paletteIndex != AlbumPalette)
            return;
        _palette.CopyTo(_fromPalette, 0);
        BuildPalette(_albumColors == null ? _paletteIndex = _random.Next(ClassicPresets.PaletteCount) : AlbumPalette,
            _toPalette);
        _paletteBlend = 0f;
    }

    /// <param name="levels">Band levels 0..1, bass first.</param>
    /// <param name="loudness">0..1.</param>
    /// <param name="flux">The analyzer's onset signal.</param>
    /// <param name="aspect">Screen width over height.</param>
    public void Update(float dt, ReadOnlySpan<float> levels, float loudness, float flux, float aspect)
    {
        dt = Math.Max(0f, dt);
        float bass = Average(levels, 0, BassBands);
        float mid = Average(levels, BassBands, TrebleFrom);
        float treble = Average(levels, TrebleFrom, levels.Length);
        Loudness = loudness = Math.Clamp(loudness, 0f, 1f);
        Bass = bass;

        float hit = _onsets.Update(flux, dt);
        Kick = Math.Max(Kick * MathF.Exp(-dt / KickRelease), Math.Clamp(hit / BigHit, 0f, 1f));
        if (hit > 0f)
            AddFront(Math.Clamp(hit / BigHit, 0.35f, 1f));
        _wobblePhase = (_wobblePhase + dt * (0.6 + 0.8 * mid)) % Math.Tau;
        _roll = (_roll + dt * (0.01 + 0.1 * treble)) % 1.0;
        var turn = Complex.FromPolarCoordinates(1, _spin * (0.03 + 0.25 * mid + 0.3 * Kick) * dt);
        BlendPalette(dt);

        _stageTime += dt;
        switch (CurrentStage)
        {
            case Stage.Surface:
                UpdateSurface(aspect, bass, turn);
                break;
            case Stage.Dive:
                UpdateDive(aspect, bass, loudness, hit, dt, turn);
                break;
            default:
                UpdateRise(aspect, bass, dt, turn);
                break;
        }

        SetRadius = (float)(CurrentStage == Stage.Surface
            ? Lerp(_from.Radius, _to.Radius, Smooth(Math.Min(1f, _stageTime / _stageSeconds)))
            : _to.Radius);
        PaletteDensity = (float)_density;
        PaletteShift = (float)((_roll + _wrapPhase) % 1.0);
        MeasureEdge(aspect);
        MoveFronts(dt);
    }

    // The whole set on screen; c, the framing and the palette spacing glide from the last target to the next.
    private void UpdateSurface(float aspect, float bass, Complex turn)
    {
        double t = Smooth(Math.Min(1f, _stageTime / _stageSeconds));
        var center = Lerp(_from.Center, _to.Center, t);
        double height = Geometric(_from.WideHalfHeight(aspect), _to.WideHalfHeight(aspect), t);
        _scale = Complex.FromPolarCoordinates(height, (_scale * turn).Phase);
        _shownC = Lerp(_from.C, _to.C, t) + Wobble(SurfaceWobble, bass);
        _density = Lerp(Density(_from), Density(_to), t);
        SetView(false, center, Complex.Zero);

        if (_stageTime < _stageSeconds)
            return;
        (_cycle, _shownC) = (_to.Cycle, _to.C);
        TrackCycle(_to.C + Wobble(SurfaceWobble, bass));
        (CurrentStage, _stageTime, _stageSeconds) =
            (Stage.Dive, 0f, MinDiveSeconds + (float)_random.NextDouble() * (MaxDiveSeconds - MinDiveSeconds));
    }

    private void UpdateDive(float aspect, float bass, float loudness, float hit, float dt, Complex turn)
    {
        float ramp = Smooth(Math.Min(1f, _stageTime / DiveRampSeconds));
        double speed = ramp * (0.3 + 0.5 * loudness + 0.5 * bass) + Kick;
        _scale *= Math.Exp(-speed * dt) * turn;
        double wide = _to.WideHalfHeight(aspect);
        TrackCycle(_to.C + Wobble(DeepWobble(wide), bass));

        // One repeat deeper looks exactly like here: grow back by the multiplier instead of zooming on.
        while (_scale.Magnitude < WrapDepth * wide)
        {
            _scale *= _cycle.Multiplier;
            _prevScale *= _cycle.Multiplier; // last frame, seen the same way, for the trails
            _wrapPhase = (_wrapPhase + _cycle.Period * _density) % 1.0;
            for (int i = 0; i < _frontCount; i++)
                _fronts[i] -= _cycle.Period;
            Wraps++;
        }
        SetView(true, _cycle.Points[0], DiveOffset(wide));

        if (_stageTime >= _stageSeconds || (hit >= BigHit && _stageTime >= EarlyRiseSeconds))
            (CurrentStage, _stageTime) = (Stage.Rise, 0f);
    }

    private void UpdateRise(float aspect, float bass, float dt, Complex turn)
    {
        float ramp = Smooth(Math.Min(1f, _stageTime / RiseRampSeconds));
        _scale *= Math.Exp(RiseSpeed * (0.25f + 0.75f * ramp) * dt) * turn;
        double wide = _to.WideHalfHeight(aspect);
        TrackCycle(_to.C + Wobble(DeepWobble(wide), bass));
        if (_scale.Magnitude < wide)
        {
            SetView(true, _cycle.Points[0], DiveOffset(wide));
            return;
        }

        // Back on the whole set, which is exactly where the next surface starts from.
        _scale = Complex.FromPolarCoordinates(wide, _scale.Phase);
        SetView(false, _to.Center, Complex.Zero);
        (_from, _to) = (_to, _next.Result);
        _next = Prepare();
        (CurrentStage, _stageTime, _stageSeconds) = (Stage.Surface, 0f, SurfaceSeconds);
        Dives++;
        NextPalette();
    }

    // How far the view center sits from the cycle: the whole set's center at the top, easing onto the cycle well
    // before the first wrap (shrinking faster than the scale, so the cycle glides to mid-screen).
    private Complex DiveOffset(double wide)
    {
        double depth = Math.Max(0, Math.Log(wide / _scale.Magnitude));
        double centeredAt = Math.Log(1 / WrapDepth) - CenteredBefore;
        double fade = 1 - Smooth(Math.Clamp((depth - centeredAt + 1.5) / 1.5, 0, 1));
        return (_to.Center - _cycle.Points[0]) * Math.Exp(-1.5 * depth) * fade;
    }

    // Deep down, nudging c turns the view by about (repeats deep) x slope x nudge; keep that turn small.
    private double DeepWobble(double wide)
    {
        double repeats = Math.Max(0, Math.Log(wide / _scale.Magnitude)) / _to.Cycle.Expansion;
        return Math.Min(SurfaceWobble, MaxWobbleTurn / Math.Max(1e-9, repeats * _to.Slope));
    }

    private Complex Wobble(double amount, float bass) =>
        amount * (0.6 * bass + Kick) * Complex.FromPolarCoordinates(1, _wobblePhase);

    // Follows the cycle as c moves (Newton from where it was). A c the cycle cannot follow is skipped.
    private void TrackCycle(Complex c)
    {
        var moved = JuliaMath.FindCycle(c, _cycle.Points[0], _cycle.Period);
        if (moved == null || moved.Period != _cycle.Period || moved.Multiplier.Magnitude <= 1.01 ||
            (moved.Points[0] - _cycle.Points[0]).Magnitude > 0.05)
            return;
        (_shownC, _cycle) = (c, moved);
    }

    // Publishes the view and how to find this frame's pixels in last frame's picture. Diving, the picture is
    // pinned to the cycle, so the cycle moving with c does not smear the trails.
    private void SetView(bool anchored, Complex anchor, Complex offset)
    {
        var center = anchor + offset;
        if (_hasPrev)
        {
            var moved = anchored && _prevAnchored ? anchor - _prevAnchor : Complex.Zero;
            ReprojectRatio = JuliaMath.ToVector(_scale / _prevScale);
            ReprojectShift = JuliaMath.ToVector((center - _prevCenter - moved) / _prevScale);
        }
        (_prevScale, _prevCenter, _prevAnchor, _prevAnchored, _hasPrev) = (_scale, center, anchor, anchored, true);

        C = JuliaMath.ToVector(_shownC);
        Scale = JuliaMath.ToVector(_scale);
        Offset = JuliaMath.ToVector(offset);
        Period = anchored ? _cycle.Period : 0;
        if (anchored)
            for (int k = 0; k < _cycle.Period; k++)
                _reference[k] = JuliaMath.ToVector(_cycle.Points[k]);
        else
            _reference[0] = JuliaMath.ToVector(anchor);
    }

    // The outermost escape count on screen, from the edges and corners.
    private void MeasureEdge(float aspect)
    {
        float edge = float.PositiveInfinity;
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.PI / 4;
            var u = new Vector2(Math.Clamp(MathF.Cos(a) * 1.5f, -1f, 1f) * aspect, Math.Clamp(MathF.Sin(a) * 1.5f, -1f, 1f));
            edge = Math.Min(edge, JuliaMath.SmoothCount(C, _reference[0], Reference[..Period], Offset, Scale, u,
                EdgeIterations));
        }
        if (float.IsFinite(edge))
            _edge = edge;
    }

    private void AddFront(float strength)
    {
        if (_frontCount == MaxFronts) // drop the oldest
        {
            Array.Copy(_fronts, 1, _fronts, 0, MaxFronts - 1);
            Array.Copy(_frontAges, 1, _frontAges, 0, MaxFronts - 1);
            Array.Copy(_frontStrengths, 1, _frontStrengths, 0, MaxFronts - 1);
            _frontCount--;
        }
        (_fronts[_frontCount], _frontAges[_frontCount], _frontStrengths[_frontCount]) = (_edge + 0.5f, 0f, strength);
        _frontCount++;
    }

    // Shock rings run in through the escape bands toward the set at a steady pace in zoom terms and fade out.
    private void MoveFronts(float dt)
    {
        float steps = Period > 0 ? (float)(_cycle.Period / _cycle.Expansion) : WideStepsPerExpansion;
        int kept = 0;
        for (int i = 0; i < _frontCount; i++)
        {
            float age = _frontAges[i] + dt;
            if (age >= FrontSeconds)
                continue;
            (_fronts[kept], _frontAges[kept], _frontStrengths[kept]) = (_fronts[i] + FrontSpeed * steps * dt, age,
                _frontStrengths[i]);
            kept++;
        }
        _frontCount = kept;
        Span<float> at = stackalloc float[MaxFronts];
        Span<float> strength = stackalloc float[MaxFronts];
        for (int i = 0; i < MaxFronts; i++)
        {
            float fade = i < kept ? 1f - _frontAges[i] / FrontSeconds : 0f;
            (at[i], strength[i]) = (i < kept ? _fronts[i] : -1e6f, i < kept ? _frontStrengths[i] * fade * fade : 0f);
        }
        Fronts = new Vector4(at[0], at[1], at[2], at[3]);
        FrontStrengths = new Vector4(strength[0], strength[1], strength[2], strength[3]);
    }

    // Escape counts climb by period / expansion per e-fold of zoom; this spacing makes a palette loop span the same
    // zoom on every target.
    private static double Density(JuliaTarget target) =>
        target.Cycle.Expansion / (target.Cycle.Period * LoopExpansion);

    private void NextPalette()
    {
        _palette.CopyTo(_fromPalette, 0);
        _paletteIndex = _albumColors != null && _paletteIndex != AlbumPalette && _random.NextDouble() < AlbumPaletteChance
            ? AlbumPalette
            : Other(_paletteIndex, ClassicPresets.PaletteCount);
        BuildPalette(_paletteIndex, _toPalette);
        _paletteBlend = 0f;
    }

    private void BlendPalette(float dt)
    {
        if (_paletteBlend >= 1f)
            return;
        _paletteBlend = Math.Min(1f, _paletteBlend + dt / PaletteBlendSeconds);
        float t = Smooth(_paletteBlend);
        for (int i = 0; i < _palette.Length; i++)
            _palette[i] = Vector4.Lerp(_fromPalette[i], _toPalette[i], t);
    }

    private void BuildPalette(int index, Vector4[] target)
    {
        if (index == AlbumPalette && _albumColors != null)
            ClassicPresets.BuildAlbumPalette(_albumColors, _ramp);
        else
            ClassicPresets.BuildPalette(Math.Max(0, index), _ramp);
        ClassicPresets.MirrorLoop(_ramp, target, PaletteFrom);
    }

    private int Other(int current, int count)
    {
        int next = _random.Next(current >= 0 ? count - 1 : count);
        return current >= 0 && next >= current ? next + 1 : next;
    }

    private Task<JuliaTarget> Prepare()
    {
        int seed = _random.Next();
        return Task.Run(() => _create(new Random(seed)));
    }

    private static float Average(ReadOnlySpan<float> levels, int from, int to)
    {
        to = Math.Min(to, levels.Length);
        if (to <= from)
            return 0f;
        float sum = 0f;
        for (int i = from; i < to; i++)
            sum += levels[i];
        return Math.Clamp(sum / (to - from), 0f, 1f);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static Complex Lerp(Complex a, Complex b, double t) => a + (b - a) * t;

    private static double Geometric(double a, double b, double t) => Math.Exp(Lerp(Math.Log(a), Math.Log(b), t));

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static double Smooth(double t) => t * t * (3 - 2 * t);
}
