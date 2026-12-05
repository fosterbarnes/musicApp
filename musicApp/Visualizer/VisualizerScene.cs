using System;
using System.Numerics;
using musicApp.Playback;

namespace musicApp.Visualizer;

/// <summary>
/// What is drawn each frame: the old picture streams along the current flow, the live waveform is drawn into it,
/// and the whole thing is colored through the current palette. Lives and dies with one <see cref="GpuSurface"/>.
/// </summary>
internal sealed class VisualizerScene : IVisualizerScene
{
    private const int BassBands = 6; // the bands below ~100 Hz
    private const float FieldHeight = 720f; // the picture is drawn at about this height and scaled up, like a CRT
    private const float MinFieldScale = 0.5f;
    private const float QuietPush = 0.5f; // the flow keeps moving in quiet passages
    private const float BassPush = 1.3f;
    private const float QuietIntensity = 0.6f;

    private readonly GpuSurface _surface;
    private readonly TrailField _field;
    private readonly PresetDirector _director = new(new Random());
    private readonly WaveTrace _wave = new();
    private readonly Vector2[] _points = new Vector2[TrailField.MaxCopies * WaveTrace.Points];
    private readonly Vector2[] _previousPoints = new Vector2[TrailField.MaxCopies * WaveTrace.Points];
    private readonly Vector2[] _morph = new Vector2[TrailField.MaxCopies * WaveTrace.Points];
    private MusicSense? _music;
    private int _width;
    private int _height;

    public VisualizerScene(GpuSurface surface, Vector3[]? albumColors)
    {
        _surface = surface;
        _field = new TrailField(surface.Device);
        _director.SetAlbumColors(albumColors);
    }

    public void SetAlbumColors(Vector3[]? colors) => _director.SetAlbumColors(colors);

    /// <summary>Renders into the surface's back buffer; the caller presents it.</summary>
    /// <param name="samples">The analysis window, newest last.</param>
    public void Render(SpectrumAnalyzer analyzer, ReadOnlySpan<float> samples, float dt, VisualizerOptions options)
    {
        var context = _surface.Context;
        if (_surface.Width != _width || _surface.Height != _height)
        {
            (_width, _height) = (_surface.Width, _surface.Height);
            float scale = Math.Clamp(FieldHeight / _height, MinFieldScale, 1f);
            _field.Resize(context, Math.Max(1, (int)(_width * scale)), Math.Max(1, (int)(_height * scale)));
        }

        float aspect = (float)_field.Width / _field.Height;
        _music ??= new MusicSense(BandCenters(analyzer));
        _music.Update(dt, analyzer.BandDb, analyzer.LevelDb);
        _director.Update(dt, _music, aspect);
        _wave.Update(samples, dt, options.WaveGain);

        _field.Advance(context, _director.Flow, _director.FlowCenter, dt, QuietPush + BassPush * Bass(analyzer),
            options.Trails);
        float intensity = QuietIntensity + (1f - QuietIntensity) * _music.Loud;
        var shape = _director.Current;
        int copies = _wave.Build(shape.Shape, shape.Pose, aspect, _points);
        var drawn = _points;
        if (_director.Previous is { } previous)
        {
            int before = _wave.Build(previous.Shape, previous.Pose, aspect, _previousPoints);
            copies = WaveTrace.Morph(_previousPoints, before, _points, copies, _director.ShapeBlend, _morph);
            drawn = _morph;
        }
        _field.Draw(context, drawn, copies, intensity);
        _field.Colorize(context, _director.Palette, _surface.BackBuffer, _width, _height);
    }

    public void Dispose() => _field.Dispose();

    private static float[] BandCenters(SpectrumAnalyzer analyzer)
    {
        var centers = new float[analyzer.BandCount];
        for (int b = 0; b < centers.Length; b++)
            centers[b] = analyzer.BandCenterHz(b);
        return centers;
    }

    private static float Bass(SpectrumAnalyzer analyzer)
    {
        float bass = 0f;
        for (int b = 0; b < BassBands; b++)
            bass += analyzer.Levels[b];
        return Math.Clamp(bass / BassBands, 0f, 1f);
    }
}
