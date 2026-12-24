using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using musicApp.Helpers;

namespace musicApp
{
    /// <summary><c>preferences.json</c> in %AppData%/musicApp (included when Clear Settings recycles *.json there).</summary>
    public class PreferencesManager
    {
        private static readonly string PreferencesFilePath = AppPaths.PreferencesPath;

        private static readonly JsonSerializerOptions LoadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        private static readonly JsonSerializerOptions SaveOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        public class AppPreferences
        {
            public GeneralPreferences General { get; set; } = new GeneralPreferences();
            public SidebarPreferences Sidebar { get; set; } = new SidebarPreferences();
            public PlaybackPreferences Playback { get; set; } = new PlaybackPreferences();
            public LibraryPreferences Library { get; set; } = new LibraryPreferences();
            public ThemePreferences Theme { get; set; } = new ThemePreferences();
            public ShortcutPreferences Shortcuts { get; set; } = new ShortcutPreferences();
            public VisualizerPreferences Visualizer { get; set; } = new VisualizerPreferences();
        }

        public class VisualizerPreferences
        {
            public const int ScaleMax = 100;

            /// <summary>0..100: higher draws the wave larger and lets quieter music push the picture.</summary>
            public int Sensitivity { get; set; } = 50;

            /// <summary>0..100: higher makes the motion settle more slowly after a hit.</summary>
            public int Smoothing { get; set; } = 50;

            public bool Trails { get; set; } = true;
            public bool TrackInfo { get; set; } = true;
            public bool ShowFrameRate { get; set; }

            public const int FractalQualityMax = 2;

            /// <summary>0 Low, 1 Medium, 2 High: resolution and detail of the fractal visualizer and Julia zoom.</summary>
            public int FractalQuality { get; set; } = FractalQualityMax;
        }

        public class ShortcutPreferences
        {
            /// <summary>Action name to key text ("Ctrl+Q"). Only changed keys are stored; "" means unbound.</summary>
            public Dictionary<string, string> Bindings { get; set; } = new Dictionary<string, string>();
        }

        public class ThemePreferences
        {
            /// <summary>When true, donation links are shown in About (and any other donation UI).</summary>
            public bool ShowDonationLinks { get; set; } = true;

            /// <summary>Glide when the mouse wheel turns instead of jumping.</summary>
            public bool SmoothScrolling { get; set; } = true;
        }

        public class LibraryPreferences
        {
            /// <summary>Watch an iTunes-style "Automatically Add to iTunes" folder and import what lands there.</summary>
            public bool AutoAddEnabled { get; set; }

            public string AutoAddFolder { get; set; } = "";
        }

        public class PlaybackPreferences
        {
            public bool VolumeNormalization { get; set; }

            public int CrossfadeSeconds { get; set; }

            public double CrossfadeRampSeconds { get; set; } = 2d;

            public AudioOutputBackend AudioBackend { get; set; } = AudioOutputBackend.WasapiShared;

            /// <summary>True = mixer chain volume; false = device volume; Settings checkbox label is inverted.</summary>
            public bool UseSoftwareSessionVolume { get; set; } = true;

            public int OutputSampleRateHz { get; set; } = PlaybackResampler.DefaultOutputSampleRateHz;

            public PlaybackOutputBits OutputBits { get; set; } = PlaybackOutputBitsUtil.Default;
        }

        public class GeneralPreferences
        {
            public const double UiFontSizeMin = 10;
            public const double UiFontSizeMax = 22;
            public const double UiFontSizeDefault = 14;

            public bool CheckForUpdates { get; set; }

            public bool AutomaticallyInstallUpdates { get; set; }

            public bool LaunchAppAfterUpdate { get; set; }

            public string Language { get; set; } = "en-system";

            /// <summary>WPF font family source string; empty = system / message font.</summary>
            public string UiFontFamily { get; set; } = "";

            public double UiFontSize { get; set; } = UiFontSizeDefault;
        }

        public class SidebarPreferences
        {
            public bool ShowAddMusic { get; set; }
            public bool ShowRescanLibrary { get; set; }
            public bool ShowRemoveMusic { get; set; }
            public bool ShowClearSettings { get; set; }
        }

        private static PreferencesManager? _instance;
        private static readonly object _lock = new object();

