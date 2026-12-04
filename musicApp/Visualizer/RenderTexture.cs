using System;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace musicApp.Visualizer;

/// <summary>A texture the GPU can both draw into and sample from.</summary>
internal sealed class RenderTexture : IDisposable
{
    private readonly ID3D11Texture2D _texture;

    public RenderTexture(ID3D11Device device, int width, int height, Format format)
    {
        Width = width;
        Height = height;
        _texture = device.CreateTexture2D(new Texture2DDescription(format, (uint)width, (uint)height, 1, 1,
            BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0,
            ResourceOptionFlags.None));
        Target = device.CreateRenderTargetView(_texture);
        View = device.CreateShaderResourceView(_texture);
    }

    public int Width { get; }
    public int Height { get; }
    public ID3D11RenderTargetView Target { get; }
    public ID3D11ShaderResourceView View { get; }

    public void Dispose()
    {
        View.Dispose();
        Target.Dispose();
        _texture.Dispose();
    }
}
