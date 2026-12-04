using System;
using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using musicApp.Playback;

namespace musicApp.Visualizer;

/// <summary>
/// Child window the renderer draws into from its own thread. WPF content cannot draw over it (airspace), so any
/// text on top comes from the renderer.
/// </summary>
public sealed class VisualizerHost : HwndHost
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WmNcHitTest = 0x0084;
    private const int HtTransparent = -1;

    private readonly Player _player;
    private readonly VisualizerStyle _style;
    private Vector3[]? _albumColors;
    private string _trackInfo;
    private VisualizerOptions _options;
    private VisualizerRenderer? _renderer;

    public VisualizerHost(Player player, VisualizerStyle style, Vector3[]? albumColors, string trackInfo,
        VisualizerOptions options)
    {
        _player = player;
        _style = style;
        _albumColors = albumColors;
        _trackInfo = trackInfo;
        _options = options;
    }

    public void SetOptions(VisualizerOptions options)
    {
        _options = options;
        _renderer?.SetOptions(options);
    }

    /// <summary>Raised on the UI thread when rendering stops for good.</summary>
    public event Action<Exception>? Failed;

    /// <summary>The new song's cover colors (null for none) and its title, artist and album lines.</summary>
    public void SetTrack(Vector3[]? albumColors, string trackInfo)
    {
        (_albumColors, _trackInfo) = (albumColors, trackInfo);
        _renderer?.SetAlbumColors(albumColors);
        _renderer?.SetTrackInfo(trackInfo);
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        IntPtr hwnd = CreateWindowEx(0, "static", string.Empty, WsChild | WsVisible, 0, 0, 1, 1,
            hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var dispatcher = Dispatcher;
        _renderer = new VisualizerRenderer(hwnd, _style, _player.VisualizerSamples, () => _player.OutputLatency,
            _albumColors, _trackInfo, _options);
        _renderer.Failed += ex => dispatcher.BeginInvoke(() => Failed?.Invoke(ex), DispatcherPriority.Normal);
        _renderer.Start();
        return new HandleRef(this, hwnd);
    }

    // Mouse input falls through to the WPF window behind, so double-click and cursor hiding work over the picture.
    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmNcHitTest)
        {
            handled = true;
            return new IntPtr(HtTransparent);
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _renderer?.Dispose(); // joins the render thread before its window goes away
        _renderer = null;
        DestroyWindow(hwnd.Handle);
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);
}
