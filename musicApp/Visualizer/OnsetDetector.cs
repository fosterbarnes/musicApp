using System;

namespace musicApp.Visualizer;

/// <summary>
/// Spots hits: flux well above its own recent average, so quiet and loud passages both trigger. Returns how many
/// times its average the flux was on a hit, 0 otherwise. No WPF: the test project links it.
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
