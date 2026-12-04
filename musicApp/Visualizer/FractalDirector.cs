using System;
using System.Numerics;
using System.Threading.Tasks;

namespace musicApp.Visualizer;

/// <summary>
/// Runs the fractal visualizer's show: holds a flame for a while, then morphs it into the next one (sooner on a big
/// hit), and moves it with the music every frame. Bass breathes the transforms and kicks the camera, each transform
/// turns with its own band, the treble rolls the palette, and the waveform and spectrum bend space through the audio
/// variations. Produces the transforms in the form Fractal.hlsl reads. No WPF: the test project links it.
/// </summary>
public sealed class FractalDirector
{
    public const float MinHoldSeconds = 14f;
    public const float MaxHoldSeconds = 26f;
    public const float EarlyHoldSeconds = 8f; // a big hit after this long brings the next flame early
    public const float MorphSeconds = 4f;
    public const float PaletteBlendSeconds = 2f;

    private const int BassBands = 6; // below ~100 Hz
    private const int TrebleFrom = 18; // above ~2 kHz
    private const float AlbumPaletteChance = 0.35f;
    private const float KickRelease = 0.25f;
    private const float BigHit = 3f; // flux this many times its average
    private const int AlbumPalette = -1;
    private const float FrameEvery = 0.25f; // the camera re-measures the moving flame this often
    private const int FrameSteps = 2500;
    private const float FrameEase = 0.8f; // and glides to the new framing over about this long

    private readonly Random _random;
    private readonly Random _cameraRandom; // own stream: how often the camera looks must not change the show's picks
    private readonly Func<Random, FlameGenome> _create;
    private readonly OnsetDetector _onsets = new();
    private readonly FlameXformGpu[] _gpu = new FlameXformGpu[FlameGenome.MaxXforms + 1];
    private readonly float[] _spin = new float[FlameGenome.MaxXforms];
    private readonly float[] _sway = new float[FlameGenome.MaxXforms];
    private readonly Vector4[] _fromPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _toPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _palette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _ramp = new Vector4[ClassicPresets.PaletteSize];
    private FlameGenome _from;
    private FlameGenome _to;
    private Task<FlameGenome> _next;
    private Vector3[]? _albumColors;
    private int _paletteIndex;
    private float _held, _hold, _morph = 1f, _paletteBlend = 1f, _sinceFramed;
    private Vector2 _frameCenter, _frameExtent;

    /// <param name="create">Makes a new flame; runs off the render thread. Defaults to <see cref="FlameGenome.Create"/>.</param>
    public FractalDirector(Random random, Func<Random, FlameGenome>? create = null)
    {
        _random = random;
        _cameraRandom = new Random(random.Next());
        _create = create ?? FlameGenome.Create;
        _from = _to = _create(random);
        (Center, Extent) = (_frameCenter, _frameExtent) = (_to.Center, _to.Extent);
        _next = Prepare();
        _hold = NextHold();
        _paletteIndex = random.Next(ClassicPresets.PaletteCount);
        BuildPalette(_paletteIndex, _toPalette);
        _toPalette.CopyTo(_palette, 0);
    }

    /// <summary>Transforms then the final transform at index <see cref="XformCount"/>.</summary>
    public ReadOnlySpan<FlameXformGpu> Xforms => _gpu.AsSpan(0, XformCount + 1);
    public int XformCount { get; private set; }
    public bool HasFinal { get; private set; }
    public ReadOnlySpan<Vector4> Palette => _palette;

    /// <summary>0 while a new flame is only starting to show, 1 once the morph is done.</summary>
    public float Morph => _morph;
    public int FlameChanges { get; private set; }

