using System;

namespace musicApp.Visualizer;

/// <summary>The user's visualizer settings in the form the renderer uses. Immutable: swapped whole across threads.</summary>
/// <param name="FractalQuality">0 Low, 1 Medium, 2 High (fractal visualizer and Julia zoom only).</param>
public sealed record VisualizerOptions(float Sensitivity, float Smoothing, bool Trails, bool TrackInfo, bool ShowFrameRate,
    int FractalQuality)
{
    // Sensitivity 0..1 narrows how many dB below the loudest band still shows (64 dB down to 32 dB) and draws the
    // wave larger.
    private const float RangeAtLeastSensitive = 64f;
    private const float RangeAtMostSensitive = 32f;
    private const float LeastWaveGain = 0.6f;
    private const float MostWaveGain = 1.4f;

    // Smoothing 0..1 sets the fall-back time on a log scale, 0.08 s to 0.8 s (0.25 s in the middle).
    private const float FastestRelease = 0.08f;
    private const float ReleaseRange = 10f;

    public static VisualizerOptions Default { get; } = new(0.5f, 0.5f, true, true, false, 2);

    public static VisualizerOptions From(PreferencesManager.VisualizerPreferences preferences) => new(
        (float)preferences.Sensitivity / PreferencesManager.VisualizerPreferences.ScaleMax,
        (float)preferences.Smoothing / PreferencesManager.VisualizerPreferences.ScaleMax,
        preferences.Trails,
        preferences.TrackInfo,
        preferences.ShowFrameRate,
        preferences.FractalQuality);

    public float DynamicRangeDb => RangeAtLeastSensitive + (RangeAtMostSensitive - RangeAtLeastSensitive) * Sensitivity;

    public float WaveGain => LeastWaveGain + (MostWaveGain - LeastWaveGain) * Sensitivity;

    public float ReleaseSeconds => FastestRelease * MathF.Pow(ReleaseRange, Smoothing);
}
