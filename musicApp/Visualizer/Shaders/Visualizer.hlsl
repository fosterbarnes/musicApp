// Visualizer shaders. Compiled at startup by ShaderLibrary (shader model 4.0, Direct3D 10.0+ hardware).
// The picture is one brightness value per pixel (the field); color only comes in at the end, through a palette.

Texture2D Source : register(t0);
Texture2D Palette : register(t1);
SamplerState LinearClamp : register(s0);

cbuffer FlowParams : register(b0)
{
    float Zoom; // below 1 pushes the picture outward, above 1 pulls it in
    float Rotation; // radians this frame
    float Swirl; // extra radians this frame per unit of distance from the center
    float Decay; // share of the old picture that survives this frame
    float2 Drift; // field units this frame
    float2 Ripple; // field units this frame
    float RippleFrequency;
    float RipplePhase;
    float Aspect; // width / height
    float BlurTexels;
    float2 TexelSize;
    float2 Center; // field units: where zoom, turn and stretch happen around
    float2 Stretch; // like Zoom, per axis
    float Mirror; // 0 none, 1 left matches right, 2 also top matches bottom
    float MirrorMix; // how strongly the mirrored side shows
};

cbuffer TraceParams : register(b1)
{
    float Intensity;
    float3 TracePadding;
};

struct QuadPixel
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

// One oversized triangle covers the target; no vertex buffer.
QuadPixel FullScreenVS(uint id : SV_VertexID)
{
    QuadPixel output;
    output.Uv = float2((id << 1) & 2, id & 2);
    output.Position = float4(output.Uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return output;
}

// Where the flow says the picture at field point p came from, slightly blurred. Nothing streams in from beyond the
// edges.
float Arriving(float2 p)
{
    p -= Center;
    float angle = Rotation + Swirl * length(p);
    float s, c;
    sincos(-angle, s, c);
    p = float2(p.x * c - p.y * s, p.x * s + p.y * c) * Zoom * Stretch + Center;
    p -= Ripple * sin(RippleFrequency * p.yx + RipplePhase);
    p -= Drift;
    float2 uv = p / float2(Aspect, 1) + 0.5;

    float2 d = TexelSize * BlurTexels;
    float value = Source.Sample(LinearClamp, uv).r * 0.5 +
                  (Source.Sample(LinearClamp, uv + float2(d.x, 0)).r + Source.Sample(LinearClamp, uv - float2(d.x, 0)).r +
                   Source.Sample(LinearClamp, uv + float2(0, d.y)).r + Source.Sample(LinearClamp, uv - float2(0, d.y)).r) * 0.125;
    return all(uv == saturate(uv)) ? value : 0;
}

// Each pixel takes the old picture from where the flow says it came from, faded. Run every frame, this turns anything
// drawn into trails that stream, spread and darken. A mirror also takes the brighter of the pixel's reflections, so
// whatever is drawn on one side soon shows on the other.
float4 FlowPS(QuadPixel input) : SV_Target
{
    float2 p = (input.Uv - 0.5) * float2(Aspect, 1);
    float value = Arriving(p);
    if (Mirror > 0.5)
    {
        float reflected = Arriving(float2(-p.x, p.y));
        if (Mirror > 1.5)
            reflected = max(reflected, max(Arriving(float2(p.x, -p.y)), Arriving(-p)));
        value = max(value, reflected * MirrorMix);
    }
    return float4(value * Decay, 0, 0, 1);
}

// The waveform: thin lines in clip space at full brightness (blended with max, so crossings do not pile up).
float4 TraceVS(float2 position : POSITION) : SV_Position
{
    return float4(position, 0, 1);
}

float4 TracePS(float4 position : SV_Position) : SV_Target
{
    return float4(Intensity, 0, 0, 1);
}

// Brightness to color: dim trails take the dark end of the palette, fresh lines the bright end.
float4 ColorizePS(QuadPixel input) : SV_Target
{
    float value = saturate(Source.Sample(LinearClamp, input.Uv).r);
    float u = value * (255.0 / 256.0) + 0.5 / 256.0; // texel centers of the 256-wide palette
    return float4(Palette.Sample(LinearClamp, float2(u, 0.5)).rgb, 1);
}
