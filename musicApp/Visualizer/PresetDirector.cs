using System;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// Picks the look: a flow, a shape and a palette from <see cref="ClassicPresets"/>, held for a while, then blended
/// into a new mix. Flow and palette fade across; the old shape fades out while the new one fades in. No WPF: the
/// test project links it.
/// </summary>
public sealed class PresetDirector
{
    public const float MinHoldSeconds = 10f;
    public const float MaxHoldSeconds = 20f;
    public const float BlendSeconds = 2f;

    private const float AlbumPaletteChance = 0.35f;
    private const float QuietSpin = 0.3f; // shapes still turn slowly in quiet passages
    private const int AlbumPalette = -1;

    private readonly Random _random;
    private readonly Vector4[] _fromPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _toPalette = new Vector4[ClassicPresets.PaletteSize];
    private readonly Vector4[] _palette = new Vector4[ClassicPresets.PaletteSize];
    private Vector3[]? _albumColors;
    private Flow _fromFlow;
    private int _flow, _shape, _paletteIndex;
    private float _held, _hold, _blend = 1f, _paletteBlend = 1f;

    public PresetDirector(Random random)
    {
        _random = random;
        _flow = random.Next(ClassicPresets.Flows.Length);
        _shape = random.Next(ClassicPresets.Shapes.Length);
        _paletteIndex = random.Next(ClassicPresets.PaletteCount);
        ClassicPresets.BuildPalette(_paletteIndex, _toPalette);
        _toPalette.CopyTo(_palette, 0);
        _fromFlow = ClassicPresets.Flows[_flow];
        Shape = PreviousShape = ClassicPresets.Shapes[_shape];
        Flow = _fromFlow;
        _hold = NextHold();
    }

    public Flow Flow { get; private set; }
    public Shape Shape { get; private set; }
    public float ShapeAngle { get; private set; }
    public Shape PreviousShape { get; private set; }
    public float PreviousShapeAngle { get; private set; }

    /// <summary>0 right after a change (only the previous shape shows) to 1 (only the new one).</summary>
    public float Blend => _blend;

    public ReadOnlySpan<Vector4> Palette => _palette;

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

    /// <param name="loudness">0..1; louder turns the shapes faster.</param>
    public void Update(float dt, float loudness)
    {
        dt = Math.Max(0f, dt);
        _held += dt;
        if (_held >= _hold)
            Switch();

        float spin = QuietSpin + (1f - QuietSpin) * Math.Clamp(loudness, 0f, 1f);
        ShapeAngle = Wrap(ShapeAngle + Shape.Spin * spin * dt);
        PreviousShapeAngle = Wrap(PreviousShapeAngle + PreviousShape.Spin * spin * dt);

        if (_blend < 1f)
        {
            _blend = Math.Min(1f, _blend + dt / BlendSeconds);
            Flow = Flow.Lerp(_fromFlow, ClassicPresets.Flows[_flow], Smooth(_blend));
        }
        if (_paletteBlend < 1f)
        {
            _paletteBlend = Math.Min(1f, _paletteBlend + dt / BlendSeconds);
            float t = Smooth(_paletteBlend);
            for (int i = 0; i < _palette.Length; i++)
                _palette[i] = Vector4.Lerp(_fromPalette[i], _toPalette[i], t);
        }
    }

    private void Switch()
    {
        (_held, _hold) = (0f, NextHold());
        _fromFlow = Flow;
        _palette.CopyTo(_fromPalette, 0);
        PreviousShape = Shape;
        PreviousShapeAngle = ShapeAngle;

        _flow = Other(_flow, ClassicPresets.Flows.Length);
        _shape = Other(_shape, ClassicPresets.Shapes.Length);
        Shape = ClassicPresets.Shapes[_shape];
        ShapeAngle = (float)(_random.NextDouble() * MathF.Tau);

        if (_albumColors != null && _paletteIndex != AlbumPalette && _random.NextDouble() < AlbumPaletteChance)
        {
            _paletteIndex = AlbumPalette;
            ClassicPresets.BuildAlbumPalette(_albumColors, _toPalette);
        }
        else
        {
            _paletteIndex = Other(_paletteIndex, ClassicPresets.PaletteCount);
            ClassicPresets.BuildPalette(_paletteIndex, _toPalette);
        }
        (_blend, _paletteBlend) = (0f, 0f);
    }

    // Any index but the current one (the album palette counts as none of them).
    private int Other(int current, int count)
    {
        int next = _random.Next(current >= 0 ? count - 1 : count);
        return current >= 0 && next >= current ? next + 1 : next;
    }

    private float NextHold() => MinHoldSeconds + (float)_random.NextDouble() * (MaxHoldSeconds - MinHoldSeconds);

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static float Wrap(float angle) => angle % MathF.Tau;
}
