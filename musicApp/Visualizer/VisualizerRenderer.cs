using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using musicApp.Playback;
using Vortice.Mathematics;

namespace musicApp.Visualizer;

/// <summary>
/// Render thread: analyzes what the speaker is playing now and draws a frame per vsync. Owns every GPU object;
/// none of them are touched from another thread.
/// </summary>
internal sealed class VisualizerRenderer : IDisposable
{
    private const double MaxStepSeconds = 0.05; // a stall must not make the next frame jump
    private const int IdleSleepMs = 50; // minimized or covered: nothing to show
    private const double PausedAfterSeconds = 0.15; // no new audio for this long beyond the buffer = paused
    private const double VisualLeadSeconds = 0.045; // analysis and display delays this window gets ahead of
    private const double FpsWindowSeconds = 0.5;
    private const double TrackInfoSeconds = 6;
    private const double TrackInfoFadeSeconds = 1;

    private readonly IntPtr _hwnd;
    private readonly SampleRing _samples;
    private readonly Func<TimeSpan> _outputLatency;
    private readonly VisualizerStyle _style;
    private readonly Thread _thread;
    private AlbumColors _albumColors; // swapped whole from the UI thread, read whole here
    private VisualizerOptions _options; // same
    private string _trackInfo; // same
    private volatile bool _stopping;

    public VisualizerRenderer(IntPtr hwnd, VisualizerStyle style, SampleRing samples, Func<TimeSpan> outputLatency,
        Vector3[]? albumColors, string trackInfo, VisualizerOptions options)
    {
        _hwnd = hwnd;
        _style = style;
        _samples = samples;
        _outputLatency = outputLatency;
        _albumColors = new AlbumColors(albumColors);
        _trackInfo = trackInfo;
        _options = options;
        _thread = new Thread(Run) { IsBackground = true, Name = "Visualizer render" };
    }

    /// <summary>Raised on the render thread when rendering stops for good.</summary>
    public event Action<Exception>? Failed;

    /// <summary>Any thread. The cover's colors for the palette pool, null when it has none worth using.</summary>
    public void SetAlbumColors(Vector3[]? colors) => Volatile.Write(ref _albumColors, new AlbumColors(colors));

    /// <summary>Any thread. Shown bottom left for a few seconds; empty shows nothing.</summary>
    public void SetTrackInfo(string text) => Volatile.Write(ref _trackInfo, text);

    /// <summary>Any thread. Takes effect on the next frame.</summary>
    public void SetOptions(VisualizerOptions options) => Volatile.Write(ref _options, options);

    public void Start() => _thread.Start();

    public void Dispose()
    {
        _stopping = true;
        _thread.Join();
    }

    private void Run()
    {
        var analyzer = new SpectrumAnalyzer();
        var window = new float[analyzer.FftSize];
        var clock = Stopwatch.StartNew();
        double lastFrame = 0, fpsStart = 0;
        int fpsFrames = 0;
        string fpsText = string.Empty;
        long lastWritten = -1;
        double writtenAt = 0;
        GpuSurface? surface = null;
        IVisualizerScene? scene = null;
        AlbumColors? sceneColors = null;
        string shownTrack = string.Empty;
        double trackShownAt = double.NegativeInfinity;

        try
        {
            while (!_stopping)
            {
                double now = clock.Elapsed.TotalSeconds;
                double dt = Math.Min(now - lastFrame, MaxStepSeconds);
                lastFrame = now;

                // The sample ring advances in device-buffer chunks; between chunks, move the window on by the clock so
                // the analysis glides instead of stepping.
                long written = _samples.Written;
                if (written != lastWritten)
                    (lastWritten, writtenAt) = (written, now);
                // The window ends a little ahead of what the speaker plays (from audio already decoded), so a hit has
                // been found and drawn by the time it is heard: a picture late by ~45 ms looks out of sync, one early
                // by that much does not.
                double latency = _outputLatency().TotalSeconds;
                double sinceWrite = now - writtenAt;
                int rate = _samples.SampleRate;
                long end = Math.Min(written, written - (long)((latency - sinceWrite - VisualLeadSeconds) * rate));

                var options = Volatile.Read(ref _options);
                analyzer.DynamicRangeDb = options.DynamicRangeDb;
                analyzer.ReleaseSeconds = options.ReleaseSeconds;
                if (sinceWrite > latency + PausedAfterSeconds || !_samples.TryRead(end, window))
                    Array.Clear(window); // paused or stopped: let the levels fall
                analyzer.Update(window, rate, dt);

                try
                {
                    if (surface == null)
                    {
                        sceneColors = Volatile.Read(ref _albumColors);
                        surface = new GpuSurface(_hwnd, new Color4(1f, 1f, 1f, 0.6f));
                        scene = _style switch
                        {
                            VisualizerStyle.Fractal => new FractalScene(surface, sceneColors.Colors),
                            VisualizerStyle.Julia => new JuliaScene(surface, sceneColors.Colors),
                            _ => new VisualizerScene(surface, sceneColors.Colors)
                        };
                    }
                    var colors = Volatile.Read(ref _albumColors);
                    if (!ReferenceEquals(colors, sceneColors))
                        scene!.SetAlbumColors((sceneColors = colors).Colors);
                    string track = Volatile.Read(ref _trackInfo);
                    if (!ReferenceEquals(track, shownTrack))
                        (shownTrack, trackShownAt) = (track, now);

                    bool shown = surface.Fit();
                    if (shown)
                    {
                        scene!.Render(analyzer, window, (float)dt, options);
                        float trackOpacity = options.TrackInfo ? TrackOpacity(now - trackShownAt) : 0f;
                        shown = surface.Present(options.ShowFrameRate ? fpsText : string.Empty,
                            trackOpacity > 0f ? shownTrack : string.Empty, trackOpacity);
                    }
                    if (!shown)
                    {
                        Thread.Sleep(IdleSleepMs);
                        continue;
                    }
                }
                catch (DeviceLostException)
                {
                    scene?.Dispose();
                    surface?.Dispose();
                    (scene, surface, sceneColors) = (null, null, null);
                    continue;
                }

                fpsFrames++;
                if (now - fpsStart >= FpsWindowSeconds)
                {
                    fpsText = $"{Math.Round(fpsFrames / (now - fpsStart))} FPS";
                    (fpsStart, fpsFrames) = (now, 0);
                }
            }
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
        }
        finally
        {
            scene?.Dispose();
            surface?.Dispose();
        }
    }

    // Full for a while after the track changes, then fades out.
    private static float TrackOpacity(double since) =>
        since < 0 ? 0f : (float)Math.Clamp((TrackInfoSeconds + TrackInfoFadeSeconds - since) / TrackInfoFadeSeconds, 0, 1);

    // Boxed so a new value is a new reference, even when both are null.
    private sealed record AlbumColors(Vector3[]? Colors);
}