        public static PreferencesManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        _instance ??= new PreferencesManager();
                    }
                }
                return _instance;
            }
        }

        private PreferencesManager()
        {
            AppPaths.EnsureAppDataDirectory();
        }

        public AppPreferences LoadPreferencesSync()
        {
            try
            {
                if (File.Exists(PreferencesFilePath))
                {
                    var json = File.ReadAllText(PreferencesFilePath);
                    var prefs = JsonSerializer.Deserialize<AppPreferences>(json, LoadOptions);
                    if (prefs != null)
                    {
                        EnsureInitialized(prefs);
                        if (ApplyLegacyUpdatePreferenceMigrations(json, prefs))
                            SavePreferencesSync(prefs);
                        return prefs;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error loading preferences: {ex.Message}");
            }

            return CreateDefaultPreferences();
        }

        public async Task<AppPreferences> LoadPreferencesAsync()
        {
            try
            {
                if (File.Exists(PreferencesFilePath))
                {
                    var json = await File.ReadAllTextAsync(PreferencesFilePath);
                    var prefs = JsonSerializer.Deserialize<AppPreferences>(json, LoadOptions);
                    if (prefs != null)
                    {
                        EnsureInitialized(prefs);
                        if (ApplyLegacyUpdatePreferenceMigrations(json, prefs))
                            await SavePreferencesAsync(prefs);
                        return prefs;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error loading preferences: {ex.Message}");
            }

            return CreateDefaultPreferences();
        }

        /// <summary>
        /// Returns true when it changed prefs. Callers save it: the separate updater reads the file, and an
        /// in-memory-only migration left it seeing auto-install off.
        /// </summary>
        private static bool ApplyLegacyUpdatePreferenceMigrations(string rawJson, AppPreferences prefs)
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (!doc.RootElement.TryGetProperty("general", out var g))
                    return false;
                if (g.TryGetProperty("automaticallyInstallUpdates", out _) || !prefs.General.CheckForUpdates)
                    return false;
                prefs.General.AutomaticallyInstallUpdates = true;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void SavePreferencesSync(AppPreferences preferences)
        {
            try
            {
                EnsureInitialized(preferences);
                var json = JsonSerializer.Serialize(preferences, SaveOptions);
                File.WriteAllText(PreferencesFilePath, json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error saving preferences: {ex.Message}");
            }
        }

        public async Task SavePreferencesAsync(AppPreferences preferences)
        {
            try
            {
                EnsureInitialized(preferences);
                var json = JsonSerializer.Serialize(preferences, SaveOptions);
                await File.WriteAllTextAsync(PreferencesFilePath, json);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error saving preferences: {ex.Message}");
            }
        }

        public static void EnsureInitialized(AppPreferences preferences)
        {
            preferences.General ??= new GeneralPreferences();
            preferences.Sidebar ??= new SidebarPreferences();
            preferences.Playback ??= new PlaybackPreferences();
            preferences.Library ??= new LibraryPreferences();
            preferences.Theme ??= new ThemePreferences();
            preferences.Shortcuts ??= new ShortcutPreferences();
            preferences.Visualizer ??= new VisualizerPreferences();
            preferences.Visualizer.Sensitivity = Math.Clamp(preferences.Visualizer.Sensitivity, 0, VisualizerPreferences.ScaleMax);
            preferences.Visualizer.Smoothing = Math.Clamp(preferences.Visualizer.Smoothing, 0, VisualizerPreferences.ScaleMax);
            preferences.Visualizer.FractalQuality =
                Math.Clamp(preferences.Visualizer.FractalQuality, 0, VisualizerPreferences.FractalQualityMax);
            preferences.Shortcuts.Bindings ??= new Dictionary<string, string>();
            NormalizeShortcutBindings(preferences.Shortcuts.Bindings);
            preferences.Library.AutoAddFolder ??= "";
            preferences.General.Language ??= "en-system";
            preferences.General.UiFontFamily ??= "";
            preferences.General.UiFontSize = Math.Clamp(
                preferences.General.UiFontSize,
                GeneralPreferences.UiFontSizeMin,
                GeneralPreferences.UiFontSizeMax);
            preferences.Playback.CrossfadeSeconds = Math.Clamp(preferences.Playback.CrossfadeSeconds, 0, 15);
            if (preferences.Playback.CrossfadeSeconds <= 0)
                preferences.Playback.CrossfadeRampSeconds = 0;
            else
                preferences.Playback.CrossfadeRampSeconds = Math.Clamp(preferences.Playback.CrossfadeRampSeconds, 0, 120d);
            if (!Enum.IsDefined(typeof(AudioOutputBackend), preferences.Playback.AudioBackend))
                preferences.Playback.AudioBackend = AudioOutputBackend.WasapiShared;
            preferences.Playback.OutputSampleRateHz =
                PlaybackResampler.NormalizeOutputSampleRateHz(preferences.Playback.OutputSampleRateHz);
            preferences.Playback.OutputBits = PlaybackOutputBitsUtil.Normalize(preferences.Playback.OutputBits);
        }

        public static AppPreferences CreateDefaultPreferences()
        {
            return new AppPreferences
            {
                General = new GeneralPreferences(),
                Sidebar = new SidebarPreferences(),
                Playback = new PlaybackPreferences(),
                Library = new LibraryPreferences(),
                Theme = new ThemePreferences(),
                Shortcuts = new ShortcutPreferences(),
                Visualizer = new VisualizerPreferences()
            };
        }

        // Drop unknown actions, keys that don't parse, and entries that match the default
        private static void NormalizeShortcutBindings(Dictionary<string, string> bindings)
        {
            foreach (var (name, text) in bindings.ToList())
            {
                bool keep = Enum.TryParse<Hotkey.ShortcutAction>(name, out var action)
                    && Enum.IsDefined(action)
                    && action.ToString() == name
                    && text != null
                    && (text.Length == 0
                        || Hotkey.ShortcutGesture.TryParse(text) is { } g && g != Hotkey.ShortcutCatalog.Get(action).Default);
                if (!keep)
                    bindings.Remove(name);
            }

            // Two actions on one key (e.g. from an edited or imported file): the lookup keeps only the first, so the
            // other silently did nothing. Drop the later override instead, so that action falls back to its default.
            var used = new HashSet<Hotkey.ShortcutGesture>();
            foreach (var def in Hotkey.ShortcutCatalog.All)
            {
                var name = def.Action.ToString();
                if (bindings.ContainsKey(name) &&
                    Hotkey.ShortcutCatalog.Resolve(def.Action, bindings) is { } overridden && used.Contains(overridden))
                    bindings.Remove(name);
                if (Hotkey.ShortcutCatalog.Resolve(def.Action, bindings) is { } effective)
                    used.Add(effective);
            }
        }
    }
}
