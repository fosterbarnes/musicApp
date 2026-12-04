// Fractal visualizer shaders (shader model 5.0, Direct3D 11 hardware). Compiled at startup by ShaderLibrary.
// A fractal flame is drawn by the chaos game: many walkers each hop through randomly picked transforms, and every
// spot they land on is counted. The counts become the picture through a log scale (dense spots do not just burn
// white), as in "The Fractal Flame Algorithm" (Draves and Reckase). Between frames the counts flow and fade like
// the classic visualizer's trails.

struct Xform // FlameXformGpu in FlameMath.cs
{
    float4 Pre; // x' = Pre.x * x + Pre.y * y + PreOffset.x, y' = Pre.z * x + Pre.w * y + PreOffset.y
    float4 PreOffset; // offset, color, color speed
    float4 Post;
    float4 PostOffset; // offset, opacity, running share of the total weight
    int4 Kind0;
    int4 Kind1;
    float4 Weight0;
    float4 Weight1;
    float4 Param0;
    float4 Param1;
};

StructuredBuffer<Xform> Xforms : register(t0); // XformCount transforms, then the final transform
StructuredBuffer<float> Wave : register(t1);
StructuredBuffer<float> Spectrum : register(t2);
StructuredBuffer<float4> Points : register(t3);
StructuredBuffer<float4> Palette : register(t4);
Texture2D<float4> Accum : register(t5);
RWStructuredBuffer<float4> Walkers : register(u0); // position, color, random state
RWStructuredBuffer<float4> Plotted : register(u1); // clip position, color, opacity (0 = nothing)

cbuffer IterateParams : register(b0)
{
    uint WalkerCount;
    uint Steps;
    uint XformCount;
    uint FinalOn;
    float2 Center;
    float2 CameraTurn; // cos, sin
    float CameraScale; // flame units to clip height
    float Aspect;
    float WaveAmp;
    float SpectrumAmp;
    float ColorShift;
    uint WaveCount;
    uint BandCount;
    uint Seed;
};

cbuffer FlowParams : register(b1)
{
    float Zoom; // below 1 pushes the picture outward
    float Turn; // radians this frame
    float Decay; // share of the old picture that survives this frame
    float FlowAspect;
    float2 AccumSize;
    float2 FlowPadding;
};

cbuffer ToneParams : register(b2)
{
    float DensityScale; // turns counts into roughly "a few" on a well covered spot
    float Brightness;
    float Gamma;
    float Vibrancy;
    float Highlight;
    float SoftRadius; // texels: sparse spots are blurred over this, dense ones stay sharp
    float2 ToneAccumSize;
    float3 Background;
    float GammaThreshold; // below this the curve is a straight line: faint haze stays dark instead of lifting
};

static const float Pi = 3.14159265;

// ---------------------------------------------------------------- random

