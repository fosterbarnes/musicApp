using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using musicApp.Helpers;

namespace musicApp
{
    public class LibraryManager
    {
        private static readonly string AppDataPath = AppPaths.AppDataDirectory;

        public static string SettingsDirectoryPath => AppDataPath;
        
        private static readonly string LibraryCacheFilePath = Path.Combine(AppDataPath, "library.json");
        private static readonly string RecentlyPlayedFilePath = Path.Combine(AppDataPath, "recentlyPlayed.json");
        private static readonly string LibraryFoldersFilePath = Path.Combine(AppDataPath, "libraryFolders.json");
        private static readonly string PlaylistsFilePath = Path.Combine(AppDataPath, "playlists.json");

        public class LibraryCache
        {
            public List<Song> Tracks { get; set; } = new List<Song>();

            /// <summary>
            /// False in files saved before Date Added came from the file's creation time; startup then moves each
            /// date back to the file's date once (MainWindow.LoadMusicFromCacheAsync). Every save writes true.
            /// </summary>
            public bool DateAddedFromFiles { get; set; }
        }

        public class LibraryFolders
        {
            public List<string> MusicFolders { get; set; } = new List<string>();
            public Dictionary<string, DateTime> FolderLastScanned { get; set; } = new Dictionary<string, DateTime>();
        }

        public class RecentlyPlayedCache
        {
            public List<RecentlyPlayedItem> RecentlyPlayed { get; set; } = new List<RecentlyPlayedItem>();
        }

        public class RecentlyPlayedItem
        {
            public string FilePath { get; set; } = "";
            public DateTime LastPlayed { get; set; } = DateTime.Now;
        }

        public class PlaylistsCache
        {
            public List<Playlist> Playlists { get; set; } = new List<Playlist>();
        }

        private static LibraryManager? _instance;
        private static readonly object _lock = new object();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> FileGates =
            new(StringComparer.OrdinalIgnoreCase);

