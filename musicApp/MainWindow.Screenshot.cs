using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using musicApp.Helpers;
using musicApp.Screenshot;

namespace musicApp
{
    /// <summary>
    /// Scripted screenshots (.scripts\shot.ps1): once the library has loaded, sets the player state, opens the
    /// view, sizes its window, waits until it stops changing, saves a PNG and exits without saving settings.
    /// Exit code 0 = saved, 2 = saved but the view never settled, 1 = failed (reason in the log).
    /// </summary>
    public partial class MainWindow
    {
        private readonly ShotRequest? _shot = App.Shot;
        private Task _startupLoad = Task.CompletedTask;
        private Task _startupReconcile = Task.CompletedTask;
        private readonly TaskCompletionSource _contentRendered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // A view counts as settled once frames 250 ms apart differ in under 0.2% of pixels three times running
        // (the playing clock ticks; album art fading in does not pass).
        private const double SettledDiff = 0.002;
        private const int SettledFrames = 3;
        private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(20);
        private const double AnimatedWaitSeconds = 6;

        private static readonly (string Name, string Section)[] SettingsShotSections =
        {
            ("general", "General"), ("playback", "Playback"), ("library", "Library"),
            ("shortcuts", "KeyboardShortcuts"), ("keyboardshortcuts", "KeyboardShortcuts"), ("theme", "Theme"),
            ("about", "About"),
        };

        private static readonly (string Name, string Section)[] ArtistsShotSections =
        {
            ("list", "List"), ("albums", "Albums"),
        };

        private static readonly (string Name, string Section)[] InfoShotSections =
        {
            ("details", "Details"), ("artwork", "Artwork"), ("lyrics", "Lyrics"), ("options", "Options"),
            ("sorting", "Sorting"), ("file", "File"),
        };

        private async Task RunShotAsync(ShotRequest shot)
        {
            var exitCode = 1;
            var clock = Stopwatch.StartNew();
            try
            {
                await _contentRendered.Task;
                await _startupLoad;
                await _startupReconcile;
                EnsureOtherViewsCreated();
                ShotLog.Write(shot.LogPath, $"library {allTracks.Count} tracks, loaded in {clock.ElapsedMilliseconds} ms");

                await ApplyShotPlaybackAsync(shot);
                var (window, animated) = OpenShotView(shot);
                SizeShotWindow(window, shot);

                var settled = await SettleShotAsync(window, shot, animated);
                var image = CaptureShot(window, shot);
                WindowCapture.SavePng(image, shot.OutPath);
                ShotLog.Write(shot.LogPath,
                    $"saved {image.PixelWidth}x{image.PixelHeight} {(settled ? "settled" : "NOT settled")} " +
                    $"after {clock.ElapsedMilliseconds} ms");
                exitCode = settled ? 0 : 2;
            }
            catch (Exception ex)
            {
                ShotLog.Write(shot.LogPath, $"ERROR {ex.Message}");
            }

            // Skips FinishShutdownAsync, so nothing is saved.
            _shutdownCloseFinalized = true;
            _player.Dispose();
            Application.Current.Shutdown(exitCode);
        }

        /// <summary>Plays the song muted (the title bar keeps showing the saved volume), then seeks and pauses.</summary>
        private async Task ApplyShotPlaybackAsync(ShotRequest shot)
        {
            if (shot.Playback == ShotPlayback.None)
                return;

            var song = FindShotSong(shot.Song);
            _player.Volume = 0f;
            PlayTrack(song, songsView);
            await WaitForShotAsync(() => _player.IsPlaying && _player.Duration > TimeSpan.Zero, "the song to start");

            var at = Math.Min(shot.AtSeconds, Math.Max(0, _player.Duration.TotalSeconds - 5));
            _player.Seek(TimeSpan.FromSeconds(at));
            if (shot.Playback == ShotPlayback.Paused)
                _player.PlayPause();
            ShotLog.Write(shot.LogPath, $"{shot.Playback.ToString().ToLowerInvariant()} '{song.Title}' at {at:0} s");
        }

        /// <summary>Search text matched against title, then artist/album too; empty takes the library's first song.</summary>
        private Song FindShotSong(string? query)
        {
            var ordered = allTracks
                .OrderBy(t => t.AlbumArtist is { Length: > 0 } ? t.AlbumArtist : t.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.TrackNumber)
                .ToList();
            if (string.IsNullOrWhiteSpace(query))
                return ordered.FirstOrDefault() ?? throw new InvalidOperationException("The library has no songs.");

            bool Has(string? field) => field?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            return ordered.FirstOrDefault(t => string.Equals(t.Title, query, StringComparison.OrdinalIgnoreCase))
                   ?? ordered.FirstOrDefault(t => Has(t.Title))
                   ?? ordered.FirstOrDefault(t => Has($"{t.Artist} - {t.Title}") || Has(t.Album))
                   ?? throw new InvalidOperationException($"No song matches '{query}'.");
        }

