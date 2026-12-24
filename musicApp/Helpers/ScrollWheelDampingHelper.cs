using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace musicApp.Helpers;

public static class ScrollWheelDampingHelper
{
    /// <summary>Song lists: 87.6 px per notch, three 29 px rows (the Windows default).</summary>
    public const double TrackListScale = 0.73;

    private static readonly DependencyProperty DeltaScaleProperty = DependencyProperty.RegisterAttached(
        "DeltaScale", typeof(double), typeof(ScrollWheelDampingHelper), new PropertyMetadata(SmoothScroll.DeltaScale));

    /// <param name="deltaScale">Pixels per wheel unit (a notch is 120); the list must scroll in pixels.</param>
    public static void Attach(UIElement target, double deltaScale = SmoothScroll.DeltaScale)
    {
        if (target == null)
            return;

        target.SetValue(DeltaScaleProperty, deltaScale);
        target.PreviewMouseWheel -= OnPreviewMouseWheel;
        target.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject source)
            return;

        var scrollViewer = FindScrollViewer(source);
        if (scrollViewer == null)
            return;

        var delta = e.Delta * (double)source.GetValue(DeltaScaleProperty);
        e.Handled = true;
        if (SmoothScroll.Enabled)
        {
            SmoothScroll.ScrollBy(scrollViewer, -delta);
            return;
        }

        var target = scrollViewer.VerticalOffset - delta;
        target = Math.Min(Math.Max(0, target), scrollViewer.ScrollableHeight);
        scrollViewer.ScrollToVerticalOffset(target);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject? start)
    {
        for (var d = start; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ScrollViewer sv)
                return sv;
        }

        if (start is FrameworkElement fe)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(fe); i++)
            {
                var child = VisualTreeHelper.GetChild(fe, i);
                var nested = FindScrollViewer(child);
                if (nested != null)
                    return nested;
            }
        }

        return null;
    }
}