    public Vector2 Center { get; private set; }
    public Vector2 Extent { get; private set; }
    public float Coverage { get; private set; }
    public float CameraAngle { get; private set; }
    public float CameraPunch { get; private set; } // 1 at rest, a little more on a kick
    public float Brightness { get; private set; }
    public float Gamma { get; private set; }
    public float Vibrancy { get; private set; }
    public float Highlight { get; private set; }
    public float FlowZoom { get; private set; }
    public float FlowTurn { get; private set; }
    public float TrailSeconds { get; private set; }
    public float ColorShift { get; private set; }
    public float Kick { get; private set; }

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
    public void Update(float dt, ReadOnlySpan<float> levels, float loudness, float flux)
    {
        dt = Math.Max(0f, dt);
        float bass = Average(levels, 0, BassBands);
        float mid = Average(levels, BassBands, TrebleFrom);
        float treble = Average(levels, TrebleFrom, levels.Length);
        loudness = Math.Clamp(loudness, 0f, 1f);

        float hit = _onsets.Update(flux, dt);
        Kick = Math.Max(Kick * MathF.Exp(-dt / KickRelease), Math.Clamp(hit / BigHit, 0f, 1f));

        _held += dt;
        if (_held >= _hold || (hit >= BigHit && _held >= EarlyHoldSeconds && _morph >= 1f))
            Switch();
        if (_morph < 1f)
            _morph = Math.Min(1f, _morph + dt / MorphSeconds);
        if (_paletteBlend < 1f)
        {
            _paletteBlend = Math.Min(1f, _paletteBlend + dt / PaletteBlendSeconds);
            float t = Smooth(_paletteBlend);
            for (int i = 0; i < _palette.Length; i++)
                _palette[i] = Vector4.Lerp(_fromPalette[i], _toPalette[i], t);
        }

        float m = Smooth(_morph);
        Span<float> band = stackalloc float[] { bass, mid, treble };
        int count = Math.Max(_from.Xforms.Length, _to.Xforms.Length);
        float total = 0f;
        for (int k = 0; k < count; k++)
        {
            var a = k < _from.Xforms.Length ? _from.Xforms[k] : null;
            var b = k < _to.Xforms.Length ? _to.Xforms[k] : null;
            var x = Blend(a, b, m);
            float weight = (a?.Weight ?? 0f) * (1f - m) + (b?.Weight ?? 0f) * m;

            // Music on top of the shape: each transform turns with its band, breathes on kicks and sways with the mids.
            float spin = Lerp(a?.Spin ?? b!.Spin, b?.Spin ?? a!.Spin, m);
            float breath = Lerp(a?.Breath ?? b!.Breath, b?.Breath ?? a!.Breath, m);
            var pre = Lerp(a?.Pre ?? b!.Pre, b?.Pre ?? a!.Pre, m);
            if (spin != 0f || breath != 0f)
            {
                _spin[k] = Wrap(_spin[k] + dt * spin * (0.25f + 1.5f * band[k % 3]));
                _sway[k] = Wrap(_sway[k] + dt * (0.5f + 0.13f * k));
                var offset = pre.Translation + 0.05f * mid * new Vector2(MathF.Cos(_sway[k]), MathF.Sin(_sway[k]));
                pre.Translation = Vector2.Zero;
                pre = pre * Matrix3x2.CreateRotation(_spin[k]) * Matrix3x2.CreateScale(1f + breath * (Kick + 0.4f * bass));
                pre.Translation = offset;
            }
            x.Pre = FlameXformGpu.Linear(pre);
            x.PreOffset.X = pre.M31;
            x.PreOffset.Y = pre.M32;
            total += weight;
            x.PostOffset.W = total; // made a share below
            _gpu[k] = x;
        }
        for (int k = 0; k < count; k++)
            _gpu[k].PostOffset.W = total > 0f ? _gpu[k].PostOffset.W / total : (k + 1f) / count;
        _gpu[count - 1].PostOffset.W = 1f;
        XformCount = count;
        HasFinal = _from.Final != null || _to.Final != null;
        var final = Blend(_from.Final ?? Identity, _to.Final ?? Identity, m);
        final.PostOffset.Z = 1f;
        _gpu[count] = final;

        FollowFlame(dt);
        Coverage = Lerp(_from.Coverage, _to.Coverage, m);
        Gamma = Lerp(_from.Gamma, _to.Gamma, m);
        Vibrancy = Lerp(_from.Vibrancy, _to.Vibrancy, m);
        Highlight = Lerp(_from.Highlight, _to.Highlight, m);
        TrailSeconds = Lerp(_from.TrailSeconds, _to.TrailSeconds, m);
        FlowTurn = Lerp(_from.FlowTurn, _to.FlowTurn, m);
        FlowZoom = Lerp(_from.FlowZoom, _to.FlowZoom, m) * (0.5f + 1.3f * bass) + 0.25f * Kick;
        CameraAngle = Wrap(CameraAngle + dt * Lerp(_from.CameraSpin, _to.CameraSpin, m) * (0.3f + loudness));
        CameraPunch = 1f + 0.06f * Kick;
        Brightness = (0.65f + 0.7f * loudness) * (1f + 0.4f * Kick);
        ColorShift = (ColorShift + dt * (0.01f + 0.15f * treble)) % 1f;
    }

    // The music keeps turning and breathing the transforms, which moves the flame; a short chaos game on what is
    // actually being drawn tells the camera where it went.
    private void FollowFlame(float dt)
    {
        _sinceFramed += dt;
        if (_sinceFramed >= FrameEvery)
        {
            _sinceFramed = 0f;
            int count = XformCount;
            var measured = FlameGenome.Sample(p => FlameMath.Apply(_gpu[PickXform(count)], p, _cameraRandom),
                HasFinal ? p => FlameMath.Apply(_gpu[count], p, _cameraRandom) : null, _cameraRandom, FrameSteps);
            if (measured is { } r)
                (_frameCenter, _frameExtent) = (r.Center, r.Extent);
        }
        float t = 1f - MathF.Exp(-dt / FrameEase);
        Center = Vector2.Lerp(Center, _frameCenter, t);
        Extent = new Vector2(Geometric(Extent.X, _frameExtent.X, t), Geometric(Extent.Y, _frameExtent.Y, t));
    }