        public static LibraryManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        _instance ??= new LibraryManager();
                    }
                }
                return _instance;
            }
        }

        private LibraryManager()
        {
            AppPaths.EnsureAppDataDirectory();
        }

        // The gate keeps saves of one file in the order they were asked for. The data is written out off the UI
        // thread: a big library takes long enough to stutter playback controls.
        private static async Task SaveJsonAsync<T>(
            string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, bool isSnapshot = false)
        {
            var gate = FileGate(path);
            await gate.WaitAsync();
            try
            {
                if (isSnapshot)
                {
                    await Task.Run(() => SafeFile.Write(path, s => JsonSerializer.Serialize(s, value, typeInfo)));
                    return;
                }
                // Holds live lists the UI can change meanwhile, so read them here and only write on the worker.
                var json = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
                await Task.Run(() => SafeFile.Write(path, s => s.Write(json)));
            }
            finally
            {
                gate.Release();
            }
        }

        private static Task<T?> LoadJsonAsync<T>(
            string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) where T : class =>
            Task.Run(() => SafeFile.Read(path, s => JsonSerializer.Deserialize(s, typeInfo)));

        private static SemaphoreSlim FileGate(string path) =>
            FileGates.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));

        #region Library Cache Management

        public async Task<LibraryCache> LoadLibraryCacheAsync()
        {
            try
            {
                return await LoadJsonAsync(LibraryCacheFilePath, LibraryJsonContext.Default.LibraryCache)
                       ?? new LibraryCache();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading library cache: {ex.Message}");
            }
            return new LibraryCache();
        }

        public async Task SaveLibraryCacheAsync(LibraryCache cache)
        {
            try
            {
                await SaveJsonAsync(LibraryCacheFilePath, cache, LibraryJsonContext.Default.LibraryCache, isSnapshot: true);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving library cache: {ex.Message}");
            }
        }

        /// <summary>Saves both now, on this thread: Windows is shutting down and will not wait for a worker.</summary>
        public void SavePlayHistoryNow(LibraryCache cache, RecentlyPlayedCache recentlyPlayed)
        {
            SafeFile.Write(RecentlyPlayedFilePath,
                s => JsonSerializer.Serialize(s, recentlyPlayed, LibraryJsonContext.Default.RecentlyPlayedCache));
            SafeFile.Write(LibraryCacheFilePath,
                s => JsonSerializer.Serialize(s, cache, LibraryJsonContext.Default.LibraryCache));
        }

        #endregion

        #region Recently Played Management

        public async Task<RecentlyPlayedCache> LoadRecentlyPlayedAsync()
        {
            try
            {
                return await LoadJsonAsync(RecentlyPlayedFilePath, LibraryJsonContext.Default.RecentlyPlayedCache)
                       ?? new RecentlyPlayedCache();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading recently played: {ex.Message}");
            }
            return new RecentlyPlayedCache();
        }

        public async Task SaveRecentlyPlayedAsync(RecentlyPlayedCache recentlyPlayed)
        {
            try
            {
                await SaveJsonAsync(RecentlyPlayedFilePath, recentlyPlayed, LibraryJsonContext.Default.RecentlyPlayedCache);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving recently played: {ex.Message}");
            }
        }

        #endregion

        #region Library Folders Management

        public async Task<LibraryFolders> LoadLibraryFoldersAsync()
        {
            try
            {
                var result = await LoadJsonAsync(LibraryFoldersFilePath, LibraryJsonContext.Default.LibraryFolders);
                if (result != null)
                {
                    ApplyMusicFolderNormalization(result);
                    return result;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading library folders: {ex.Message}");
            }
            return new LibraryFolders();
        }

        private static void ApplyMusicFolderNormalization(LibraryFolders folders)
        {
            var raw = folders.MusicFolders ?? new List<string>();
            var collapsed = LibraryPathHelper.CollapseOverlappingMusicRoots(raw);
            var mergedScan = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in folders.FolderLastScanned)
            {
                var root = LibraryPathHelper.FindCanonicalMusicRoot(kv.Key, collapsed);
                if (root == null) continue;
                if (!mergedScan.TryGetValue(root, out var existing) || kv.Value > existing)
                    mergedScan[root] = kv.Value;
            }
            folders.MusicFolders = collapsed;
            folders.FolderLastScanned = mergedScan;
        }

        public async Task SaveLibraryFoldersAsync(LibraryFolders folders)
        {
            try
            {
                ApplyMusicFolderNormalization(folders);
                await SaveJsonAsync(LibraryFoldersFilePath, folders, LibraryJsonContext.Default.LibraryFolders);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving library folders: {ex.Message}");
            }
        }

        #endregion

        #region Playlists Management

        public async Task<PlaylistsCache> LoadPlaylistsAsync()
        {
            try
            {
                return await LoadJsonAsync(PlaylistsFilePath, LibraryJsonContext.Default.PlaylistsCache)
                       ?? new PlaylistsCache();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error loading playlists: {ex.Message}");
            }
            return new PlaylistsCache();
        }

        public async Task SavePlaylistsAsync(PlaylistsCache playlists)
        {
            try
            {
                await SaveJsonAsync(PlaylistsFilePath, playlists, LibraryJsonContext.Default.PlaylistsCache);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error saving playlists: {ex.Message}");
            }
        }

        /// <summary>
        /// Saves playlists from an enumerable collection of Playlist objects.
        /// </summary>
        public Task SavePlaylistsFromCollectionAsync(IEnumerable<Playlist> playlistsCollection)
        {
            var cache = new PlaylistsCache
            {
                Playlists = playlistsCollection?.ToList() ?? new List<Playlist>()
            };
            return SavePlaylistsAsync(cache);
        }

        /// <summary>
        /// Imports a playlist from an M3U file and returns a Playlist instance with TrackFilePaths populated.
        /// Caller is responsible for adding it to any collections and persisting via SavePlaylistsFromCollectionAsync.
        /// </summary>
        public Playlist ImportPlaylistFromM3u(string m3uPath, string playlistName, IEnumerable<Song> allSongs)
        {
            if (string.IsNullOrWhiteSpace(m3uPath))
                throw new ArgumentException("M3U path must not be null or empty.", nameof(m3uPath));
            if (string.IsNullOrWhiteSpace(playlistName))
                playlistName = Path.GetFileNameWithoutExtension(m3uPath);

            var playlist = new Playlist(playlistName);

            var tracksByPath = Playlist.IndexByPath(allSongs ?? []);
            var m3uDir = Path.GetDirectoryName(Path.GetFullPath(m3uPath))!;
            foreach (var entry in Helpers.M3uPlaylistHelper.Parse(m3uPath))
            {
                var path = entry.FilePath;
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                // Also turns forward slashes into the backslashes the library uses.
                path = Path.GetFullPath(path, m3uDir);

                tracksByPath.TryGetValue(path, out var match);
                // Store the library's spelling of the path so later removes, which compare paths, find it.
                playlist.TrackFilePaths.Add(match?.FilePath ?? path);
                if (match != null)
                {
                    playlist.Tracks.Add(match);
                }
            }

            playlist.LastModified = DateTime.Now;
            return playlist;
        }

        /// <summary>
        /// Exports the given playlist to an M3U file.
        /// </summary>
        public void ExportPlaylistToM3u(Playlist playlist, string outputPath)
        {
            if (playlist == null)
                throw new ArgumentNullException(nameof(playlist));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("Output path must not be null or empty.", nameof(outputPath));

            // Every saved path, so songs on an unplugged drive are exported too.
            var tracksByPath = Playlist.IndexByPath(playlist.Tracks);
            var tracks = playlist.TrackFilePaths.Select(path => tracksByPath.TryGetValue(path, out var track)
                ? track
                : new Song { FilePath = path, Title = Path.GetFileNameWithoutExtension(path) });

            Helpers.M3uPlaylistHelper.Write(outputPath, tracks);
        }

        /// <summary>
        /// Adds a new playlist to an in-memory collection. Caller is responsible for persisting via SavePlaylistsFromCollectionAsync.
        /// </summary>
        public void AddPlaylist(ICollection<Playlist> playlistsCollection, Playlist playlist)
        {
            if (playlistsCollection == null || playlist == null)
                return;

            playlistsCollection.Add(playlist);
        }

        /// <summary>
        /// Deletes an existing playlist from an in-memory collection. Caller is responsible for persisting via SavePlaylistsFromCollectionAsync.
        /// </summary>
        public void DeletePlaylist(ICollection<Playlist> playlistsCollection, Playlist playlist)
        {
            if (playlistsCollection == null || playlist == null)
                return;

            if (!playlistsCollection.Remove(playlist))
            {
                var toRemove = playlistsCollection.FirstOrDefault(p => string.Equals(p.Name, playlist.Name, StringComparison.OrdinalIgnoreCase));
                if (toRemove != null)
                    playlistsCollection.Remove(toRemove);
            }
        }

        #endregion

        #region Music Folders Management

        public async Task<List<string>> GetMusicFoldersAsync()
        {
            var folders = await LoadLibraryFoldersAsync();
            return folders.MusicFolders ?? new List<string>();
        }

        private static readonly SemaphoreSlim FoldersUpdateGate = new(1, 1);

        // One load-change-save at a time: a folder add and a scan-time stamp used to load the same old copy,
        // and whichever saved last dropped the other's change. mutate returns false when nothing changed.
        private async Task UpdateLibraryFoldersAsync(Func<LibraryFolders, bool> mutate)
        {
            await FoldersUpdateGate.WaitAsync();
            try
            {
                var folders = await LoadLibraryFoldersAsync();
                if (mutate(folders))
                    await SaveLibraryFoldersAsync(folders);
            }
            finally
            {
                FoldersUpdateGate.Release();
            }
        }

        public Task AddMusicFolderAsync(string folderPath)
        {
            var normalized = LibraryPathHelper.TryNormalizePath(folderPath);
            if (normalized == null) return Task.CompletedTask;
            return UpdateLibraryFoldersAsync(folders =>
            {
                if (folders.MusicFolders.Any(f => LibraryPathHelper.PathsEqual(f, normalized))) return false;
                folders.MusicFolders.Add(normalized);
                return true;
            });
        }

        public Task RemoveMusicFolderAsync(string folderPath) =>
            UpdateLibraryFoldersAsync(folders =>
            {
                var match = folders.MusicFolders.FirstOrDefault(f => LibraryPathHelper.PathsEqual(f, folderPath));
                return match != null && folders.MusicFolders.Remove(match); // saving also drops its scan time
            });

        #endregion

        #region Utility Methods

        public async Task UpdateFolderScanTimeAsync(string folderPath)
        {
            try
            {
                var normalized = LibraryPathHelper.TryNormalizePath(folderPath);
                if (normalized == null) return;
                await UpdateLibraryFoldersAsync(folders =>
                {
                    folders.FolderLastScanned[normalized] = DateTime.Now;
                    return true;
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error updating folder scan time: {ex.Message}");
            }
        }

        #endregion
    }
}
