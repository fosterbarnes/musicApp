// Julia zoom shaders (shader model 4.0). Compiled at startup by ShaderLibrary.
// Every pixel runs f(z) = z^2 + c until it escapes; how long that takes colors it. The camera dives into a
// repelling cycle of f, where the set repeats itself at every scale, and the CPU keeps the scale within one repeat
// (JuliaDirector), so plain floats never run out of precision. Pixels near the cycle follow only their tiny offset
// from it (perturbation), against the cycle's own exactly repeating orbit. Keep the escape loop in step with
// JuliaMath.SmoothCount.

cbuffer JuliaParams : register(b0) // JuliaField.Params
{
    float2 C;
    float2 Scale; // screen units (half the height = 1) to set units, as a complex number: zoom and turn
    float2 Offset; // view center minus RefPoint(0)
    float2 Jitter; // sub-pixel, screen units
    float2 ReprojectRatio; // last frame's screen point = ratio * u + shift (complex)
    float2 ReprojectShift;
    float2 FieldSize;
    float Aspect;
    uint Period; // 0 = no cycle: plain points around RefPoint(0)
    uint MaxIterations;
    float Density; // palette loops per escape step
    float PaletteShift;
    float EdgeWidth; // pixels
    float Exposure;
    float Halo;
    float History; // share of last frame kept
    float WaveDepth; // how far the waveform pushes the palette along each escape band
    float WaveGlow; // and how much it brightens
    float FrontWidth; // escape steps
    float Padding;
    float4 Fronts; // escape counts of up to four shock rings
    float4 FrontStrengths;
    float4 Ref[4]; // the cycle, two points per row
};

cbuffer JuliaTables : register(b1)
{
    float4 Palette[256];
    float4 Wave[128]; // 512 waveform values, four per row
};

Texture2D<float4> Previous : register(t0);
SamplerState Linear : register(s0);

static const float Pi = 3.14159265;
static const float EscapeRadius2 = 1e6;
static const float SwitchRadius2 = 1e-4;

struct QuadPixel
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

QuadPixel FullScreenVS(uint id : SV_VertexID)
{
    QuadPixel output;
    output.Uv = float2((id << 1) & 2, id & 2);
    output.Position = float4(output.Uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return output;
}

float2 Mul(float2 a, float2 b)
{
    return float2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x);
}

float2 RefPoint(uint k)
{
    float4 row = Ref[k >> 1];
    return (k & 1) ? row.zw : row.xy;
}

float3 PaletteAt(float t)
{
    float i = frac(t) * 256;
    uint i0 = (uint)i & 255;
    return lerp(Palette[i0].rgb, Palette[(i0 + 1) & 255].rgb, frac(i));
}

// The waveform wrapped once around a circle, by angle. Its ends are tapered to zero, so it closes without a seam.
// Read at an escaped point's last position, it runs along every escape band, all the way down the zoom.
float WaveAt(float2 z)
{
    float i = (atan2(z.y, z.x) / (2 * Pi) + 0.5) * 511;
    uint i0 = min((uint)i, 510);
    float a = Wave[i0 >> 2][i0 & 3];
    float b = Wave[(i0 + 1) >> 2][(i0 + 1) & 3];
    return lerp(a, b, saturate(i - i0));
}

float4 JuliaPS(QuadPixel input) : SV_Target
{
    float2 u = (input.Uv - 0.5) * float2(2 * Aspect, -2);
    float2 d = Offset + Mul(Scale, u + Jitter);
    float2 dz = Scale * (2 / FieldSize.y); // how z moves per pixel: edges sharpen to a pixel whatever the zoom
    uint n = 0;
    float2 z;

    [branch] if (Period > 0 && dot(d, d) < SwitchRadius2)
    {
        // z = cycle point + d, and (Z + d)^2 + c = next Z + 2Zd + d^2: only d needs following.
        uint k = 0;
        [loop] while (n < MaxIterations && dot(d, d) < SwitchRadius2)
        {
            float2 cycle = RefPoint(k);
            dz = 2 * Mul(cycle + d, dz);
            d = 2 * Mul(cycle, d) + Mul(d, d);
            k = k + 1 == Period ? 0 : k + 1;
            n++;
        }
        z = RefPoint(k) + d;
    }
    else
        z = RefPoint(0) + d;

    // Plain points. Orbits that settle into a loop are inside the set (checked against a point saved at doubling
    // intervals).
    float2 saved = z;
    uint span = 8;
    uint check = n + span;
    [loop] while (n < MaxIterations && dot(z, z) <= EscapeRadius2)
    {
        dz = 2 * Mul(z, dz);
        z = Mul(z, z) + C;
        n++;
        float2 gap = z - saved;
        if (dot(gap, gap) < 1e-11)
            break; // settled into a loop: inside, no need to run on
        if (n == check)
        {
            saved = z;
            span *= 2;
            check = n + span;
        }
    }

    float r2 = dot(z, z);
    float3 color;
    [branch] if (r2 > EscapeRadius2)
    {
        float mu = n + 1 - log2(0.5 * log(r2));
        // Distance to the set in pixels (|z| ln|z| / |dz|); an overflowed derivative means right on it.
        float slope = length(dz);
        float dist = slope > 1e-30 && slope < 1e30 ? 0.5 * sqrt(r2) * log(r2) / slope : 0;
        // How far through its escape band the point is (0 just escaped, 1 about to escape a step sooner): the
        // waveform fades out at band edges, where the last position jumps from one step to the next.
        float through = saturate(log2(0.5 * log(r2) / log(sqrt(EscapeRadius2))));
        float ripple = sin(Pi * through) * WaveAt(z);
        float at = mu * Density + PaletteShift + WaveDepth * ripple;
        float3 base = PaletteAt(at) * (1 + WaveGlow * ripple);
        float edge = exp(-dist / EdgeWidth);
        float depth = clamp(1.15 - 0.12 * log2(1 + dist), 0.2, 1);
        color = base * (0.55 * depth + 1.4 * edge) + 0.35 * edge * edge;
        color += Halo * PaletteAt(at + 0.5) * exp(-dist / (12 * EdgeWidth));
        float4 f = (mu - Fronts) / FrontWidth;
        float pulse = dot(FrontStrengths, exp(-f * f));
        color = color * (1 + 0.8 * pulse) + 0.25 * pulse * base;
    }
    else // inside, or still undecided (slowly settling near the edge, or right on the set's thin dust)
        color = 0.08 * PaletteAt(PaletteShift + 0.5);

    color = 1 - exp(-color * Exposure);

    // Last frame, moved to where this pixel's spot was then: smooths edges over frames and leaves zoom trails.
    float2 back = Mul(ReprojectRatio, u) + ReprojectShift;
    float2 uv = float2(back.x / (2 * Aspect) + 0.5, 0.5 - 0.5 * back.y);
    float2 margin = min(uv, 1 - uv);
    float keep = History * smoothstep(0, 0.04, min(margin.x, margin.y)); // no hard seam where last frame ends
    color = lerp(color, Previous.SampleLevel(Linear, uv, 0).rgb, keep);
    return float4(color, 1);
}

float4 PresentPS(QuadPixel input) : SV_Target
{
    return float4(Previous.SampleLevel(Linear, input.Uv, 0).rgb, 1);
}