    private int PickXform(int count)
    {
        float u = (float)_cameraRandom.NextDouble();
        for (int k = 0; k < count - 1; k++)
            if (u < _gpu[k].PostOffset.W)
                return k;
        return count - 1;
    }

    private static readonly FlameXform Identity = new(Matrix3x2.Identity, Matrix3x2.Identity,
        [new FlameVar(FlameVariation.Linear, 1f)], 1f, 0f, 0f);

    // One transform part way from a to b. A side that is missing lends the other side's shape, so a transform
    // that comes or goes only fades by weight instead of collapsing.
    private static FlameXformGpu Blend(FlameXform? a, FlameXform? b, float t)
    {
        var from = a ?? b!;
        var to = b ?? a!;
        var post = Lerp(from.Post, to.Post, t);
        var x = new FlameXformGpu
        {
            PreOffset = new Vector4(0f, 0f, Lerp(from.Color, to.Color, t), Lerp(from.ColorSpeed, to.ColorSpeed, t)),
            Post = FlameXformGpu.Linear(post),
            PostOffset = new Vector4(post.M31, post.M32, Lerp(from.Opacity, to.Opacity, t), 0f)
        };
        var pre = Lerp(from.Pre, to.Pre, t);
        x.Pre = FlameXformGpu.Linear(pre);
        (x.PreOffset.X, x.PreOffset.Y) = (pre.M31, pre.M32);

        int slot = 0;
        if (a != null && b != null && !ReferenceEquals(a, b))
        {
            slot = AddVars(ref x, slot, a.Vars, 1f - t);
            AddVars(ref x, slot, b.Vars, t);
        }
        else
            AddVars(ref x, slot, from.Vars, 1f);
        return x;
    }

    private static int AddVars(ref FlameXformGpu x, int slot, FlameVar[] vars, float scale)
    {
        foreach (var v in vars)
        {
            if (slot == FlameXformGpu.Slots)
                break;
            x.Kinds[slot] = (int)v.Kind;
            x.Weights[slot] = v.Weight * scale;
            x.Params[slot] = v.Param;
            slot++;
        }
        return slot;
    }

    private void Switch()
    {
        _from = _to; // holds outlast the morph, so the last one has finished
        _to = _next.Result;
        _next = Prepare();
        (_held, _hold, _morph) = (0f, NextHold(), 0f);
        FlameChanges++;

        _palette.CopyTo(_fromPalette, 0);
        _paletteIndex = _albumColors != null && _paletteIndex != AlbumPalette && _random.NextDouble() < AlbumPaletteChance
            ? AlbumPalette
            : Other(_paletteIndex, ClassicPresets.PaletteCount);
        BuildPalette(_paletteIndex, _toPalette);
        _paletteBlend = 0f;
    }

    private Task<FlameGenome> Prepare()
    {
        int seed = _random.Next();
        return Task.Run(() => _create(new Random(seed)));
    }

    // Flames color by position along the palette, so the built-in ramps' dark ends are skipped and the ramp is
    // mirrored into a loop the palette can roll around without a seam.
    private void BuildPalette(int index, Vector4[] target)
    {
        if (index == AlbumPalette && _albumColors != null)
            ClassicPresets.BuildAlbumPalette(_albumColors, _ramp);
        else
            ClassicPresets.BuildPalette(Math.Max(0, index), _ramp);
        ClassicPresets.MirrorLoop(_ramp, target, 0.4f);
    }

    private int Other(int current, int count)
    {
        int next = _random.Next(current >= 0 ? count - 1 : count);
        return current >= 0 && next >= current ? next + 1 : next;
    }

    private float NextHold() => MinHoldSeconds + (float)_random.NextDouble() * (MaxHoldSeconds - MinHoldSeconds);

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

    private static Matrix3x2 Lerp(Matrix3x2 a, Matrix3x2 b, float t) => Matrix3x2.Lerp(a, b, t);

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static float Geometric(float a, float b, float t) => MathF.Exp(Lerp(MathF.Log(a), MathF.Log(b), t));

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static float Wrap(float angle) => angle % MathF.Tau;
}

/// <summary>
/// Spots hits: flux well above its own recent average, so quiet and loud passages both trigger. Returns how many
/// times its average the flux was on a hit, 0 otherwise.
/// </summary>
public sealed class OnsetDetector
{
    private const float AverageSeconds = 1f;
    private const float Threshold = 1.8f;
    private const float Floor = 0.004f; // flux this small is noise even after silence
    private const float CooldownSeconds = 0.12f;

    private float _average;
    private float _cooldown;

    public float Update(float flux, float dt)
    {
        dt = Math.Max(0f, dt);
        _cooldown = Math.Max(0f, _cooldown - dt);
        float ratio = flux / Math.Max(_average, 1e-4f);
        bool hit = _cooldown <= 0f && flux > Threshold * _average + Floor;
        _average += (flux - _average) * (1f - MathF.Exp(-dt / AverageSeconds));
        if (!hit)
            return 0f;
        _cooldown = CooldownSeconds;
        return Math.Max(Threshold, ratio);
    }
}
