using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace musicApp.Visualizer;

/// <summary>
/// The fractal visualizer on the GPU. Each frame: walkers play the chaos game in a compute shader and record where
/// they land, last frame's counts flow and fade into the other count texture, the landings are added on top as
/// single pixels (color and count), and the counts are tone mapped onto the back buffer. Render thread only.
/// </summary>
internal sealed class FlameField : IDisposable
{
    public const int MaxWalkers = 1 << 18; // buffers are sized for this; a lower quality runs fewer
    public const int Steps = 16;

    private const int GroupSize = 256; // numthreads in IterateCS
    private const int MaxBands = 64;
    private const Format AccumFormat = Format.R32G32B32A32_Float; // counts climb past what 16-bit floats can add to

    [StructLayout(LayoutKind.Sequential)]
    private struct IterateParams
    {
        public uint WalkerCount, Steps, XformCount, FinalOn;
        public Vector2 Center, CameraTurn;
        public float CameraScale, Aspect, WaveAmp, SpectrumAmp;
        public float ColorShift;
        public uint WaveCount, BandCount, Seed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlowParams
    {
        public float Zoom, Turn, Decay, Aspect;
        public Vector2 AccumSize, Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ToneParams
    {
        public float DensityScale, Brightness, Gamma, Vibrancy;
        public float Highlight, SoftRadius;
        public Vector2 AccumSize;
        public Vector3 Background;
        public float GammaThreshold;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11ComputeShader _iterate;
    private readonly ID3D11VertexShader _pointVertex;
    private readonly ID3D11PixelShader _pointPixel;
    private readonly ID3D11VertexShader _fullScreen;
    private readonly ID3D11PixelShader _flow;
    private readonly ID3D11PixelShader _tone;
    private readonly ID3D11Buffer _walkers;
    private readonly ID3D11UnorderedAccessView _walkersAccess;
    private readonly ID3D11Buffer _points;
    private readonly ID3D11UnorderedAccessView _pointsAccess;
    private readonly ID3D11ShaderResourceView _pointsView;
    private readonly ID3D11Buffer _xforms;
    private readonly ID3D11ShaderResourceView _xformsView;
    private readonly ID3D11Buffer _palette;
    private readonly ID3D11ShaderResourceView _paletteView;
    private readonly ID3D11Buffer _wave;
    private readonly ID3D11ShaderResourceView _waveView;
    private readonly ID3D11Buffer _bands;
    private readonly ID3D11ShaderResourceView _bandsView;
    private readonly ID3D11Buffer _iterateConstants;
    private readonly ID3D11Buffer _flowConstants;
    private readonly ID3D11Buffer _toneConstants;
    private readonly ID3D11BlendState _opaque;
    private readonly ID3D11BlendState _additive;
    private readonly ID3D11RasterizerState _noCull;
    private readonly FlameXformGpu[] _xformUpload = new FlameXformGpu[FlameGenome.MaxXforms + 1];
    private readonly Vector4[] _paletteUpload = new Vector4[ClassicPresets.PaletteSize];
    private readonly float[] _waveUpload = new float[WaveTrace.Points];
    private readonly float[] _bandUpload = new float[MaxBands];
    private RenderTexture? _previous;
    private RenderTexture? _current;
    private uint _seed;

    public FlameField(ID3D11Device device, ID3D11DeviceContext context)
    {
        if (device.FeatureLevel < FeatureLevel.Level_11_0)
            throw new NotSupportedException("The fractal visualizer needs a Direct3D 11 graphics card.");
        _device = device;
        _iterate = device.CreateComputeShader(Code("IterateCS", "cs_5_0"));
        _pointVertex = device.CreateVertexShader(Code("PointVS", "vs_5_0"));
        _pointPixel = device.CreatePixelShader(Code("PointPS", "ps_5_0"));
        _fullScreen = device.CreateVertexShader(Code("FullScreenVS", "vs_5_0"));
        _flow = device.CreatePixelShader(Code("FlowPS", "ps_5_0"));
        _tone = device.CreatePixelShader(Code("TonePS", "ps_5_0"));

        _walkers = Structured(device, MaxWalkers, 16, BindFlags.UnorderedAccess);
        _walkersAccess = device.CreateUnorderedAccessView(_walkers);
        _points = Structured(device, MaxWalkers * Steps, 16, BindFlags.UnorderedAccess | BindFlags.ShaderResource);
        _pointsAccess = device.CreateUnorderedAccessView(_points);
        _pointsView = device.CreateShaderResourceView(_points);
        _xforms = Structured(device, _xformUpload.Length, Marshal.SizeOf<FlameXformGpu>(), BindFlags.ShaderResource);
        _xformsView = device.CreateShaderResourceView(_xforms);
        _palette = Structured(device, _paletteUpload.Length, 16, BindFlags.ShaderResource);
        _paletteView = device.CreateShaderResourceView(_palette);
        _wave = Structured(device, _waveUpload.Length, 4, BindFlags.ShaderResource);
        _waveView = device.CreateShaderResourceView(_wave);
        _bands = Structured(device, MaxBands, 4, BindFlags.ShaderResource);
        _bandsView = device.CreateShaderResourceView(_bands);
        _iterateConstants = Constants<IterateParams>(device);
        _flowConstants = Constants<FlowParams>(device);
        _toneConstants = Constants<ToneParams>(device);

        _opaque = device.CreateBlendState(BlendDescription.Opaque);
        _additive = device.CreateBlendState(new BlendDescription(Blend.One, Blend.One));
        _noCull = device.CreateRasterizerState(RasterizerDescription.CullNone);

        context.ClearUnorderedAccessView(_walkersAccess, new Int4(0)); // random state 0 = a fresh walker
    }

    public int Width => _current?.Width ?? 0;
    public int Height => _current?.Height ?? 0;

    public void Resize(ID3D11DeviceContext context, int width, int height)
    {
        ReleaseTargets();
        _previous = new RenderTexture(_device, width, height, AccumFormat);
        _current = new RenderTexture(_device, width, height, AccumFormat);
        context.ClearRenderTargetView(_previous.Target, new Color4(0f, 0f, 0f, 0f));
        context.ClearRenderTargetView(_current.Target, new Color4(0f, 0f, 0f, 0f));
    }

    /// <summary>Plays the chaos game: the first <paramref name="walkers"/> walkers take <see cref="Steps"/> hops each
    /// and record every landing.</summary>
    /// <param name="cameraScale">Flame units to clip-space height.</param>
    public void Iterate(ID3D11DeviceContext context, int walkers, FractalDirector director, float cameraScale, float aspect,
        ReadOnlySpan<float> wave, ReadOnlySpan<float> bands, float waveAmp, float spectrumAmp)
    {
        director.Xforms.CopyTo(_xformUpload);
        context.UpdateSubresource(_xformUpload, _xforms, 0, 0, 0, null);
        wave.CopyTo(_waveUpload);
        context.UpdateSubresource(_waveUpload, _wave, 0, 0, 0, null);
        int bandCount = Math.Min(bands.Length, MaxBands);
        bands[..bandCount].CopyTo(_bandUpload);
        context.UpdateSubresource(_bandUpload, _bands, 0, 0, 0, null);

        var parameters = new IterateParams
        {
            WalkerCount = (uint)walkers,
            Steps = Steps,
            XformCount = (uint)director.XformCount,
            FinalOn = director.HasFinal ? 1u : 0u,
            Center = director.Center,
            CameraTurn = new Vector2(MathF.Cos(director.CameraAngle), MathF.Sin(director.CameraAngle)),
            CameraScale = cameraScale,
            Aspect = aspect,
            WaveAmp = waveAmp,
            SpectrumAmp = spectrumAmp,
            ColorShift = director.ColorShift,
            WaveCount = (uint)_waveUpload.Length,
            BandCount = (uint)Math.Max(1, bandCount),
            Seed = ++_seed
        };
        context.UpdateSubresource(in parameters, _iterateConstants, 0, 0, 0, null);

        context.CSSetShader(_iterate);
        context.CSSetConstantBuffer(0, _iterateConstants);
        context.CSSetShaderResource(0, _xformsView);
        context.CSSetShaderResource(1, _waveView);
        context.CSSetShaderResource(2, _bandsView);
        context.CSSetUnorderedAccessView(0, _walkersAccess);
        context.CSSetUnorderedAccessView(1, _pointsAccess);
        context.Dispatch((uint)(walkers + GroupSize - 1) / GroupSize, 1, 1);
        context.CSUnsetUnorderedAccessView(0);
        context.CSUnsetUnorderedAccessView(1);
        context.CSUnsetShaderResources(0, 3);
    }

    /// <summary>Moves last frame's counts into this frame's: zoomed (below 1 streams outward), turned, faded.</summary>
    public void Flow(ID3D11DeviceContext context, float zoom, float turn, float decay)
    {
        (_previous, _current) = (_current, _previous);
        var target = _current!;
        var parameters = new FlowParams
        {
            Zoom = zoom,
            Turn = turn,
            Decay = decay,
            Aspect = (float)target.Width / target.Height,
            AccumSize = new Vector2(target.Width, target.Height)
        };
        context.UpdateSubresource(in parameters, _flowConstants, 0, 0, 0, null);
        context.PSSetConstantBuffer(1, _flowConstants);
        FullScreen(context, _flow, _previous!.View, target.Target, target.Width, target.Height);
    }

    /// <summary>Adds the landings of the first <paramref name="walkers"/> walkers to the counts, colored through
    /// <paramref name="palette"/>.</summary>
    public void Splat(ID3D11DeviceContext context, int walkers, ReadOnlySpan<Vector4> palette)
    {
        var target = _current!;
        palette.CopyTo(_paletteUpload);
        context.UpdateSubresource(_paletteUpload, _palette, 0, 0, 0, null);
        context.IASetPrimitiveTopology(PrimitiveTopology.PointList);
        context.IASetInputLayout(null);
        context.VSSetShader(_pointVertex);
        context.VSSetConstantBuffer(0, _iterateConstants);
        context.VSSetShaderResource(3, _pointsView);
        context.VSSetShaderResource(4, _paletteView);
        context.PSSetShader(_pointPixel);
        context.RSSetState(_noCull);
        context.RSSetViewport(0, 0, target.Width, target.Height);
        context.OMSetBlendState(_additive);
        context.OMSetRenderTargets(target.Target, null);
        context.Draw((uint)(walkers * Steps), 0);
        context.VSUnsetShaderResources(3, 2);
    }

    /// <summary>Turns the counts into the finished picture on <paramref name="output"/>.</summary>
    public void Tone(ID3D11DeviceContext context, ToneParams parameters, ID3D11RenderTargetView output, int width,
        int height)
    {
        parameters.AccumSize = new Vector2(_current!.Width, _current.Height);
        context.UpdateSubresource(in parameters, _toneConstants, 0, 0, 0, null);
        context.PSSetConstantBuffer(2, _toneConstants);
        FullScreen(context, _tone, _current.View, output, width, height);
    }

    public void Dispose()
    {
        ReleaseTargets();
        _noCull.Dispose();
        _additive.Dispose();
        _opaque.Dispose();
        _toneConstants.Dispose();
        _flowConstants.Dispose();
        _iterateConstants.Dispose();
        _bandsView.Dispose();
        _bands.Dispose();
        _waveView.Dispose();
        _wave.Dispose();
        _paletteView.Dispose();
        _palette.Dispose();
        _xformsView.Dispose();
        _xforms.Dispose();
        _pointsView.Dispose();
        _pointsAccess.Dispose();
        _points.Dispose();
        _walkersAccess.Dispose();
        _walkers.Dispose();
        _tone.Dispose();
        _flow.Dispose();
        _fullScreen.Dispose();
        _pointPixel.Dispose();
        _pointVertex.Dispose();
        _iterate.Dispose();
    }

    private static ReadOnlySpan<byte> Code(string entryPoint, string profile) =>
        ShaderLibrary.Get(ShaderLibrary.Fractal, entryPoint, profile).Span;

    private static ID3D11Buffer Structured(ID3D11Device device, int count, int stride, BindFlags bind) =>
        device.CreateBuffer((uint)(count * stride), bind, ResourceUsage.Default, CpuAccessFlags.None,
            ResourceOptionFlags.BufferStructured, (uint)stride);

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
        context.PSSetShaderResource(5, source);
        context.Draw(3, 0);
        context.PSUnsetShaderResources(5, 1);
    }

    private void ReleaseTargets()
    {
        _previous?.Dispose();
        _current?.Dispose();
        (_previous, _current) = (null, null);
    }
}
