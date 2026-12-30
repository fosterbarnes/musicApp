using System;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using musicApp.Helpers;
using musicApp.Playback;

namespace musicApp.Visualizer;

public sealed class VisualizerWindow : Window
{
    private const int ArtSamplePixels = 64; // plenty for a handful of colors
    private static readonly TimeSpan CursorIdle = TimeSpan.FromSeconds(2);

    private readonly VisualizerHost _host;
    private readonly DispatcherTimer _cursorTimer;
    private Point _lastMouse;

    public VisualizerWindow(Player player, VisualizerStyle style, VisualizerOptions options)
    {
        Kind = style;
        Title = style switch
        {
            VisualizerStyle.Fractal => "Fractal Visualizer",
            VisualizerStyle.Julia => "Julia Zoom",
            _ => "Visualizer"
        };
        Width = 960;
        Height = 540;
        MinWidth = 320;
        MinHeight = 180;
        Background = Brushes.Black;

        _host = new VisualizerHost(player, style, CoverColors(player.CurrentTrack), TrackInfo(player.CurrentTrack),
            options);
        _host.Failed += OnRenderFailed;
        Content = _host;

        _cursorTimer = new DispatcherTimer { Interval = CursorIdle };
        _cursorTimer.Tick += (_, _) =>
        {
            _cursorTimer.Stop();
            if (IsFullScreen)
                Cursor = Cursors.None;
        };

        player.TrackChanged += OnTrackChanged;
        Closed += (_, _) =>
        {
            player.TrackChanged -= OnTrackChanged;
            _cursorTimer.Stop();
            // Closing a window only parks a hosted child window: its render thread and GPU memory stay until this.
            _host.Dispose();
        };
    }

    /// <summary>Raised on the UI thread when the GPU could not be used; the window has closed itself.</summary>
    public event Action<Exception>? RenderFailed;

    public bool IsFullScreen { get; private set; }

    public VisualizerStyle Kind { get; }

    public void SetOptions(VisualizerOptions options) => _host.SetOptions(options);

    /// <summary>Borderless over the whole monitor, taskbar included; the windowed bounds come back on exit.</summary>
    public void SetFullScreen(bool fullScreen)
    {
        if (fullScreen == IsFullScreen)
            return;
        IsFullScreen = fullScreen;
        if (fullScreen)
        {
            WindowState = WindowState.Normal; // a maximized window keeps its frame unless it re-maximizes
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _cursorTimer.Start();
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = WindowState.Normal;
            _cursorTimer.Stop();
            ClearValue(CursorProperty);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F11:
                SetFullScreen(!IsFullScreen);
                e.Handled = true;
                break;
            case Key.Escape when IsFullScreen:
                SetFullScreen(false);
                e.Handled = true;
                break;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDoubleClick(MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            SetFullScreen(!IsFullScreen);
            e.Handled = true;
        }
        base.OnMouseDoubleClick(e);
    }

    // Windows sends mouse moves for clicks and window changes too; only real movement brings the cursor back.
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var position = e.GetPosition(this);
        if (position != _lastMouse)
        {
            _lastMouse = position;
            ClearValue(CursorProperty);
            if (IsFullScreen)
            {
                _cursorTimer.Stop();
                _cursorTimer.Start();
            }
        }
        base.OnMouseMove(e);
    }

    private void OnTrackChanged(Song? track) => _host.SetTrack(CoverColors(track), TrackInfo(track));

    private static string TrackInfo(Song? track) => track == null
        ? string.Empty
        : string.Join('\n', new[] { track.Title, track.Artist, track.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));

    // Null when there is no cover or it is black and white: the built-in palettes cover that.
    private static Vector3[]? CoverColors(Song? track)
    {
        if (track == null || AlbumArtLoader.LoadAlbumArt(track, ArtSamplePixels) is not { } art)
            return null;

        var bgra = new FormatConvertedBitmap(art, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return PaletteExtractor.Extract(pixels, bgra.PixelWidth, bgra.PixelHeight, stride);
    }

    private void OnRenderFailed(Exception ex)
    {
        Close();
        RenderFailed?.Invoke(ex);
    }

}
