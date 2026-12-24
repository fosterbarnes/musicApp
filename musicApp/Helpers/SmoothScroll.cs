using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace musicApp.Helpers;

/// <summary>
/// Glides wheel scrolling over a few frames instead of jumping (Settings > Theme/UI > Scrolling). Works on viewers
/// that scroll in pixels; lists that scroll by item keep the WPF behavior.
/// </summary>
public static class SmoothScroll
{
    /// <summary>Pixels per wheel unit: 48 per notch, the same distance as a plain WPF viewer.</summary>
    public const double DeltaScale = 0.4;

    // Time to cover ~63% of what is left.
    private const double TimeConstantSeconds = 0.07;
    private const double MinFrameSeconds = 0.001;
    private const double MaxFrameSeconds = 0.05;
    private const double OffsetTolerance = 2;
    private const int MaxPendingFrames = 5;

    private sealed class Glide(ScrollViewer viewer)
    {
        public ScrollViewer Viewer { get; } = viewer;
        public double Remaining;
        public double From;
        public double? Expected;
        public double Extent;
        public int PendingFrames;
    }

    private static readonly List<Glide> _glides = new();
    private static TimeSpan _lastFrame;
    private static bool _registered;

    public static bool Enabled { get; set; } = true;

    /// <summary>Covers every viewer without its own wheel handling (Settings, Info, the artist and playlist names).</summary>
    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent,
            new MouseWheelEventHandler(OnMouseWheel));
    }

    /// <summary>Glides by <paramref name="distance"/> pixels (positive is down), adding to a glide still running.</summary>
    public static void ScrollBy(ScrollViewer viewer, double distance)
    {
        var glide = _glides.Find(g => ReferenceEquals(g.Viewer, viewer));
        double remaining = glide?.Remaining ?? 0;
        if (Math.Sign(remaining) != Math.Sign(distance))
            remaining = 0; // turning around answers at once
        remaining = Clamp(viewer, remaining + distance);
        if (remaining == 0)
        {
            if (glide != null)
                Remove(glide);
            return;
        }

        if (glide == null)
        {
            glide = new Glide(viewer);
            _glides.Add(glide);
            if (_glides.Count == 1)
            {
                _lastFrame = TimeSpan.Zero;
                CompositionTarget.Rendering += OnRendering;
            }
        }
        glide.Remaining = remaining;
    }

    /// <summary>Ends a running glide; call before scrolling a viewer to a set place.</summary>
    public static void Stop(ScrollViewer viewer)
    {
        if (_glides.Find(g => ReferenceEquals(g.Viewer, viewer)) is { } glide)
            Remove(glide);
    }

    private static void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Enabled || e.Handled || sender is not ScrollViewer viewer || !CanGlide(viewer))
            return;
        ScrollBy(viewer, -e.Delta * DeltaScale);
        e.Handled = true;
    }

    private static bool CanGlide(ScrollViewer viewer)
    {
        if (viewer.ScrollableHeight <= 0 || viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled)
            return false;
        // Text boxes scroll their own viewer, and pass the wheel on when there is nothing to scroll.
        if (viewer.TemplatedParent is TextBoxBase or PasswordBox)
            return false;
        return !viewer.CanContentScroll ||
               viewer.TemplatedParent is ItemsControl list && VirtualizingPanel.GetScrollUnit(list) == ScrollUnit.Pixel;
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        // Rendering can fire more than once for a frame, with times that differ by a fraction of a millisecond.
        var now = ((RenderingEventArgs)e).RenderingTime;
        if ((now - _lastFrame).Duration().TotalSeconds < MinFrameSeconds)
            return;
        double seconds = _lastFrame == TimeSpan.Zero ? 1d / 60 : Math.Min((now - _lastFrame).TotalSeconds, MaxFrameSeconds);
        _lastFrame = now;

        for (int i = _glides.Count - 1; i >= 0; i--)
        {
            if (!Step(_glides[i], seconds))
                Remove(_glides[i]);
        }
    }

    private static bool Step(Glide glide, double seconds)
    {
        var viewer = glide.Viewer;
        if (!viewer.IsVisible)
            return false;

        double offset = viewer.VerticalOffset;
        if (glide.Expected is { } expected)
        {
            bool notAppliedYet = Math.Abs(offset - glide.From) < 0.01 && Math.Abs(expected - glide.From) >= 0.01;
            if (notAppliedYet)
                return ++glide.PendingFrames <= MaxPendingFrames;
            // Moved by something else (scrollbar drag, jump to a song): let it win. A virtualized list also shifts
            // its offset when it re-estimates its height, which changes the extent and is not a jump.
            if (Math.Abs(offset - expected) > OffsetTolerance && Math.Abs(viewer.ExtentHeight - glide.Extent) < 0.5)
                return false;
        }

        double remaining = Clamp(viewer, glide.Remaining);
        if (remaining == 0)
            return false;

        // Whole screen pixels keep text sharp, and at least one per frame ends the glide promptly.
        double pixel = 1 / VisualTreeHelper.GetDpi(viewer).DpiScaleY;
        double eased = Math.Abs(remaining) * (1 - Math.Exp(-seconds / TimeConstantSeconds));
        double distance = Math.Min(Math.Abs(remaining), Math.Max(pixel, Math.Round(eased / pixel) * pixel));
        double step = Math.Sign(remaining) * distance;

        viewer.ScrollToVerticalOffset(offset + step);
        glide.From = offset;
        glide.Expected = offset + step;
        glide.Extent = viewer.ExtentHeight;
        glide.PendingFrames = 0;
        glide.Remaining = remaining - step;
        return Math.Abs(glide.Remaining) > 0.01;
    }

    private static double Clamp(ScrollViewer viewer, double distance) =>
        Math.Clamp(distance, -viewer.VerticalOffset, Math.Max(0, viewer.ScrollableHeight - viewer.VerticalOffset));

    private static void Remove(Glide glide)
    {
        if (_glides.Remove(glide) && _glides.Count == 0)
            CompositionTarget.Rendering -= OnRendering;
    }
}
