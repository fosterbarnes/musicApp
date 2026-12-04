using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace musicApp.Visualizer;

/// <summary>
/// The Julia zoom on the GPU: each frame every pixel of the field runs the escape loop and blends with last frame's
/// picture (moved to follow the camera), then the field is scaled onto the back buffer. Two field textures take
/// turns as this frame and last frame. Render thread only.
/// </summary>
internal sealed class JuliaField : IDisposable
{
    private const Format FieldFormat = Format.R16G16B16A16_Float;

    /// <summary>Julia.hlsl's JuliaParams, register for register.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Params
    {
        public Vector2 C, Scale;
        public Vector2 Offset, Jitter;
        public Vector2 ReprojectRatio, ReprojectShift;
        public Vector2 FieldSize;
        public float Aspect;
        public uint Period;
        public uint MaxIterations;
        public float Density, PaletteShift, EdgeWidth;
        public float Exposure, Halo, History, WaveDepth;
        public float WaveGlow, FrontWidth, Padding0, Padding1;
        public Vector4 Fronts;
        public Vector4 FrontStrengths;
        public Vector4 Ref0, Ref1, Ref2, Ref3;

        public void SetReference(ReadOnlySpan<Vector2> points)
        {
            Span<Vector2> all = stackalloc Vector2[JuliaMath.MaxPeriod];
            points[..Math.Min(points.Length, all.Length)].CopyTo(all);
            (Ref0, Ref1, Ref2, Ref3) = (Row(all[0], all[1]), Row(all[2], all[3]), Row(all[4], all[5]), Row(all[6], all[7]));
        }

        private static Vector4 Row(Vector2 a, Vector2 b) => new(a.X, a.Y, b.X, b.Y);
    }

    private const int PaletteRows = ClassicPresets.PaletteSize;
    private const int WaveRows = WaveTrace.Points / 4;

    private readonly ID3D11Device _device;
    private readonly ID3D11VertexShader _fullScreen;
    private readonly ID3D11PixelShader _julia;
    private readonly ID3D11PixelShader _present;
    private readonly ID3D11Buffer _params;
    private readonly ID3D11Buffer _tables;
    private readonly ID3D11SamplerState _linear;
    private readonly ID3D11BlendState _opaque;
    private readonly ID3D11RasterizerState _noCull;
    private readonly Vector4[] _tableUpload = new Vector4[PaletteRows + WaveRows];
    private RenderTexture? _previous;
    private RenderTexture? _current;

    public JuliaField(ID3D11Device device)
    {
        _device = device;
        _fullScreen = device.CreateVertexShader(ShaderLibrary.Get(ShaderLibrary.Julia, "FullScreenVS", "vs_4_0").Span);
        _julia = device.CreatePixelShader(ShaderLibrary.Get(ShaderLibrary.Julia, "JuliaPS", "ps_4_0").Span);
        _present = device.CreatePixelShader(ShaderLibrary.Get(ShaderLibrary.Julia, "PresentPS", "ps_4_0").Span);
        _params = Constants((uint)Marshal.SizeOf<Params>());
        _tables = Constants((uint)(_tableUpload.Length * 16));
        _linear = device.CreateSamplerState(SamplerDescription.LinearClamp);
        _opaque = device.CreateBlendState(BlendDescription.Opaque);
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

    /// <summary>Draws this frame into the field, over last frame's picture.</summary>
    public void Render(ID3D11DeviceContext context, Params parameters, ReadOnlySpan<Vector4> palette,
        ReadOnlySpan<float> wave)
    {
        (_previous, _current) = (_current, _previous);
        var target = _current!;
        parameters.FieldSize = new Vector2(target.Width, target.Height);
        parameters.Aspect = (float)target.Width / target.Height;
        palette[..PaletteRows].CopyTo(_tableUpload);
        MemoryMarshal.Cast<float, Vector4>(wave[..(WaveRows * 4)]).CopyTo(_tableUpload.AsSpan(PaletteRows));
        context.UpdateSubresource(in parameters, _params, 0, 0, 0, null);
        context.UpdateSubresource(_tableUpload, _tables, 0, 0, 0, null);
        context.PSSetConstantBuffer(0, _params);
        context.PSSetConstantBuffer(1, _tables);
        FullScreen(context, _julia, _previous!.View, target.Target, target.Width, target.Height);
    }

    /// <summary>Scales the field onto <paramref name="output"/>.</summary>
    public void Present(ID3D11DeviceContext context, ID3D11RenderTargetView output, int width, int height) =>
        FullScreen(context, _present, _current!.View, output, width, height);

    public void Dispose()
    {
        ReleaseTargets();
        _noCull.Dispose();
        _opaque.Dispose();
        _linear.Dispose();
        _tables.Dispose();
        _params.Dispose();
        _present.Dispose();
        _julia.Dispose();
        _fullScreen.Dispose();
    }

    private ID3D11Buffer Constants(uint size) => _device.CreateBuffer(size, BindFlags.ConstantBuffer,
        ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);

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
        context.PSSetSampler(0, _linear);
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
