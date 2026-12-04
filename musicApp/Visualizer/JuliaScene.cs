using System;
using System.Numerics;
using musicApp.Playback;

namespace musicApp.Visualizer;

/// <summary>
/// The Julia zoom: an endless dive into Julia sets, run by <see cref="JuliaDirector"/> with the music and drawn by
/// <see cref="JuliaField"/>. Lives and dies with one <see cref="GpuSurface"/>.
/// </summary>
internal sealed class JuliaScene : IVisualizerScene
{
    // Per fractal quality (Low, Medium, High): the tallest the field gets (window size up to this), and how many
    // escape steps a pixel may take.
    private static readonly (float MaxFieldHeight, uint MaxIterations)[] Qualities =
    {
        (720f, 500u),
        (1080f, 800u),
        (1440f, 1200u)
    };

    private const float TrailSeconds = 0.07f; // how long last frame lingers with trails on
    private const float SmoothSeconds = 0.035f; // and off: just enough to smooth edges over frames
    private const float FrontWidth = 0.8f; // escape steps: far out, one step spans much of the screen

    private readonly GpuSurface _surface;
    private readonly JuliaField _field;
    private readonly JuliaDirector _director = new(new Random());
    private readonly WaveTrace _wave = new();
    private int _width;
    private int _height;
    private int _quality = -1;
    private uint _frame;

    public JuliaScene(GpuSurface surface, Vector3[]? albumColors)
    {
        _surface = surface;
        _field = new JuliaField(surface.Device);
        _director.SetAlbumColors(albumColors);
    }

    public void SetAlbumColors(Vector3[]? colors) => _director.SetAlbumColors(colors);

    public void Render(SpectrumAnalyzer analyzer, ReadOnlySpan<float> samples, float dt, VisualizerOptions options)
    {
        var context = _surface.Context;
        int quality = Math.Clamp(options.FractalQuality, 0, Qualities.Length - 1);
        var (maxFieldHeight, maxIterations) = Qualities[quality];
        if (_surface.Width != _width || _surface.Height != _height || quality != _quality)
        {
            (_width, _height, _quality) = (_surface.Width, _surface.Height, quality);
            float scale = Math.Min(1f, maxFieldHeight / _height);
            _field.Resize(context, Math.Max(1, (int)(_width * scale)), Math.Max(1, (int)(_height * scale)));
        }

        float aspect = (float)_field.Width / _field.Height;
        _director.Update(dt, analyzer.Levels, analyzer.Loudness, analyzer.Flux, aspect);
        _wave.Update(samples, dt, options.WaveGain);

        // A different sub-pixel spot each frame (Halton 2, 3); blended over frames this smooths the edges.
        _frame++;
        var jitter = new Vector2(Halton(_frame, 2) - 0.5f, Halton(_frame, 3) - 0.5f) * (2f / _field.Height);
        float loud = _director.Loudness;
        var parameters = new JuliaField.Params
        {
            C = _director.C,
            Scale = _director.Scale,
            Offset = _director.Offset,
            Jitter = jitter,
            ReprojectRatio = _director.ReprojectRatio,
            ReprojectShift = _director.ReprojectShift,
            Period = (uint)_director.Period,
            MaxIterations = maxIterations,
            Density = _director.PaletteDensity,
            PaletteShift = _director.PaletteShift,
            EdgeWidth = 0.9f + 1.4f * _director.Kick,
            Exposure = 1f + 0.5f * loud + 0.5f * _director.Kick,
            Halo = 0.25f + 0.5f * _director.Bass,
            History = MathF.Exp(-dt / (options.Trails ? TrailSeconds : SmoothSeconds)),
            WaveDepth = 0.12f * (0.4f + loud),
            WaveGlow = 0.35f * (0.4f + loud),
            FrontWidth = FrontWidth,
            Fronts = _director.Fronts,
            FrontStrengths = _director.FrontStrengths
        };
        parameters.SetReference(_director.Reference);
        _field.Render(context, parameters, _director.Palette, _wave.Values);
        _field.Present(context, _surface.BackBuffer, _width, _height);
    }

    public void Dispose() => _field.Dispose();

    private static float Halton(uint index, uint radix)
    {
        float result = 0f, fraction = 1f;
        for (uint i = index; i > 0; i /= radix)
        {
            fraction /= radix;
            result += fraction * (i % radix);
        }
        return result;
    }
}
