using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace musicApp.Visualizer;

/// <summary>
/// The picture as one brightness value per pixel, in two textures used in turn. Each frame the old picture is
/// moved by the flow, blurred and faded into the other, the waveform is drawn on top, and the result is colored
/// through a palette onto the back buffer. Render thread only.
/// </summary>
internal sealed class TrailField : IDisposable
{
    private const Format FieldFormat = Format.R16_Float;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlowParams
    {
        public float Zoom;
        public float Rotation;
        public float Swirl;
        public float Decay;
        public Vector2 Drift;
        public Vector2 Ripple;
        public float RippleFrequency;
        public float RipplePhase;
        public float Aspect;
        public float BlurTexels;
        public Vector2 TexelSize;
        public Vector2 Center;
        public Vector2 Stretch;
        public float Mirror;
        public float MirrorMix;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceParams
    {
        public float Intensity;
        public Vector3 Padding;
    }

    private static readonly InputElementDescription[] TraceLayout =
    {
        new("POSITION", 0, Format.R32G32_Float, 0, 0)
    };

    public static readonly int MaxCopies = ClassicPresets.Shapes.Max(s => Math.Max(1, s.Copies));

    private readonly ID3D11Device _device;
    private readonly ID3D11VertexShader _fullScreen;
    private readonly ID3D11PixelShader _flow;
    private readonly ID3D11PixelShader _colorize;
    private readonly ID3D11VertexShader _traceVertex;
    private readonly ID3D11PixelShader _tracePixel;
    private readonly ID3D11InputLayout _traceInput;
    private readonly ID3D11Buffer _traceVertices;
    private readonly ID3D11Buffer _flowConstants;
    private readonly ID3D11Buffer _traceConstants;
    private readonly ID3D11Texture2D _paletteTexture;
    private readonly ID3D11ShaderResourceView _paletteView;
    private readonly ID3D11SamplerState _linearClamp;
    private readonly ID3D11BlendState _opaque;
    private readonly ID3D11BlendState _brightest;
    private readonly ID3D11RasterizerState _noCull;
    private readonly Vector4[] _paletteUpload = new Vector4[ClassicPresets.PaletteSize];
    private RenderTexture? _previous;
    private RenderTexture? _current;
    private float _ripplePhase;

    public TrailField(ID3D11Device device)
    {
        _device = device;
        _fullScreen = device.CreateVertexShader(ShaderLibrary.Vertex("FullScreenVS").Span);
        _flow = device.CreatePixelShader(ShaderLibrary.Pixel("FlowPS").Span);
        _colorize = device.CreatePixelShader(ShaderLibrary.Pixel("ColorizePS").Span);
        var traceCode = ShaderLibrary.Vertex("TraceVS");
        _traceVertex = device.CreateVertexShader(traceCode.Span);
        _tracePixel = device.CreatePixelShader(ShaderLibrary.Pixel("TracePS").Span);
        _traceInput = device.CreateInputLayout(TraceLayout, traceCode.Span);
        _traceVertices = device.CreateBuffer((uint)(MaxCopies * WaveTrace.Points * Marshal.SizeOf<Vector2>()),
            BindFlags.VertexBuffer, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
        _flowConstants = Constants<FlowParams>(device);
        _traceConstants = Constants<TraceParams>(device);
        _paletteTexture = device.CreateTexture2D(new Texture2DDescription(Format.R32G32B32A32_Float,
            ClassicPresets.PaletteSize, 1, 1, 1, BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None,
            1, 0, ResourceOptionFlags.None));
        _paletteView = device.CreateShaderResourceView(_paletteTexture);
        _linearClamp = device.CreateSamplerState(SamplerDescription.LinearClamp);
        _opaque = device.CreateBlendState(BlendDescription.Opaque);
        var brightest = new BlendDescription(Blend.One, Blend.One);
        brightest.RenderTarget[0].BlendOperation = BlendOperation.Max;
        brightest.RenderTarget[0].BlendOperationAlpha = BlendOperation.Max;
        _brightest = device.CreateBlendState(brightest);
        _noCull = device.CreateRasterizerState(RasterizerDescription.CullNone);
    }

    public int Width => _current?.Width ?? 0;
    public int Height => _current?.Height ?? 0;

    public void Resize(ID3D11DeviceContext context, int width, int height)
    {
        ReleaseTargets();
        _previous = new RenderTexture(_device, width, height, FieldFormat);
        _current = new RenderTexture(_device, width, height, FieldFormat);
        context.ClearRenderTargetView(_previous.Target, new Color4(0f, 0f, 0f, 1f));
        context.ClearRenderTargetView(_current.Target, new Color4(0f, 0f, 0f, 1f));
    }

    /// <summary>Moves, blurs and fades last frame's picture into this frame's.</summary>
    /// <param name="center">Where the flow zooms and turns around, field units from the middle.</param>
    /// <param name="push">Scales how far the picture moves this frame (louder bass moves it further).</param>
    /// <param name="trails">False clears the old picture, leaving only what is drawn this frame.</param>
    public void Advance(ID3D11DeviceContext context, in Flow flow, Vector2 center, float dt, float push, bool trails)
    {
        (_previous, _current) = (_current, _previous);
        var target = _current!;
        _ripplePhase = (_ripplePhase + flow.RippleSpeed * dt) % MathF.Tau;
        float step = dt * push;
        var parameters = new FlowParams
        {
            Zoom = MathF.Exp(-flow.Zoom * step),
            Rotation = flow.Rotate * step,
            Swirl = flow.Swirl * step,
            Decay = trails ? MathF.Exp(-dt / Math.Max(0.05f, flow.TrailSeconds)) : 0f,
            Drift = flow.Drift * step,
            Ripple = flow.Ripple * step,
            RippleFrequency = flow.RippleFrequency,
            RipplePhase = _ripplePhase,
            Aspect = (float)target.Width / target.Height,
            BlurTexels = flow.Blur,
            TexelSize = new Vector2(1f / target.Width, 1f / target.Height),
            Center = center,
            Stretch = new Vector2(MathF.Exp(-flow.Stretch.X * step), MathF.Exp(-flow.Stretch.Y * step)),
            Mirror = flow.Mirror,
            MirrorMix = flow.MirrorMix
        };
        context.UpdateSubresource(in parameters, _flowConstants, 0, 0, 0, null);
        context.PSSetConstantBuffer(0, _flowConstants);
        FullScreen(context, _flow, _previous!.View, target.Target, target.Width, target.Height);
    }

    /// <summary>Draws <paramref name="copies"/> line strips of <see cref="WaveTrace.Points"/> clip-space points each
    /// into this frame's picture at <paramref name="intensity"/> brightness (0..1).</summary>
    /// <param name="points">At least <see cref="MaxCopies"/> strips long (the whole buffer is uploaded).</param>
    public void Draw(ID3D11DeviceContext context, Vector2[] points, int copies, float intensity)
    {
        if (intensity <= 0f)
            return;
        if (points.Length != MaxCopies * WaveTrace.Points || copies > MaxCopies)
            throw new ArgumentException("Points must fill the trace buffer.", nameof(points));
        var target = _current!;
        context.UpdateSubresource(points, _traceVertices, 0, 0, 0, null);

        var parameters = new TraceParams { Intensity = intensity };
        context.UpdateSubresource(in parameters, _traceConstants, 0, 0, 0, null);
        context.PSSetConstantBuffer(1, _traceConstants);
        context.OMSetRenderTargets(target.Target, null);
        context.OMSetBlendState(_brightest);
        context.RSSetState(_noCull);
        context.RSSetViewport(0, 0, target.Width, target.Height);
        context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
        context.IASetInputLayout(_traceInput);
        context.IASetVertexBuffer(0, _traceVertices, (uint)Marshal.SizeOf<Vector2>(), 0);
        context.VSSetShader(_traceVertex);
        context.PSSetShader(_tracePixel);
        for (int copy = 0; copy < copies; copy++)
            context.Draw(WaveTrace.Points, (uint)(copy * WaveTrace.Points));
    }

    /// <summary>Colors this frame's picture through <paramref name="palette"/> onto <paramref name="output"/>.</summary>
    public void Colorize(ID3D11DeviceContext context, ReadOnlySpan<Vector4> palette, ID3D11RenderTargetView output,
        int width, int height)
    {
        palette.CopyTo(_paletteUpload);
        context.UpdateSubresource(_paletteUpload, _paletteTexture, 0,
            (uint)(_paletteUpload.Length * Marshal.SizeOf<Vector4>()), 0, null);
        context.PSSetShaderResource(1, _paletteView);
        FullScreen(context, _colorize, _current!.View, output, width, height);
        context.PSUnsetShaderResources(1, 1);
    }

    public void Dispose()
    {
        ReleaseTargets();
        _noCull.Dispose();
        _brightest.Dispose();
        _opaque.Dispose();
        _linearClamp.Dispose();
        _paletteView.Dispose();
        _paletteTexture.Dispose();
        _traceConstants.Dispose();
        _flowConstants.Dispose();
        _traceVertices.Dispose();
        _traceInput.Dispose();
        _tracePixel.Dispose();
        _traceVertex.Dispose();
        _colorize.Dispose();
        _flow.Dispose();
        _fullScreen.Dispose();
    }

    private static ID3D11Buffer Constants<T>(ID3D11Device device) where T : unmanaged =>
        device.CreateBuffer((uint)Marshal.SizeOf<T>(), BindFlags.ConstantBuffer, ResourceUsage.Default,
            CpuAccessFlags.None, ResourceOptionFlags.None, 0);

    private void FullScreen(ID3D11DeviceContext context, ID3D11PixelShader shader, ID3D11ShaderResourceView source,
        ID3D11RenderTargetView target, int width, int height)
    {
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.IASetInputLayout(null);
        context.VSSetShader(_fullScreen);
        context.RSSetState(_noCull);
        context.RSSetViewport(0, 0, width, height);
        context.OMSetBlendState(_opaque);
        context.OMSetRenderTargets(target, null);
        context.PSSetShader(shader);
        context.PSSetSampler(0, _linearClamp);
        context.PSSetShaderResource(0, source);
        context.Draw(3, 0);
        context.PSUnsetShaderResources(0, 1);
    }

    private void ReleaseTargets()
    {
        _previous?.Dispose();
        _current?.Dispose();
        (_previous, _current) = (null, null);
    }
}
