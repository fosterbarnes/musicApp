using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using musicApp;
using musicApp.Dialogs;
using musicApp.Helpers;
using musicApp.Hotkey;

namespace musicApp.Views
{
    public partial class SettingsView : Window
    {
        private static readonly string[] SettingsSectionOrder =
        {
            "General", "Playback", "Library", "KeyboardShortcuts", "Theme", "About"
        };

        private PreferencesManager.AppPreferences _preferences = PreferencesManager.CreateDefaultPreferences();
        private string _aboutInstallPath = "";
        private string _aboutSettingsPath = "";
        private string _fileStorageMusicPathOpen = "";
        private bool _playbackNormalizationCheckLoading;
        private bool _sidebarLibraryActionCheckLoading;
        private bool _autoAddUiLoading;
        private bool _themeDonationLinksCheckLoading;
        private bool _themeSmoothScrollingCheckLoading;
        private bool _libraryAlbumArtScanGuiBusy;
        private bool _generalFontUiLoading;
        private bool _visualizerUiLoading = true; // sliders raise ValueChanged during InitializeComponent
        private bool _generalUIFontSizeTextLoading;

        private readonly ObservableCollection<KeyboardShortcutRow> _shortcutRows = new();
        // Pending key changes; copied into preferences on OK/Apply
        private Dictionary<string, string> _shortcutDraft = new();
        private KeyboardShortcutRow? _capturingShortcutRow;
        private CancellationTokenSource? _libraryAlbumArtScanCts;

        public SettingsView(string? launchSection = null)
        {
            InitializeComponent();
            SourceInitialized += (_, _) => WindowsTitleBarTheme.ApplyImmersiveDarkMode(this);
            KeyboardShortcutsInAppListView.ItemsSource = _shortcutRows;
            KeyboardShortcutsGlobalListView.ItemsSource = KeyboardShortcutCatalog.Global;
            PreviewKeyDown += SettingsView_PreviewKeyDown;
            Loaded += SettingsView_Loaded;
            ShowSection(launchSection ?? "General");
        }

        protected override void OnClosed(EventArgs e)
        {
            // The scan's progress UI goes away with this window, so the scan stops too.
            _libraryAlbumArtScanCts?.Cancel();
            CleanupLibraryAlbumArtScanGuiState();
            base.OnClosed(e);
            WindowFocusHelper.ScheduleActivateOwner(this);
        }

        private void SettingsView_Loaded(object sender, RoutedEventArgs e)
        {
            ApplyAboutTitle();
            ApplyAboutVersionSubtitle();

            try
            {
                var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                _aboutInstallPath = string.IsNullOrEmpty(baseDir) ? "-" : baseDir;
            }
            catch
            {
                _aboutInstallPath = "-";
            }

            SetAboutPathRichText(AboutInstallLocationText, _aboutInstallPath);
            AboutOpenInstallLocationButton.IsEnabled = CanOpenAboutFolder(_aboutInstallPath);

            try
            {
                _aboutSettingsPath = LibraryManager.SettingsDirectoryPath;
            }
            catch
            {
                _aboutSettingsPath = "-";
            }

            SetAboutPathRichText(AboutSettingsLocationText, _aboutSettingsPath);
            AboutOpenSettingsLocationButton.IsEnabled = CanOpenAboutFolder(_aboutSettingsPath);

            FileStorageSettingsPathText.Text = _aboutSettingsPath ?? "";
            FileStorageOpenSettingsPathButton.IsEnabled = CanOpenAboutFolder(_aboutSettingsPath);

            _ = LoadFileStorageMusicPathsAsync();

            _generalFontUiLoading = true;
            try
            {
                AppLanguageCatalog.PopulateGeneralLanguageComboBox(GeneralLanguageComboBox);
                SystemFontCatalog.PopulateFontFamilyComboBox(GeneralFontFamilyComboBox);
                LoadPreferencesIntoUi();
            }
            finally
            {
                _generalFontUiLoading = false;
            }

            UpdateLibraryActionButtonsEnabled();
            RefreshPlaybackNormalizationStatsLine();
        }

        private void RefreshPlaybackNormalizationStatsLine()
        {
            if (Owner is not MainWindow mw)
            {
                PlaybackLoudnormCacheStatsText.Text = "—";
                return;
            }

            try
            {
                var total = mw.CopyLibraryFilePathsForLoudnormStats().Count;
                PlaybackLoudnormCacheStatsText.Text = $"0/{total}";
            }
            catch
            {
                PlaybackLoudnormCacheStatsText.Text = "—";
            }
        }

        private async Task LoadFileStorageMusicPathsAsync()
        {
            try
            {
                var folders = await LibraryManager.Instance.GetMusicFoldersAsync();
                string display;
                if (folders == null || folders.Count == 0)
                {
                    display = "-";
                    _fileStorageMusicPathOpen = "";
                }
                else
                {
                    display = string.Join(Environment.NewLine, folders);
                    _fileStorageMusicPathOpen = folders[0] ?? "";
                }

                await Dispatcher.InvokeAsync(() =>
                {
                    FileStorageMusicLibraryPathText.Text = display ?? "";
                    FileStorageOpenMusicLibraryButton.IsEnabled = CanOpenAboutFolder(_fileStorageMusicPathOpen);
                });
            }
            catch
            {
                _fileStorageMusicPathOpen = "";
                await Dispatcher.InvokeAsync(() =>
                {
                    FileStorageMusicLibraryPathText.Text = "-";
                    FileStorageOpenMusicLibraryButton.IsEnabled = false;
                });
            }
        }

        private void FileStorageOpenMusicLibrary_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderInExplorer(_fileStorageMusicPathOpen);
        }

