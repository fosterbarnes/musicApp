using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using ATL;

namespace musicApp.Helpers;

/// <summary>Loads and scales album art for thumbnails (e.g. search popup, lists). Uses same logic as title bar: embedded art via ATL, then directory fallback.</summary>
public static class AlbumArtThumbnailHelper
{
    /// <summary>Default thumbnail size in pixels (for 40px display at 2x DPI).</summary>
    public const int DefaultThumbnailSize = 80;
    // Decoded pixels, not files: one 4500 px cover is 81 MB in memory, and an entry count let them add up to gigabytes.
    private const long FullSizeCacheMaxBytes = 96L * 1024 * 1024;
    /// <summary>Larger than any place that shows full-size art, even on a 4K screen.</summary>
    private const int FullSizeMaxPixelWidth = 2160;
    private static readonly ConcurrentDictionary<string, BitmapImage?> _fullSizeCache = new();

    public static void ClearFullSizeCache() => _fullSizeCache.Clear();

    private static void TrimFullSizeCacheIfNeeded(string newest)
    {
        if (_fullSizeCache.Values.Sum(b => b == null ? 0 : (long)b.PixelWidth * b.PixelHeight * 4) <= FullSizeCacheMaxBytes)
            return;
        foreach (var key in _fullSizeCache.Keys.Where(k => k != newest))
            _fullSizeCache.TryRemove(key, out _);
    }

    /// <summary>
    /// Load album art for a track and scale to the given size. Returns null if none found.
    /// <paramref name="keepInMemory"/> false skips the shared thumbnail memory cache (see LoadFromCachePath).
    /// </summary>
    public static BitmapSource? LoadForTrack(Song track, int targetSizePx = DefaultThumbnailSize, bool keepInMemory = true)
    {
        if (track == null || string.IsNullOrWhiteSpace(track.FilePath))
            return null;

        // Fast path: on-disk thumbnail cache, decoded near target size.
        var decodePx = targetSizePx > 0 ? Math.Max(targetSizePx, 64) : 0;
        var fromCache = AlbumArtCacheManager.TryGetCachedForTrack(track, decodePx, keepInMemory);
        if (fromCache != null)
            return fromCache;

        try
        {
            var embedded = AlbumArtSourceResolver.TryLoadEmbeddedBytes(track.FilePath);
            if (embedded != null)
                return AlbumArtDownscaleHelper.TryDownscaleToBitmapSource(embedded, targetSizePx);

            var albumArtFile = AlbumArtSourceResolver.TryFindDirectoryCoverPath(track.FilePath);
            if (albumArtFile != null)
                return AlbumArtDownscaleHelper.TryDownscaleToBitmapSource(albumArtFile, targetSizePx);

            var itcBytes = AlbumArtSourceResolver.TryLoadItunesCacheBytes(track.FilePath);
            if (itcBytes != null)
                return AlbumArtDownscaleHelper.TryDownscaleToBitmapSource(itcBytes, targetSizePx);

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Loads full-resolution album art for a selected album flyout.
    /// Uses a memory cache keyed by file path to avoid repeated decoding.
    /// </summary>
    public static BitmapImage? LoadFullSizeForTrack(Song track)
    {
        if (track == null || string.IsNullOrWhiteSpace(track.FilePath))
            return null;

        var key = track.FilePath;
        if (_fullSizeCache.TryGetValue(key, out var cached))
            return cached;

        BitmapImage? result = null;

        try
        {
            var embedded = AlbumArtSourceResolver.TryLoadEmbeddedBytes(track.FilePath);
            if (embedded != null)
                result = LoadBitmapImageFromBytes(embedded);

            if (result == null)
            {
                var albumArtFile = AlbumArtSourceResolver.TryFindDirectoryCoverPath(track.FilePath);
                if (albumArtFile != null)
                    result = LoadBitmapImageFromBytes(File.ReadAllBytes(albumArtFile));
            }

            if (result == null)
            {
                var itcBytes = AlbumArtSourceResolver.TryLoadItunesCacheBytes(track.FilePath);
                if (itcBytes != null)
                    result = LoadBitmapImageFromBytes(itcBytes);
            }
        }
        catch
        {
            result = null;
        }

        _fullSizeCache[key] = result;
        TrimFullSizeCacheIfNeeded(key);
        return result;
    }

    public static void InvalidateFullSizeCache(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;
        _fullSizeCache.TryRemove(filePath, out _);
    }

    private static BitmapImage? LoadBitmapImageFromBytes(byte[] imageData)
    {
        if (imageData.Length == 0)
            return null;

        try
        {
            using var stream = new MemoryStream(imageData, writable: false);
            // Reads the header only.
            int width = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;
            stream.Position = 0;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (width > FullSizeMaxPixelWidth)
                bitmap.DecodePixelWidth = FullSizeMaxPixelWidth;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
                return null;
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
