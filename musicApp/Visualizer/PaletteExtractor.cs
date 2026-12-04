using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace musicApp.Visualizer;

/// <summary>
/// Picks a few colors from album art for the visualizer's palette. No WPF: it works on
/// raw BGRA bytes, so the test project can link it.
/// </summary>
public static class PaletteExtractor
{
    private const int Clusters = 5;
    private const int Iterations = 8;
    private const float MinSaturation = 0.15f; // grayer clusters are left out of the gradient
    private const float MinColorfulImage = 0.12f; // below this the whole cover counts as black and white
    private const int MaxSamples = 4096;

    /// <summary>
    /// Up to five colors ordered around the color wheel, starting from the most prominent, each scaled so its
    /// brightest channel is 1. Null when the image is empty or essentially gray.
    /// </summary>
    public static Vector3[]? Extract(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        var pixels = Sample(bgra, width, height, stride);
        if (pixels.Count < Clusters)
            return null;

        var centers = KMeans(pixels, out var counts);
        var clusters = Enumerable.Range(0, Clusters)
            .Where(c => counts[c] > 0)
            .Select(c => (Color: centers[c], Weight: counts[c] * Saturation(centers[c])))
            .ToList();
        if (clusters.Count == 0 || clusters.Max(c => Saturation(c.Color)) < MinColorfulImage)
            return null;

        var colorful = clusters.Where(c => Saturation(c.Color) >= MinSaturation).ToList();
        if (colorful.Count == 0)
            colorful = clusters.OrderByDescending(c => c.Weight).Take(1).ToList();

        float startHue = Hue(colorful.OrderByDescending(c => c.Weight).First().Color);
        return colorful
            .OrderBy(c => (Hue(c.Color) - startHue + 1f) % 1f)
            .Select(c => c.Color / MathF.Max(MathF.Max(c.Color.X, c.Color.Y), MathF.Max(c.Color.Z, 1e-4f)))
            .ToArray();
    }

    private static List<Vector3> Sample(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        var pixels = new List<Vector3>();
        if (width <= 0 || height <= 0)
            return pixels;
        int step = Math.Max(1, (int)Math.Sqrt((double)width * height / MaxSamples));
        for (int y = 0; y < height; y += step)
        for (int x = 0; x < width; x += step)
        {
            int i = y * stride + x * 4;
            if (bgra[i + 3] < 128)
                continue; // transparent
            pixels.Add(new Vector3(bgra[i + 2], bgra[i + 1], bgra[i]) / 255f);
        }
        return pixels;
    }

    // Starts from luminance quantiles, so the same image always gives the same colors.
    private static Vector3[] KMeans(List<Vector3> pixels, out int[] counts)
    {
        var byLuma = pixels.OrderBy(Luma).ToList();
        var centers = new Vector3[Clusters];
        for (int c = 0; c < Clusters; c++)
            centers[c] = byLuma[(int)((c + 0.5f) / Clusters * (byLuma.Count - 1))];

        counts = new int[Clusters];
        var sums = new Vector3[Clusters];
        for (int iteration = 0; iteration < Iterations; iteration++)
        {
            Array.Clear(counts);
            Array.Clear(sums);
            foreach (var p in pixels)
            {
                int nearest = 0;
                for (int c = 1; c < Clusters; c++)
                    if (Vector3.DistanceSquared(p, centers[c]) < Vector3.DistanceSquared(p, centers[nearest]))
                        nearest = c;
                counts[nearest]++;
                sums[nearest] += p;
            }
            for (int c = 0; c < Clusters; c++)
                if (counts[c] > 0)
                    centers[c] = sums[c] / counts[c];
        }
        return centers;
    }

    private static float Luma(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    private static float Saturation(Vector3 c)
    {
        float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        float min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        return max <= 0f ? 0f : (max - min) / max;
    }

    // 0..1 around the color wheel.
    private static float Hue(Vector3 c)
    {
        float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        float min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
        float delta = max - min;
        if (delta <= 0f)
            return 0f;
        float hue = max == c.X ? (c.Y - c.Z) / delta : max == c.Y ? 2f + (c.Z - c.X) / delta : 4f + (c.X - c.Y) / delta;
        return (hue / 6f + 1f) % 1f;
    }
}
