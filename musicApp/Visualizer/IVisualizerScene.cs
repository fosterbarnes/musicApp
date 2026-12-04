using System;
using System.Numerics;
using musicApp.Playback;

namespace musicApp.Visualizer;

/// <summary>Which visualizer a window shows.</summary>
public enum VisualizerStyle
{
    Classic,
    Fractal,
    Julia
}

/// <summary>What is drawn each frame. Lives and dies with one <see cref="GpuSurface"/>; render thread only.</summary>
internal interface IVisualizerScene : IDisposable
{
    void SetAlbumColors(Vector3[]? colors);

    /// <summary>Renders into the surface's back buffer; the caller presents it.</summary>
    /// <param name="samples">The analysis window, newest last.</param>
    void Render(SpectrumAnalyzer analyzer, ReadOnlySpan<float> samples, float dt, VisualizerOptions options);
}
