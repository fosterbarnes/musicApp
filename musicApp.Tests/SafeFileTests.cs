using System.Text.Json;
using musicApp;
using musicApp.Helpers;
using Xunit;

namespace musicApp.Tests;

public sealed class SafeFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("musicApp.Tests").FullName;
    private string FilePath => Path.Combine(_folder, "data.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Save(params int[] value) => SafeFile.Write(FilePath, s => JsonSerializer.Serialize(s, value));
    private int[]? Load() => SafeFile.Read(FilePath, s => JsonSerializer.Deserialize<int[]>(s));

    [Fact]
    public void MissingFileReadsAsNull() => Assert.Null(Load());

    [Theory]
    [InlineData("")]
    [InlineData("[1, 2")]
    [InlineData("\0\0\0\0")]
    public void DamagedFileFallsBackToTheVersionBefore(string damaged)
    {
        Save(1);
        Save(1, 2);
        File.WriteAllText(FilePath, damaged);

        Assert.Equal(new[] { 1 }, Load()!);
        Assert.Equal(damaged, File.ReadAllText(FilePath + ".damaged"));
        Save(3);
        Assert.Equal(new[] { 3 }, Load()!);
    }

    [Fact]
    public void FailedWriteLeavesTheOldFileAlone()
    {
        Save(1);

        Assert.Throws<InvalidOperationException>(() => SafeFile.Write(FilePath, s =>
        {
            s.WriteByte(1);
            throw new InvalidOperationException();
        }));

        Assert.Equal(new[] { 1 }, Load()!);
    }

    [Fact]
    public void LockedFileThrowsInsteadOfReadingAsEmpty()
    {
        Save(1);
        using var locked = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.ThrowsAny<IOException>(() => Load());
    }

    [Fact]
    public void PlaylistKeepsPathsOfSongsThatAreNotThere()
    {
        var playlist = new Playlist("mix") { TrackFilePaths = [@"C:\a.mp3", @"E:\gone.mp3"] };

        playlist.ReconstructTracks(Playlist.IndexByPath([new Song { FilePath = @"c:\A.mp3" }]));

        Assert.Single(playlist.Tracks);
        Assert.Equal(2, playlist.TrackFilePaths.Count);
    }
}
