using System;
using NAudio.Dsp;

namespace musicApp.Playback;

/// <summary>
/// Turns a window of mono samples into log-spaced band levels for visualizers. Levels are 0..1 after auto-gain,
/// so quiet and loud recordings drive visuals alike; they jump up on a hit and fall back over time, the same at
/// any frame rate. Runs on the render thread and allocates nothing after construction.
/// </summary>
public sealed class SpectrumAnalyzer
{
    private const float SilenceDb = -90f; // quieter than this counts as nothing
    private const float MinCeilingDb = -40f; // auto-gain stops here, or background noise would fill the screen
    private const float CeilingFallDbPerSecond = 3f;
    private const float TiltPivotHz = 1000f;

    private readonly int _log2Size;
    private readonly float[] _window;
    private readonly float _powerScale;
    private readonly Complex[] _fft;
    private readonly float[] _bandLowHz;
    private readonly float[] _bandHighHz;
    private readonly float[] _bandCenterHz;
    private readonly float[] _bandDb;
    private readonly float[] _raw;
    private readonly float[] _previousRaw;
    private readonly float[] _smoothed;
    private readonly float[] _levels;
    private float _ceilingDb = MinCeilingDb;

    public SpectrumAnalyzer(int fftSize = 2048, int bandsPerOctave = 3, double minHz = 30, double maxHz = 16000)
    {
        if (fftSize < 64 || (fftSize & (fftSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(fftSize), "FFT size must be a power of two, at least 64.");
        if (bandsPerOctave < 1 || minHz <= 0 || maxHz <= minHz)
            throw new ArgumentOutOfRangeException(nameof(bandsPerOctave), "Bands need a positive, increasing range.");

        FftSize = fftSize;
        _log2Size = (int)Math.Log2(fftSize);
        _fft = new Complex[fftSize];

        // Hann window. Parseval: band power in mean-square units = 2 * sum|X|^2 / mean(w^2), so a sine of
        // amplitude A reads A^2/2 (-3 dB at full scale) and noise reads the same per Hz at any band width.
        _window = new float[fftSize];
        double windowPower = 0;
        for (int i = 0; i < fftSize; i++)
        {
            _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / fftSize));
            windowPower += _window[i] * _window[i];
        }
        _powerScale = (float)(2.0 / (windowPower / fftSize));

        int count = (int)Math.Floor(Math.Log2(maxHz / minHz) * bandsPerOctave) + 1;
        _bandLowHz = new float[count];
        _bandHighHz = new float[count];
        _bandCenterHz = new float[count];
        double halfStep = Math.Pow(2, 0.5 / bandsPerOctave);
        for (int b = 0; b < count; b++)
        {
            double center = minHz * Math.Pow(2, (double)b / bandsPerOctave);
            _bandCenterHz[b] = (float)center;
            _bandLowHz[b] = (float)(center / halfStep);
            _bandHighHz[b] = (float)(center * halfStep);
        }

        _bandDb = new float[count];
        _raw = new float[count];
        _previousRaw = new float[count];
        _smoothed = new float[count];
        _levels = new float[count];
    }

    public int FftSize { get; }
    public int BandCount => _levels.Length;

    /// <summary>How many dB below the loudest recent band still shows; quieter is 0.</summary>
    public float DynamicRangeDb { get; set; } = 48f;

    /// <summary>Lifts treble around 1 kHz, since music carries less energy up there.</summary>
    public float TiltDbPerOctave { get; set; } = 1.5f;

    /// <summary>Time for a level to fall to about a third once the sound stops.</summary>
    public float ReleaseSeconds { get; set; } = 0.25f;

    /// <summary>0..1 per band, smoothed and enveloped.</summary>
    public ReadOnlySpan<float> Levels => _levels;

    /// <summary>Band power in dB relative to full scale, before tilt and auto-gain (a full-scale sine reads -3).</summary>
    public ReadOnlySpan<float> BandDb => _bandDb;

    /// <summary>0..1 overall level, enveloped like the bands.</summary>
    public float Loudness { get; private set; }

    /// <summary>Overall level in dB relative to full scale, before auto-gain and enveloping; silence reads -90.</summary>
    public float LevelDb { get; private set; } = SilenceDb;

    /// <summary>How much the bands rose since the last update, 0..1; spikes on note and drum onsets.</summary>
    public float Flux { get; private set; }

