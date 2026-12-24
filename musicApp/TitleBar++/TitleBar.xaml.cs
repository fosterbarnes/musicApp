using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MaterialDesignThemes.Wpf;
using musicApp;
using musicApp.Helpers;
using musicApp.Playback;

namespace musicApp.TitleBarPlus
{
    public partial class TitleBar : System.Windows.Controls.UserControl
    {
        // === Events ===
        public event EventHandler? PlayPauseRequested;
        public event EventHandler? PreviousTrackRequested;
        public event EventHandler? NextTrackRequested;
        public event EventHandler? WindowMinimizeRequested;
        public event EventHandler? WindowMaximizeRequested;
        public event EventHandler? WindowCloseRequested;
        public event EventHandler<double>? VolumeChanged;
        public event EventHandler<bool>? ShuffleStateChanged;
        public event EventHandler<RepeatMode>? RepeatModeChanged;
        /// <summary>Raised when search text changes (debounced). EventArgs is the current query; empty string when cleared or placeholder.</summary>
        public event EventHandler<string>? SearchTextChanged;
        public event EventHandler<string>? ArtistNavigationRequested;
        public event EventHandler<string>? AlbumNavigationRequested;
        public event EventHandler? QueuePopupToggleRequested;

        // === Audio Playback State ===
        private Player? _player;
        private bool isPlaying = false;
        private bool isMuted = false;
        private double previousVolume = 50;
        private DispatcherTimer? seekBarTimer;
        private TimeSpan totalDuration;

        // === Player Settings State ===
        private bool isShuffleEnabled = false;
        private RepeatMode repeatMode = RepeatMode.Off;

        // === Constants ===
        private const double MIN_SPACING_FROM_EDGE = 20;
        private const double MAX_SPACING_FROM_EDGE = 50;
        private const double MIN_SPACING_BETWEEN_CONTROLS = 20;
        private const double MAX_SPACING_BETWEEN_CONTROLS = 50;
        private const double MIN_WINDOW_WIDTH_FOR_SPACING = 1039;
        private const double MAX_WINDOW_WIDTH_FOR_SPACING = 1600;

        private const double BUTTON_FILL_SIZE = 24.0;
        private const int ANIMATION_DURATION_MS = 200;
        private const int MOUSE_MOVE_DELAY_MS = 50;
        private const double MOUSE_POSITION_TOLERANCE = 100;
        private const double VOLUME_MAX = 100;
        private const double FALLBACK_PLAYBACK_CONTROLS_WIDTH = 146;
        private const double WINDOW_CONTROLS_WIDTH = 140;
        private const double SEARCH_BAR_RIGHT_MARGIN_OFFSET = -134;
        private const double GRADIENT_MASK_WIDTH = 120;
        private const double GRADIENT_MASK_HEIGHT = 38;
        private const double REPEAT_ICON_OFFSET_Y = -1.5;
        private const double SEARCH_PLACEHOLDER_COLOR_R = 204;
        private const double SEARCH_PLACEHOLDER_COLOR_G = 204;
        private const double SEARCH_PLACEHOLDER_COLOR_B = 204;
        private const int SEARCH_DEBOUNCE_MS = 300;
        private const string SEARCH_PLACEHOLDER_TEXT = "Search";

        private DispatcherTimer? _searchDebounceTimer;
        private bool _searchPlaceholderShown;

        // === Properties ===
        public bool IsPlaying
        {
            get => isPlaying;
            set
            {
                isPlaying = value;
                UpdatePlayPauseIcon();
                UpdateSeekBarTimer();
            }
        }

        public double Volume
        {
            get => sliderVolume.Value;
            set
            {
                sliderVolume.Value = Math.Max(0, Math.Min(VOLUME_MAX, value));
            }
        }

        public bool IsMuted
        {
            get => isMuted;
            set
            {
                isMuted = value;
                UpdateVolumeIcon();
            }
        }

