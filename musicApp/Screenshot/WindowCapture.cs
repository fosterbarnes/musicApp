using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace musicApp.Screenshot;

/// <summary>
/// Grabs a window as an image without it being on screen or in front: from the window's composited pixels
/// (what the screen would show) or rendered again by WPF. Neither includes popups, which are separate windows.
/// </summary>
internal static class WindowCapture
{
    /// <summary>The window's own composited pixels at monitor scale, Direct3D content included. Works while the
    /// window is covered, not while minimized or fully off screen (Windows does not draw it then).</summary>
    public static BitmapSource FromWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var outer))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetWindowRect failed.");
        // Extended frame bounds skip the invisible resize borders that the window rect includes on Windows 10.
        var hr = DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT visible, Marshal.SizeOf<RECT>());
        if (hr != 0)
            throw new Win32Exception(hr, "DwmGetWindowAttribute failed.");

        int w = outer.Right - outer.Left, h = outer.Bottom - outer.Top;
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(mem, bmp);
        try
        {
            if (!PrintWindow(hwnd, mem, PW_RENDERFULLCONTENT))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "PrintWindow failed.");
            SelectObject(mem, old);
            var crop = new Int32Rect(visible.Left - outer.Left, visible.Top - outer.Top,
                visible.Right - visible.Left, visible.Bottom - visible.Top);
            var image = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, crop, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>WPF content rendered at <paramref name="scale"/> (1 = one pixel per DIP). No native title bar
    /// or Direct3D surfaces.</summary>
    public static BitmapSource Rendered(Window window, double scale)
    {
        var w = (int)Math.Round(window.ActualWidth * scale);
        var h = (int)Math.Round(window.ActualHeight * scale);
        var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(window);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Share of pixels that differ; 1 when the sizes differ.</summary>
    public static double DiffFraction(BitmapSource a, BitmapSource b)
    {
        if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight)
            return 1;
        var pa = Pixels(a);
        var pb = Pixels(b);
        int diff = 0;
        for (int i = 0; i < pa.Length; i++)
            if (pa[i] != pb[i])
                diff++;
        return (double)diff / pa.Length;
    }

    public static bool IsBlank(BitmapSource image)
    {
        var px = Pixels(image);
        return Array.TrueForAll(px, p => p == px[0]);
    }

    /// <summary>Bottom of the z-order without activating; before the first show it opens there.</summary>
    public static void SendToBack(Window window) =>
        SetWindowPos(new WindowInteropHelper(window).Handle, HWND_BOTTOM, 0, 0, 0, 0,
            SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);

    public static void SavePng(BitmapSource image, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private static int[] Pixels(BitmapSource source)
    {
        var bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var px = new int[bgra.PixelWidth * bgra.PixelHeight];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        return px;
    }

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint PW_RENDERFULLCONTENT = 2;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr dc);
}
