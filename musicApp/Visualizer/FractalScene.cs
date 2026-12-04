using System;
using System.Numerics;
using musicApp.Playback;

namespace musicApp.Visualizer;

/// <summary>
/// The fractal visualizer: a fractal flame played by the GPU, moved by <see cref="FractalDirector"/> with the
/// music, leaving flowing trails like the classic visualizer. Lives and dies with one <see cref="GpuSurface"/>.
/// </summary>
internal sealed class FractalScene : IVisualizerScene
{
    // Per quality (Low, Medium, High): walkers, and the tallest the count buffer gets (window size up to this).
    private static readonly (int Walkers, float MaxFieldHeight)[] Qualities =
    {
        (FlameField.MaxWalkers / 4, 720f),
        (FlameField.MaxWalkers / 2, 1080f),
        (FlameField.MaxWalkers, 1440f)
    };

    private const float Fill = 0.85f; // share of the window the flame's box fills
    private const float WaveDepth = 0.35f; // how far the waveform pushes space through the audio variations
    private const float SpectrumDepth = 0.6f;
    private const float TargetDensity = 4f; // tone map: what an average covered spot's count is scaled to
    private const float MinCovered = 0.02f;
    private const float BaseBrightness = 0.6f;
    private const float SoftRadius = 0.35f;
    private const float GammaThreshold = 0.08f;

    private readonly GpuSurface _surface;
    private readonly FlameField _field;
    private readonly FractalDirector _director = new(new Random());
    private readonly WaveTrace _wave = new();
    private int _width;
    private int _height;
    private int _quality = -1;

    public FractalScene(GpuSurface surface, Vector3[]? albumColors)
    {
        _surface = surface;
        _field = new FlameField(surface.Device, surface.Context);
        _director.SetAlbumColors(albumColors);
    }

    public void SetAlbumColors(Vector3[]? colors) => _director.SetAlbumColors(colors);

    public void Render(SpectrumAnalyzer analyzer, ReadOnlySpan<float> samples, float dt, VisualizerOptions options)
    {
        var context = _surface.Context;
        int quality = Math.Clamp(options.FractalQuality, 0, Qualities.Length - 1);
        var (walkers, maxFieldHeight) = Qualities[quality];
        if (_surface.Width != _width || _surface.Height != _height || quality != _quality)
        {
            (_width, _height, _quality) = (_surface.Width, _surface.Height, quality);
            float scale = Math.Min(1f, maxFieldHeight / _height);
            _field.Resize(context, Math.Max(1, (int)(_width * scale)), Math.Max(1, (int)(_height * scale)));
        }

        _director.Update(dt, analyzer.Levels, analyzer.Loudness, analyzer.Flux);
        _wave.Update(samples, dt, options.WaveGain);

        float aspect = (float)_field.Width / _field.Height;
        var extent = _director.Extent;
        float cameraScale = Fill * Math.Min(2f / extent.Y, 2f * aspect / extent.X) * _director.CameraPunch;
        _field.Iterate(context, walkers, _director, cameraScale, aspect, _wave.Values, analyzer.Levels,
            WaveDepth, SpectrumDepth * options.WaveGain);

        float decay = options.Trails ? MathF.Exp(-dt / Math.Max(0.05f, _director.TrailSeconds)) : 0f;
        _field.Flow(context, MathF.Exp(-_director.FlowZoom * dt), _director.FlowTurn * dt, decay);
        _field.Splat(context, walkers, _director.Palette);

        // Auto exposure. Counts pile up over about 1 / (1 - decay) frames and spread over the part of the screen the
        // flame covers (its measured fill of its box, times the box's share of the screen), so an average covered
        // spot reads the same whatever the flame, window size, frame rate or trail length.
        float frames = 1f / Math.Max(1e-3f, 1f - decay);
        float boxShare = Math.Min(1f, extent.X * cameraScale / aspect * 0.5f) * Math.Min(1f, extent.Y * cameraScale * 0.5f);
        float covered = Math.Clamp(_director.Coverage * boxShare, MinCovered, 1f);
        float density = TargetDensity * covered * _field.Width * _field.Height / (walkers * FlameField.Steps * frames);
        var palette = _director.Palette;
        var tint = palette[palette.Length / 2];
        _field.Tone(context, new FlameField.ToneParams
        {
            DensityScale = density,
            Brightness = BaseBrightness * _director.Brightness,
            Gamma = _director.Gamma,
            Vibrancy = _director.Vibrancy,
            Highlight = _director.Highlight,
            SoftRadius = SoftRadius,
            GammaThreshold = GammaThreshold,
            Background = new Vector3(tint.X, tint.Y, tint.Z) * 0.015f
        }, _surface.BackBuffer, _width, _height);
    }

    public void Dispose() => _field.Dispose();
}
