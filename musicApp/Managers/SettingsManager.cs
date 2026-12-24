using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using musicApp.Constants;
using musicApp.Helpers;

namespace musicApp
{
    public class SettingsManager
    {
        private static readonly string SettingsFilePath = AppPaths.SettingsPath;

        public class AppSettings
        {
            public WindowStateSettings WindowState { get; set; } = new WindowStateSettings();
            public MiniPlayerWindowStateSettings MiniPlayerWindow { get; set; } = new MiniPlayerWindowStateSettings();
            public VisualizerWindowStateSettings VisualizerWindow { get; set; } = new VisualizerWindowStateSettings();
            public VisualizerWindowStateSettings FractalVisualizerWindow { get; set; } = new VisualizerWindowStateSettings();
            public VisualizerWindowStateSettings JuliaVisualizerWindow { get; set; } = new VisualizerWindowStateSettings();
            public PlayerSettings Player { get; set; } = new PlayerSettings();
            public string LastActiveView { get; set; } = "Library";

            /// <summary>Artists view: true shows the selected artist as an album grid, false as a song list.</summary>
            public bool ArtistsShowAlbums { get; set; }
        }

        /// <summary>Bounds are the windowed size, kept while fullscreen.</summary>
        public class VisualizerWindowStateSettings
        {
            public double Width { get; set; } = 960;
            public double Height { get; set; } = 540;
            public double? Left { get; set; }
            public double? Top { get; set; }
            public bool IsFullScreen { get; set; }
        }

        public class MiniPlayerWindowStateSettings
        {
            public double Width { get; set; } = 300;
            public double Height { get; set; } = 900;
            public double? Left { get; set; }
            public double? Top { get; set; }
            public bool IsOpen { get; set; }
        }

        public class PlayerSettings
        {
            public bool IsShuffleEnabled { get; set; } = false;
            public RepeatMode RepeatMode { get; set; } = RepeatMode.Off;

            /// <summary>Title bar volume slider 0–100; omitted in older settings files means default 100.</summary>
            public double? TitleBarVolume0To100 { get; set; }
        }

        public class WindowStateSettings
        {
            public bool IsMaximized { get; set; } = false;
            public double Width { get; set; } = 1200;
            public double Height { get; set; } = 700;
            public double Left { get; set; } = 100;
            public double Top { get; set; } = 100;
            public double SidebarWidth { get; set; } = UILayoutConstants.SidebarMinWidth;
            /// <summary>Set once the legacy 250 px default was checked, so a width the user later sets to 250 stays.</summary>
            public bool SidebarWidthMigrated { get; set; }
            public Dictionary<string, double> SongsViewColumnWidths { get; set; } = new Dictionary<string, double>();
            public Dictionary<string, Dictionary<string, double>> ColumnWidths { get; set; } = new Dictionary<string, Dictionary<string, double>>();
            public Dictionary<string, List<string>> ColumnVisibility { get; set; } = new Dictionary<string, List<string>>();
        }

        private static SettingsManager? _instance;
        private static readonly object _lock = new object();