        public bool IsShuffleEnabled
        {
            get => isShuffleEnabled;
            set
            {
                if (isShuffleEnabled != value)
                {
                    isShuffleEnabled = value;
                    UpdateShuffleIcon();
                    ShuffleStateChanged?.Invoke(this, isShuffleEnabled);
                }
            }
        }

        public RepeatMode RepeatMode
        {
            get => repeatMode;
            set
            {
                repeatMode = value;
                UpdateRepeatIcon();
                RepeatModeChanged?.Invoke(this, value);
            }
        }

        public bool IsRepeatEnabled
        {
            get => repeatMode != RepeatMode.Off;
        }

        // === Constructor ===
        public TitleBar()
        {
            InitializeComponent();
            this.Loaded += TitleBar_Loaded;
            this.Unloaded += TitleBar_Unloaded;
            InitializeSeekBarTimer();

            if (txtSearch != null)
            {
                ShowSearchPlaceholder();
                txtSearch.GotFocus += TxtSearch_GotFocus;
                txtSearch.LostFocus += TxtSearch_LostFocus;
                txtSearch.TextChanged += TxtSearch_TextChanged;
            }
            _searchDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(SEARCH_DEBOUNCE_MS)
            };
            _searchDebounceTimer.Tick += SearchDebounceTimer_Tick;
            if (btnSearchClear != null)
                btnSearchClear.Visibility = Visibility.Collapsed;

            // Alt+Tab or a popup can take the capture mid-drag; without this the drag (and its volume duck) sticks.
            seekBarBackground.LostMouseCapture += (_, _) =>
            {
                if (isDragging)
                    EndDragOperation();
            };
        }

        /// <summary>Returns the current search query; empty string if placeholder or blank.</summary>
        public string GetSearchQuery()
        {
            if (txtSearch == null || _searchPlaceholderShown) return "";
            return txtSearch.Text?.Trim() ?? "";
        }

        // The placeholder is real text in the box; a flag (not a text compare) tells it apart from a typed "Search".
        private void ShowSearchPlaceholder()
        {
            if (txtSearch == null) return;
            _searchPlaceholderShown = true;
            txtSearch.Text = SEARCH_PLACEHOLDER_TEXT;
            txtSearch.Foreground = new SolidColorBrush(Color.FromRgb((byte)SEARCH_PLACEHOLDER_COLOR_R, (byte)SEARCH_PLACEHOLDER_COLOR_G, (byte)SEARCH_PLACEHOLDER_COLOR_B));
        }

        /// <summary>Search bar border for popup placement.</summary>
        public Border? SearchBarBorder => searchBarBorder;