        /// <summary>Opens the view and returns the window to capture; animated windows never settle.</summary>
        private (Window Window, bool Animated) OpenShotView(ShotRequest shot)
        {
            switch (shot.View.ToLowerInvariant())
            {
                case "songs" or "library": ShowLibraryView(); return (this, false);
                case "albums": ShowAlbumsView(); return (this, false);
                case "recentlyadded": ShowRecentlyAddedView(); return (this, false);
                case "artists":
                    ShowArtistsView();
                    if (ShotSection(shot, ArtistsShotSections) is { } layout && artistsViewControl != null)
                    {
                        artistsViewControl.ShowAlbums = layout == "Albums";
                        var artistSong = CurrentTrack ?? FindShotSong(shot.Song);
                        if (string.IsNullOrWhiteSpace(shot.Song))
                            artistsViewControl.SelectTrack(artistSong);
                        else
                            artistsViewControl.RevealTrack(artistSong);
                    }
                    return (this, false);
                case "genres": ShowGenresView(); return (this, false);
                case "playlists": ShowPlaylistsView(); return (this, false);
                case "recentlyplayed": ShowRecentlyPlayedView(); return (this, false);
                case "queue": ShowQueueView(); return (this, false);
                case "settings":
                    ShowSettingsWindow(ShotSection(shot, SettingsShotSections) ?? "General");
                    return (_settingsWindow!, false);
                case "info":
                    var track = CurrentTrack ?? FindShotSong(shot.Song);
                    return (ShowTrackInfoDialog(track, ShotSection(shot, InfoShotSections) ?? "Details"), false);
                case "miniplayer":
                    ShowMiniPlayerWindow();
                    return (_miniPlayerWindow!, false);
                case "visualizer" or "classic": return (ShowShotVisualizer(Visualizer.VisualizerStyle.Classic), true);
                case "fractal": return (ShowShotVisualizer(Visualizer.VisualizerStyle.Fractal), true);
                case "julia": return (ShowShotVisualizer(Visualizer.VisualizerStyle.Julia), true);
                default:
                    throw new ArgumentException($"Unknown view '{shot.View}'. Views: songs, albums, recentlyAdded, " +
                        "artists[/list|albums], genres, playlists, recentlyPlayed, queue, settings/<section>, info/<section>, " +
                        "miniplayer, visualizer, fractal, julia.");
            }
        }

        private Window ShowShotVisualizer(Visualizer.VisualizerStyle style)
        {
            ShowVisualizerWindow(style);
            return VisualizerWindowFor(style)!;
        }

        private static string? ShotSection(ShotRequest shot, (string Name, string Section)[] sections)
        {
            if (string.IsNullOrEmpty(shot.Section))
                return null;
            foreach (var (name, section) in sections)
                if (name.Equals(shot.Section, StringComparison.OrdinalIgnoreCase))
                    return section;
            throw new ArgumentException($"Unknown {shot.View} section '{shot.Section}'. Sections: " +
                string.Join(", ", sections.Select(s => s.Name)) + ".");
        }

        /// <summary>Size is in DIPs (window units, like settings.json). Shots sit on the primary monitor, so max
        /// is its work area and a window capture comes out at its scale.</summary>
        private void SizeShotWindow(Window window, ShotRequest shot)
        {
            if (ReferenceEquals(window, this))
            {
                if (shot.Maximize && !windowManager.IsCustomMaximized)
                    windowManager.MaximizeToWorkArea();
                else if (shot.Size is { } mainSize)
                {
                    if (windowManager.IsCustomMaximized)
                        windowManager.RestoreWindow();
                    (Width, Height) = mainSize;
                }
            }
            else if (shot.Maximize)
            {
                if (!MonitorWorkArea.TryGet(window, new Rect(window.Left, window.Top, window.Width, window.Height), out var work))
                    throw new InvalidOperationException("Could not read the monitor work area.");
                (window.Width, window.Height) = (work.Width, work.Height);
            }
            else if (shot.Size is { } size)
            {
                (window.MinWidth, window.MinHeight) = (Math.Min(window.MinWidth, size.Width), Math.Min(window.MinHeight, size.Height));
                (window.Width, window.Height) = size;
            }
            ParkShotWindow(window);
        }

        /// <summary>Shot windows open without focus at the bottom of the window stack, so the person at the PC keeps
        /// working undisturbed; window capture reads covered windows. Not off screen: Windows does not draw those.</summary>
        private void PrepareShotWindow(Window window)
        {
            if (_shot == null)
                return;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.SourceInitialized += (_, _) => WindowCapture.SendToBack(window);
            ParkShotWindow(window);
        }

        private static void ParkShotWindow(Window window)
        {
            var work = SystemParameters.WorkArea;
            (window.Left, window.Top) = (work.Left, work.Top);
        }

        private async Task<bool> SettleShotAsync(Window window, ShotRequest shot, bool animated)
        {
            var wait = animated && shot.WaitSeconds == 0 ? AnimatedWaitSeconds : shot.WaitSeconds;
            await Task.Delay(TimeSpan.FromSeconds(wait));
            if (animated)
                return !WindowCapture.IsBlank(CaptureShot(window, shot));

            var deadline = Stopwatch.StartNew();
            BitmapSource? previous = null;
            var stable = 0;
            while (deadline.Elapsed < SettleTimeout)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(250);
                var frame = CaptureShot(window, shot);
                // One flat color means the window has not drawn yet.
                if (WindowCapture.IsBlank(frame))
                {
                    (previous, stable) = (null, 0);
                    continue;
                }
                stable = previous != null && WindowCapture.DiffFraction(previous, frame) < SettledDiff ? stable + 1 : 0;
                if (stable >= SettledFrames)
                    return true;
                previous = frame;
            }
            return false;
        }

        private static BitmapSource CaptureShot(Window window, ShotRequest shot) => shot.Capture == ShotCapture.Window
            ? WindowCapture.FromWindow(window)
            : WindowCapture.Rendered(window, shot.Scale ?? VisualTreeHelper.GetDpi(window).DpiScaleX);

        private static async Task WaitForShotAsync(Func<bool> done, string what)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                if (clock.Elapsed > TimeSpan.FromSeconds(10))
                    throw new TimeoutException($"Timed out waiting for {what}.");
                await Task.Delay(50);
            }
        }
    }
}
