using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using musicApp.Helpers;

namespace musicApp
{
    /// <summary>Saves the library, play history and window state, and keeps songs whose drive is not connected.</summary>
    public partial class MainWindow
    {
        // library.json is rewritten whole, so plays are collected for a while. Closing saves them too; only a crash
        // or a power cut can lose this much.
        private static readonly TimeSpan PlayCountSaveDelay = TimeSpan.FromMinutes(5);

        // Songs in library folders that were not there at startup (unplugged drive, offline share). They are not shown,
        // but every save keeps them, or their play counts, dates and favorites would be gone when the drive is back.
        private readonly List<Song> _offlineTracks = new();
        private readonly List<LibraryManager.RecentlyPlayedItem> _offlineRecentlyPlayed = new();
        private DispatcherTimer? _playCountSaveTimer;
        private bool _playCountsUnsaved;
        // Closing before the saved list was read must not replace it with an empty one.
        private bool _recentlyPlayedLoaded;

        // A folder that takes longer (sleeping disk, network share) is added when it answers.
        private static readonly TimeSpan FolderCheckTimeout = TimeSpan.FromSeconds(2);

        private LibraryManager.LibraryCache SnapshotLibrary() => new()
        {
            // Offline songs did not get the one-time Date Added repair, so leave it to a start that has them.
            DateAddedFromFiles = _offlineTracks.Count == 0,
            Tracks = allTracks.Concat(_offlineTracks).ToList()
        };

        private LibraryManager.RecentlyPlayedCache SnapshotRecentlyPlayed() => new()
        {
            RecentlyPlayed = recentlyPlayed
                .Select(s => new LibraryManager.RecentlyPlayedItem { FilePath = s.FilePath, LastPlayed = s.LastPlayed })
                .Concat(_offlineRecentlyPlayed)
                .OrderByDescending(i => i.LastPlayed)
                .Take(RecentlyPlayedMax)
                .ToList()
        };

        private async Task UpdateLibraryCacheAsync()
        {
            _playCountsUnsaved = false;
            await libraryManager.SaveLibraryCacheAsync(SnapshotLibrary());
        }

        private void OnTrackPlayed(Song track)
        {
            AddToRecentlyPlayed(track);
            if (_recentlyPlayedLoaded)
                _ = libraryManager.SaveRecentlyPlayedAsync(SnapshotRecentlyPlayed());

            _playCountsUnsaved = true;
            if (_playCountSaveTimer == null)
            {
                _playCountSaveTimer = new DispatcherTimer { Interval = PlayCountSaveDelay };
                _playCountSaveTimer.Tick += async (_, _) =>
                {
                    _playCountSaveTimer.Stop();
                    if (_playCountsUnsaved)
                        await UpdateLibraryCacheAsync();
                };
            }
            if (!_playCountSaveTimer.IsEnabled)
                _playCountSaveTimer.Start();
        }

        /// <summary>Takes back songs whose folder is connected again; their play history carries over.</summary>
        private void ReconnectOfflineTracks()
        {
            if (_offlineTracks.Count == 0 && _offlineRecentlyPlayed.Count == 0)
                return;
            var loaded = Playlist.IndexByPath(allTracks);
            _offlineTracks.RemoveAll(t => loaded.ContainsKey(t.FilePath));

            if (_offlineRecentlyPlayed.RemoveAll(i => loaded.ContainsKey(i.FilePath)) == 0)
                return;
            var recent = allTracks.Where(t => t.LastPlayed > DateTime.MinValue)
                .OrderByDescending(t => t.LastPlayed).Take(RecentlyPlayedMax).ToList();
            recentlyPlayed.Clear();
            foreach (var track in recent)
                recentlyPlayed.Add(track);
        }

        /// <summary>Loads a folder that did not answer in time at startup, as if it had.</summary>
        private async Task ConnectLateFolderAsync(string folderPath, LibraryManager.LibraryCache libraryCache)
        {
            // It can have been removed, or everything cleared, while it was slow.
            if (!(await libraryManager.GetMusicFoldersAsync()).Contains(folderPath))
                return;
            await LoadMusicFromCacheAsync(folderPath, libraryCache);
            ReconnectOfflineTracks();
            ReconnectPlaylists();
            UpdateUI();
            StartThumbnailCacheBackfillIfNeeded();
            await ReconcileLibraryFoldersWithDiskAsync([folderPath], libraryCache);
        }

        /// <summary>Songs that came back (reconnected drive, restored file) show up in their playlists again.</summary>
        private void ReconnectPlaylists()
        {
            var incomplete = playlists.Where(p => p.Tracks.Count < p.TrackFilePaths.Count).ToList();
            if (incomplete.Count == 0)
                return;
            var tracksByPath = Playlist.IndexByPath(allTracks);
            foreach (var playlist in incomplete)
                playlist.ReconstructTracks(tracksByPath);
        }

        /// <summary>Reads the window and player state that is saved on close, as one change to settings.json.</summary>
        private Action<SettingsManager.AppSettings> CaptureClosingState()
        {
            var lastView = GetCurrentMainViewKey();
            var shuffle = titleBarPlayer.IsShuffleEnabled;
            var repeat = titleBarPlayer.RepeatMode;
            // Muted shows volume 0; keep the saved volume so a restart does not come back silent.
            double? volume = titleBarPlayer.IsMuted ? null : titleBarPlayer.Volume;
            var bounds = CaptureWindowBounds();
            CaptureMiniPlayerWindowState(_miniPlayerWindow, isOpen: _miniPlayerWindow != null);
            var miniPlayer = appSettings.MiniPlayerWindow;
            CaptureVisualizerWindowState(_visualizerWindow);
            CaptureVisualizerWindowState(_fractalVisualizerWindow);
            CaptureVisualizerWindowState(_juliaVisualizerWindow);
            var visualizer = appSettings.VisualizerWindow;
            var fractalVisualizer = appSettings.FractalVisualizerWindow;
            var juliaVisualizer = appSettings.JuliaVisualizerWindow;
            appSettings.LastActiveView = lastView;

            return s =>
            {
                s.LastActiveView = lastView;
                s.Player.IsShuffleEnabled = shuffle;
                s.Player.RepeatMode = repeat;
                if (volume.HasValue)
                    s.Player.TitleBarVolume0To100 = volume;
                CopyWindowBounds(bounds, s.WindowState);
                s.MiniPlayerWindow = miniPlayer;
                s.VisualizerWindow = visualizer;
                s.FractalVisualizerWindow = fractalVisualizer;
                s.JuliaVisualizerWindow = juliaVisualizer;
            };
        }

        /// <summary>
        /// Windows is signing out or shutting down: the app is ended as soon as this returns, so the normal
        /// asynchronous close would save nothing.
        /// </summary>
        internal void SaveForSessionEnd()
        {
            if (_shutdownStarted)
                return;
            _shutdownStarted = true;
            _shutdownCloseFinalized = true;
            try
            {
                settingsManager.UpdateSettingsNow(CaptureClosingState());
                if (_playCountsUnsaved)
                    libraryManager.SavePlayHistoryNow(SnapshotLibrary(), SnapshotRecentlyPlayed());
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error saving at sign-out: {ex.Message}");
            }
        }
    }
}