        public FrameworkElement? QueuePopupPlacementTarget => btnQueue;

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            _searchDebounceTimer?.Stop();
            if (txtSearch == null) return;
            if (btnSearchClear != null)
                btnSearchClear.Visibility = string.IsNullOrWhiteSpace(GetSearchQuery()) ? Visibility.Collapsed : Visibility.Visible;
            var query = GetSearchQuery();
            if (query.Length == 0)
            {
                SearchTextChanged?.Invoke(this, "");
                return;
            }
            _searchDebounceTimer?.Start();
        }

        private void SearchDebounceTimer_Tick(object? sender, EventArgs e)
        {
            _searchDebounceTimer?.Stop();
            var query = GetSearchQuery();
            SearchTextChanged?.Invoke(this, query);
        }

        private void BtnSearchClear_Click(object sender, RoutedEventArgs e)
        {
            if (txtSearch == null) return;
            ShowSearchPlaceholder();
            if (btnSearchClear != null) btnSearchClear.Visibility = Visibility.Collapsed;
            SearchTextChanged?.Invoke(this, "");
        }

        private void TxtSearch_GotFocus(object sender, RoutedEventArgs e)
        {
            if (txtSearch != null && _searchPlaceholderShown)
            {
                _searchPlaceholderShown = false;
                txtSearch.Text = "";
                txtSearch.Foreground = new SolidColorBrush(Colors.White);
            }
        }

        private void TxtSearch_LostFocus(object sender, RoutedEventArgs e)
        {
            if (txtSearch != null && string.IsNullOrWhiteSpace(txtSearch.Text))
                ShowSearchPlaceholder();
        }

        // === Window Control Events ===
        private async void TitleBar_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_searchDebounceTimer != null)
                {
                    _searchDebounceTimer.Tick -= SearchDebounceTimer_Tick;
                    _searchDebounceTimer.Tick += SearchDebounceTimer_Tick;
                }

                if (seekBarTimer == null)
                    InitializeSeekBarTimer();

                var window = Window.GetWindow(this);
                if (window != null)
                {
                    window.SizeChanged -= Window_SizeChanged;
                    window.SizeChanged += Window_SizeChanged;
                    UpdateSongInfoWidth();
                }

                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                    UpdateGradientMask();
                    var window = Window.GetWindow(this);
                    if (window != null)
                    {
                        UpdateControlSpacing(window.ActualWidth);
                    }
                }));

                await LoadPlayerSettingsAsync();
            }
            catch (Exception ex)
            {
                HandleError("TitleBar_Loaded", ex);
            }
        }

        private void TitleBar_Unloaded(object sender, RoutedEventArgs e)
        {
            try
            {
                var window = Window.GetWindow(this);
                if (window != null)
                    window.SizeChanged -= Window_SizeChanged;

                if (_searchDebounceTimer != null)
                {
                    _searchDebounceTimer.Stop();
                    _searchDebounceTimer.Tick -= SearchDebounceTimer_Tick;
                }

                if (seekBarTimer != null)
                {
                    seekBarTimer.Stop();
                    seekBarTimer.Tick -= SeekBarTimer_Tick;
                    seekBarTimer = null;
                }
            }
            catch (Exception ex)
            {
                HandleError("TitleBar_Unloaded", ex);
            }
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                UpdateSongInfoWidth();
                UpdateGradientMask();
            }
            catch (Exception ex)
            {
                HandleError("Window_SizeChanged", ex);
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.Source == seekBarBackground || seekBarBackground.IsMouseOver)
                return;

            if (e.ChangedButton == MouseButton.Left)
            {
                if (e.ClickCount == 2)
                {
                    WindowMaximizeRequested?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    Window.GetWindow(this)?.DragMove();
                }
            }
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            WindowMinimizeRequested?.Invoke(this, EventArgs.Empty);
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            WindowMaximizeRequested?.Invoke(this, EventArgs.Empty);
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            WindowCloseRequested?.Invoke(this, EventArgs.Empty);
        }

        // === Playback Control Events ===
        private void BtnPlayPause_Click(object sender, RoutedEventArgs e)
        {
            PlayPauseRequested?.Invoke(this, EventArgs.Empty);
        }

        private void BtnPrevious_Click(object sender, RoutedEventArgs e)
        {
            PreviousTrackRequested?.Invoke(this, EventArgs.Empty);
        }

        private void BtnNext_Click(object sender, RoutedEventArgs e)
        {
            NextTrackRequested?.Invoke(this, EventArgs.Empty);
        }

        // === Shuffle and Repeat Button Events ===
        private void BtnShuffle_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ToggleShuffle();
        }

        private void BtnRepeat_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            CycleRepeat();
        }

        internal async void ToggleShuffle()
        {
            IsShuffleEnabled = !IsShuffleEnabled;
            await SettingsManager.Instance.SetShuffleStateAsync(IsShuffleEnabled);
        }

        internal void EnableShuffle()
        {
            if (!IsShuffleEnabled)
                ToggleShuffle();
        }

        internal async void CycleRepeat()
        {
            var newMode = repeatMode switch
            {
                RepeatMode.Off => RepeatMode.All,
                RepeatMode.All => RepeatMode.One,
                RepeatMode.One => RepeatMode.Off,
                _ => RepeatMode.Off
            };

            RepeatMode = newMode;
            await SettingsManager.Instance.SetRepeatModeAsync(newMode);
        }

        // === Button Animation Helper Methods ===
        private void AnimateFillExpand(System.Windows.FrameworkElement fillElement)
        {
            if (fillElement != null)
            {
                var animation = new System.Windows.Media.Animation.DoubleAnimation
                {
                    To = BUTTON_FILL_SIZE,
                    Duration = TimeSpan.FromMilliseconds(ANIMATION_DURATION_MS),
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                };

                fillElement.BeginAnimation(WidthProperty, animation);
                fillElement.BeginAnimation(HeightProperty, animation);
            }
        }

        private void AnimateFillContract(System.Windows.FrameworkElement fillElement)
        {
            if (fillElement != null)
            {
                var animation = new System.Windows.Media.Animation.DoubleAnimation
                {
                    To = 0.0,
                    Duration = TimeSpan.FromMilliseconds(ANIMATION_DURATION_MS),
                    EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
                };

                fillElement.BeginAnimation(WidthProperty, animation);
                fillElement.BeginAnimation(HeightProperty, animation);
            }
        }

        // === Queue Button Events ===
        private void BtnQueue_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            QueuePopupToggleRequested?.Invoke(this, EventArgs.Empty);
        }

        // === Song Info Navigation Events ===
        private void TxtCurrentArtist_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var artist = txtCurrentArtist?.Text;
            if (!string.IsNullOrWhiteSpace(artist))
            {
                e.Handled = true;
                ArtistNavigationRequested?.Invoke(this, artist);
            }
        }

        private void TxtCurrentAlbum_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var album = txtCurrentAlbum?.Text;
            if (!string.IsNullOrWhiteSpace(album))
            {
                e.Handled = true;
                AlbumNavigationRequested?.Invoke(this, album);
            }
        }

        // === Volume Control Events ===
        private void SliderVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            ApplyOutputVolumeFromUi(sliderVolume.Value);
        }

        private void IconVolume_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            ToggleMute();
            e.Handled = true; // Otherwise it bubbles to the title bar's DragMove.
        }

        // Nudges the slider; any change unmutes
        internal void StepVolume(double delta)
        {
            double from = isMuted ? previousVolume : sliderVolume.Value;
            if (isMuted)
            {
                isMuted = false;
                iconVolume.Kind = PackIconKind.VolumeHigh;
            }
            sliderVolume.Value = Math.Clamp(from + delta, 0, VOLUME_MAX);
        }

        internal void ToggleMute()
        {
            if (isMuted)
            {
                isMuted = false;
                iconVolume.Kind = PackIconKind.VolumeHigh;
                sliderVolume.Value = previousVolume;
            }
            else
            {
                isMuted = true;
                previousVolume = sliderVolume.Value;
                iconVolume.Kind = PackIconKind.VolumeOff;
                sliderVolume.Value = 0;
            }
        }

        // === Public Methods ===
        public void SetTrackInfo(string title, string artist, string? album = null, ImageSource? albumArt = null)
        {
            if (txtCurrentTrack != null)
                txtCurrentTrack.Text = title ?? "No track selected";
            if (txtCurrentArtist != null)
                txtCurrentArtist.Text = artist ?? "";
            if (txtCurrentAlbum != null)
                txtCurrentAlbum.Text = album ?? "";

            bool hasAlbum = !string.IsNullOrEmpty(album);
            if (txtDashSeparator != null)
                txtDashSeparator.Visibility = hasAlbum ? Visibility.Visible : Visibility.Collapsed;
            if (txtCurrentAlbum != null)
                txtCurrentAlbum.Visibility = hasAlbum ? Visibility.Visible : Visibility.Collapsed;

            if (imgAlbumArt != null)
            {
                imgAlbumArt.Source = albumArt;
            }
        }

        public void AttachPlayer(Player player) => _player = player;

        /// <summary>Resyncs the seek bar after a track, play state, or output change.</summary>
        public void RefreshPlaybackState()
        {
            if (!HasLoadedTrack)
            {
                ResetToInitialState();
                return;
            }

            totalDuration = _player!.Duration;
            if (!isDragging)
                UpdateSeekBar(_player.Position, totalDuration);
            UpdateSeekBarTimer();
        }

        public void ResetToInitialState()
        {
            try
            {
                seekBarTimer?.Stop();

                totalDuration = TimeSpan.Zero;
                isPlaying = false;

                isDragging = false;
                dragTargetPosition = TimeSpan.Zero;

                UpdateSeekBar(TimeSpan.Zero, TimeSpan.Zero);
                UpdatePlayPauseIcon();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error during TitleBar reset: {ex.Message}");
            }
        }

        public void UpdateWindowStateIcon(WindowState state)
        {
            if (state == WindowState.Maximized)
            {
                iconMaximize.Kind = PackIconKind.WindowRestore;
            }
            else
            {
                iconMaximize.Kind = PackIconKind.WindowMaximize;
            }
        }

        public PackIconKind GetCurrentWindowStateIcon()
        {
            return iconMaximize.Kind;
        }

        // === Private Helper Methods ===
        public Task ReloadPlayerSettingsFromDiskAsync() => LoadPlayerSettingsAsync();

        private async Task LoadPlayerSettingsAsync()
        {
            try
            {
                IsShuffleEnabled = await SettingsManager.Instance.GetShuffleStateAsync();
                RepeatMode = await SettingsManager.Instance.GetRepeatModeAsync();

                double restoredVol = await SettingsManager.Instance.GetTitleBarVolume0To100Async();
                sliderVolume.Value = Math.Max(0, Math.Min(VOLUME_MAX, restoredVol));
                previousVolume = restoredVol > 0 ? restoredVol : 100;
                // The slider raises no event when the saved value equals its default.
                ApplyOutputVolumeFromUi(sliderVolume.Value);

                UpdateShuffleIcon();
                UpdateRepeatIcon();
            }
            catch (Exception ex)
            {
                HandleError("LoadPlayerSettingsAsync", ex);
            }
        }

        private void UpdatePlayPauseIcon()
        {
            try
            {
                iconPlayPause.Kind = isPlaying ? PackIconKind.Pause : PackIconKind.Play;
            }
            catch (Exception ex)
            {
                HandleError("UpdatePlayPauseIcon", ex);
            }
        }

        private void UpdateVolumeIcon()
        {
            try
            {
                iconVolume.Kind = isMuted ? PackIconKind.VolumeOff : PackIconKind.VolumeHigh;
            }
            catch (Exception ex)
            {
                HandleError("UpdateVolumeIcon", ex);
            }
        }

        private void UpdateShuffleIcon()
        {
            try
            {
                if (IsShuffleEnabled)
                {
                    iconShuffle.Kind = PackIconKind.ShuffleVariant;
                    AnimateFillExpand(btnShuffleFill);
                }
                else
                {
                    iconShuffle.Kind = PackIconKind.ShuffleVariant;
                    AnimateFillContract(btnShuffleFill);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in UpdateShuffleIcon: {ex.Message}");
            }
        }

        private void UpdateRepeatIcon()
        {
            try
            {
                switch (RepeatMode)
                {
                    case RepeatMode.Off:
                        iconRepeat.Source = Application.Current.Resources["RepeatStandardIcon"] as ImageSource;
                        AnimateFillContract(btnRepeatFill);
                        ResetRepeatIconTransform();
                        break;

                    case RepeatMode.All:
                        iconRepeat.Source = Application.Current.Resources["RepeatStandardIcon"] as ImageSource;
                        AnimateFillExpand(btnRepeatFill);
                        ResetRepeatIconTransform();
                        break;

                    case RepeatMode.One:
                        var customIcon = Application.Current.Resources["RepeatOneIcon"] as ImageSource;
                        iconRepeat.Source = customIcon ?? Application.Current.Resources["RepeatStandardIcon"] as ImageSource;
                        
                        if (customIcon != null && iconRepeat.RenderTransform is TranslateTransform transform)
                        {
                            transform.Y = REPEAT_ICON_OFFSET_Y;
                        }

                        AnimateFillExpand(btnRepeatFill);
                        break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in UpdateRepeatIcon: {ex.Message}");
            }
        }

        private void ResetRepeatIconTransform()
        {
            if (iconRepeat?.RenderTransform is TranslateTransform transform)
            {
                transform.Y = 0;
            }
        }

        private void UpdateSongInfoWidth()
        {
            var window = Window.GetWindow(this);
            if (window == null) return;

            double windowWidth = window.ActualWidth;
            double calculatedWidth = CalculateResponsiveWidth(windowWidth);

            var songInfoBorder = this.FindName("songInfoBorder") as Border;
            if (songInfoBorder != null)
            {
                songInfoBorder.Width = calculatedWidth;
                UpdateSongInfoPosition(windowWidth, calculatedWidth);
            }

            UpdateGradientMask();
            UpdateControlSpacing(windowWidth);
        }

        private void UpdateSongInfoPosition(double windowWidth, double songInfoWidth)
        {
            var songInfoBorder = this.FindName("songInfoBorder") as Border;
            if (songInfoBorder == null) return;

            songInfoBorder.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            songInfoBorder.Margin = new Thickness(0, 5, 0, 5);
        }

        private double CalculateResponsiveWidth(double windowWidth)
        {
            const double MIN_WIDTH = 300;
            const double MAX_WIDTH = 600;
            const double MIN_WINDOW_WIDTH = 1039;
            const double MAX_WINDOW_WIDTH = 1600;

            if (windowWidth <= MIN_WINDOW_WIDTH)
                return MIN_WIDTH;
            if (windowWidth >= MAX_WINDOW_WIDTH)
                return MAX_WIDTH;

            double windowRange = MAX_WINDOW_WIDTH - MIN_WINDOW_WIDTH;
            double widthRange = MAX_WIDTH - MIN_WIDTH;
            double progress = (windowWidth - MIN_WINDOW_WIDTH) / windowRange;
            return MIN_WIDTH + (widthRange * progress);
        }

        private double CalculateVolumeSliderWidth(double windowWidth)
        {
            const double MIN_SLIDER_WIDTH = 60;
            const double MAX_SLIDER_WIDTH = 100;
            const double SONG_INFO_MIN_WINDOW_WIDTH = 1039;
            const double VOLUME_SLIDER_MIN_WINDOW_WIDTH = 800;

            if (windowWidth >= SONG_INFO_MIN_WINDOW_WIDTH)
                return MAX_SLIDER_WIDTH;
            if (windowWidth <= VOLUME_SLIDER_MIN_WINDOW_WIDTH)
                return MIN_SLIDER_WIDTH;

            double windowRange = SONG_INFO_MIN_WINDOW_WIDTH - VOLUME_SLIDER_MIN_WINDOW_WIDTH;
            double widthRange = MAX_SLIDER_WIDTH - MIN_SLIDER_WIDTH;
            double progress = (windowWidth - VOLUME_SLIDER_MIN_WINDOW_WIDTH) / windowRange;
            return MIN_SLIDER_WIDTH + (widthRange * progress);
        }

        private double CalculateSearchWidth(double windowWidth)
        {
            const double MIN_SEARCH_WIDTH = 150;
            const double MAX_SEARCH_WIDTH = 300;
            const double MIN_WINDOW_WIDTH = 1039;
            const double MAX_WINDOW_WIDTH = 1600;

            if (windowWidth <= MIN_WINDOW_WIDTH)
                return MIN_SEARCH_WIDTH;
            if (windowWidth >= MAX_WINDOW_WIDTH)
                return MAX_SEARCH_WIDTH;

            double windowRange = MAX_WINDOW_WIDTH - MIN_WINDOW_WIDTH;
            double widthRange = MAX_SEARCH_WIDTH - MIN_SEARCH_WIDTH;
            double progress = (windowWidth - MIN_WINDOW_WIDTH) / windowRange;
            return MIN_SEARCH_WIDTH + (widthRange * progress);
        }

        private double CalculateSpacingFromEdge(double windowWidth)
        {
            if (windowWidth <= MIN_WINDOW_WIDTH_FOR_SPACING)
                return MIN_SPACING_FROM_EDGE;
            if (windowWidth >= MAX_WINDOW_WIDTH_FOR_SPACING)
                return MAX_SPACING_FROM_EDGE;

            double windowRange = MAX_WINDOW_WIDTH_FOR_SPACING - MIN_WINDOW_WIDTH_FOR_SPACING;
            double spacingRange = MAX_SPACING_FROM_EDGE - MIN_SPACING_FROM_EDGE;
            double progress = (windowWidth - MIN_WINDOW_WIDTH_FOR_SPACING) / windowRange;
            return MIN_SPACING_FROM_EDGE + (spacingRange * progress);
        }

        private double CalculateSpacingBetweenControls(double windowWidth)
        {
            if (windowWidth <= MIN_WINDOW_WIDTH_FOR_SPACING)
                return MIN_SPACING_BETWEEN_CONTROLS;
            if (windowWidth >= MAX_WINDOW_WIDTH_FOR_SPACING)
                return MAX_SPACING_BETWEEN_CONTROLS;

            double windowRange = MAX_WINDOW_WIDTH_FOR_SPACING - MIN_WINDOW_WIDTH_FOR_SPACING;
            double spacingRange = MAX_SPACING_BETWEEN_CONTROLS - MIN_SPACING_BETWEEN_CONTROLS;
            double progress = (windowWidth - MIN_WINDOW_WIDTH_FOR_SPACING) / windowRange;
            return MIN_SPACING_BETWEEN_CONTROLS + (spacingRange * progress);
        }

        private void UpdateControlSpacing(double windowWidth)
        {
            if (playbackControlsPanel == null || volumeControlsPanel == null) return;
            if (windowWidth <= 0) return;

            double spacingFromEdge = CalculateSpacingFromEdge(windowWidth);
            double spacingBetweenControls = CalculateSpacingBetweenControls(windowWidth);

            if (sliderVolume != null)
            {
                sliderVolume.Width = CalculateVolumeSliderWidth(windowWidth);
            }

            playbackControlsPanel.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            volumeControlsPanel.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            
            double playbackControlsWidth = playbackControlsPanel.DesiredSize.Width;
            if (playbackControlsWidth <= 0) playbackControlsWidth = FALLBACK_PLAYBACK_CONTROLS_WIDTH;

            playbackControlsPanel.Margin = new Thickness(spacingFromEdge, 0, 0, 0);
            
            double volumeLeftEdge = spacingFromEdge + playbackControlsWidth + spacingBetweenControls;
            volumeControlsPanel.Margin = new Thickness(volumeLeftEdge, 0, 0, 0);

            if (searchBarBorder != null)
            {
                double searchBarWidth = CalculateSearchWidth(windowWidth);
                searchBarBorder.Width = searchBarWidth;
                double searchRightMargin = WINDOW_CONTROLS_WIDTH + SEARCH_BAR_RIGHT_MARGIN_OFFSET;
                searchBarBorder.Margin = new Thickness(0, 0, searchRightMargin, 0);
            }
        }

        private void UpdateGradientMask()
        {
            if (textGradientMask == null) return;

            var window = Window.GetWindow(this);
            if (window == null) return;

            textGradientMask.Width = GRADIENT_MASK_WIDTH;
            textGradientMask.Height = GRADIENT_MASK_HEIGHT;
            textGradientMask.Margin = new Thickness(0, 0, 0, 0);
        }

        public void UpdateSeekBar(TimeSpan currentTime, TimeSpan totalTime)
        {
            try
            {
                if (txtCurrentTime != null)
                    txtCurrentTime.Text = PlaybackDisplayText.FormatTimeSpan(currentTime);
                if (txtTotalDuration != null)
                    txtTotalDuration.Text = PlaybackDisplayText.FormatTimeSpan(totalTime);

                totalDuration = totalTime;

                progressFillScale.ScaleX = SeekBarInteractionHelper.ProgressFraction(currentTime, totalTime);
            }
            catch (Exception ex)
            {
                HandleError("UpdateSeekBar", ex);
            }
        }



        private void InitializeSeekBarTimer()
        {
            try
            {
                seekBarTimer = new DispatcherTimer();
                seekBarTimer.Interval = TimeSpan.FromSeconds(1);
                seekBarTimer.Tick += SeekBarTimer_Tick;
            }
            catch (Exception ex)
            {
                HandleError("InitializeSeekBarTimer", ex);
            }
        }

        private bool HasLoadedTrack => _player?.CurrentTrack != null && _player.Duration > TimeSpan.Zero;

        private void UpdateSeekBarTimer()
        {
            if (seekBarTimer == null) return;

            seekBarTimer.Stop();
            if (isPlaying && HasLoadedTrack)
                seekBarTimer.Start();
        }

        private void SeekBarTimer_Tick(object? sender, EventArgs e)
        {
            if (isDragging) return;

            if (!isPlaying || !HasLoadedTrack)
            {
                seekBarTimer?.Stop();
                return;
            }

            UpdateSeekBar(_player!.Position, totalDuration);
        }

        // === Seek Bar Interaction Events ===
        private bool isDragging = false;
        private bool wasMutedBeforeDrag = false;
        private double volumeBeforeDrag = 100;
        private System.Windows.Point lastValidMousePosition;
        private DateTime lastMouseDownTime;
        private TimeSpan dragTargetPosition;

        private void SeekBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!HasLoadedTrack || totalDuration.TotalSeconds <= 0) return;

            double barWidth = seekBarBackground.ActualWidth;
            System.Windows.Point clickPoint = e.GetPosition(seekBarBackground);
            double clickPosition = SeekBarInteractionHelper.Clamp(clickPoint.X, 0, barWidth);

            lastValidMousePosition = clickPoint;
            lastMouseDownTime = DateTime.Now;

            dragTargetPosition = SeekBarInteractionHelper.TimeFromSeekX(clickPosition, barWidth, totalDuration);
            UpdateSeekBar(dragTargetPosition, totalDuration);

            wasMutedBeforeDrag = isMuted;
            volumeBeforeDrag = sliderVolume.Value;

            if (!isMuted)
                VolumeChanged?.Invoke(this, 0);

            isDragging = true;
            seekBarBackground.CaptureMouse();
            e.Handled = true;
        }

        private void SeekBar_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!isDragging || !HasLoadedTrack || totalDuration.TotalSeconds <= 0) return;

            if (!SeekBarInteractionHelper.HasPassedMoveDelay(lastMouseDownTime, MOUSE_MOVE_DELAY_MS))
                return;

            double barWidth = seekBarBackground.ActualWidth;
            System.Windows.Point currentPoint = e.GetPosition(seekBarBackground);
            double currentPosition = currentPoint.X;

            if (!SeekBarInteractionHelper.IsWithinDragTolerance(currentPosition, barWidth, MOUSE_POSITION_TOLERANCE))
                return;

            currentPosition = SeekBarInteractionHelper.Clamp(currentPosition, 0, barWidth);
            lastValidMousePosition = currentPoint;

            dragTargetPosition = SeekBarInteractionHelper.TimeFromSeekX(currentPosition, barWidth, totalDuration);
            UpdateSeekBar(dragTargetPosition, totalDuration);
        }

        private void SeekBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!isDragging) return;

            EndDragOperation();
            e.Handled = true;
        }

        private void SeekBar_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
        }

        private void ApplyOutputVolumeFromUi(double slider0To100) => VolumeChanged?.Invoke(this, slider0To100);

        private void EndDragOperation()
        {
            VolumeChanged?.Invoke(this, wasMutedBeforeDrag ? 0 : volumeBeforeDrag);

            if (HasLoadedTrack && totalDuration.TotalSeconds > 0)
            {
                _player!.Seek(dragTargetPosition);
                UpdateSeekBar(dragTargetPosition, totalDuration);
            }

            isDragging = false;
            seekBarBackground.ReleaseMouseCapture();
        }

        private static void HandleError(string context, Exception ex) =>
            System.Diagnostics.Debug.WriteLine($"Error in {context}: {ex.Message}");

    }
}