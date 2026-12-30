using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using musicApp;
using musicApp.Constants;
using musicApp.Converters;
using musicApp.Helpers;

namespace musicApp.Views
{
    public partial class TrackListView : UserControl
    {
        public static readonly DependencyProperty ViewNameProperty = DependencyProperty.Register(
            nameof(ViewName), typeof(string), typeof(TrackListView),
            new PropertyMetadata("Songs", OnViewNameChanged));

        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
            nameof(ItemsSource), typeof(System.Collections.IEnumerable), typeof(TrackListView),
            new PropertyMetadata(null, OnItemsSourceChanged));

        public static readonly DependencyProperty SingleClickPlaysProperty = DependencyProperty.Register(
            nameof(SingleClickPlays), typeof(bool), typeof(TrackListView), new PropertyMetadata(false));

        public static readonly DependencyProperty ContextMenuViewNameProperty = DependencyProperty.Register(
            nameof(ContextMenuViewName), typeof(string), typeof(TrackListView), new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty AllowRowReorderProperty = DependencyProperty.Register(
            nameof(AllowRowReorder), typeof(bool), typeof(TrackListView), new PropertyMetadata(false, OnAllowRowReorderChanged));

        public string ViewName
        {
            get => (string)GetValue(ViewNameProperty);
            set => SetValue(ViewNameProperty, value);
        }

        public System.Collections.IEnumerable? ItemsSource
        {
            get => (System.Collections.IEnumerable?)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        public bool SingleClickPlays
        {
            get => (bool)GetValue(SingleClickPlaysProperty);
            set => SetValue(SingleClickPlaysProperty, value);
        }

        public string ContextMenuViewName
        {
            get => (string)GetValue(ContextMenuViewNameProperty);
            set => SetValue(ContextMenuViewNameProperty, value);
        }

        public bool AllowRowReorder
        {
            get => (bool)GetValue(AllowRowReorderProperty);
            set => SetValue(AllowRowReorderProperty, value);
        }

        public event EventHandler<Song>? PlayTrackRequested;
        public event EventHandler<(int fromViewIndex, int toViewIndex)>? TrackRowsReordered;

        public event EventHandler<Song>? AddToPlaylistRequested;
        public event EventHandler<(Song track, Playlist playlist)>? AddTrackToPlaylistRequested;
        public event EventHandler<(Song track, Playlist playlist)>? RemoveFromPlaylistRequested;
        public event EventHandler<Song>? CreateNewPlaylistWithTrackRequested;
        public event EventHandler<Song>? PlayNextRequested;
        public event EventHandler<Song>? AddToQueueRequested;
        public event EventHandler? RemoveFromQueueRequested;
        public event EventHandler<Song>? InfoRequested;
        public event EventHandler<Song>? ShowInArtistsRequested;
        public event EventHandler<Song>? ShowInSongsRequested;
        public event EventHandler<Song>? ShowInAlbumsRequested;
        public event EventHandler<Song>? ShowInQueueRequested;
        public event EventHandler<Song>? ShowInExplorerRequested;
        public event EventHandler<IReadOnlyList<Song>>? RemoveFromLibraryRequested;
        public event EventHandler<Song>? DeleteRequested;

        public Song? SelectedTrack => lstTracks.SelectedItem as Song;

        // Selected songs in list order (SelectedItems is in click order)
        public IReadOnlyList<Song> GetSelectedTracks()
        {
            if (lstTracks.SelectedItems.Count <= 1)
                return SelectedTrack is { } one ? new[] { one } : Array.Empty<Song>();

            var picked = new HashSet<Song>(lstTracks.SelectedItems.OfType<Song>(), ReferenceEqualityComparer.Instance);
            return lstTracks.Items.OfType<Song>().Where(picked.Contains).ToList();
        }

        public void RefreshItemBindings()
        {
            try
            {
                lstTracks.Items.Refresh();
            }
            catch { }
        }

        public void ScrollToSong(Song song, bool grabFocus = false)
        {
            // Selecting a song that is not in this list makes WPF clear the user's selection instead.
            if (!lstTracks.Items.Contains(song))
                return;
            lstTracks.SelectedItem = song;
            lstTracks.ScrollIntoView(song);

            if (grabFocus)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (lstTracks.ItemContainerGenerator.ContainerFromItem(song) is UIElement container)
                    {
                        container.Focus();
                    }
                }), DispatcherPriority.Loaded);
            }
        }

        public Playlist? CurrentPlaylist { get; set; }

        private readonly HashSet<GridViewColumnHeader> _wiredHeaders = new();
        private readonly HashSet<GridViewColumn> _wiredColumnWidthHandlers = new();
        private readonly Dictionary<GridViewColumn, string> _columnPersistKeys = new();
        private (string column, ListSortDirection direction) _sortState;
        private ContextMenu? _columnContextMenu;
        private SettingsManager.AppSettings? _cachedSettings;
        private DispatcherTimer? _columnWidthSaveTimer;
        private bool _columnWidthDirty;
        private bool _contextMenuOpeningHandlerAdded;

        private const string RowReorderDragFormat = "musicApp.TrackList.RowReorder";
        private Point _rowReorderPressPos;
        private int _rowReorderSourceIndex = -1;
        private bool _singleClickPlayedThisPress;

        public TrackListView()
        {
            InitializeComponent();
            ScrollWheelDampingHelper.Attach(lstTracks, ScrollWheelDampingHelper.TrackListScale);
            TrackListColumnConfig.Initialize();
            Loaded += TrackListView_Loaded;
            lstTracks.SelectionChanged += LstTracks_SelectionChanged;
            lstTracks.MouseDoubleClick += LstTracks_MouseDoubleClick;
            lstTracks.SizeChanged += LstTracks_SizeChanged;
            lstTracks.PreviewMouseLeftButtonDown += LstTracks_PreviewMouseLeftButtonDown;
            lstTracks.PreviewMouseMove += LstTracks_PreviewMouseMove;
            lstTracks.PreviewMouseLeftButtonUp += LstTracks_PreviewMouseLeftButtonUp;
            lstTracks.DragOver += LstTracks_DragOver;
            lstTracks.Drop += LstTracks_Drop;
            lstTracks.AddHandler(UIElement.PreviewMouseRightButtonDownEvent,
                new MouseButtonEventHandler(LstTracks_PreviewMouseRightButtonDown));
            SetupColumnWidthTracking();
            ApplyAllowRowReorderToListView();
        }

        private static void OnAllowRowReorderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TrackListView view)
                view.ApplyAllowRowReorderToListView();
        }

        private void ApplyAllowRowReorderToListView()
        {
            lstTracks.AllowDrop = AllowRowReorder;
        }

        private void LstTracks_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateLastColumnFillWidth();
        }

        private static void OnViewNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TrackListView view && view.lstTracks != null)
                view.BuildGridViewColumns();
        }

        private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is TrackListView view)
                view.lstTracks.ItemsSource = view.ItemsSource;
        }

        private void TrackListView_Loaded(object sender, RoutedEventArgs e)
        {
            lstTracks.ItemsSource = ItemsSource;
            EnsureSettingsLoaded();
            BuildGridViewColumns();
            WireUpAddToPlaylistSubmenu();
        }

        private void WireUpAddToPlaylistSubmenu()
        {
            if (_contextMenuOpeningHandlerAdded) return;
            _contextMenuOpeningHandlerAdded = true;
            lstTracks.AddHandler(FrameworkElement.ContextMenuOpeningEvent,
                (ContextMenuEventHandler)ContextMenu_Opening);
        }

        private void ContextMenu_Opening(object sender, ContextMenuEventArgs e)
        {
            var listView = sender as ListView;
            var contextMenu = listView?.ContextMenu;
            if (contextMenu?.Items == null) return;
            Song? selectedSong = null;
            if (listView != null && TrackContextMenuHelper.TryGetSingleSelectedSong(listView, out var one))
                selectedSong = one;
            var mainWindow = Application.Current?.MainWindow as MainWindow;
            var contextName = string.IsNullOrWhiteSpace(ContextMenuViewName) ? ViewName : ContextMenuViewName;
            TrackContextMenuHelper.ApplyStandardOpened(
                contextMenu.Items,
                contextName,
                selectedSong,
                mainWindow?.Playlists,
                PlaylistSubmenuItem_Click,
                applyRemoveFromPlaylist: true,
                removeFromPlaylistVisible: CurrentPlaylist != null);
        }

        private void PlaylistSubmenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem menuItem || menuItem.Tag is not Playlist playlist)
                return;
            var addToPlaylistParent = menuItem.Parent as MenuItem;
            var contextMenu = addToPlaylistParent?.Parent as ContextMenu;
            var listView = contextMenu?.PlacementTarget as ListView;
            if (!TrackContextMenuHelper.TryGetSingleSelectedSong(listView, out var song) || song == null)
                return;
            AddTrackToPlaylistRequested?.Invoke(this, (song, playlist));
        }

        public void RebuildColumns()
        {
            _cachedSettings = null;
            EnsureSettingsLoaded();
            BuildGridViewColumns();
        }

        private void EnsureSettingsLoaded()
        {
            if (_cachedSettings != null) return;
            _cachedSettings = SettingsManager.Instance.LoadSettingsSync();
        }

        private List<string> GetVisibleColumns()
        {
            EnsureSettingsLoaded();
            if (_cachedSettings?.WindowState?.ColumnVisibility != null &&
                _cachedSettings.WindowState.ColumnVisibility.TryGetValue(ViewName, out var saved) &&
                saved != null && saved.Count > 0)
                return saved;
            if (TrackListColumnConfig.DefaultVisibleColumns.TryGetValue(ViewName, out var defaults))
                return defaults;
            return new List<string> { "Title", "Artist", "Album", "Time" };
        }

        private void TeardownGridViewColumnHandlers(GridView gridView)
        {
            foreach (var header in _wiredHeaders.ToList())
            {
                try { header.Click -= ColumnHeader_Click; }
                catch { /* ignore */ }
            }
            _wiredHeaders.Clear();

            var widthDescriptor = DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));
            foreach (var column in gridView.Columns)
            {
                if (!_wiredColumnWidthHandlers.Contains(column)) continue;
                widthDescriptor?.RemoveValueChanged(column, OnGridViewColumnWidthChanged);
            }
            _wiredColumnWidthHandlers.Clear();
        }

        private void OnGridViewColumnWidthChanged(object? sender, EventArgs e)
        {
            if (sender is not GridViewColumn col) return;
            double minWidth = UILayoutConstants.TrackListMinimumColumnWidth;
            if (_columnPersistKeys.TryGetValue(col, out var pk) && pk == "#")
                minWidth = UILayoutConstants.TrackListQueueOrderColumnMinWidth;
            if (!double.IsNaN(col.Width) && col.Width < minWidth)
                col.Width = minWidth;
            // The last column fills the rest; resizing another column has to resize it too.
            if (lstTracks.View is GridView gridView && gridView.Columns.Count > 0 &&
                !ReferenceEquals(col, gridView.Columns[^1]))
                UpdateLastColumnFillWidth();
            MarkColumnWidthDirty();
        }

        private void BuildGridViewColumns()
        {
            try
            {
                var gridView = lstTracks.View as GridView ?? new GridView();
                lstTracks.View = gridView;
                TeardownGridViewColumnHandlers(gridView);
                gridView.Columns.Clear();
                _columnPersistKeys.Clear();

                var visibleColumns = GetVisibleColumns();
                if (visibleColumns == null || visibleColumns.Count == 0)
                    visibleColumns = TrackListColumnConfig.DefaultVisibleColumns.TryGetValue(ViewName, out var d) ? d : new List<string> { "Title", "Artist", "Album", "Time" };

                Dictionary<string, double> savedWidths;
                if (_cachedSettings?.WindowState?.ColumnWidths != null &&
                    _cachedSettings.WindowState.ColumnWidths.TryGetValue(ViewName, out var viewWidths))
                    savedWidths = viewWidths;
                else
                    savedWidths = _cachedSettings?.WindowState?.SongsViewColumnWidths ?? new Dictionary<string, double>();

                for (int i = 0; i < visibleColumns.Count; i++)
                {
                    var columnName = visibleColumns[i];
                    if (!TrackListColumnConfig.ColumnDefinitions.TryGetValue(columnName, out var columnDef))
                        continue;
                    bool isLastColumn = (i == visibleColumns.Count - 1);
                    string persistKey = string.IsNullOrEmpty(columnDef.DisplayName) ? columnName : columnDef.DisplayName;
                    double width = savedWidths.TryGetValue(persistKey, out var w) && w > 0 ? w : columnDef.DefaultWidth;
                    var column = new GridViewColumn
                    {
                        Header = columnDef.DisplayName,
                        Width = width
                    };
                    _columnPersistKeys[column] = persistKey;
                    var dataTemplate = new DataTemplate();
                    var textBlockFactory = new FrameworkElementFactory(typeof(TextBlock));
                    textBlockFactory.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
                    textBlockFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                    textBlockFactory.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
                    if (columnName == "#")
                    {
                        var orderBinding = new Binding
                        {
                            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ListViewItem), 1),
                            Converter = new ListViewItemQueueOrderConverter(),
                            ConverterParameter = lstTracks
                        };
                        textBlockFactory.SetBinding(TextBlock.TextProperty, orderBinding);
                        textBlockFactory.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
                        textBlockFactory.SetValue(TextBlock.MarginProperty, new Thickness(0, 0, 4, 0));
                    }
                    else
                    {
                        var binding = new Binding(columnDef.PropertyName);
                        if (columnDef.Converter != null)
                            binding.Converter = columnDef.Converter;
                        textBlockFactory.SetBinding(TextBlock.TextProperty, binding);
                        textBlockFactory.SetValue(TextBlock.MarginProperty, new Thickness(-9, 0, 0, 0));
                    }
                    dataTemplate.VisualTree = textBlockFactory;
                    column.CellTemplate = dataTemplate;
                    gridView.Columns.Add(column);
                }

                var headerStyle = TryFindResource("CompactGridViewHeaderStyle") as Style;
                if (headerStyle != null)
                    gridView.ColumnHeaderContainerStyle = headerStyle;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateLastColumnFillWidth();
                    LockLastColumnResizeGripper();
                    WireUpHeadersForListView();
                    WireUpColumnWidthMonitoring();
                    WireUpContextMenuForHeaders();
                }), DispatcherPriority.Loaded);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TrackListView BuildGridViewColumns {ViewName}: {ex.Message}");
            }
        }

        private void LockLastColumnResizeGripper()
        {
            if (lstTracks.View is not GridView gridView || gridView.Columns.Count == 0) return;
            var lastColumn = gridView.Columns[gridView.Columns.Count - 1];
            foreach (var header in FindVisualChildren<GridViewColumnHeader>(lstTracks))
            {
                if (header.Column != lastColumn) continue;
                foreach (var thumb in FindVisualChildren<Thumb>(header))
                {
                    thumb.IsHitTestVisible = false;
                    return;
                }
                return;
            }
        }

        private void UpdateLastColumnFillWidth()
        {
            if (lstTracks.View is not GridView gridView || gridView.Columns.Count == 0) return;
            var lastColumn = gridView.Columns[gridView.Columns.Count - 1];
            double otherWidth = 0;
            for (int i = 0; i < gridView.Columns.Count - 1; i++)
            {
                var w = gridView.Columns[i].Width;
                if (!double.IsNaN(w) && w > 0) otherWidth += w;
            }
            double available = lstTracks.ActualWidth - SystemParameters.VerticalScrollBarWidth;
            double fillWidth = Math.Max(UILayoutConstants.TrackListMinimumColumnWidth, available - otherWidth);
            lastColumn.Width = fillWidth;
        }

        private void WireUpHeadersForListView()
        {
            foreach (var header in FindVisualChildren<GridViewColumnHeader>(lstTracks))
            {
                if (_wiredHeaders.Contains(header)) continue;
                header.Click += ColumnHeader_Click;
                _wiredHeaders.Add(header);
            }
        }

        private void ColumnHeader_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not GridViewColumnHeader clickedHeader) return;
            var col = clickedHeader.Column;
            var columnKey = col != null && _columnPersistKeys.TryGetValue(col, out var pk) ? pk.Trim() : "";
            if (string.IsNullOrEmpty(columnKey))
                columnKey = clickedHeader.Content?.ToString() ?? "";
            var direction = _sortState.column == columnKey && _sortState.direction == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
            _sortState = (columnKey, direction);
            SortListView(columnKey, direction);
        }

        private void SortListView(string columnName, ListSortDirection direction)
        {
            if (lstTracks.ItemsSource == null) return;
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(lstTracks.ItemsSource);
            if (view == null) return;
            view.SortDescriptions.Clear();
            var propertyName = TrackListColumnConfig.ColumnDefinitions.TryGetValue(columnName, out var def)
                ? def.SortPropertyName
                : columnName;
            if (string.IsNullOrEmpty(propertyName))
            {
                view.Refresh();
                return;
            }
            view.SortDescriptions.Add(new SortDescription(propertyName, direction));
            view.Refresh();
        }

        private void WireUpColumnWidthMonitoring()
        {
            if (lstTracks.View is not GridView gridView) return;
            var descriptor = DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));
            if (descriptor == null) return;
            foreach (var column in gridView.Columns)
            {
                if (_wiredColumnWidthHandlers.Contains(column)) continue;
                descriptor.AddValueChanged(column, OnGridViewColumnWidthChanged);
                _wiredColumnWidthHandlers.Add(column);
            }
        }

        private void SetupColumnWidthTracking()
        {
            _columnWidthSaveTimer = new DispatcherTimer(
                UILayoutConstants.ColumnWidthSaveDelay,
                DispatcherPriority.Background,
                ColumnWidthSaveTimer_Tick,
                Dispatcher.CurrentDispatcher);
        }

        private void MarkColumnWidthDirty()
        {
            _columnWidthDirty = true;
            _columnWidthSaveTimer?.Start();
        }

        private async void ColumnWidthSaveTimer_Tick(object? sender, EventArgs e)
        {
            if (!_columnWidthDirty) return;
            _columnWidthDirty = false;
            _columnWidthSaveTimer?.Stop();
            try
            {
                // Widths are read inside the update (after the file load), so a resize made meanwhile is saved too.
                await SettingsManager.Instance.UpdateSettingsAsync(settings =>
                {
                    if (lstTracks.View is not GridView gridView)
                        return;
                    settings.WindowState.ColumnWidths ??= new Dictionary<string, Dictionary<string, double>>();
                    var columnWidths = new Dictionary<string, double>();
                    int lastIndex = gridView.Columns.Count - 1;
                    for (int i = 0; i < gridView.Columns.Count; i++)
                    {
                        var column = gridView.Columns[i];
                        if (i == lastIndex) continue; // last column is star-sized; don't persist
                        var persistKey = _columnPersistKeys.TryGetValue(column, out var p) ? p : column.Header?.ToString() ?? "";
                        if (!string.IsNullOrEmpty(persistKey) && !double.IsNaN(column.Width))
                            columnWidths[persistKey] = column.Width;
                    }
                    settings.WindowState.ColumnWidths[ViewName] = columnWidths;
                    if (ViewName == "Songs")
                        settings.WindowState.SongsViewColumnWidths = columnWidths;
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TrackListView save column widths: {ex.Message}");
            }
        }

        private void WireUpContextMenuForHeaders()
        {
            _columnContextMenu = CreateColumnContextMenu();
            foreach (var header in FindVisualChildren<GridViewColumnHeader>(lstTracks))
                header.ContextMenu = _columnContextMenu;
        }

        private ContextMenu CreateColumnContextMenu()
        {
            var contextMenu = new ContextMenu
            {
                Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x2D)),
                Foreground = new SolidColorBrush(Colors.White)
            };
            var autoSizeItem = new MenuItem { Header = "Auto Size All Columns", Foreground = new SolidColorBrush(Colors.White) };
            autoSizeItem.Click += (s, e) => AutoSizeAllColumns();
            contextMenu.Items.Add(autoSizeItem);
            contextMenu.Items.Add(new Separator());

            var visibleColumns = GetVisibleColumns();
            foreach (var kvp in TrackListColumnConfig.ColumnDefinitions.OrderBy(x => x.Key))
            {
                var columnName = kvp.Key;
                var isVisible = visibleColumns.Contains(columnName);
                var menuItem = new MenuItem
                {
                    Header = string.IsNullOrEmpty(kvp.Value.DisplayName) ? "Order" : kvp.Value.DisplayName,
                    IsCheckable = true,
                    IsChecked = isVisible,
                    Foreground = new SolidColorBrush(Colors.White)
                };
                menuItem.Checked += (s, e) =>
                {
                    var current = GetVisibleColumns();
                    if (!current.Contains(columnName))
                        _ = UpdateColumnVisibilityAsync(new List<string>(current) { columnName });
                };
                menuItem.Unchecked += (s, e) =>
                {
                    var current = GetVisibleColumns();
                    if (current.Count > 1)
                    {
                        var updated = new List<string>(current);
                        updated.Remove(columnName);
                        _ = UpdateColumnVisibilityAsync(updated);
                    }
                    else
                        menuItem.IsChecked = true;
                };
                contextMenu.Items.Add(menuItem);
            }
            return contextMenu;
        }

        private void AutoSizeAllColumns()
        {
            if (lstTracks.View is GridView gridView)
            {
                foreach (var column in gridView.Columns)
                    column.Width = double.NaN;
            }
        }

        private async System.Threading.Tasks.Task UpdateColumnVisibilityAsync(List<string> visibleColumns)
        {
            // Update the cache first: a second toggle before this save finishes builds its list from it,
            // so it keeps this toggle instead of overwriting it.
            EnsureSettingsLoaded();
            _cachedSettings!.WindowState.ColumnVisibility ??= new Dictionary<string, List<string>>();
            _cachedSettings.WindowState.ColumnVisibility[ViewName] = visibleColumns;

            await SettingsManager.Instance.UpdateSettingsAsync(settings =>
            {
                settings.WindowState.ColumnVisibility ??= new Dictionary<string, List<string>>();
                settings.WindowState.ColumnVisibility[ViewName] = visibleColumns;
            });
            _cachedSettings = null;
            EnsureSettingsLoaded();
            BuildGridViewColumns();
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject depObj) where T : DependencyObject =>
            VisualTreeExtensions.FindVisualChildren<T>(depObj);

        private static T? FindVisualAncestor<T>(DependencyObject? node) where T : DependencyObject =>
            VisualTreeExtensions.FindVisualAncestor<T>(node);

        private int TryGetSongItemIndexFromSource(DependencyObject? source)
        {
            if (source == null)
                return -1;
            var row = FindVisualAncestor<ListViewItem>(source);
            if (row == null || row.DataContext is not Song)
                return -1;
            return lstTracks.Items.IndexOf(row.DataContext);
        }

        private void AlignReorderDropLineToIndex(ref int toIndex, ref double lineY, int count)
        {
            // toIndex is insert-before, so count (after the last row) is a valid slot.
            toIndex = Math.Max(1, Math.Min(toIndex, count));
            var gen = lstTracks.ItemContainerGenerator;
            if (gen.Status == GeneratorStatus.ContainersGenerated &&
                gen.ContainerFromIndex(toIndex) is ListViewItem itemAt)
                lineY = itemAt.TranslatePoint(new Point(0, 0), lstTracks).Y;
            else if (toIndex > 0 &&
                     gen.Status == GeneratorStatus.ContainersGenerated &&
                     gen.ContainerFromIndex(toIndex - 1) is ListViewItem prev)
            {
                var tl = prev.TranslatePoint(new Point(0, 0), lstTracks);
                lineY = tl.Y + prev.ActualHeight;
            }
        }

        private void GetRowReorderDropGeometry(Point listPos, out int toIndex, out double lineY)
        {
            int count = lstTracks.Items.Count;
            toIndex = -1;
            lineY = 0;

            if (count <= 1)
                return;

            var hit = VisualTreeHelper.HitTest(lstTracks, listPos);
            var row = hit?.VisualHit != null ? FindVisualAncestor<ListViewItem>(hit.VisualHit) : null;

            if (row == null)
            {
                toIndex = count;
                AlignReorderDropLineToIndex(ref toIndex, ref lineY, count);
                if (lineY <= 0)
                    lineY = Math.Clamp(listPos.Y, 1, Math.Max(1, lstTracks.ActualHeight - 2));
                return;
            }

            int rowIndex = lstTracks.Items.IndexOf(row.DataContext);
            if (rowIndex < 0)
            {
                toIndex = count;
                AlignReorderDropLineToIndex(ref toIndex, ref lineY, count);
                if (lineY <= 0)
                    lineY = Math.Clamp(listPos.Y, 1, Math.Max(1, lstTracks.ActualHeight - 2));
                return;
            }

            Point topLeft = row.TranslatePoint(new Point(0, 0), lstTracks);
            double bottom = topLeft.Y + row.ActualHeight;
            double mid = topLeft.Y + row.ActualHeight * 0.5;

            if (rowIndex == 0)
            {
                toIndex = 1;
                lineY = bottom;
            }
            else if (listPos.Y < mid)
            {
                toIndex = rowIndex;
                lineY = topLeft.Y;
            }
            else
            {
                toIndex = rowIndex + 1;
                lineY = bottom;
            }

            AlignReorderDropLineToIndex(ref toIndex, ref lineY, count);
            double maxY = Math.Max(0, lstTracks.ActualHeight - 2);
            lineY = Math.Clamp(lineY, 0, maxY);
        }

        private int ComputeTargetViewIndexFromDrop(Point listPos)
        {
            GetRowReorderDropGeometry(listPos, out int toIndex, out _);
            return toIndex;
        }

        private void UpdateRowReorderInsertLine(Point listPos)
        {
            GetRowReorderDropGeometry(listPos, out int toIndex, out double lineY);
            if (toIndex < 1)
            {
                HideRowReorderInsertLine();
                return;
            }

            RowReorderInsertLine.Margin = new Thickness(0, lineY, 0, 0);
            RowReorderInsertLine.Visibility = Visibility.Visible;
        }

        private void HideRowReorderInsertLine()
        {
            RowReorderInsertLine.Visibility = Visibility.Collapsed;
        }

        private void LstTracks_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 1)
                _singleClickPlayedThisPress = false;

            if (!AllowRowReorder)
            {
                _rowReorderSourceIndex = -1;
                return;
            }

            int idx = TryGetSongItemIndexFromSource(e.OriginalSource as DependencyObject);
            if (idx < 1)
            {
                _rowReorderSourceIndex = -1;
                return;
            }

            _rowReorderSourceIndex = idx;
            _rowReorderPressPos = e.GetPosition(lstTracks);
        }

        private void LstTracks_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_rowReorderSourceIndex < 1 || e.LeftButton != MouseButtonState.Pressed)
                return;
            if (!AllowRowReorder)
                return;

            var pos = e.GetPosition(lstTracks);
            double dx = pos.X - _rowReorderPressPos.X;
            double dy = pos.Y - _rowReorderPressPos.Y;
            if (Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance)
                return;

            int from = _rowReorderSourceIndex;
            _rowReorderSourceIndex = -1;

            var data = new DataObject();
            data.SetData(RowReorderDragFormat, from);
            try
            {
                DragDrop.DoDragDrop(lstTracks, data, DragDropEffects.Move);
            }
            catch { }
            finally
            {
                HideRowReorderInsertLine();
            }
        }

        private void LstTracks_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _rowReorderSourceIndex = -1;
        }

        private void LstTracks_DragOver(object sender, DragEventArgs e)
        {
            if (!AllowRowReorder || !e.Data.GetDataPresent(RowReorderDragFormat))
                return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            UpdateRowReorderInsertLine(e.GetPosition(lstTracks));
        }

        private void LstTracks_Drop(object sender, DragEventArgs e)
        {
            if (!AllowRowReorder || !e.Data.GetDataPresent(RowReorderDragFormat))
                return;

            if (e.Data.GetData(RowReorderDragFormat) is not int fromIndex || fromIndex < 1)
            {
                e.Handled = true;
                return;
            }

            int toIndex = ComputeTargetViewIndexFromDrop(e.GetPosition(lstTracks));
            if (toIndex < 1)
            {
                e.Handled = true;
                return;
            }

            // insert-before drop index → Move index
            int toMove = fromIndex < toIndex ? toIndex - 1 : toIndex;
            if (fromIndex == toMove)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            TrackRowsReordered?.Invoke(this, (fromIndex, toMove));
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            HideRowReorderInsertLine();
        }

        private void LstTracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!SingleClickPlays) return;
            // Next and Previous select the new song here, and right-click and the arrow keys select too. Playing on
            // those replaced the queue with this list.
            if (Mouse.LeftButton != MouseButtonState.Pressed || !lstTracks.IsMouseOver) return;
            if (lstTracks.SelectedItems.Count != 1) return;
            var mods = Keyboard.Modifiers;
            if ((mods & ModifierKeys.Control) != 0 || (mods & ModifierKeys.Shift) != 0)
                return;
            if (lstTracks.SelectedItem is Song track)
            {
                _singleClickPlayedThisPress = true;
                PlayTrackRequested?.Invoke(this, track);
            }
        }

        private void LstTracks_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (lstTracks.SelectedItems.Count <= 1)
                return;
            var item = FindVisualAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            if (item != null && item.IsSelected)
                e.Handled = true;
        }

        private void LstTracks_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // The first click of this double-click already started the song; playing again would restart it.
            if (_singleClickPlayedThisPress)
                return;
            if (lstTracks.SelectedItem is Song track)
                PlayTrackRequested?.Invoke(this, track);
        }

        public void RequestAddToPlaylist(Song song)
        {
            if (song != null)
                AddToPlaylistRequested?.Invoke(this, song);
        }

        public void RequestRemoveFromPlaylist(Song song)
        {
            if (song != null && CurrentPlaylist != null)
                RemoveFromPlaylistRequested?.Invoke(this, (song, CurrentPlaylist));
        }

        public void RequestRemoveFromQueue() => RemoveFromQueueRequested?.Invoke(this, EventArgs.Empty);

        public void RequestCreateNewPlaylistWithTrack(Song song)
        {
            if (song != null)
                CreateNewPlaylistWithTrackRequested?.Invoke(this, song);
        }

        public void RequestPlayNext(Song song)
        {
            if (song != null)
                PlayNextRequested?.Invoke(this, song);
        }

        public void RequestAddToQueue(Song song)
        {
            if (song != null)
                AddToQueueRequested?.Invoke(this, song);
        }

        public void RequestInfo(Song song)
        {
            if (song != null)
                InfoRequested?.Invoke(this, song);
        }

        public void RequestShowInArtists(Song song)
        {
            if (song != null)
                ShowInArtistsRequested?.Invoke(this, song);
        }

        public void RequestShowInSongs(Song song)
        {
            if (song != null)
                ShowInSongsRequested?.Invoke(this, song);
        }

        public void RequestShowInAlbums(Song song)
        {
            if (song != null)
                ShowInAlbumsRequested?.Invoke(this, song);
        }

        public void RequestShowInQueue(Song song)
        {
            if (song != null)
                ShowInQueueRequested?.Invoke(this, song);
        }

        public void RequestShowInExplorer(Song song)
        {
            if (song != null)
                ShowInExplorerRequested?.Invoke(this, song);
        }

        public void RequestRemoveFromLibrary(IReadOnlyList<Song> songs)
        {
            if (songs == null || songs.Count == 0)
                return;
            RemoveFromLibraryRequested?.Invoke(this, songs);
        }

        public void RequestDelete(Song song)
        {
            if (song != null)
                DeleteRequested?.Invoke(this, song);
        }
    }
}