        private void FileStorageOpenSettingsPath_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderInExplorer(_aboutSettingsPath);
        }

        private void UpdateLibraryActionButtonsEnabled()
        {
            var canRunLibraryActions = Owner is MainWindow && !_libraryAlbumArtScanGuiBusy;
            LibraryAddMusicButton.IsEnabled = canRunLibraryActions;
            LibraryRescanLibraryButton.IsEnabled = canRunLibraryActions;
            LibraryRemoveMusicButton.IsEnabled = canRunLibraryActions;
            LibraryClearSettingsButton.IsEnabled = canRunLibraryActions;
            LibraryScanMissingAlbumArtButton.IsEnabled = canRunLibraryActions;
        }

        private MainWindow? OwnerMainWhenLibraryIdle()
        {
            if (_libraryAlbumArtScanGuiBusy) return null;
            return Owner as MainWindow;
        }

        private async void LibraryAddMusicButton_Click(object sender, RoutedEventArgs e)
        {
            var main = OwnerMainWhenLibraryIdle();
            if (main != null)
                await main.RunAddMusicFromSettingsAsync();
            await RefreshAutoAddDestinationAsync();
        }

        private async void LibraryRescanLibraryButton_Click(object sender, RoutedEventArgs e)
        {
            var main = OwnerMainWhenLibraryIdle();
            if (main != null)
                await main.RunRescanLibraryFromSettingsAsync();
        }

        private async void LibraryRemoveMusicButton_Click(object sender, RoutedEventArgs e)
        {
            var main = OwnerMainWhenLibraryIdle();
            if (main != null)
                await main.RunRemoveMusicFromSettingsAsync();
            // "Moves to" depends on the library folders.
            await RefreshAutoAddDestinationAsync();
        }

        private void LibraryClearSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            var main = OwnerMainWhenLibraryIdle();
            if (main != null)
                main.RunClearSettingsFromSettings();
        }

        private void CleanupLibraryAlbumArtScanGuiState()
        {
            _libraryAlbumArtScanGuiBusy = false;
            LibraryAlbumArtScanProgressPanel.Visibility = Visibility.Collapsed;
            LibraryScanMissingAlbumArtButton.Content = "Scan";
            UpdateLibraryActionButtonsEnabled();
        }

        private async void LibraryScanMissingAlbumArtButton_Click(object sender, RoutedEventArgs e)
        {
            if (_libraryAlbumArtScanGuiBusy || Owner is not MainWindow main)
                return;

            _libraryAlbumArtScanGuiBusy = true;
            LibraryScanMissingAlbumArtButton.Content = "Scanning...";
            LibraryAlbumArtScanProgressStatusText.Text = "Starting scan…";
            LibraryAlbumArtScanProgressBar.IsIndeterminate = true;
            LibraryAlbumArtScanProgressBar.Value = 0;
            LibraryAlbumArtScanProgressPanel.Visibility = Visibility.Visible;
            UpdateLibraryActionButtonsEnabled();

            var progress = new Progress<RemoteAlbumArtScanUiProgress>(p =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    LibraryAlbumArtScanProgressStatusText.Text = p.Message;
                    if (p.Total < 0)
                    {
                        LibraryAlbumArtScanProgressBar.IsIndeterminate = true;
                        return;
                    }

                    if (LibraryAlbumArtScanProgressBar.IsIndeterminate)
                        LibraryAlbumArtScanProgressBar.IsIndeterminate = false;
                    LibraryAlbumArtScanProgressBar.Maximum = p.Total;
                    LibraryAlbumArtScanProgressBar.Value = Math.Min(p.Done, p.Total);
                }), DispatcherPriority.Background);
            });

            using var scanCts = new CancellationTokenSource();
            _libraryAlbumArtScanCts = scanCts;
            try
            {
                var (ok, skipped, failed) =
                    await main.RunScanMissingRemoteAlbumArtAsync(progress, scanCts.Token).ConfigureAwait(true);

                LibraryAlbumArtScanProgressStatusText.Text = ok == 0 && failed == 0
                    ? $"Done. Nothing new to embed (skipped {skipped})."
                    : $"Done. Saved {ok}, skipped {skipped}, failed {failed}.";
            }
            catch (OperationCanceledException)
            {
                LibraryAlbumArtScanProgressStatusText.Text = "Canceled.";
            }
            catch (Exception ex)
            {
                LibraryAlbumArtScanProgressStatusText.Text = $"Error: {ex.Message}";
            }
            finally
            {
                _libraryAlbumArtScanCts = null;
                _libraryAlbumArtScanGuiBusy = false;
                LibraryScanMissingAlbumArtButton.Content = "Scan";
                LibraryAlbumArtScanProgressBar.IsIndeterminate = false;
                UpdateLibraryActionButtonsEnabled();
            }
        }

        private void SidebarLibraryActionShowInSidebar_CheckChanged(object sender, RoutedEventArgs e)
        {
            if (_sidebarLibraryActionCheckLoading)
                return;
            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.Sidebar.ShowAddMusic = SidebarAddMusicCheckBox.IsChecked == true;
            _preferences.Sidebar.ShowRescanLibrary = SidebarRescanLibraryCheckBox.IsChecked == true;
            _preferences.Sidebar.ShowRemoveMusic = SidebarRemoveMusicCheckBox.IsChecked == true;
            _preferences.Sidebar.ShowClearSettings = SidebarClearSettingsCheckBox.IsChecked == true;
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            if (Owner is MainWindow main)
                main.ApplySidebarPreferences();
        }

        // Auto-add saves right away (like the sidebar checkboxes) so the watcher follows the toggle.
        private async void LibraryAutoAddCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_autoAddUiLoading)
                return;
            PreferencesManager.EnsureInitialized(_preferences);
            var enable = LibraryAutoAddCheckBox.IsChecked == true;
            var folder = _preferences.Library.AutoAddFolder;
            if (enable)
            {
                var musicFolders = await LibraryManager.Instance.GetMusicFoldersAsync();
                // Unchecked again while the folders loaded: that newer change already saved.
                if (LibraryAutoAddCheckBox.IsChecked != true)
                    return;
                if (string.IsNullOrWhiteSpace(folder))
                    folder = AutoAddFolderLocator.Detect(musicFolders) ?? PickAutoAddFolder();
                if (folder == null || !TryPrepareAutoAddFolder(folder, musicFolders))
                {
                    SetAutoAddCheckBoxQuietly(false);
                    return;
                }
            }
            SaveAutoAddPreferences(enable, folder ?? "");
        }

        private async void LibraryAutoAddBrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var folder = PickAutoAddFolder();
            if (folder == null)
                return;
            PreferencesManager.EnsureInitialized(_preferences);
            // Validate even while off, or a folder inside the library is saved and only fails at enable.
            if (!TryPrepareAutoAddFolder(folder, await LibraryManager.Instance.GetMusicFoldersAsync()))
                return;
            SaveAutoAddPreferences(_preferences.Library.AutoAddEnabled, folder);
        }

        private string? PickAutoAddFolder()
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Automatically add folder" };
            var current = _preferences.Library.AutoAddFolder;
            if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                dialog.InitialDirectory = current;
            return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        }

        // Creates the folder like iTunes does, and refuses one that has no library to add into or overlaps it.
        private bool TryPrepareAutoAddFolder(string folder, IReadOnlyList<string> musicFolders)
        {
            if (musicFolders.Count == 0)
            {
                MessageDialog.Show(this, "Automatically Add", "Add a music folder to your library first.",
                    MessageDialog.Buttons.Ok);
                return false;
            }
            if (AutoAddFolderLocator.DestinationRoot(folder, musicFolders) == null)
            {
                MessageDialog.Show(this, "Automatically Add",
                    "Choose a folder outside your music library folders.", MessageDialog.Buttons.Ok);
                return false;
            }
            try
            {
                Directory.CreateDirectory(folder);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                           or NotSupportedException)
            {
                MessageDialog.Show(this, "Automatically Add", $"Could not create the folder: {ex.Message}",
                    MessageDialog.Buttons.Ok);
                return false;
            }
        }

        private void SaveAutoAddPreferences(bool enabled, string folder)
        {
            _preferences.Library.AutoAddEnabled = enabled;
            _preferences.Library.AutoAddFolder = folder;
            LibraryAutoAddFolderText.Text = folder;
            _ = RefreshAutoAddDestinationAsync();
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            if (Owner is MainWindow main)
                main.ApplyAutoAddPreferences();
        }

        // Same rule the importer uses, so the shown folder is where songs really go.
        private async Task RefreshAutoAddDestinationAsync()
        {
            var folder = _preferences.Library.AutoAddFolder;
            var musicFolders = await LibraryManager.Instance.GetMusicFoldersAsync();
            LibraryAutoAddDestinationText.Text = string.IsNullOrWhiteSpace(folder)
                ? ""
                : AutoAddFolderLocator.DestinationRoot(folder, musicFolders) ?? "";
        }

        private void SetAutoAddCheckBoxQuietly(bool value)
        {
            _autoAddUiLoading = true;
            try
            {
                LibraryAutoAddCheckBox.IsChecked = value;
            }
            finally
            {
                _autoAddUiLoading = false;
            }
        }

        private void LoadPreferencesIntoUi()
        {
            _preferences = PreferencesManager.Instance.LoadPreferencesSync();
            PreferencesManager.EnsureInitialized(_preferences);
            BindPreferencesModelToUi();
        }

        private void BindPreferencesModelToUi()
        {
            var g = _preferences.General;
            GeneralCheckForUpdatesCheckBox.IsChecked = g.CheckForUpdates;
            GeneralAutoInstallUpdatesCheckBox.IsChecked = g.AutomaticallyInstallUpdates;
            GeneralLaunchAfterUpdateCheckBox.IsChecked = g.LaunchAppAfterUpdate;

            var lang = g.Language ?? AppLanguageCatalog.SystemLanguageTag;
            var langItem = GeneralLanguageComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => i.Tag is string s && s == lang);
            GeneralLanguageComboBox.SelectedItem = langItem
                ?? GeneralLanguageComboBox.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag is string s && s == AppLanguageCatalog.SystemLanguageTag);

            var wantFont = _preferences.General.UiFontFamily ?? SystemFontCatalog.SystemDefaultTag;
            var fontItem = GeneralFontFamilyComboBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i =>
                    i.Tag is string t && string.Equals(t, wantFont, StringComparison.OrdinalIgnoreCase));
            GeneralFontFamilyComboBox.SelectedItem = fontItem
                ?? GeneralFontFamilyComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault();

            GeneralUIFontSizeSlider.ValueChanged -= GeneralUIFontSizeSlider_ValueChanged;
            GeneralUIFontSizeSlider.Value = _preferences.General.UiFontSize;
            GeneralUIFontSizeSlider.ValueChanged += GeneralUIFontSizeSlider_ValueChanged;

            if (GeneralUIFontSizeTextBox is not null)
            {
                _generalUIFontSizeTextLoading = true;
                try
                {
                    GeneralUIFontSizeTextBox.Text = ((int)Math.Round(_preferences.General.UiFontSize)).ToString(
                        CultureInfo.CurrentCulture);
                }
                finally
                {
                    _generalUIFontSizeTextLoading = false;
                }
            }

            UpdateGeneralFontPreview();

            var sb = _preferences.Sidebar;
            _sidebarLibraryActionCheckLoading = true;
            try
            {
                SidebarAddMusicCheckBox.IsChecked = sb.ShowAddMusic;
                SidebarRescanLibraryCheckBox.IsChecked = sb.ShowRescanLibrary;
                SidebarRemoveMusicCheckBox.IsChecked = sb.ShowRemoveMusic;
                SidebarClearSettingsCheckBox.IsChecked = sb.ShowClearSettings;
            }
            finally
            {
                _sidebarLibraryActionCheckLoading = false;
            }

            _autoAddUiLoading = true;
            try
            {
                LibraryAutoAddCheckBox.IsChecked = _preferences.Library.AutoAddEnabled;
                LibraryAutoAddFolderText.Text = _preferences.Library.AutoAddFolder;
            }
            finally
            {
                _autoAddUiLoading = false;
            }
            _ = RefreshAutoAddDestinationAsync();

            _playbackNormalizationCheckLoading = true;
            try
            {
                PlaybackVolumeNormalizationCheckBox.IsChecked = _preferences.Playback.VolumeNormalization;
            }
            finally
            {
                _playbackNormalizationCheckLoading = false;
            }

            PlaybackCrossfadeSlider.ValueChanged -= PlaybackCrossfadeSlider_ValueChanged;
            PlaybackCrossfadeSlider.Value = _preferences.Playback.CrossfadeSeconds;
            PlaybackCrossfadeSlider.ValueChanged += PlaybackCrossfadeSlider_ValueChanged;

            _playbackCrossfadeRampTextLoading = true;
            try
            {
                PlaybackCrossfadeRampTextBox.Text = _preferences.Playback.CrossfadeRampSeconds.ToString(
                    "0.######",
                    CultureInfo.CurrentCulture);
            }
            finally
            {
                _playbackCrossfadeRampTextLoading = false;
            }

            _playbackAudioOutputUiLoading = true;
            try
            {
                var want = _preferences.Playback.AudioBackend.ToString();
                var backendItem = PlaybackAudioBackendComboBox.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag is string t && t == want);
                PlaybackAudioBackendComboBox.SelectedItem = backendItem
                    ?? PlaybackAudioBackendComboBox.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(i => i.Tag is string t && t == AudioOutputBackend.WasapiShared.ToString());

                PlaybackSoftwareVolumeCheckBox.IsChecked = !_preferences.Playback.UseSoftwareSessionVolume;

                var rateHz = _preferences.Playback.OutputSampleRateHz;
                var rateTag = rateHz.ToString(CultureInfo.InvariantCulture);
                var rateItem = PlaybackOutputSampleRateComboBox.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag is string t && t == rateTag);
                PlaybackOutputSampleRateComboBox.SelectedItem = rateItem
                    ?? PlaybackOutputSampleRateComboBox.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(i => i.Tag is string t && t == "48000");

                var wantBits = _preferences.Playback.OutputBits.ToString();
                var bitsItem = PlaybackOutputBitsComboBox.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => i.Tag is string t && t == wantBits);
                PlaybackOutputBitsComboBox.SelectedItem = bitsItem
                    ?? PlaybackOutputBitsComboBox.Items.OfType<ComboBoxItem>()
                        .FirstOrDefault(i => i.Tag is string t && t == nameof(PlaybackOutputBits.Pcm16));
            }
            finally
            {
                _playbackAudioOutputUiLoading = false;
            }

            _visualizerUiLoading = true;
            try
            {
                VisualizerSensitivitySlider.Value = _preferences.Visualizer.Sensitivity;
                VisualizerSmoothingSlider.Value = _preferences.Visualizer.Smoothing;
                VisualizerTrailsCheckBox.IsChecked = _preferences.Visualizer.Trails;
                VisualizerTrackInfoCheckBox.IsChecked = _preferences.Visualizer.TrackInfo;
                VisualizerFrameRateCheckBox.IsChecked = _preferences.Visualizer.ShowFrameRate;
                VisualizerFractalQualityComboBox.SelectedIndex = _preferences.Visualizer.FractalQuality;
            }
            finally
            {
                _visualizerUiLoading = false;
            }

            _themeDonationLinksCheckLoading = true;
            try
            {
                ThemeShowDonationLinksCheckBox.IsChecked = _preferences.Theme.ShowDonationLinks;
            }
            finally
            {
                _themeDonationLinksCheckLoading = false;
            }

            _themeSmoothScrollingCheckLoading = true;
            try
            {
                ThemeSmoothScrollingCheckBox.IsChecked = _preferences.Theme.SmoothScrolling;
            }
            finally
            {
                _themeSmoothScrollingCheckLoading = false;
            }

            ApplyDonationLinksVisibility();
            BindShortcutRows();
        }

        private void BindShortcutRows()
        {
            EndShortcutCapture();
            _shortcutDraft = new Dictionary<string, string>(_preferences.Shortcuts.Bindings);
            _shortcutRows.Clear();
            foreach (var def in ShortcutCatalog.All)
                _shortcutRows.Add(new KeyboardShortcutRow { Action = def.Action, Name = def.Name, Shortcut = ShortcutLabel(def.Action) });
            foreach (var row in KeyboardShortcutCatalog.FixedInApp)
                _shortcutRows.Add(row);
            ShowShortcutStatus(null);
        }

        // Status line under the table: only shown for conflicts and cleared keys
        private void ShowShortcutStatus(string? text)
        {
            KeyboardShortcutsStatusText.Text = text ?? "";
            KeyboardShortcutsStatusText.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private string ShortcutLabel(ShortcutAction action) =>
            ShortcutCatalog.Resolve(action, _shortcutDraft)?.ToDisplayString() ?? "None";

        private void ShortcutKeyButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: KeyboardShortcutRow { IsEditable: true } row } button)
                return;
            EndShortcutCapture();
            _capturingShortcutRow = row;
            row.IsCapturing = true;
            row.Shortcut = "Press a key";
            button.Focus();
        }

        private void ShortcutKeyButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is Button { Tag: KeyboardShortcutRow row } && ReferenceEquals(row, _capturingShortcutRow))
                EndShortcutCapture();
        }

        private void EndShortcutCapture()
        {
            if (_capturingShortcutRow is not { Action: { } action } row)
                return;
            _capturingShortcutRow = null;
            row.IsCapturing = false;
            row.Shortcut = ShortcutLabel(action);
        }

        // While a row is listening, every key goes to it (so Enter/Esc don't hit OK/Cancel)
        private void SettingsView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_capturingShortcutRow is not { Action: { } action })
                return;
            e.Handled = true;

            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            if (ShortcutCatalog.IsModifierKey(key))
                return;

            if (mods == ModifierKeys.None && key is Key.Escape or Key.Back)
            {
                if (key == Key.Back)
                {
                    SetShortcutDraft(action, null);
                    ShowShortcutStatus($"{ShortcutCatalog.Get(action).Name} has no key now.");
                }
                EndShortcutCapture();
                return;
            }

            var gesture = new ShortcutGesture(key, mods);
            if (ShortcutCatalog.IsReserved(gesture))
            {
                ShowShortcutStatus($"{gesture.ToDisplayString()} is reserved. Try another key.");
                return;
            }

            // One key, one action: take it away from whoever had it
            var takenFrom = ShortcutCatalog.All
                .Where(d => d.Action != action && ShortcutCatalog.Resolve(d.Action, _shortcutDraft) == gesture)
                .ToList();
            foreach (var other in takenFrom)
            {
                SetShortcutDraft(other.Action, null);
                if (_shortcutRows.FirstOrDefault(r => r.Action == other.Action) is { } otherRow)
                    otherRow.Shortcut = ShortcutLabel(other.Action);
            }

            SetShortcutDraft(action, gesture);
            ShowShortcutStatus(takenFrom.Count == 0
                ? null
                : $"{gesture.ToDisplayString()} moved from {string.Join(", ", takenFrom.Select(d => d.Name))}, which now has no key.");
            EndShortcutCapture();
        }

        // Only differences from the default are stored; "" means unbound
        private void SetShortcutDraft(ShortcutAction action, ShortcutGesture? gesture)
        {
            var name = action.ToString();
            if (gesture == ShortcutCatalog.Get(action).Default)
                _shortcutDraft.Remove(name);
            else
                _shortcutDraft[name] = gesture?.ToString() ?? "";
        }

        private void RestoreDefaultsButton_Click(object sender, RoutedEventArgs e)
        {
            _generalFontUiLoading = true;
            try
            {
                _preferences = PreferencesManager.CreateDefaultPreferences();
                PreferencesManager.EnsureInitialized(_preferences);
                BindPreferencesModelToUi();
            }
            finally
            {
                _generalFontUiLoading = false;
            }

            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void GeneralExportSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Exports the edits on screen without saving them: Cancel on Settings must still discard them.
                ReadUiIntoPreferences();

                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Export Settings",
                    Filter = SettingsBundleIO.FileFilter,
                    FileName = SettingsBundleIO.DefaultExportFileName,
                    AddExtension = true,
                    DefaultExt = ".json"
                };

                if (dlg.ShowDialog(this) != true)
                    return;

                var settings = SettingsManager.Instance.LoadSettingsSync();
                SettingsBundleIO.Export(dlg.FileName, settings, _preferences);
                MessageDialog.Show(this, "Export Settings", "Settings exported successfully.", MessageDialog.Buttons.Ok);
            }
            catch (Exception ex)
            {
                MessageDialog.Show(this, "Export Settings", $"Failed to export settings: {ex.Message}", MessageDialog.Buttons.Ok);
            }
        }

        private void GeneralImportSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Import Settings",
                    Filter = SettingsBundleIO.FileFilter,
                    CheckFileExists = true
                };

                if (dlg.ShowDialog(this) != true)
                    return;

                var confirm = MessageDialog.Show(
                    this,
                    "Import Settings",
                    "This will replace your current settings and preferences (not your music library).\n\nContinue?",
                    MessageDialog.Buttons.YesNo);
                if (confirm != true)
                    return;

                var bundle = SettingsBundleIO.Import(dlg.FileName);

                if (bundle.Settings != null)
                    SettingsManager.Instance.SaveSettingsSync(bundle.Settings);

                if (bundle.Preferences != null)
                {
                    PreferencesManager.EnsureInitialized(bundle.Preferences);
                    PreferencesManager.Instance.SavePreferencesSync(bundle.Preferences);
                    _preferences = bundle.Preferences;
                }
                else
                {
                    _preferences = PreferencesManager.Instance.LoadPreferencesSync();
                }

                _generalFontUiLoading = true;
                try
                {
                    BindPreferencesModelToUi();
                }
                finally
                {
                    _generalFontUiLoading = false;
                }

                if (Owner is MainWindow main)
                    main.ApplyImportedSettingsFromDisk();
                else
                    NotifyMainWindowIfOwner();

                MessageDialog.Show(this, "Import Settings", "Settings imported successfully.", MessageDialog.Buttons.Ok);
            }
            catch (Exception ex)
            {
                MessageDialog.Show(this, "Import Settings", $"Failed to import settings: {ex.Message}", MessageDialog.Buttons.Ok);
            }
        }

        private bool _playbackCrossfadeRampTextLoading;
        private bool _playbackAudioOutputUiLoading;

        private void PlaybackCrossfadeRampTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_playbackCrossfadeRampTextLoading)
                return;
            CommitPlaybackCrossfadeRampFromTextBox();
        }

        private void CommitPlaybackCrossfadeRampFromTextBox()
        {
            if (!double.TryParse(
                    PlaybackCrossfadeRampTextBox.Text.Trim(),
                    NumberStyles.Float,
                    CultureInfo.CurrentCulture,
                    out var v))
            {
                v = Math.Clamp((int)Math.Round(PlaybackCrossfadeSlider.Value), 0, 15) <= 0 ? 0d : 2d;
            }

            v = Math.Clamp(v, 0, 120d);
            if (Math.Clamp((int)Math.Round(PlaybackCrossfadeSlider.Value), 0, 15) <= 0)
                v = 0;
            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.Playback.CrossfadeRampSeconds = v;
            _playbackCrossfadeRampTextLoading = true;
            try
            {
                PlaybackCrossfadeRampTextBox.Text = v.ToString("0.######", CultureInfo.CurrentCulture);
            }
            finally
            {
                _playbackCrossfadeRampTextLoading = false;
            }

            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void ReadUiIntoPreferences()
        {
            PreferencesManager.EnsureInitialized(_preferences);
            CommitGeneralUIFontSizeFromTextBox();

            _preferences.General.CheckForUpdates = GeneralCheckForUpdatesCheckBox.IsChecked == true;
            _preferences.General.AutomaticallyInstallUpdates = GeneralAutoInstallUpdatesCheckBox.IsChecked == true;
            _preferences.General.LaunchAppAfterUpdate = GeneralLaunchAfterUpdateCheckBox.IsChecked == true;
            if (GeneralLanguageComboBox.SelectedItem is ComboBoxItem langItem && langItem.Tag is string code)
                _preferences.General.Language = code;
            else
                _preferences.General.Language = AppLanguageCatalog.SystemLanguageTag;

            if (GeneralFontFamilyComboBox.SelectedItem is ComboBoxItem fontItem && fontItem.Tag is string fontTag)
                _preferences.General.UiFontFamily = fontTag;
            else
                _preferences.General.UiFontFamily = SystemFontCatalog.SystemDefaultTag;

            _preferences.General.UiFontSize = Math.Clamp(
                GeneralUIFontSizeSlider.Value,
                PreferencesManager.GeneralPreferences.UiFontSizeMin,
                PreferencesManager.GeneralPreferences.UiFontSizeMax);

            _preferences.Sidebar.ShowAddMusic = SidebarAddMusicCheckBox.IsChecked == true;
            _preferences.Sidebar.ShowRescanLibrary = SidebarRescanLibraryCheckBox.IsChecked == true;
            _preferences.Sidebar.ShowRemoveMusic = SidebarRemoveMusicCheckBox.IsChecked == true;
            _preferences.Sidebar.ShowClearSettings = SidebarClearSettingsCheckBox.IsChecked == true;

            _preferences.Shortcuts.Bindings = new Dictionary<string, string>(_shortcutDraft);

            _preferences.Playback.VolumeNormalization = PlaybackVolumeNormalizationCheckBox.IsChecked == true;
            var crossfadeSec = Math.Clamp((int)Math.Round(PlaybackCrossfadeSlider.Value), 0, 15);
            _preferences.Playback.CrossfadeSeconds = crossfadeSec;
            if (crossfadeSec <= 0)
                _preferences.Playback.CrossfadeRampSeconds = 0;
            else if (double.TryParse(
                         PlaybackCrossfadeRampTextBox.Text.Trim(),
                         NumberStyles.Float,
                         CultureInfo.CurrentCulture,
                         out var ramp))
                _preferences.Playback.CrossfadeRampSeconds = Math.Clamp(ramp, 0, 120d);

            if (PlaybackAudioBackendComboBox.SelectedItem is ComboBoxItem bi && bi.Tag is string tag &&
                Enum.TryParse<AudioOutputBackend>(tag, out var backend))
                _preferences.Playback.AudioBackend = backend;
            else
                _preferences.Playback.AudioBackend = AudioOutputBackend.WasapiShared;

            _preferences.Playback.UseSoftwareSessionVolume = PlaybackSoftwareVolumeCheckBox.IsChecked != true;

            if (PlaybackOutputSampleRateComboBox.SelectedItem is ComboBoxItem rateItem && rateItem.Tag is string rateTag &&
                int.TryParse(rateTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rateParsed))
                _preferences.Playback.OutputSampleRateHz = PlaybackResampler.NormalizeOutputSampleRateHz(rateParsed);
            else
                _preferences.Playback.OutputSampleRateHz = PlaybackResampler.DefaultOutputSampleRateHz;

            if (PlaybackOutputBitsComboBox.SelectedItem is ComboBoxItem bitsItem && bitsItem.Tag is string bitsTag &&
                Enum.TryParse<PlaybackOutputBits>(bitsTag, out var bitsParsed))
                _preferences.Playback.OutputBits = PlaybackOutputBitsUtil.Normalize(bitsParsed);
            else
                _preferences.Playback.OutputBits = PlaybackOutputBitsUtil.Default;

            _preferences.Theme.ShowDonationLinks = ThemeShowDonationLinksCheckBox.IsChecked == true;
            _preferences.Theme.SmoothScrolling = ThemeSmoothScrollingCheckBox.IsChecked == true;
            ReadVisualizerUi();
        }

        private void ReadVisualizerUi()
        {
            var visualizer = _preferences.Visualizer;
            visualizer.Sensitivity = (int)Math.Round(VisualizerSensitivitySlider.Value);
            visualizer.Smoothing = (int)Math.Round(VisualizerSmoothingSlider.Value);
            visualizer.Trails = VisualizerTrailsCheckBox.IsChecked == true;
            visualizer.TrackInfo = VisualizerTrackInfoCheckBox.IsChecked == true;
            visualizer.ShowFrameRate = VisualizerFrameRateCheckBox.IsChecked == true;
            if (VisualizerFractalQualityComboBox.SelectedIndex >= 0)
                visualizer.FractalQuality = VisualizerFractalQualityComboBox.SelectedIndex;
        }

        private void VisualizerSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_visualizerUiLoading)
                return;
            PreferencesManager.EnsureInitialized(_preferences);
            ReadVisualizerUi();
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void UpdateGeneralFontPreview()
        {
            if (GeneralFontFamilyComboBox.SelectedItem is ComboBoxItem ci && ci.Tag is string tag)
                GeneralFontPreviewText.FontFamily = SystemFontCatalog.ResolveFontFamily(tag);
            else
                GeneralFontPreviewText.FontFamily = SystemFonts.MessageFontFamily;
        }

        private void GeneralFontFamilyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_generalFontUiLoading)
                return;
            UpdateGeneralFontPreview();
            PreferencesManager.EnsureInitialized(_preferences);
            if (GeneralFontFamilyComboBox.SelectedItem is ComboBoxItem fontItem && fontItem.Tag is string ft)
                _preferences.General.UiFontFamily = ft;
            else
                _preferences.General.UiFontFamily = SystemFontCatalog.SystemDefaultTag;
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void GeneralUIFontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_generalFontUiLoading)
                return;
            // ValueChanged can run during InitializeComponent before named fields (e.g. TextBox) exist.
            if (GeneralUIFontSizeTextBox is null)
                return;

            if (!_generalUIFontSizeTextLoading)
            {
                _generalUIFontSizeTextLoading = true;
                try
                {
                    GeneralUIFontSizeTextBox.Text = ((int)Math.Round(GeneralUIFontSizeSlider.Value)).ToString(
                        CultureInfo.CurrentCulture);
                }
                finally
                {
                    _generalUIFontSizeTextLoading = false;
                }
            }

            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.General.UiFontSize = Math.Clamp(
                GeneralUIFontSizeSlider.Value,
                PreferencesManager.GeneralPreferences.UiFontSizeMin,
                PreferencesManager.GeneralPreferences.UiFontSizeMax);
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void CommitGeneralUIFontSizeFromTextBox()
        {
            if (GeneralUIFontSizeTextBox is null || _generalFontUiLoading || _generalUIFontSizeTextLoading)
                return;

            var min = (int)PreferencesManager.GeneralPreferences.UiFontSizeMin;
            var max = (int)PreferencesManager.GeneralPreferences.UiFontSizeMax;

            if (!int.TryParse(GeneralUIFontSizeTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed))
                parsed = (int)Math.Round(GeneralUIFontSizeSlider.Value);

            var clamped = Math.Clamp(parsed, min, max);

            _generalUIFontSizeTextLoading = true;
            try
            {
                GeneralUIFontSizeTextBox.Text = clamped.ToString(CultureInfo.CurrentCulture);
                GeneralUIFontSizeSlider.Value = clamped;
            }
            finally
            {
                _generalUIFontSizeTextLoading = false;
            }
        }

        private void GeneralUIFontSizeTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitGeneralUIFontSizeFromTextBox();
        }

        private void GeneralUIFontSizeTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitGeneralUIFontSizeFromTextBox();
                e.Handled = true;
            }
        }

        private void PlaybackCrossfadeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            PreferencesManager.EnsureInitialized(_preferences);
            var n = Math.Clamp((int)Math.Round(PlaybackCrossfadeSlider.Value), 0, 15);
            _preferences.Playback.CrossfadeSeconds = n;

            if (n <= 0)
            {
                _preferences.Playback.CrossfadeRampSeconds = 0;
                _playbackCrossfadeRampTextLoading = true;
                try
                {
                    PlaybackCrossfadeRampTextBox.Text = 0d.ToString("0.######", CultureInfo.CurrentCulture);
                }
                finally
                {
                    _playbackCrossfadeRampTextLoading = false;
                }
            }
            else if (n >= 1)
            {
                var defaultRamp = CrossfadeParameters.GetDefaultRampSecondsForOverlap(n);
                _preferences.Playback.CrossfadeRampSeconds = Math.Clamp(defaultRamp, 0, 120d);
                _playbackCrossfadeRampTextLoading = true;
                try
                {
                    PlaybackCrossfadeRampTextBox.Text = defaultRamp.ToString("0.######", CultureInfo.CurrentCulture);
                }
                finally
                {
                    _playbackCrossfadeRampTextLoading = false;
                }
            }

            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void PlaybackVolumeNormalizationCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_playbackNormalizationCheckLoading) return;
            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.Playback.VolumeNormalization = PlaybackVolumeNormalizationCheckBox.IsChecked == true;
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
            RefreshPlaybackNormalizationStatsLine();
        }

        private void ThemeSmoothScrollingCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_themeSmoothScrollingCheckLoading)
                return;
            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.Theme.SmoothScrolling = ThemeSmoothScrollingCheckBox.IsChecked == true;
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void ThemeShowDonationLinksCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_themeDonationLinksCheckLoading)
                return;
            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.Theme.ShowDonationLinks = ThemeShowDonationLinksCheckBox.IsChecked == true;
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            ApplyDonationLinksVisibility();
        }

        private void ApplyDonationLinksVisibility()
        {
            var show = ThemeShowDonationLinksCheckBox.IsChecked == true;
            AboutDonationLinkText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PlaybackAudioInfrastructure_Changed(object sender, RoutedEventArgs e)
        {
            if (_playbackAudioOutputUiLoading) return;
            PreferencesManager.EnsureInitialized(_preferences);
            if (PlaybackAudioBackendComboBox.SelectedItem is ComboBoxItem bi && bi.Tag is string tag &&
                Enum.TryParse<AudioOutputBackend>(tag, out var backend))
                _preferences.Playback.AudioBackend = backend;
            else
                _preferences.Playback.AudioBackend = AudioOutputBackend.WasapiShared;

            _preferences.Playback.UseSoftwareSessionVolume = PlaybackSoftwareVolumeCheckBox.IsChecked != true;

            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void PlaybackOutputSampleRateComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_playbackAudioOutputUiLoading)
                return;
            if (PlaybackOutputSampleRateComboBox.SelectedItem is not ComboBoxItem rateItem || rateItem.Tag is not string rateTag)
                return;
            if (!int.TryParse(rateTag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hz))
                return;

            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.Playback.OutputSampleRateHz = PlaybackResampler.NormalizeOutputSampleRateHz(hz);
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void PlaybackOutputBitsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_playbackAudioOutputUiLoading)
                return;
            if (PlaybackOutputBitsComboBox.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
                return;
            if (!Enum.TryParse<PlaybackOutputBits>(tag, out var bits))
                return;

            PreferencesManager.EnsureInitialized(_preferences);
            _preferences.Playback.OutputBits = PlaybackOutputBitsUtil.Normalize(bits);
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void ApplyAboutTitle()
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                TextAlignment = TextAlignment.Left,
                FontFamily = TextElement.GetFontFamily(AboutTitleRichTextBox),
                FontSize = TextElement.GetFontSize(AboutTitleRichTextBox),
                Foreground = AboutTitleRichTextBox.Foreground
            };
            var link = new Hyperlink(new Run("musicApp"))
            {
                NavigateUri = new Uri("https://github.com/fosterbarnes/musicApp", UriKind.Absolute)
            };
            if (AboutTitleRichTextBox.TryFindResource("AboutHyperlinkStyle") is Style aboutLinkStyle)
                link.Style = aboutLinkStyle;
            link.FontWeight = FontWeights.SemiBold;
            if (AboutTitleRichTextBox.TryFindResource("TextPrimary-brush") is Brush primaryBrush)
                link.Foreground = primaryBrush;
            link.RequestNavigate += AboutHyperlink_RequestNavigate;

            var para = new Paragraph { Margin = new Thickness(0) };
            para.Inlines.Add(link);

            var suffix = AppVersionFiles.GetAboutTitleSuffix();
            if (!string.IsNullOrEmpty(suffix))
            {
                var run = new Run(suffix)
                {
                    FontWeight = FontWeights.SemiBold
                };
                if (AboutTitleRichTextBox.TryFindResource("TextPrimary-brush") is Brush p)
                    run.Foreground = p;
                para.Inlines.Add(run);
            }

            doc.Blocks.Add(para);
            AboutTitleRichTextBox.Document = doc;
        }

        private void ApplyAboutVersionSubtitle()
        {
            var text = AppVersionFiles.GetAboutVersionSubtitle();
            var url = AppVersionFiles.GetGitHubReleaseUrlForCurrentVersion();
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                TextAlignment = TextAlignment.Left,
                FontFamily = TextElement.GetFontFamily(AboutVersionSubtitleText),
                FontSize = TextElement.GetFontSize(AboutVersionSubtitleText),
                Foreground = AboutVersionSubtitleText.Foreground
            };
            var link = new Hyperlink(new Run(text))
            {
                NavigateUri = new Uri(url, UriKind.Absolute)
            };
            if (AboutVersionSubtitleText.TryFindResource("AboutHyperlinkStyle") is Style aboutLinkStyle)
                link.Style = aboutLinkStyle;
            if (AboutVersionSubtitleText.TryFindResource("TextLinkStrong-brush") is Brush linkBrush)
                link.Foreground = linkBrush;
            link.RequestNavigate += AboutHyperlink_RequestNavigate;
            doc.Blocks.Add(new Paragraph(link) { Margin = new Thickness(0) });
            AboutVersionSubtitleText.Document = doc;
        }

        private static bool CanOpenAboutFolder(string? path)
        {
            return !string.IsNullOrWhiteSpace(path) && path != "-";
        }

        private static void OpenFolderInExplorer(string path)
        {
            if (!CanOpenAboutFolder(path))
                return;
            try
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch
            {
            }
        }

        private void AboutOpenInstallLocation_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderInExplorer(_aboutInstallPath);
        }

        private void AboutOpenSettingsLocation_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderInExplorer(_aboutSettingsPath);
        }

        private static void SetAboutPathRichText(RichTextBox box, string text)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                TextAlignment = TextAlignment.Left,
                Foreground = box.Foreground,
                FontFamily = TextElement.GetFontFamily(box),
                FontSize = TextElement.GetFontSize(box)
            };
            var p = new Paragraph(new Run(text ?? string.Empty)) { Margin = new Thickness(0) };
            doc.Blocks.Add(p);
            box.Document = doc;
        }

        private void NotifyMainWindowIfOwner()
        {
            if (Owner is MainWindow main)
            {
                main.ApplySidebarPreferences();
                main.ApplyScrollPreferences();
                main.ApplyPlaybackPreferences();
                main.ApplyShortcutPreferences();
                main.ApplyAutoAddPreferences();
                main.ApplyVisualizerPreferences();
            }
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            ReadUiIntoPreferences();
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            ReadUiIntoPreferences();
            PreferencesManager.Instance.SavePreferencesSync(_preferences);
            NotifyMainWindowIfOwner();
        }

        private void AboutHyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            OpenLink(e.Uri);
            e.Handled = true;
        }

        private void AboutCreditLineHyperlink_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Hyperlink h && h.NavigateUri != null)
                OpenLink(h.NavigateUri);
            e.Handled = true;
        }

        // Start throws when no browser handles the link; uncaught in a click handler that closes the app.
        private void OpenLink(Uri uri)
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageDialog.Show(this, "Open Link", $"Could not open {uri.AbsoluteUri}: {ex.Message}", MessageDialog.Buttons.Ok);
            }
        }



        private void SectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string sectionName)
            {
                return;
            }

            ShowSection(sectionName);
        }

        private void ShowSection(string sectionName)
        {
            GeneralSectionPanel.Visibility = sectionName == "General" ? Visibility.Visible : Visibility.Collapsed;
            PlaybackSectionPanel.Visibility = sectionName == "Playback" ? Visibility.Visible : Visibility.Collapsed;
            LibrarySectionPanel.Visibility = sectionName == "Library" ? Visibility.Visible : Visibility.Collapsed;
            ThemeSectionPanel.Visibility = sectionName == "Theme" ? Visibility.Visible : Visibility.Collapsed;
            KeyboardShortcutsSectionPanel.Visibility = sectionName == "KeyboardShortcuts" ? Visibility.Visible : Visibility.Collapsed;
            AboutSectionPanel.Visibility = sectionName == "About" ? Visibility.Visible : Visibility.Collapsed;

            var idx = Array.IndexOf(SettingsSectionOrder, sectionName);
            SectionSegmentUi.ApplySegmentStates(
                this,
                new[]
                {
                    GeneralSectionButton,
                    PlaybackSectionButton,
                    LibrarySectionButton,
                    KeyboardShortcutsSectionButton,
                    ThemeSectionButton,
                    AboutSectionButton
                },
                idx < 0 ? 0 : idx);

            if (sectionName == "Playback")
                RefreshPlaybackNormalizationStatsLine();

        }
    }
}
