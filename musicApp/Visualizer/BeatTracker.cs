using System;

namespace musicApp.Visualizer;

/// <summary>
/// Follows the beat of whatever is playing: tempo from the autocorrelation of an onset curve, and a beat clock whose
/// phase is pulled toward the comb of past onsets that fits best, so motion can land on the next beat before it
/// sounds. Works on a fixed 100 Hz time grid, so render frame rate does not change the result. No WPF: the test
/// project links it.
/// </summary>
public sealed class BeatTracker
{
    public const float BinSeconds = 0.01f;
    public const float MinBpm = 60f;
    public const float MaxBpm = 190f;

    private const int HistoryBins = 800; // 8 s of onset curve
    private const float EstimateSeconds = 0.25f; // tempo and phase are re-measured this often
    private const float PriorBpm = 120f; // tempos near this are preferred when two octaves fit alike
    private const float PriorOctaves = 0.9f; // width of that preference (standard deviation, octaves)
    private const float HoldOctaves = 0.25f; // and a pull toward the current tempo, so it does not hop octaves
    private const float TempoEase = 0.35f; // share of the gap to a new tempo closed per estimate
    private const float PhaseGain = 0.25f; // share of the phase error corrected per estimate
    private static readonly float[] CombWeights = { 1f, 0.5f, 0.25f }; // one, two and three beats apart
    private const int CombBeats = 8; // past beats a phase is checked against
    private const float CombDecay = 0.85f; // older beats count less
    private const float ConfidenceEase = 0.3f;
    private const float MinActivity = 0.02f; // average onset strength per bin below which nothing is happening
    private const float SteadyOctaves = 0.1f; // a new estimate within ~7% of the tempo counts as the same tempo
    private const float HoppingTrust = 0.2f; // how much an estimate that hops away counts toward confidence

    private readonly float[] _curve = new float[HistoryBins];
    private readonly float[] _centered = new float[HistoryBins];
    private int _head; // the bin being filled; the curve runs backward from here
    private float _binClock, _estimateClock, _filled;
    private double _beats; // beats since start; the fraction is the phase, 0 = on a beat
    private float _period = 60f / PriorBpm / BinSeconds; // bins per beat

    public float Bpm => 60f / (_period * BinSeconds);

    /// <summary>0 right on a beat, rising to 1 just before the next.</summary>
    public float Phase => (float)(_beats - Math.Floor(_beats));

    /// <summary>Whole beats counted so far; ticks over when <see cref="Phase"/> wraps.</summary>
    public long Beat => (long)Math.Floor(_beats);

    /// <summary>Beats counted so far, with the fraction: a clock that reads whole numbers on the beats.</summary>
    public double Beats => _beats;

    /// <summary>0..1: how clearly the music has a steady beat right now.</summary>
    public float Confidence { get; private set; }

    /// <param name="novelty">This frame's onset strength (sum of rises across bands, at least 0).</param>
    public void Update(float dt, float novelty)
    {
        dt = Math.Max(0f, dt);
        _beats += dt / (_period * BinSeconds);

        // Rises are added into the bin they happened in, so a slow and a fast frame rate fill the grid alike.
        _curve[_head] += Math.Max(0f, novelty);
        _binClock += dt;
        while (_binClock >= BinSeconds)
        {
            _binClock -= BinSeconds;
            _head = (_head + 1) % HistoryBins;
            _curve[_head] = 0f;
            _filled = Math.Min(HistoryBins, _filled + 1);
        }

        _estimateClock += dt;
        if (_estimateClock < EstimateSeconds || _filled < HistoryBins / 2)
            return;
        _estimateClock -= EstimateSeconds;
        Estimate();
    }