        public static SettingsManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        _instance ??= new SettingsManager();
                    }
                }
                return _instance;
            }
        }

        private SettingsManager()
        {
            AppPaths.EnsureAppDataDirectory();
        }

        /// <summary>
        /// Older builds defaulted <see cref="WindowStateSettings.SidebarWidth"/> to 250 while the UI min width was 180.
        /// Normalize that legacy default so saved settings match the narrow sidebar (without wiping custom widths).
        /// </summary>
        private static void MigrateLegacySidebarWidth(WindowStateSettings ws)
        {
            const double legacyDefaultSidebarWidth = 250;
            if (ws.SidebarWidthMigrated)
                return;
            if (Math.Abs(ws.SidebarWidth - legacyDefaultSidebarWidth) < 0.5)
                ws.SidebarWidth = UILayoutConstants.SidebarMinWidth;
            ws.SidebarWidthMigrated = true;
        }

        #region Settings Management

        public AppSettings LoadSettingsSync()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    var json = File.ReadAllText(SettingsFilePath);
                    var options = new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    };
                    var settings = JsonSerializer.Deserialize<AppSettings>(json, options);

                    if (settings != null)
                    {
                        settings.Player ??= new PlayerSettings();
                        settings.WindowState ??= new WindowStateSettings();
                        settings.MiniPlayerWindow ??= new MiniPlayerWindowStateSettings();
                        settings.VisualizerWindow ??= new VisualizerWindowStateSettings();
                        settings.FractalVisualizerWindow ??= new VisualizerWindowStateSettings();
                        settings.JuliaVisualizerWindow ??= new VisualizerWindowStateSettings();
                        MigrateLegacySidebarWidth(settings.WindowState);
                        return settings;
                    }
                }
            }
            catch
            {
            }

            return new AppSettings
            {
                Player = new PlayerSettings(),
                WindowState = new WindowStateSettings()
            };
        }

        public async Task<AppSettings> LoadSettingsAsync() =>
            await TryLoadSettingsAsync() ?? new AppSettings();

        /// <summary>Defaults when there is no file yet; null when the file exists but could not be read.</summary>
        private static async Task<AppSettings?> TryLoadSettingsAsync()
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                    return new AppSettings();

                var json = await File.ReadAllTextAsync(SettingsFilePath);
                var options = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };
                var settings = JsonSerializer.Deserialize<AppSettings>(json, options);
                if (settings == null)
                    return null;

                settings.Player ??= new PlayerSettings();
                settings.WindowState ??= new WindowStateSettings();
                settings.MiniPlayerWindow ??= new MiniPlayerWindowStateSettings();
                settings.VisualizerWindow ??= new VisualizerWindowStateSettings();
                settings.FractalVisualizerWindow ??= new VisualizerWindowStateSettings();
                settings.JuliaVisualizerWindow ??= new VisualizerWindowStateSettings();
                MigrateLegacySidebarWidth(settings.WindowState);
                return settings;
            }
            catch
            {
                return null;
            }
        }

        public async Task SaveSettingsAsync(AppSettings settings)
        {
            try
            {
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                };
                var json = JsonSerializer.Serialize(settings, options);
                await File.WriteAllTextAsync(SettingsFilePath, json);
            }
            catch
            {
            }
        }

        private static readonly SemaphoreSlim UpdateGate = new(1, 1);

        /// <summary>
        /// Loads the file, applies one change, and saves, one caller at a time. Writers that save a whole
        /// AppSettings they loaded earlier overwrite fields others changed since (columns, shuffle, volume).
        /// Continues on the caller's context, so <paramref name="mutate"/> may read UI state.
        /// </summary>
        public async Task UpdateSettingsAsync(Action<AppSettings> mutate)
        {
            await UpdateGate.WaitAsync();
            try
            {
                // An unreadable file (mid-write elsewhere, corrupt) must not be replaced by defaults plus one change.
                if (await TryLoadSettingsAsync() is not { } settings)
                    return;
                mutate(settings);
                await SaveSettingsAsync(settings);
            }
            finally
            {
                UpdateGate.Release();
            }
        }

        public void SaveSettingsSync(AppSettings settings)
        {
            AppPaths.EnsureAppDataDirectory();
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };
            var json = JsonSerializer.Serialize(settings, options);
            File.WriteAllText(SettingsFilePath, json);
        }

        #endregion

        #region Player Settings

        public async Task<bool> GetShuffleStateAsync()
        {
            var settings = await LoadSettingsAsync();
            return settings.Player?.IsShuffleEnabled ?? false;
        }

        public Task SetShuffleStateAsync(bool isEnabled) =>
            UpdateSettingsAsync(s => s.Player.IsShuffleEnabled = isEnabled);

        public async Task<RepeatMode> GetRepeatModeAsync()
        {
            var settings = await LoadSettingsAsync();
            return settings.Player?.RepeatMode ?? RepeatMode.Off;
        }

        public Task SetRepeatModeAsync(RepeatMode repeatMode) =>
            UpdateSettingsAsync(s => s.Player.RepeatMode = repeatMode);

        public Task SetTitleBarVolume0To100Async(double volume0To100) =>
            UpdateSettingsAsync(s => s.Player.TitleBarVolume0To100 = Math.Clamp(volume0To100, 0, 100));

        public async Task<double> GetTitleBarVolume0To100Async()
        {
            var settings = await LoadSettingsAsync();
            var v = settings.Player?.TitleBarVolume0To100;
            if (!v.HasValue)
                return 100;
            return Math.Clamp(v.Value, 0, 100);
        }

        #endregion
    }
}