uint Pcg(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

float Random(inout uint state)
{
    return (Pcg(state) >> 8) * (1.0 / 16777216.0);
}

// ---------------------------------------------------------------- variations (same order as FlameVariation)

float AudioRing(float2 p, StructuredBuffer<float> values, uint count)
{
    // Around the circle and back, so the ends of the window meet without a seam.
    float t = abs(atan2(p.y, p.x)) / Pi * (count - 1);
    uint i = (uint)t;
    return lerp(values[i], values[min(i + 1, count - 1)], t - i);
}

float2 Variation(int kind, float2 p, float param, inout uint rng)
{
    float x = p.x, y = p.y;
    float r2 = x * x + y * y + 1e-12;
    float r = sqrt(r2);
    float sa = x / r, ca = y / r;
    float theta = atan2(x, y);
    switch (kind)
    {
        case 1: return sin(p);
        case 2: return p / r2;
        case 3: { float s, c; sincos(r2, s, c); return float2(x * s - y * c, x * c + y * s); }
        case 4: return float2((x - y) * (x + y), 2 * x * y) / r;
        case 5: return float2(theta / Pi, r - 1);
        case 6: return r * float2(sin(theta + r), cos(theta - r));
        case 7: return r * float2(sin(theta * r), -cos(theta * r));
        case 8: return theta / Pi * float2(sin(Pi * r), cos(Pi * r));
        case 9: return float2(ca + sin(r), sa - cos(r)) / r;
        case 10: return float2(sa / r, ca * r);
        case 11: return float2(sa * cos(r), ca * sin(r));
        case 12:
        {
            float n0 = sin(theta + r), n1 = cos(theta - r);
            float m0 = n0 * n0 * n0, m1 = n1 * n1 * n1;
            return r * float2(m0 + m1, m0 - m1);
        }
        case 13:
        {
            float a = theta * 0.5 + (Random(rng) < 0.5 ? 0 : Pi);
            return sqrt(r) * float2(cos(a), sin(a));
        }
        case 14: return float2(x < 0 ? 2 * x : x, y < 0 ? y * 0.5 : y);
        case 15: return 2 / (r + 1) * float2(y, x);
        case 16: return exp(x - 1) * float2(cos(Pi * y), sin(Pi * y));
        case 17: return pow(r, sa) * float2(ca, sa);
        case 18: return float2(cos(Pi * x) * cosh(y), -sin(Pi * x) * sinh(y));
        case 19:
        {
            float c2 = param * param + 1e-6;
            float rr = r + c2 - 2 * c2 * floor((r + c2) / (2 * c2)) + r * (1 - c2);
            return rr * float2(ca, sa);
        }
        case 20: return 2 / (r + 1) * p;
        case 21: return 4 / (r2 + 4) * p;
        case 22: return float2(sin(x), y);
        case 23:
        {
            float re = 1 + param * x, im = param * y;
            return float2(x * re + y * im, y * re - x * im) / (re * re + im * im + 1e-12);
        }
        case 24:
        {
            float n = param == 0 ? 2 : param;
            float t = (atan2(y, x) + 2 * Pi * floor(abs(n) * Random(rng))) / n;
            return pow(r, 1 / n) * float2(cos(t), sin(t));
        }
        case 25: return float2(sin(x) / cos(y), tan(y));
        case 26: { float d = x * x - y * y; return p * sqrt(1 / (d * d + 1e-12)); }
        case 27: return p / sqrt(r2 + 1);
        case 28:
        {
            float a = Random(rng) * 2 * Pi;
            float g = Random(rng) + Random(rng) + Random(rng) + Random(rng) - 2;
            return g * float2(cos(a), sin(a));
        }
        case 29: return p * (1 + WaveAmp * param * AudioRing(p, Wave, WaveCount));
        case 30: return p * (1 + SpectrumAmp * param * (AudioRing(p, Spectrum, BandCount) - 0.4));
        default: return p;
    }
}

float2 Apply(Xform xf, float2 p, inout float color, inout uint rng)
{
    float2 q = float2(dot(xf.Pre.xy, p), dot(xf.Pre.zw, p)) + xf.PreOffset.xy;
    float2 sum = 0;
    [loop] for (int i = 0; i < 4; i++)
    {
        if (xf.Weight0[i] != 0)
            sum += xf.Weight0[i] * Variation(xf.Kind0[i], q, xf.Param0[i], rng);
    }
    [loop] for (int j = 0; j < 4; j++)
    {
        if (xf.Weight1[j] != 0)
            sum += xf.Weight1[j] * Variation(xf.Kind1[j], q, xf.Param1[j], rng);
    }
    color = lerp(color, xf.PreOffset.z, xf.PreOffset.w);
    return float2(dot(xf.Post.xy, sum), dot(xf.Post.zw, sum)) + xf.PostOffset.xy;
}

bool Bad(float2 p)
{
    return any(isnan(p)) || any(isinf(p)) || dot(p, p) > 1e10;
}

// ---------------------------------------------------------------- chaos game

static const uint FuseSteps = 20; // a fresh walker hops this many times before it lands on the attractor

[numthreads(256, 1, 1)]
void IterateCS(uint3 id : SV_DispatchThreadID)
{
    uint w = id.x;
    if (w >= WalkerCount)
        return;
    float4 walker = Walkers[w];
    float2 p = walker.xy;
    float color = walker.z;
    uint rng = asuint(walker.w);
    uint fuse = 0;
    if (rng == 0 || Bad(p))
    {
        rng = (w * 9781u + Seed * 6271u) | 1u;
        p = float2(Random(rng), Random(rng)) * 2 - 1;
        color = Random(rng);
        fuse = FuseSteps;
    }

    uint first = w * Steps;
    for (uint s = 0; s < Steps + fuse; s++)
    {
        float u = Random(rng);
        uint k = 0;
        while (k + 1 < XformCount && u >= Xforms[k].PostOffset.w)
            k++;
        p = Apply(Xforms[k], p, color, rng);
        if (Bad(p))
        {
            p = float2(Random(rng), Random(rng)) * 2 - 1;
            if (s >= fuse)
                Plotted[first + s - fuse] = (float4)0;
            continue;
        }
        if (s < fuse)
            continue;

        float shownColor = color;
        float2 f = FinalOn != 0 ? Apply(Xforms[XformCount], p, shownColor, rng) : p;
        float2 q = f - Center;
        q = float2(q.x * CameraTurn.x - q.y * CameraTurn.y, q.x * CameraTurn.y + q.y * CameraTurn.x) * CameraScale;
        float opacity = Xforms[k].PostOffset.z;
        Plotted[first + s - fuse] = Bad(q) ? (float4)0 : float4(q.x / Aspect, -q.y, shownColor, opacity);
    }
    Walkers[w] = float4(p, color, asfloat(rng));
}

// ---------------------------------------------------------------- splatting

struct PointPixel
{
    float4 Position : SV_Position;
    float4 Color : COLOR0;
};

// One pixel per landing, added up: rgb gathers palette color, alpha counts landings.
PointPixel PointVS(uint id : SV_VertexID)
{
    float4 pt = Points[id];
    PointPixel output;
    output.Position = pt.w > 0 ? float4(pt.xy, 0, 1) : float4(4, 4, 0, 1); // nothing lands outside clip space
    uint index = (uint)(frac(pt.z + ColorShift) * 255.99);
    output.Color = float4(Palette[index].rgb, 1) * pt.w;
    return output;
}

float4 PointPS(PointPixel input) : SV_Target
{
    return input.Color;
}

// ---------------------------------------------------------------- full screen passes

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

// Bilinear by hand: filtering 32-bit float textures is not guaranteed. Outside the picture is empty.
float4 Fetch(float2 uv, float2 size)
{
    float2 xy = uv * size - 0.5;
    int2 i = (int2)floor(xy);
    float2 f = xy - i;
    int2 last = (int2)size - 1;
    float4 s00 = all(i >= 0) && all(i <= last) ? Accum.Load(int3(i, 0)) : 0;
    float4 s10 = all(i + int2(1, 0) >= 0) && all(i + int2(1, 0) <= last) ? Accum.Load(int3(i + int2(1, 0), 0)) : 0;
    float4 s01 = all(i + int2(0, 1) >= 0) && all(i + int2(0, 1) <= last) ? Accum.Load(int3(i + int2(0, 1), 0)) : 0;
    float4 s11 = all(i + 1 >= 0) && all(i + 1 <= last) ? Accum.Load(int3(i + 1, 0)) : 0;
    return lerp(lerp(s00, s10, f.x), lerp(s01, s11, f.x), f.y);
}

// Last frame's counts, turned and zoomed a little and faded: the flame leaves trails as it moves.
float4 FlowPS(QuadPixel input) : SV_Target
{
    float2 p = (input.Uv - 0.5) * float2(FlowAspect, 1);
    float s, c;
    sincos(-Turn, s, c);
    p = float2(p.x * c - p.y * s, p.x * s + p.y * c) * Zoom;
    return Fetch(p / float2(FlowAspect, 1) + 0.5, AccumSize) * Decay;
}

// Counts to color. Log density keeps both faint wisps and dense cores visible; gamma is applied to the overall
// density and the color follows it (vibrancy), so colors stay rich instead of washing out per channel. Channels
// pushed past 1 bleed toward white by Highlight while keeping their hue.
float4 TonePS(QuadPixel input) : SV_Target
{
    float2 texel = 1 / ToneAccumSize;
    float4 sum = Fetch(input.Uv, ToneAccumSize);
    float density = sum.a * DensityScale;

    // Sparse spots are grainy; soften them with their neighbours, more the sparser they are.
    float soft = saturate(SoftRadius / sqrt(1 + density));
    if (soft > 0.02)
    {
        float4 ring = 0;
        [unroll] for (int i = 0; i < 8; i++)
        {
            float a = i * (Pi / 4);
            ring += Fetch(input.Uv + float2(cos(a), sin(a)) * texel * 1.5, ToneAccumSize);
        }
        sum = lerp(sum, 0.2 * sum + 0.1 * ring, soft);
        density = sum.a * DensityScale;
    }
    if (density <= 1e-6)
        return float4(Background, 1);

    float scale = Brightness * log(1 + density) / density;
    float alpha = density * scale;
    float3 color = sum.rgb * DensityScale * scale;
    float shown = alpha < GammaThreshold
        ? alpha * pow(GammaThreshold, 1 / Gamma) / GammaThreshold
        : pow(alpha, 1 / Gamma);
    float3 rich = color * (shown / alpha);
    float3 flat = pow(max(color, 0), 1 / Gamma) * saturate(alpha / GammaThreshold);
    float3 result = Vibrancy * rich + (1 - Vibrancy) * flat;

    float peak = max(result.r, max(result.g, result.b));
    if (peak > 1)
        result = lerp(result / peak, 1, saturate((peak - 1) * Highlight));
    return float4(result + Background * (1 - saturate(shown)), 1);
}