    private void Estimate()
    {
        // Oldest to newest, smoothed a little and mean-removed, skipping the bin still being filled.
        int count = (int)_filled - 1;
        float mean = 0f;
        for (int i = 0; i < count; i++)
        {
            int at = Index(count - i);
            float value = 0.25f * _curve[Index(count - i + 1)] + 0.5f * _curve[at] + 0.25f * _curve[Index(count - i - 1)];
            _centered[i] = value;
            mean += value;
        }
        mean /= count;
        float power = 0f;
        for (int i = 0; i < count; i++)
        {
            _centered[i] = Math.Max(0f, _centered[i] - mean);
            power += _centered[i] * _centered[i];
        }
        // A held note or silence still wobbles a little; that is not a rhythm to lock onto.
        if (mean < MinActivity)
        {
            Confidence *= 1f - ConfidenceEase;
            return;
        }

        float period = BestPeriod(count, power, out float strength);
        float ratio = period / _period;
        _period *= MathF.Pow(ratio, TempoEase);
        Lock(count, out float contrast);
        // A tempo that keeps hopping is a guess, however strong each estimate looks on its own.
        float steady = MathF.Abs(MathF.Log2(ratio)) < SteadyOctaves ? 1f : HoppingTrust;
        float clarity = Math.Clamp(strength * 2f, 0f, 1f) * Math.Clamp((contrast - 1f) / 2f, 0f, 1f) * steady;
        Confidence += (clarity - Confidence) * ConfidenceEase;
    }

    // The beat length whose autocorrelation (plus its double, which a real beat also shows) scores best under a
    // preference for common tempos and for the current one.
    private float BestPeriod(int count, float power, out float strength)
    {
        int minLag = (int)(60f / MaxBpm / BinSeconds), maxLag = (int)MathF.Ceiling(60f / MinBpm / BinSeconds);
        float best = float.MinValue, bestLag = _period;
        strength = 0f;
        Span<float> scores = stackalloc float[maxLag + 2];
        for (int lag = minLag - 1; lag <= maxLag + 1; lag++)
        {
            // A comb: a real beat also repeats two and three beats on, which a tempo two thirds or three halves
            // of it does not do as well.
            float score = 0f;
            for (int k = 0; k < CombWeights.Length; k++)
                score += CombWeights[k] * Autocorrelation(count, (k + 1) * lag);
            scores[lag] = score;
        }
        for (int lag = minLag; lag <= maxLag; lag++)
        {
            float octaves = MathF.Log2(lag * BinSeconds / (60f / PriorBpm));
            float hold = MathF.Log2(lag / _period);
            float weight = MathF.Exp(-0.5f * (octaves * octaves / (PriorOctaves * PriorOctaves))) *
                           (0.6f + 0.4f * MathF.Exp(-0.5f * hold * hold / (HoldOctaves * HoldOctaves)));
            float score = scores[lag] * weight;
            if (score <= best || scores[lag] < scores[lag - 1] || scores[lag] < scores[lag + 1])
                continue;
            best = score;
            // Parabola through the peak and its neighbours, for a tempo between whole bins.
            float a = scores[lag - 1], b = scores[lag], c = scores[lag + 1];
            float denominator = a - 2f * b + c;
            bestLag = lag + (denominator < 0f ? 0.5f * (a - c) / denominator : 0f);
            strength = b / power;
        }
        return bestLag;
    }

    private float Autocorrelation(int count, int lag)
    {
        if (lag >= count)
            return 0f;
        float sum = 0f;
        for (int i = lag; i < count; i++)
            sum += _centered[i] * _centered[i - lag];
        return sum * count / (count - lag);
    }

    // Finds where past onsets line up best with a comb of beats one period apart, and pulls the clock's phase toward
    // it. Contrast is how far the best comb stands above an average one.
    private void Lock(int count, out float contrast)
    {
        int steps = Math.Max(4, (int)MathF.Round(_period));
        float best = float.MinValue, total = 0f;
        int bestOffset = 0;
        for (int offset = 0; offset < steps; offset++)
        {
            float score = 0f, weight = 1f;
            for (int k = 0; k < CombBeats; k++, weight *= CombDecay)
            {
                int at = count - 1 - offset - (int)MathF.Round(k * _period);
                if (at < 0)
                    break;
                score += _centered[at] * weight;
            }
            total += score;
            if (score > best)
                (best, bestOffset) = (score, offset);
        }
        float average = total / steps;
        contrast = average > 1e-9f ? best / average : 1f;

        // The newest bin ends _binClock + one bin ago... close enough: the best comb says the last beat was
        // bestOffset bins back, so the clock should read bestOffset / period beats past a whole beat.
        float wanted = (bestOffset + 1f) / _period;
        float error = wanted - Phase;
        error -= MathF.Round(error);
        _beats += error * PhaseGain;
    }

    private int Index(int back) => ((_head - back) % HistoryBins + HistoryBins) % HistoryBins;
}
