using System;
using System.Collections.Generic;
using System.IO;
using ATL;

namespace musicApp.Helpers;

public sealed record TrackMetadataEdit
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Composer { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Comment { get; set; } = "";
    public int Year { get; set; }
    public int TrackNumber { get; set; }
    public int TrackTotal { get; set; }
    public int DiscNumber { get; set; }
    public int DiscTotal { get; set; }
    public int BeatsPerMinute { get; set; }
    public bool Compilation { get; set; }

    public byte[]? EmbeddedFrontCoverPictureData { get; set; }
}

public static class TrackMetadataSaver
{
    /// <summary>
    /// Writes only the fields that differ from what was shown. The rest keep what the file has, so placeholders such as
    /// "Unknown Artist" don't become real tags.
    /// </summary>
    public static bool TrySave(string filePath, TrackMetadataEdit shown, TrackMetadataEdit edit, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(filePath))
        {
            error = "No file path.";
            return false;
        }

        try
        {
            if (!File.Exists(filePath))
            {
                error = "File not found.";
                return false;
            }

            var t = new Track(filePath);

            if (edit.Title != shown.Title) t.Title = edit.Title;
            if (edit.Artist != shown.Artist) t.Artist = edit.Artist;
            if (edit.Album != shown.Album) t.Album = edit.Album;
            if (edit.AlbumArtist != shown.AlbumArtist) t.AlbumArtist = edit.AlbumArtist;
            if (edit.Composer != shown.Composer) t.Composer = edit.Composer;
            if (edit.Genre != shown.Genre) t.Genre = edit.Genre;
            if (edit.Comment != shown.Comment) t.Comment = edit.Comment;
            if (edit.Year != shown.Year) t.Year = PositiveOrNull(edit.Year);
            if (edit.TrackNumber != shown.TrackNumber) t.TrackNumber = PositiveOrNull(edit.TrackNumber);
            if (edit.TrackTotal != shown.TrackTotal) t.TrackTotal = PositiveOrNull(edit.TrackTotal);
            if (edit.DiscNumber != shown.DiscNumber) t.DiscNumber = PositiveOrNull(edit.DiscNumber);
            if (edit.DiscTotal != shown.DiscTotal) t.DiscTotal = PositiveOrNull(edit.DiscTotal);
            if (edit.BeatsPerMinute != shown.BeatsPerMinute) t.BPM = PositiveOrNull(edit.BeatsPerMinute);
            if (edit.Compilation != shown.Compilation) SetCompilationTag(t, edit.Compilation);

            if (edit.EmbeddedFrontCoverPictureData is { Length: > 0 } picBytes)
            {
                var pics = t.EmbeddedPictures;
                for (int i = pics.Count - 1; i >= 0; i--)
                    pics.RemoveAt(i);

                var newPicture = PictureInfo.fromBinaryData(picBytes, PictureInfo.PIC_TYPE.Front);
                pics.Add(newPicture);
            }

            if (!t.Save())
            {
                error = "The tag writer could not save changes to this file.";
                return false;
            }

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "Access denied. The file may be read-only or in use.";
            return false;
        }
        catch (IOException ex)
        {
            error = $"Could not write the file: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TrySaveEmbeddedCoverOnly(string filePath, byte[] pictureBytes, string? musicBrainzReleaseId,
        out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(filePath))
        {
            error = "No file path.";
            return false;
        }

        if (pictureBytes is not { Length: > 0 })
        {
            error = "No image data.";
            return false;
        }

        try
        {
            if (!File.Exists(filePath))
            {
                error = "File not found.";
                return false;
            }

            var t = new Track(filePath);

            var pics = t.EmbeddedPictures;
            for (int i = pics.Count - 1; i >= 0; i--)
                pics.RemoveAt(i);

            pics.Add(PictureInfo.fromBinaryData(pictureBytes, PictureInfo.PIC_TYPE.Front));

            if (!string.IsNullOrWhiteSpace(musicBrainzReleaseId) &&
                Guid.TryParse(musicBrainzReleaseId.Trim(), out _))
            {
                var id = musicBrainzReleaseId.Trim();
                if (t.AdditionalFields != null)
                    t.AdditionalFields["MUSICBRAINZ_RELEASEID"] = id;
            }

            if (!t.Save())
            {
                error = "The tag writer could not save changes to this file.";
                return false;
            }

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "Access denied. The file may be read-only or in use.";
            return false;
        }
        catch (IOException ex)
        {
            error = $"Could not write the file: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TrySaveLyrics(string filePath, string? lyricsText, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(filePath))
        {
            error = "No file path.";
            return false;
        }

        try
        {
            if (!File.Exists(filePath))
            {
                error = "File not found.";
                return false;
            }

            var t = new Track(filePath);
            var trimmed = lyricsText?.Trim() ?? "";

            if (string.IsNullOrEmpty(trimmed))
            {
                t.Lyrics = new List<LyricsInfo> { LyricsInfo.ForRemoval() };
            }
            else
            {
                var li = new LyricsInfo
                {
                    ContentType = LyricsInfo.LyricsType.LYRICS,
                    Format = LyricsInfo.LyricsFormat.UNSYNCHRONIZED,
                    UnsynchronizedLyrics = trimmed,
                    LanguageCode = "eng"
                };
                t.Lyrics = new List<LyricsInfo> { li };
            }

            if (!t.Save())
            {
                error = "The tag writer could not save lyrics to this file.";
                return false;
            }

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "Access denied. The file may be read-only or in use.";
            return false;
        }
        catch (IOException ex)
        {
            error = $"Could not write the file: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static int? PositiveOrNull(int value) => value > 0 ? value : null;

    private static void SetCompilationTag(Track t, bool compilation)
    {
        t.AdditionalFields ??= new Dictionary<string, string>();

        var value = compilation ? "1" : "0";
        t.AdditionalFields["TCMP"] = value;
        t.AdditionalFields["cpil"] = value;
    }
}