    public float BandCenterHz(int band) => _bandCenterHz[band];

    /// <param name="samples">Exactly <see cref="FftSize"/> mono samples, newest last.</param>
    /// <param name="dtSeconds">Time since the previous update.</param>
    public void Update(ReadOnlySpan<float> samples, int sampleRate, double dtSeconds)
    {
        if (samples.Length != FftSize)
            throw new ArgumentException($"Expected {FftSize} samples.", nameof(samples));

        double meanSquare = 0;
        for (int i = 0; i < FftSize; i++)
        {
            float s = samples[i];
            meanSquare += s * s;
            _fft[i].X = s * _window[i];
            _fft[i].Y = 0f;
        }
        meanSquare /= FftSize;
        FastFourierTransform.FFT(true, _log2Size, _fft);

        float binHz = (float)sampleRate / FftSize;
        float loudestDb = SilenceDb;
        for (int b = 0; b < BandCount; b++)
        {
            float db = ToDb(BandPower(b, binHz));
            _bandDb[b] = db;
            loudestDb = Math.Max(loudestDb, db);
        }

        float dt = (float)Math.Max(0, dtSeconds);
        _ceilingDb = Math.Max(Math.Max(loudestDb, MinCeilingDb), _ceilingDb - CeilingFallDbPerSecond * dt);
        float floorDb = _ceilingDb - DynamicRangeDb;

        float flux = 0f;
        for (int b = 0; b < BandCount; b++)
        {
            float db = _bandDb[b];
            float tilted = db + TiltDbPerOctave * MathF.Log2(_bandCenterHz[b] / TiltPivotHz);
            _raw[b] = db <= SilenceDb ? 0f : Math.Clamp((tilted - floorDb) / DynamicRangeDb, 0f, 1f);
            flux += Math.Max(0f, _raw[b] - _previousRaw[b]);
            _previousRaw[b] = _raw[b];
        }
        Flux = flux / BandCount;

        // Light blur across neighbours so single bands do not flicker on their own.
        int last = BandCount - 1;
        for (int b = 0; b <= last; b++)
            _smoothed[b] = 0.25f * _raw[Math.Max(b - 1, 0)] + 0.5f * _raw[b] + 0.25f * _raw[Math.Min(b + 1, last)];

        float keep = ReleaseSeconds > 0 ? MathF.Exp(-dt / ReleaseSeconds) : 0f;
        for (int b = 0; b < BandCount; b++)
            _levels[b] = Envelope(_levels[b], _smoothed[b], keep);

        float overallDb = ToDb((float)meanSquare);
        LevelDb = Math.Max(SilenceDb, overallDb);
        float overall = overallDb <= SilenceDb ? 0f : Math.Clamp((overallDb - floorDb) / DynamicRangeDb, 0f, 1f);
        Loudness = Envelope(Loudness, overall, keep);
    }

    // Instant attack, exponential release toward the new value.
    private static float Envelope(float current, float target, float keep) =>
        target >= current ? target : target + (current - target) * keep;

    private static float ToDb(float power) => 10f * MathF.Log10(power + 1e-12f);

    /// <summary>Sums the bins inside the band. A band narrower than one bin (the bass, at 2048 points) takes
    /// the power density at its center times its width, so noise still reads evenly.</summary>
    private float BandPower(int band, float binHz)
    {
        int half = FftSize / 2;
        int first = Math.Max(1, (int)MathF.Ceiling(_bandLowHz[band] / binHz));
        int end = Math.Min(half, (int)MathF.Ceiling(_bandHighHz[band] / binHz));
        if (first >= half)
            return 0f;

        if (end > first)
        {
            float sum = 0f;
            for (int k = first; k < end; k++)
                sum += BinPower(k);
            return sum * _powerScale;
        }

        float position = _bandCenterHz[band] / binHz;
        int below = Math.Clamp((int)position, 1, half - 2);
        float t = Math.Clamp(position - below, 0f, 1f);
        float density = BinPower(below) + (BinPower(below + 1) - BinPower(below)) * t;
        return density * ((_bandHighHz[band] - _bandLowHz[band]) / binHz) * _powerScale;
    }

    private float BinPower(int k) => _fft[k].X * _fft[k].X + _fft[k].Y * _fft[k].Y;
}
