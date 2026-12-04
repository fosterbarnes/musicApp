using System;
using System.Runtime.InteropServices;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DFactoryType = Vortice.Direct2D1.FactoryType;
using DWriteFactoryType = Vortice.DirectWrite.FactoryType;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace musicApp.Visualizer;

/// <summary>
/// D3D11 device and flip-model swap chain for one window, plus Direct2D/DirectWrite on the same back buffer for
/// text. Render thread only. Throws <see cref="DeviceLostException"/> when the GPU resets; build a new one.
/// </summary>
internal sealed class GpuSurface : IDisposable
{
    private const int StatusOccluded = 0x087A0001;
    private const Format BackBufferFormat = Format.B8G8R8A8_UNorm;
    private const float TextSizeDip = 13f;
    private const float TrackTextSizeDip = 15f;
    private const float MarginDip = 16f;

    private static readonly FeatureLevel[] FeatureLevels =
        { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };

    private readonly IntPtr _hwnd;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGISwapChain1 _swapChain;
    private readonly ID2D1Factory1 _d2dFactory;
    private readonly ID2D1DeviceContext _d2d;
    private readonly IDWriteFactory _dwrite;
    private ID3D11RenderTargetView? _renderTarget;
    private ID2D1Bitmap1? _textTarget;
    private ID2D1SolidColorBrush? _textBrush;
    private ID2D1SolidColorBrush? _shadowBrush;
    private IDWriteTextFormat? _textFormat;
    private IDWriteTextFormat? _trackFormat;
    private uint _dpi;

    public GpuSurface(IntPtr hwnd, Color4 textColor)
    {
        _hwnd = hwnd;
        TextColor = textColor;
        var (width, height) = ClientSize(hwnd);
        (Width, Height) = (Math.Max(1, width), Math.Max(1, height)); // the layout pass may not have sized it yet

        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevels,
            out _device, out _context).CheckError();

        using (var factory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false))
        {
            var description = new SwapChainDescription1
            {
                Width = (uint)Width,
                Height = (uint)Height,
                Format = BackBufferFormat,
                BufferCount = 2,
                BufferUsage = Usage.RenderTargetOutput,
                SampleDescription = new SampleDescription(1, 0),
                SwapEffect = SwapEffect.FlipDiscard,
                Scaling = Scaling.Stretch,
                AlphaMode = Vortice.DXGI.AlphaMode.Ignore
            };
            _swapChain = factory.CreateSwapChainForHwnd(_device, hwnd, description);
            factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter);
        }

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(D2DFactoryType.SingleThreaded);
        using (var dxgiDevice = _device.QueryInterface<IDXGIDevice>())
        using (var d2dDevice = _d2dFactory.CreateDevice(dxgiDevice))
            _d2d = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _dwrite = DWrite.DWriteCreateFactory<IDWriteFactory>(DWriteFactoryType.Shared);

        CreateTargets();
    }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public float DpiScale => _dpi / 96f;
    public Color4 TextColor { get; }
    public ID3D11Device Device => _device;
    public ID3D11DeviceContext Context => _context;
    public ID3D11RenderTargetView BackBuffer => _renderTarget!;

    /// <summary>Matches the back buffer to the window. False while the window has no area (minimized).</summary>
    public bool Fit()
    {
        var (width, height) = ClientSize(_hwnd);
        if (width == 0 || height == 0)
            return false;
        if (width == Width && height == Height && GetDpiForWindow(_hwnd) == _dpi)
            return true;

        ReleaseTargets();
        Check(_swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None));
        (Width, Height) = (width, height);
        CreateTargets();
        return true;
    }

    /// <summary>
    /// Draws <paramref name="topLeft"/> and <paramref name="bottomLeft"/> (at <paramref name="bottomOpacity"/>) over
    /// the finished frame and shows it. False while occluded.
    /// </summary>
    public bool Present(string topLeft, string bottomLeft, float bottomOpacity)
    {
        if (topLeft.Length > 0 || bottomLeft.Length > 0)
        {
            float scale = DpiScale;
            _d2d.BeginDraw();
            if (topLeft.Length > 0)
                _d2d.DrawText(topLeft, _textFormat!, new Rect(12 * scale, 8 * scale, 240 * scale, 32 * scale),
                    _textBrush!);
            if (bottomLeft.Length > 0)
            {
                // The palette can be white where the text sits, so a soft dark copy goes underneath.
                float margin = MarginDip * scale;
                var area = new Rect(margin, margin, Width - 2 * margin, Height - 2 * margin);
                var shadow = new Rect(area.X + scale, area.Y + scale, area.Width, area.Height);
                _shadowBrush!.Opacity = 0.7f * bottomOpacity;
                _textBrush!.Opacity = bottomOpacity;
                _d2d.DrawText(bottomLeft, _trackFormat!, shadow, _shadowBrush);
                _d2d.DrawText(bottomLeft, _trackFormat!, area, _textBrush);
                _textBrush.Opacity = 1f;
            }
            Check(_d2d.EndDraw());
        }

        var result = _swapChain.Present(1, PresentFlags.None);
        if (result.Code == StatusOccluded)
            return false;
        Check(result);
        return true;
    }

    public void Dispose()
    {
        ReleaseTargets();
        _dwrite.Dispose();
        _d2d.Dispose();
        _d2dFactory.Dispose();
        _swapChain.Dispose();
        _context.ClearState();
        _context.Dispose();
        _device.Dispose();
    }

    private void CreateTargets()
    {
        _dpi = GetDpiForWindow(_hwnd);
        using (var backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0))
            _renderTarget = _device.CreateRenderTargetView(backBuffer);

        // Direct2D works in pixels here (96 dpi bitmap); the text size scales with the window's dpi instead.
        using (var surface = _swapChain.GetBuffer<IDXGISurface>(0))
            _textTarget = _d2d.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
                new PixelFormat(BackBufferFormat, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96,
                BitmapOptions.Target | BitmapOptions.CannotDraw));
        _d2d.Target = _textTarget;
        _textBrush = _d2d.CreateSolidColorBrush(TextColor);
        _shadowBrush = _d2d.CreateSolidColorBrush(new Color4(0f, 0f, 0f, 1f));
        _textFormat = _dwrite.CreateTextFormat("Segoe UI", TextSizeDip * _dpi / 96f);
        _trackFormat = _dwrite.CreateTextFormat("Segoe UI", TrackTextSizeDip * _dpi / 96f);
        _trackFormat.ParagraphAlignment = ParagraphAlignment.Far; // bottom of the area
    }

    private void ReleaseTargets()
    {
        _d2d.Target = null;
        _trackFormat?.Dispose();
        _textFormat?.Dispose();
        _shadowBrush?.Dispose();
        _textBrush?.Dispose();
        _textTarget?.Dispose();
        _renderTarget?.Dispose();
        (_trackFormat, _textFormat, _shadowBrush, _textBrush, _textTarget, _renderTarget) =
            (null, null, null, null, null, null);
    }

    // Device loss is expected (driver update, GPU reset); anything else is a real failure.
    private static void Check(SharpGen.Runtime.Result result)
    {
        if (result == Vortice.DXGI.ResultCode.DeviceRemoved || result == Vortice.DXGI.ResultCode.DeviceReset ||
            result == Vortice.Direct2D1.ResultCode.RecreateTarget)
            throw new DeviceLostException();
        result.CheckError();
    }

    private static (int Width, int Height) ClientSize(IntPtr hwnd)
    {
        GetClientRect(hwnd, out var rect);
        return (Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}

internal sealed class DeviceLostException : Exception
{
}
