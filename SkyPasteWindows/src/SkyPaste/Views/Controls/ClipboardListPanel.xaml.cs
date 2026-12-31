using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkyPaste.Core.Core;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Core.Services;
using SkyPaste.Services;

namespace SkyPaste.Views.Controls;

/// <summary>
/// Shared clipboard list UI for the main panel and the tray popover
/// (mirrors SkyPanelView + SkyMenuBarClipboardView): search, selection preview,
/// filter chips with source menu, day-grouped cards, footer actions, batch mode.
/// </summary>
public partial class ClipboardListPanel : UserControl
{
    private readonly App _app;
    private readonly bool _popoverMode;

    private ClipboardFilter _selectedFilter = ClipboardFilter.All;
    private ClipboardSourceSelection _sourceSelection = ClipboardSourceSelection.AllApps;
    private ClipboardSourceAppOption? _displayedSourceApp;
    private string? _displayedSourceGlyph;
    private Guid? _selectedItemId;
    private bool _batchMode;
    private readonly HashSet<Guid> _batchSelection = new();
    private SearchQuery _query = new(string.Empty);
    private DispatcherTimer? _searchDebounce;
    private DispatcherTimer? _pendingPrimaryAction;
    private IInputElement? _focusBeforeOverlay;
    private ContextMenu? _filterMenu;
    private ContextMenu? _rowMenu;
    private Border? _pressedRow;
    private bool _suppressSearchCallback;
    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private static System.Windows.Media.FontFamily GlyphFont =>
        (System.Windows.Media.FontFamily)System.Windows.Application.Current.TryFindResource("GlyphFont");

    private List<RowModel> _flatRows = new();
    private readonly Dictionary<Guid, Border> _rowBorders = new();
    private int _rebuildGeneration;
    private readonly HashSet<int> _realized = [];
    private bool _refreshQueued;

    public event Action? CloseRequested;

    public ClipboardListPanel(App app, bool popoverMode)
    {
        InitializeComponent();
        _app = app;
        _popoverMode = popoverMode;
        ContentScroll.ScrollChanged += (_, _) => RealizeViewport();

        if (popoverMode)
        {
            PanelHeader.Visibility = Visibility.Collapsed;
            Grid.SetRow(SearchBar, 2);
            SearchBar.Margin = new Thickness(16, 8, 16, 0);
            SearchBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            SizeChanged += (_, _) => UpdatePreviewLayout();
            _app.Transfers.Changed += UpdateTransferPreview;
            _app.Transfers.Advanced += OnTransferProgress;
            FooterNormal.SizeChanged += (_, _) => HeaderHint.Margin = new Thickness(0, 0, FooterNormal.ActualWidth + 12, 0);
        }

        _app.Settings.FilterOrderSettingsChanged += RebuildChips;
        _app.Settings.PropertyChanged += OnSettingsChanged;
        _app.Store.UndoChanged += UpdateHistoryStatus;
        L10n.LanguageChanged += RefreshLocalization;
        _app.Theme.ThemeChanged += RefreshTheme;
        Loaded += (_, _) => { RefreshLocalization(); ShowStartupNotice(); };
        Unloaded += (_, _) =>
        {
            CancelPendingPrimaryAction();
            CloseFilterMenu();
        };
    }

    // ---- public API -------------------------------------------------------------

    public void OnStoreChanged()
    {
        if (!IsVisible || _refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _refreshQueued = false;
            if (IsVisible) Rebuild();
        });
    }

    internal bool IsSearchFocused => SearchBox.IsKeyboardFocusWithin;
    internal bool IsConfirmationOpen => OverlayHost.Visibility == Visibility.Visible;
    internal bool IsContextMenuOpen => _rowMenu?.IsOpen == true || _filterMenu?.IsOpen == true;

    internal void ReleaseSubscriptions()
    {
        _app.Transfers.Changed -= UpdateTransferPreview;
        _app.Transfers.Advanced -= OnTransferProgress;
        _app.Settings.FilterOrderSettingsChanged -= RebuildChips;
        _app.Settings.PropertyChanged -= OnSettingsChanged;
        _app.Store.UndoChanged -= UpdateHistoryStatus;
        L10n.LanguageChanged -= RefreshLocalization;
        _app.Theme.ThemeChanged -= RefreshTheme;
        CancelPendingPrimaryAction();
        CloseFilterMenu();
        _searchDebounce?.Stop();
        _batchBannerTimer?.Stop();
        _rebuildGeneration++;
    }

    public void RefreshLocalization()
    {
        UpdateHistoryStatus();
        SearchPlaceholder.Text = L10n.T("panel.search_placeholder");
        AutomationProperties.SetName(SearchBox, SearchPlaceholder.Text);
        SetIconLabel(FilterOverflow, "panel.categories");
        SetIconLabel(TransferButton, "transfer.title");
        SetIconLabel(StatisticsButton, "stats.title");
        SetIconLabel(SettingsButton, "menu.preferences");
        UpdateSearchVisibility();
        SetIconLabel(BatchToggle, "panel.batch_select");
        SetIconLabel(SearchFilters, "history.filters");
        SearchBox.ToolTip = L10n.T("history.example");
        SetIconLabel(SearchClear, "panel.clear_search");
        UpdateSourceMenuLabel();
        UpdateShortcutHint();
        RebuildChips();
        Rebuild();
    }

    private void UpdateShortcutHint() =>
        HeaderHint.Text = _popoverMode
            ? L10n.T("menu.clipboard_manager")
            : SelectedRow?.Item.Content.FileOffer is not null ? L10n.T("panel.transferHint")
            : (_app.Settings.AutoPasteEnabled
                ? L10n.T("panel.shortcut_hint")
                : L10n.T("panel.shortcut_hint_copy_only"));

    private void UpdateHistoryStatus()
    {
        var count = _app.Store.UndoCount;
        HistoryStatus.Visibility = count > 0 || _app.Settings.CapturePaused ? Visibility.Visible : Visibility.Collapsed;
        HistoryMessage.Text = count > 0 ? L10n.Format("history.deleted", count) : L10n.T("history.paused");
        HistoryAction.Content = L10n.T(count > 0 ? "history.undo" : "history.resume");
        HistoryAction.Tag = count > 0;
    }

    private void OnHistoryAction(object sender, RoutedEventArgs e)
    {
        if (HistoryAction.Tag is true)
        {
            if (!_app.Store.UndoDelete()) _app.Toast.Show(L10n.T("history.restore_failed"));
        }
        else _app.Settings.CapturePaused = false;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettingsService.CapturePaused)) UpdateHistoryStatus();
        if (e.PropertyName == nameof(AppSettingsService.AutoPasteEnabled))
        {
            CancelPendingPrimaryAction();
            UpdateShortcutHint();
            if (IsLoaded)
            {
                UpdateFooter();
            }
        }
    }

    private void RefreshTheme()
    {
        if (IsVisible)
        {
            RefreshLocalization();
        }
    }

    private static void SetIconLabel(Button button, string key)
    {
        var label = L10n.T(key);
        button.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(button, label);
    }

    /// <summary>Central keyboard handler; returns true when the key was consumed.</summary>
    public bool HandleKeyDown(Key key, ModifierKeys modifiers)
    {
        if (IsConfirmationOpen)
        {
            if (key == Key.Escape)
            {
                HideOverlay();
                return true;
            }
            return false;
        }
        if (key == Key.Tab && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            var filters = FilterChips.Children.OfType<Border>().Select(chip => (ClipboardFilter)chip.Tag).ToList();
            if (filters.Count == 0) return false;
            var direction = modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
            SelectFilter(filters[(filters.IndexOf(_selectedFilter) + direction + filters.Count) % filters.Count]);
            return true;
        }
        if (key == Key.F && modifiers == ModifierKeys.Control)
        {
            FocusSearch();
            return true;
        }
        if (key == Key.Escape && _batchMode)
        {
            ToggleBatchMode();
            return true;
        }
        if (QuickText.IsKeyboardFocusWithin && key != Key.Escape)
        {
            return false;
        }
        if (IsSearchFocused)
        {
            if (key == Key.Escape && (SearchBox.Text.Length > 0 || _popoverMode))
            {
                ToggleSearch(false);
                return true;
            }
            if (key == Key.C && SearchBox.SelectionLength > 0)
            {
                return false;
            }
        }
        if (key is Key.Up or Key.Down or Key.Enter || modifiers == ModifierKeys.Control)
        {
            ApplyPendingSearch();
        }
        if (Keyboard.FocusedElement is Button && key is (Key.Enter or Key.Space))
        {
            return false;
        }
        if (key == Key.Space && modifiers == ModifierKeys.None && !IsSearchFocused && SelectedRow is { } preview)
        {
            if (_batchMode) SelectRow(preview.Item.Id);
            else ShowDetails(preview.Item);
            return true;
        }
        switch (key)
        {
            case Key.Escape when !_popoverMode:
                CancelPendingPrimaryAction();
                CloseRequested?.Invoke();
                return true;
            case Key.Enter when !_batchMode && modifiers == ModifierKeys.None:
                CancelPendingPrimaryAction();
                var selected = SelectedRow;
                if (selected is not null)
                {
                    RunPrimaryAction(selected.Item);
                }
                return true;
            case Key.C when !_batchMode && modifiers == ModifierKeys.Control:
                CancelPendingPrimaryAction();
                if (SelectedRow is { } copyRow)
                {
                    CopyOrReceive(copyRow.Item);
                }
                return true;
            case Key.Up when modifiers == ModifierKeys.None:
                MoveSelection(-1);
                return true;
            case Key.Down when modifiers == ModifierKeys.None:
                MoveSelection(1);
                return true;
        }

        if (!_batchMode && modifiers == ModifierKeys.Control && key is >= Key.D1 and <= Key.D9)
        {
            var index = key - Key.D1;
            if (index < _flatRows.Count)
            {
                CancelPendingPrimaryAction();
                var row = _flatRows[index];
                SelectRow(row.Item.Id);
                CopyOrReceive(row.Item);
                return true;
            }
        }
        return false;
    }

    public void FocusSearch() => ToggleSearch(open: true);

    // ---- models -------------------------------------------------------------------

    public sealed class RowModel
    {
        public required ClipboardItem Item { get; init; }
        public string Title => Item.Title;
        public string Subtitle => Item.Subtitle;
        public string Time => L10n.TimeText(Item.CreatedAt);
        public required Decorator Host { get; init; }
        public Border? Border { get; set; }
        internal TextBlock? CopyHint { get; set; }
        internal TextBlock? BatchGlyph { get; set; }
        public bool ShowThumbnail => Item.IsImage || Item.IsSingleImageFile;
    }

    private RowModel? SelectedRow =>
        _selectedItemId is { } id ? _flatRows.FirstOrDefault(r => r.Item.Id == id) : null;

    private IReadOnlyList<ClipboardItem> CurrentItems
    {
        get
        {
            if (!_app.Store.FilteredItemsByFilter.TryGetValue(_selectedFilter, out var items)) return [];
            var allApps = _sourceSelection.Kind == ClipboardSourceSelection.SelectionKind.AllApps;
            var empty = _query.IsEmpty;
            IEnumerable<ClipboardItem> result = items;
            if (!allApps || !empty)
                result = result.Where(item => (allApps || _sourceSelection.Matches(item)) && (empty || _query.Matches(item)));
            if (_popoverMode && _selectedFilter != ClipboardFilter.Favorites && empty)
                result = result.Take(80);
            return result as IReadOnlyList<ClipboardItem> ?? result.ToList();
        }
    }

    // Keep the full selection model, but materialize controls and thumbnails only
    // near the viewport. Day actions and Select All still operate on the complete result.
    private void Rebuild()
    {
        if (!IsLoaded)
        {
            return;
        }
        var generation = Interlocked.Increment(ref _rebuildGeneration);
        try
        {
            ValidateSourceSelection();
            var items = CurrentItems;

            SectionHost.Children.Clear();
            _realized.Clear();
            _rowBorders.Clear();
            _flatRows = new List<RowModel>();

            var sections = new List<(string Title, IReadOnlyList<ClipboardItem> Items, bool AllowDayDelete)>();
            if (_selectedFilter == ClipboardFilter.Favorites)
            {
                if (items.Count > 0)
                {
                    sections.Add((L10n.T("section.favorites"), items, false));
                }
            }
            else
            {
                foreach (var group in items
                    .GroupBy(i => i.CreatedAt.ToLocalTime().Date)
                    .OrderByDescending(g => g.Key))
                {
                    sections.Add((L10n.SectionTitle(group.Key), group.ToList(), true));
                }
            }

            // Select from the rendered day order, independently of which rows are on screen.
            if (sections.Count > 0) _selectedItemId ??= sections[0].Items[0].Id;
            foreach (var (title, sectionItems, allowDayDelete) in sections)
            {
                SectionHost.Children.Add(BuildSection(title, sectionItems, allowDayDelete));
            }
            if (sections.Count == 0) AddEmptyState();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (generation == _rebuildGeneration) RealizeViewport();
            });

            _batchSelection.IntersectWith(_flatRows.Select(row => row.Item.Id));
            RestoreSelectionBaseline();
            UpdatePreviewLayout();

            UpdateFooter();
            UpdateSearchVisibility();
        }
        catch (Exception error)
        {
            App.UiLog($"Clipboard list render failed: {error.GetType().Name}");
        }
    }

    /// <summary>Mac validateSourceAppSelection: a stale app selection falls back to all.</summary>
    private void ValidateSourceSelection()
    {
        if (_sourceSelection.Kind == ClipboardSourceSelection.SelectionKind.App
            && SelectedSourceApp() is null)
        {
            _sourceSelection = ClipboardSourceSelection.AllApps;
        }
        UpdateSourceMenuLabel();
    }

    /// <summary>Mac keeps a valid selection baseline (defaults to the first row).</summary>
    private void RestoreSelectionBaseline()
    {
        if (_selectedItemId is null || _flatRows.All(r => r.Item.Id != _selectedItemId))
        {
            _selectedItemId = _flatRows.Count > 0 ? _flatRows[0].Item.Id : null;
        }
        foreach (var itemId in _rowBorders.Keys)
        {
            UpdateRowVisual(itemId);
        }
    }

    private Border BuildSection(string title, IReadOnlyList<ClipboardItem> items, bool allowDayDelete)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = (Brush)FindResource("SectionCard.Background"),
            BorderBrush = (Brush)FindResource("Card.Border"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 3, 5, 5),
            Margin = new Thickness(0, 0, 0, _popoverMode ? 8 : 12),
        };
        var stack = new StackPanel();

        var header = new Grid
        {
            Margin = new Thickness(10, 1, 6, 2),
            MinHeight = _popoverMode ? 26 : 30,
        };
        header.Children.Add(new TextBlock
        {
            Text = $"{title}   {items.Count}",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Text.Secondary"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (allowDayDelete)
        {
            var deleteDay = new Button
            {
                Style = (Style)FindResource("IconIconButton"),
                HorizontalAlignment = HorizontalAlignment.Right,
                Content = new TextBlock { Text = "\uE74D", FontSize = 11, FontFamily = GlyphFont },
                Width = 26, Height = 26,
                Foreground = (Brush)FindResource("Text.Secondary"),
                ToolTip = L10n.Format("panel.confirm_delete_count", items.Count),
            };
            AutomationProperties.SetName(deleteDay, (string)deleteDay.ToolTip);
            deleteDay.Click += (_, _) => ShowDeleteDayConfirm(items);
            header.Children.Add(deleteDay);
        }
        stack.Children.Add(header);

        foreach (var item in items)
        {
            var host = new Decorator { MinHeight = (_popoverMode ? 58 : 62) + (item.Note.Length > 0 ? 20 : 0) };
            _flatRows.Add(new RowModel { Item = item, Host = host });
            stack.Children.Add(host);
        }
        card.Child = stack;
        return card;
    }

    private void RealizeViewport()
    {
        if (!IsVisible || _flatRows.Count == 0 || !_flatRows[0].Host.IsArrangeValid) return;
        var height = Math.Max(1, ContentScroll.ViewportHeight);
        double Top(int i) => _flatRows[i].Host.TranslatePoint(new Point(), ContentScroll).Y;
        int start = 0, high = _flatRows.Count;
        while (start < high)
        {
            int mid = (high + start) / 2;
            if (Top(mid) < -height - 100) start = mid + 1;
            else high = mid;
        }
        int end = start;
        while (end < _flatRows.Count && Top(end) <= 2 * height) end++;
        foreach (var i in _realized.ToArray())
        {
            if (i >= start && i < end) continue;
            var row = _flatRows[i];
            if (row.Border?.IsMouseCaptured == true || row.Border?.ContextMenu?.IsOpen == true) continue;
            row.Host.MinHeight = Math.Max(row.Host.MinHeight, row.Host.ActualHeight);
            row.Host.Child = null;
            row.Border = null;
            row.CopyHint = row.BatchGlyph = null;
            _rowBorders.Remove(row.Item.Id);
            _realized.Remove(i);
        }
        for (int index = start; index < end; index++)
        {
            if (!_realized.Add(index)) continue;
            var row = _flatRows[index];
            BuildRow(row);
            row.Host.Child = row.Border;
        }
    }

    private void BuildRow(RowModel row)
    {
        var item = row.Item;
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = _popoverMode ? new Thickness(9, 6, 9, 6) : new Thickness(9, 8, 9, 8),
            Tag = row,
            Cursor = Cursors.Hand,
            ContextMenu = new ContextMenu { Style = (Style)FindResource("ListMenu") },
        };
        _rowBorders[item.Id] = border;

        var grid = new Grid { MinHeight = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (row.ShowThumbnail)
        {
            var thumbBorder = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = (Brush)FindResource("IconBlock.Background"),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 10, 0),
            };
            var placeholder = new TextBlock
            {
                Text = "\uE8B9",
                FontSize = 14,
                FontFamily = GlyphFont,
                Foreground = (Brush)FindResource("Text.Secondary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            thumbBorder.Child = placeholder;
            grid.Children.Add(thumbBorder);
            LoadThumbnail(row, thumbBorder);
        }
        else
        {
            var iconBrush = IconBrushFor(item);
            var iconBorder = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(((SolidColorBrush)iconBrush).Color) { Opacity = _app.Theme.IsDarkMode ? 0.17 : 0.10 },
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = IconGlyphFor(item),
                    FontSize = 17,
                    FontFamily = GlyphFont,
                    Foreground = iconBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            grid.Children.Add(iconBorder);
        }

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
        var titleBlock = new TextBlock
        {
            Text = row.Title,
            FontSize = 14,
            FontWeight = FontWeights.Normal,
            Foreground = (Brush)FindResource("Text.Primary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 32,
        };
        UiTypography.ApplyContent(titleBlock, item.IsCode);
        if (row.Title.Length > 24)
            titleBlock.ToolTip = new TextBlock { MaxWidth = 460, TextWrapping = TextWrapping.Wrap,
                Text = row.Title.Length > 500 ? row.Title[..500] + "…" : row.Title };
        textStack.Children.Add(titleBlock);
        Button? note = null;
        if (item.Note.Length > 0)
        {
            note = NoteButton.Create(_app, item, row: true);
            note.IsHitTestVisible = note.Focusable = !_batchMode;
            textStack.Children.Add(note);
        }

        var metaStack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        var metadata = new TextBlock
        {
            Text = row.Subtitle + "  ·  " + row.Time,
            FontSize = 12,
            Foreground = (Brush)FindResource("Text.Secondary"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        metaStack.Children.Add(metadata);
        if (item.Content.FileOffer != null)
        {
            void UpdateTransfer()
            {
                var current = _app.Transfers.Jobs.FirstOrDefault(j => j.Record.Id == item.Id);
                if (current is null) { metadata.ToolTip = null; metadata.Text = row.Subtitle + "  ·  " + row.Time; return; }
                var pct = current.Phase == TransferPhase.Running && current.Progress is { Total: > 0 } p
                    ? string.Create(L10n.Culture, $" {(double)p.Received / p.Total:P0}") : "";
                var status = _app.Transfers.StatusKey(current);
                metadata.ToolTip = L10n.T(status);
                var shortKey = status switch
                {
                    "transfer.disabled" => "transfer.off",
                    "file_sync.offline" => "settings.desktop_sync_offline",
                    "transfer.expired" => "transfer.expiredShort",
                    _ when current.Phase == TransferPhase.Failed => "transfer.issue",
                    _ => status
                };
                metadata.Text = L10n.T(shortKey) + pct + "  ·  " + row.Time;
            }
            void ProgressChanged(TransferJob job) { if (job.Record.Id == item.Id) UpdateTransfer(); }
            metadata.Loaded += (_, _) =>
            {
                _app.Transfers.Changed += UpdateTransfer;
                _app.Transfers.Advanced += ProgressChanged;
                UpdateTransfer();
            };
            metadata.Unloaded += (_, _) =>
            {
                _app.Transfers.Changed -= UpdateTransfer;
                _app.Transfers.Advanced -= ProgressChanged;
            };
        }
        if (item.IsDeviceContent || item.Source == ClipboardSource.DesktopDevice || item.SourceApp is not null)
        {
            var sourceApp = !item.IsDeviceContent && item.SourceApp is { } app
                ? new ClipboardSourceAppOption(app.ProcessId, app.Name, app.ExecutablePath)
                : null;
            var icon = SourceIcon.Create(sourceApp, 14, item.IsDeviceContent ? SourceIcon.DeviceGlyph : SourceIcon.DesktopGlyph);
            icon.Margin = new Thickness(6, 0, 0, 0);
            icon.SetResourceReference(TextElement.ForegroundProperty, "Text.Secondary");
            var sourceName = item.SourceApp?.DisplayName ?? item.DeviceName ?? item.Source.BadgeText();
            icon.ToolTip = sourceName;
            AutomationProperties.SetName(icon, sourceName);
            metaStack.Children.Add(icon);
            if (item.DesktopPlatformLabel is { } platform)
            {
                metaStack.Children.Add(new TextBlock
                {
                    Text = platform,
                    ToolTip = item.DeviceName,
                    Margin = new Thickness(4, 0, 0, 0),
                    FontSize = 12,
                    Foreground = (Brush)FindResource("Text.Secondary"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
        }
        textStack.Children.Add(metaStack);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var tailStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = _popoverMode ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
            Margin = new Thickness(8, 0, 0, 0),
        };
        if (!_batchMode && item.Content.FileOffer is null)
        {
            row.CopyHint = new TextBlock
            {
                Text = L10n.T("menu.command_c_copy"),
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Secondary"),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = _popoverMode ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 6, 0),
                Visibility = Visibility.Collapsed,
            };
            row.CopyHint.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(row.CopyHint, 2);
            grid.Children.Add(row.CopyHint);
        }
        Button? quickCopy = null;
        if (!_batchMode)
        {
            quickCopy = new Button
            {
                Style = (Style)FindResource("IconIconButton"),
                Content = new TextBlock { Text = item.Content.FileOffer is null ? "\uE8C8" : "\uE896", FontFamily = GlyphFont, FontSize = 14 },
                Visibility = Visibility.Collapsed,
                Focusable = false,
                Width = 30,
                Height = 28,
            };
            SetIconLabel(quickCopy, item.Content.FileOffer is null ? "menu.copy" : "transfer.title");
            quickCopy.Click += (_, e) =>
            {
                e.Handled = true;
                CancelPendingPrimaryAction();
                CopyOrReceive(item);
            };
            tailStack.Children.Add(quickCopy);
        }
        if (item.IsFavorite)
        {
            tailStack.Children.Add(new TextBlock
            {
                Text = "\uE735",
                FontSize = 12,
                FontFamily = GlyphFont,
                Foreground = (Brush)FindResource("Favorite"),
                Margin = new Thickness(4, 2, 0, 0),
            });
        }
        if (_batchMode)
        {
            row.BatchGlyph = new TextBlock
            {
                FontSize = 15,
                FontFamily = GlyphFont,
                Margin = new Thickness(8, 0, 0, 0),
            };
            tailStack.Children.Add(row.BatchGlyph);
        }
        if (!_batchMode) tailStack.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(tailStack, 2);
        grid.Children.Add(tailStack);

        border.Child = grid;

        border.MouseEnter += (_, _) =>
        {
            if (quickCopy is not null) quickCopy.Visibility = Visibility.Visible;
            if (_selectedItemId != item.Id && !_batchSelection.Contains(item.Id))
            {
                border.Background = (System.Windows.Media.Brush)FindResource("Row.Hover");
            }
        };
        border.MouseLeave += (_, _) =>
        {
            if (quickCopy is not null) quickCopy.Visibility = Visibility.Collapsed;
            UpdateRowVisual(item.Id);
        };
        Point? dragOrigin = null;
        void EndDragGesture()
        {
            dragOrigin = null;
            if (border.IsMouseCaptured)
            {
                border.ReleaseMouseCapture();
            }
        }
        border.LostMouseCapture += (_, _) => dragOrigin = null;
        var suppressRelease = false;
        var rowMenu = border.ContextMenu;
        void PrepareRowMenu()
        {
            CancelPendingPrimaryAction();
            _pressedRow = null;
            EndDragGesture();
            if (!_batchMode && _selectedItemId != item.Id)
            {
                SelectRow(item.Id);
            }
        }
        border.PreviewMouseRightButtonDown += (_, _) => PrepareRowMenu();
        border.ContextMenuOpening += (_, _) =>
        {
            if (rowMenu.Items.Count == 0) PopulateRowMenu(rowMenu, item);
        };
        rowMenu.Opened += (_, _) =>
        {
            _rowMenu = rowMenu;
            // The previous popup can consume the right-button press that dismisses it.
            // Always align selection with the menu that actually opened.
            PrepareRowMenu();
        };
        rowMenu.Closed += (_, _) =>
        {
            // WPF can close the popup before routing the mouse event that dismissed it.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (ReferenceEquals(_rowMenu, rowMenu) && !rowMenu.IsOpen) _rowMenu = null;
            });
        };
        border.PreviewMouseLeftButtonDown += (_, e) =>
        {
            CancelPendingPrimaryAction();
            if (_rowMenu is not null)
            {
                e.Handled = true;
                return;
            }
            if (quickCopy?.IsMouseOver == true || note?.IsMouseOver == true)
            {
                _pressedRow = null;
                return;
            }
            Focus();
            _pressedRow = border;
            suppressRelease = e.ClickCount > 1;
            if (suppressRelease)
            {
                EndDragGesture();
                if (!_batchMode && e.ClickCount == 2)
                {
                    SelectRow(item.Id);
                    ShowDetails(item);
                }
                return;
            }
            SelectRow(item.Id);
            if (!_batchMode && DragOutService.CanDrag(item) && Mouse.Capture(border, CaptureMode.SubTree))
            {
                dragOrigin = e.GetPosition(border);
            }
        };
        border.PreviewMouseLeftButtonUp += (_, e) =>
        {
            EndDragGesture();
            var pressedHere = ReferenceEquals(_pressedRow, border);
            _pressedRow = null;
            if (_rowMenu is not null)
            {
                e.Handled = true;
                return;
            }
            if (pressedHere && !suppressRelease && !_batchMode && border.IsMouseOver)
            {
                SchedulePendingPrimaryAction(item);
            }
        };
        border.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndDragGesture();
                return;
            }
            if (_rowMenu is not null || !ReferenceEquals(_pressedRow, border) || _batchMode || dragOrigin is not Point origin)
            {
                return;
            }
            var position = e.GetPosition(border);
            if (Math.Abs(position.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(position.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            EndDragGesture();
            suppressRelease = true;
            CancelPendingPrimaryAction();
            var full = item.IsImage ? _app.Store.RestoreFullResolutionItem(item) : item;
            var missing = DragOutService.MissingFiles(full);
            var data = missing.Count == 0 ? DragOutService.BuildDataObject(full) : null;
            if (data is null)
            {
                _app.Toast.Show(missing.Count > 0
                    ? L10n.Format("drag.missing_item_message", missing[0])
                    : L10n.T("preview.unavailable_message"));
                return;
            }
            using var dragPreview = DragPreviewService.AttachPreview(full, data, border);
            DragOutService.StartDrag(border, data);
        };

        row.Border = border;
        UpdateRowVisual(item.Id);
    }

    private async void LoadThumbnail(RowModel row, Border thumbnail)
    {
        var image = await Task.Run(() =>
        {
            var bytes = row.Item.IsImage
                ? ThumbnailProvider.Shared.GetImageThumbnail(row.Item)
                : row.Item.SingleFilePath is { } file ? ThumbnailProvider.Shared.GetFileThumbnail(file) : null;
            return bytes is null ? null : ClipboardWriter.DecodeBitmap(bytes);
        });
        if (image is null) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (!_rowBorders.TryGetValue(row.Item.Id, out var active) || active != row.Border) return;
            thumbnail.Child = null;
            thumbnail.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        });
    }

    private void SchedulePendingPrimaryAction(ClipboardItem item)
    {
        // Mac semantics: single click (autoPaste=on) copies ONLY after the
        // double-click window - the panel stays open. Popover copies too.
        if (!_app.Settings.AutoPasteEnabled || item.Content.FileOffer is not null)
        {
            return; // autoPaste=off: click only selects
        }
        CancelPendingPrimaryAction();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime()) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _pendingPrimaryAction = null;
            if (!_app.Settings.AutoPasteEnabled || _batchMode || _selectedItemId != item.Id)
            {
                return;
            }
            _app.Coordinator.CopyOnly(item);
        };
        _pendingPrimaryAction = timer;
        timer.Start();
    }

    private void CancelPendingPrimaryAction()
    {
        _pendingPrimaryAction?.Stop();
        _pendingPrimaryAction = null;
    }

    private void CopyOrReceive(ClipboardItem item)
    {
        if (item.Content.FileOffer is null) _app.Coordinator.CopyOnly(item);
        else ShowDetails(item);
    }

    private void RunPrimaryAction(ClipboardItem item)
    {
        if (_popoverMode || item.Content.FileOffer is not null)
        {
            CopyOrReceive(item);
        }
        else if (_app.Settings.AutoPasteEnabled)
        {
            _app.Coordinator.Paste(item);
        }
        else if (_app.Coordinator.CopyOnly(item))
        {
            CloseRequested?.Invoke();
        }
    }

    private void SelectRow(Guid? id)
    {
        if (_batchMode && id is { } batchId)
        {
            if (!_batchSelection.Add(batchId)) _batchSelection.Remove(batchId);
            SetActiveRow(batchId);
            UpdateFooter();
            return;
        }
        SetActiveRow(id);
    }

    private void SetActiveRow(Guid? id)
    {
        var previous = _selectedItemId;
        _selectedItemId = id;
        if (previous is Guid oldId) UpdateRowVisual(oldId);
        if (id is Guid newId) UpdateRowVisual(newId);
        UpdatePreviewLayout();
        UpdatePrimaryButton();
    }

    private void UpdateRowVisual(Guid itemId)
    {
        if (!_rowBorders.TryGetValue(itemId, out var border))
        {
            return;
        }
        var active = _selectedItemId == itemId;
        var selected = _batchMode ? _batchSelection.Contains(itemId) : active;
        if (border.Tag is RowModel row)
        {
            if (row.CopyHint is { } hint)
                hint.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            if (row.BatchGlyph is { } glyph)
            {
                glyph.Text = selected ? "\uE73E" : "\uE739";
                glyph.Foreground = (Brush)FindResource(selected ? "AccentTextBrush" : "Text.Secondary");
            }
        }
        border.Background = selected ? (Brush)FindResource("Row.Selected.Background") : Brushes.Transparent;
        border.BorderBrush = _batchMode && active ? (Brush)FindResource("AccentBrush")
            : selected ? (Brush)FindResource("Row.Selected.Border") : Brushes.Transparent;
        border.BorderThickness = new Thickness(1);
    }

    private void MoveSelection(int delta)
    {
        if (_flatRows.Count == 0)
        {
            return;
        }
        var currentIndex = _selectedItemId is { } id
            ? _flatRows.FindIndex(r => r.Item.Id == id)
            : -1;
        var nextIndex = Math.Clamp((currentIndex < 0 ? (delta > 0 ? -1 : 1) : currentIndex) + delta, 0, _flatRows.Count - 1);
        if (nextIndex < 0)
        {
            nextIndex = 0;
        }
        CancelPendingPrimaryAction();
        var nextId = _flatRows[nextIndex].Item.Id;
        SetActiveRow(nextId);
        _flatRows[nextIndex].Host.BringIntoView();
    }

    // ---- sections helpers -------------------------------------------------------------

    private void AddEmptyState()
    {
        var searching = !_query.IsEmpty || !_sourceSelection.Equals(ClipboardSourceSelection.AllApps);
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = (Brush)FindResource("SectionCard.Background"),
            Padding = new Thickness(24),
            MinHeight = 220,
            Margin = new Thickness(0, 0, 0, 12),
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = searching ? "\uE71E" : "\uE7B8",
                        FontSize = 28,
                        FontFamily = GlyphFont,
                        Foreground = (Brush)FindResource("Text.Secondary"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = searching ? L10n.T("panel.search_empty_title") : L10n.T("panel.empty_title"),
                        FontSize = 14,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)FindResource("Text.Primary"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 10, 0, 0),
                    },
                    new TextBlock
                    {
                        Text = searching
                            ? (_selectedFilter == ClipboardFilter.All
                                ? L10n.T("panel.search_empty_message")
                                : L10n.Format("panel.search_empty_message_scoped", FilterLabel(_selectedFilter)))
                            : (_selectedFilter == ClipboardFilter.All
                                ? L10n.T("panel.empty_message")
                                : L10n.Format("panel.empty_message_scoped", FilterLabel(_selectedFilter))),
                        FontSize = 11,
                        Foreground = (Brush)FindResource("Text.Secondary"),
                        TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center,
                        MaxWidth = 360,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 6, 0, 0),
                    },
                },
            },
        };
        if (searching || _selectedFilter != ClipboardFilter.All)
        {
            var clearButton = new Button
            {
                Style = (Style)FindResource("CapsuleButton"),
                Content = L10n.T("panel.reset_filters"),
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            clearButton.Click += (_, _) =>
            {
                _selectedFilter = ClipboardFilter.All;
                _sourceSelection = ClipboardSourceSelection.AllApps;
                RebuildChips();
                FilterScroll.ScrollToLeftEnd();
                ToggleSearch(open: false);
            };
            ((StackPanel)card.Child).Children.Add(clearButton);
        }
        SectionHost.Children.Add(card);
    }

    private void ShowStartupNotice()
    {
        var notice = _app.Store.StartupNotice;
        if (string.IsNullOrEmpty(notice))
        {
            StartupNoticeBar.Visibility = Visibility.Collapsed;
            return;
        }
        StartupNoticeText.Text = notice;
        StartupNoticeBar.Visibility = Visibility.Visible;
    }

    private void OnStartupNoticeClose(object sender, RoutedEventArgs e)
    {
        StartupNoticeBar.Visibility = Visibility.Collapsed;
    }

    private DispatcherTimer? _batchBannerTimer;
    private void ShowBatchBanner(string text)
    {
        StartupNoticeText.Text = text;
        StartupNoticeBar.Visibility = Visibility.Visible;
        _batchBannerTimer?.Stop();
        _batchBannerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1700) };
        _batchBannerTimer.Tick += (_, _) =>
        {
            _batchBannerTimer?.Stop();
            StartupNoticeBar.Visibility = Visibility.Collapsed;
        };
        _batchBannerTimer.Start();
    }

    private static string FilterLabel(ClipboardFilter filter) => L10n.T(filter.LocalizationKey());

    // ---- delete day confirm overlay ---------------------------------------------------

    private void ShowDeleteDayConfirm(IReadOnlyList<ClipboardItem> items)
    {
        // Freeze the visible IDs so a filter, tray limit or incoming copy cannot widen the deletion.
        var ids = items.Select(item => item.Id).ToArray();
        var overlay = BuildConfirmDialog(
            title: L10n.T("menu.delete"),
            message: L10n.Format("panel.confirm_delete_count", ids.Length),
            confirmText: L10n.T("menu.delete"),
            onConfirm: () =>
            {
                if (!_app.Store.DeleteItems(ids)) _app.Toast.Show(L10n.T("menu.delete_failed"));
            });
        ShowOverlay(overlay);
    }

    private FrameworkElement BuildConfirmDialog(string title, string message, string confirmText, Action onConfirm)
    {
        var root = new Grid { UseLayoutRounding = true, SnapsToDevicePixels = true };
        KeyboardNavigation.SetTabNavigation(root, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(root, KeyboardNavigationMode.Cycle);
        var cancelButton = NewFooterButton(L10n.T("menu.cancel"), HideOverlay);
        root.Loaded += (_, _) => Keyboard.Focus(cancelButton);
        var scrim = new Border { Background = (Brush)FindResource("Overlay.Scrim") };
        scrim.MouseLeftButtonDown += (_, _) => HideOverlay();

        var dialog = new Border
        {
            MaxWidth = 340,
            Margin = new Thickness(12),
            CornerRadius = new CornerRadius(14),
            Background = (Brush)FindResource("Dialog.Background"),
            BorderBrush = (Brush)FindResource("Card.Border"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 17,
                        FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (Brush)FindResource("Text.Primary"),
                    },
                    new TextBlock
                    {
                        Text = message,
                        FontSize = 14,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 21,
                        Foreground = (Brush)FindResource("Text.Secondary"),
                        Margin = new Thickness(0, 8, 0, 0),
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 16, 0, 0),
                        Children =
                        {
                            cancelButton,
                            NewFooterButton(confirmText, () =>
                            {
                                HideOverlay();
                                onConfirm();
                            }, danger: true),
                        },
                    },
                },
            },
        };
        TextOptions.SetTextFormattingMode(dialog, TextFormattingMode.Display);
        RenderOptions.SetClearTypeHint(dialog, ClearTypeHint.Enabled);
        root.Children.Add(scrim);
        root.Children.Add(dialog);
        return root;
    }

    private void ShowOverlay(FrameworkElement overlay)
    {
        CancelPendingPrimaryAction();
        _focusBeforeOverlay = Keyboard.FocusedElement;
        OverlayHost.Content = overlay;
        OverlayHost.Visibility = Visibility.Visible;
    }

    private void HideOverlay()
    {
        OverlayHost.Content = null;
        OverlayHost.Visibility = Visibility.Collapsed;
        if (_focusBeforeOverlay is UIElement { IsVisible: true, IsEnabled: true } previous)
        {
            Keyboard.Focus(previous);
        }
        else
        {
            Focus();
        }
        _focusBeforeOverlay = null;
    }

    // ---- filter chips -------------------------------------------------------------------

    private void OnChipsScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (_popoverMode || (e.ViewportWidthChange == 0 && e.ExtentWidthChange == 0)) return;
        var available = FilterScroll.ViewportWidth + (FilterOverflow.IsVisible ? FilterOverflow.ActualWidth : 0);
        FilterOverflow.Visibility = FilterScroll.ExtentWidth > available + 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFilterOverflow(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            Placement = PlacementMode.Bottom,
            PlacementTarget = FilterOverflow,
            Style = (Style)FindResource("ListMenu"),
        };
        foreach (var chip in FilterChips.Children.OfType<Border>())
        {
            var filter = (ClipboardFilter)chip.Tag;
            var entry = new MenuItem
            {
                Header = FilterLabel(filter),
                Style = (Style)FindResource("ListMenuEntry"),
                Icon = new TextBlock { Text = filter.IconGlyph(), FontFamily = GlyphFont, FontSize = 15 },
                IsChecked = filter == _selectedFilter,
            };
            entry.Click += (_, _) => SelectFilter(filter);
            menu.Items.Add(entry);
        }
        OpenFilterMenu(menu);
    }

    private void RebuildChips()
    {
        if (FilterChips is null)
        {
            return;
        }
        FilterChips.Children.Clear();
        var order = ClipboardFilterExtensions.FullDisplayOrder(_app.Settings.FilterOrder
            .Select(s => Enum.TryParse<ClipboardFilter>(s, out var f) ? f : ClipboardFilter.All));
        foreach (var filter in order)
        {
            FilterChips.Children.Add(BuildChip(filter));
        }
    }

    private Border BuildChip(ClipboardFilter filter)
    {
        const double chipHeight = 30;
        var isSelected = _selectedFilter == filter;
        var chip = new Border
        {
            Height = chipHeight,
            CornerRadius = new CornerRadius(chipHeight / 2),
            Padding = new Thickness(11, 5, 11, 5),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
            Tag = filter,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = filter.IconGlyph(),
                        FontSize = 10,
                        FontFamily = GlyphFont,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = L10n.T(filter.LocalizationKey()),
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(5, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                },
            },
        };
        if (filter == ClipboardFilter.Favorites)
        {
            chip.Padding = new Thickness(9, 5, 9, 5);
        }
        UpdateChipVisual(chip, filter, isSelected);

        Point? start = null;
        chip.MouseLeftButtonDown += (_, e) =>
        {
            if (chip.CaptureMouse()) start = e.GetPosition(chip);
            e.Handled = true;
        };
        chip.LostMouseCapture += (_, _) => start = null;
        chip.MouseLeftButtonUp += (_, e) =>
        {
            if (start is null) return;
            var inside = new Rect(chip.RenderSize).Contains(e.GetPosition(chip));
            chip.ReleaseMouseCapture();
            if (inside) SelectFilter(filter);
            e.Handled = true;
        };

        var menu = new ContextMenu { Style = (Style)FindResource("ListMenu") };
        if (ClipboardFilterExtensions.ReorderableCases.Contains(filter))
        {
            AddMenuItem(menu, "\uE72B", L10n.T("filter.move_first"), () => MoveChip(filter, true));
            AddMenuItem(menu, "\uE72A", L10n.T("filter.move_last"), () => MoveChip(filter, false));
        }
        AddMenuItem(menu, "\uE777", L10n.T("filter.reset_order"), () => _app.Settings.FilterOrder = []);
        chip.ContextMenu = menu;

        chip.AllowDrop = true;
        chip.MouseMove += (_, e) =>
        {
            if (start is not Point origin || e.LeftButton != MouseButtonState.Pressed
                || !ClipboardFilterExtensions.ReorderableCases.Contains(filter)) return;
            var delta = e.GetPosition(chip) - origin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            chip.ReleaseMouseCapture();
            // Keep off-screen categories reachable while dragging along the strip.
            var scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            scrollTimer.Tick += (_, _) =>
            {
                var point = Mouse.GetPosition(FilterScroll);
                if (!new Rect(FilterScroll.RenderSize).Contains(point)) return;
                if (point.X < 24) FilterScroll.LineLeft();
                else if (point.X > FilterScroll.ActualWidth - 24) FilterScroll.LineRight();
            };
            scrollTimer.Start();
            try
            {
                DragDrop.DoDragDrop(chip, new DataObject(typeof(ClipboardFilter), filter), DragDropEffects.Move);
            }
            finally
            {
                scrollTimer.Stop();
            }
        };
        chip.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(typeof(ClipboardFilter)))
            {
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        };
        chip.Drop += (_, e) =>
        {
            if (e.Data.GetData(typeof(ClipboardFilter)) is ClipboardFilter dragged
                && dragged != filter
                && ClipboardFilterExtensions.ReorderableCases.Contains(dragged))
            {
                var targetList = CurrentFilterOrder();
                // Use the target's original slot so adjacent chips can swap in either direction.
                var insertIndex = filter == ClipboardFilter.All ? 0 : targetList.IndexOf(filter);
                MoveChipToIndex(targetList, dragged, insertIndex);
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        };
        return chip;
    }

    private void UpdateChipVisual(Border chip, ClipboardFilter filter, bool isSelected)
    {
        chip.Background = isSelected
            ? (Brush)FindResource("Chip.Selected.Background")
            : (Brush)FindResource("Chip.Unselected.Background");
        chip.BorderBrush = isSelected
            ? (Brush)FindResource("AccentBorderBrush")
            : (Brush)FindResource("Chip.Unselected.Border");
        chip.BorderThickness = new Thickness(1);
        if (chip.Child is StackPanel stack)
        {
            foreach (var child in stack.Children.OfType<TextBlock>())
            {
                child.Foreground = isSelected
                    ? (Brush)FindResource("Chip.Selected.Foreground")
                    : (Brush)FindResource("Text.Primary");
            }
        }
    }

    private List<ClipboardFilter> CurrentFilterOrder() =>
        FilterChips.Children.OfType<Border>().Select(chip => (ClipboardFilter)chip.Tag)
            .Where(ClipboardFilterExtensions.ReorderableCases.Contains).ToList();

    private void MoveChip(ClipboardFilter filter, bool toFront)
    {
        var current = CurrentFilterOrder();
        MoveChipToIndex(current, filter, toFront ? 0 : current.Count - 1);
    }

    private void MoveChipToIndex(List<ClipboardFilter> current, ClipboardFilter filter, int index)
    {
        if (index < 0 || index >= current.Count || !current.Remove(filter)) return;
        current.Insert(index, filter);
        _app.Settings.FilterOrder = current.Select(f => f.ToString()).ToList();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => CenterFilter(filter));
    }

    private void SelectFilter(ClipboardFilter filter)
    {
        _selectedFilter = filter;
        ValidateSourceSelection();
        RebuildChips();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => CenterFilter(_selectedFilter));
        ResetResults();
    }

    private void CenterFilter(ClipboardFilter filter)
    {
        if (FilterScroll.ScrollableWidth <= 0)
        {
            return;
        }

        var chip = FilterChips.Children.OfType<Border>()
            .FirstOrDefault(child => Equals(child.Tag, filter));
        if (chip is not null)
        {
            var center = chip.TranslatePoint(new Point(chip.ActualWidth / 2, 0), FilterChips).X;
            var offset = Math.Clamp(center - FilterScroll.ViewportWidth / 2, 0, FilterScroll.ScrollableWidth);
            FilterScroll.ScrollToHorizontalOffset(offset);
        }
    }

    private ClipboardSourceAppOption? SelectedSourceApp() =>
        _sourceSelection.Kind == ClipboardSourceSelection.SelectionKind.App
        && _app.Store.SourceAppOptionsByFilter.TryGetValue(_selectedFilter, out var options)
            ? options.FirstOrDefault(option => option.ProcessId == _sourceSelection.ProcessId)
            : null;

    private void UpdateSourceMenuLabel()
    {
        var app = SelectedSourceApp();
        var label = _sourceSelection.Kind switch
        {
            ClipboardSourceSelection.SelectionKind.Device => L10n.T("filter.source_device"),
            ClipboardSourceSelection.SelectionKind.Desktop => L10n.T("clipboard.source.desktop"),
            ClipboardSourceSelection.SelectionKind.App => app?.Name ?? L10n.T("filter.source_label"),
            _ => L10n.T("filter.source_all"),
        };
        SourceMenuButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(SourceMenuButton, label);
        var glyph = _sourceSelection.Kind switch
        {
            ClipboardSourceSelection.SelectionKind.Device => SourceIcon.DeviceGlyph,
            ClipboardSourceSelection.SelectionKind.Desktop => SourceIcon.DesktopGlyph,
            ClipboardSourceSelection.SelectionKind.App => "\uE7F4",
            _ => SourceIcon.AllAppsGlyph,
        };
        if (app != _displayedSourceApp || glyph != _displayedSourceGlyph)
        {
            _displayedSourceApp = app;
            _displayedSourceGlyph = glyph;
            SourceMenuButton.Content = SourceIcon.Create(app, 16, glyph);
        }
    }

    // ---- source menu ---------------------------------------------------------------------

    private void OnSourceMenuClick(object sender, RoutedEventArgs e)
    {
        if (_filterMenu is { IsOpen: true })
        {
            CloseFilterMenu();
            return;
        }

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ListMenu"),
            PlacementTarget = SourceMenuButton,
            Placement = PlacementMode.Bottom,
            MaxHeight = 420,
        };
        var separatorStyle = (Style)FindResource("ListMenuSeparator");

        var allApps = NewSourceMenuItem(L10n.T("filter.source_all"), SourceIcon.AllAppsGlyph,
            ClipboardSourceSelection.AllApps);
        var devices = NewSourceMenuItem(L10n.T("filter.source_device"), SourceIcon.DeviceGlyph,
            ClipboardSourceSelection.Device);
        devices.IsEnabled = _app.Store.Items.Any(i => i.IsDeviceContent);
        menu.Items.Add(allApps);
        menu.Items.Add(new Separator { Style = separatorStyle });
        menu.Items.Add(devices);
        if (_app.Store.Items.Any(i => i.Source == ClipboardSource.DesktopDevice))
        {
            menu.Items.Add(NewSourceMenuItem(L10n.T("clipboard.source.desktop"), SourceIcon.DesktopGlyph,
                ClipboardSourceSelection.Desktop));
        }

        if (_app.Store.SourceAppOptionsByFilter.TryGetValue(_selectedFilter, out var options) && options.Count > 0)
        {
            menu.Items.Add(new Separator { Style = separatorStyle });
            foreach (var option in options)
            {
                menu.Items.Add(NewSourceMenuItem(option.DisplayName, "\uE7F4",
                    ClipboardSourceSelection.ForApp(option.ProcessId), option));
            }
        }
        OpenFilterMenu(menu);
    }

    private void OpenFilterMenu(ContextMenu menu)
    {
        CloseFilterMenu();
        _filterMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (_filterMenu == menu)
            {
                CloseFilterMenu();
            }
        };
        InputManager.Current.PreProcessInput += OnFilterMenuInput;
        menu.IsOpen = true;
    }

    private void OnFilterMenuInput(object sender, PreProcessInputEventArgs e)
    {
        if (_filterMenu is { IsOpen: true, PlacementTarget: Button trigger }
            && e.StagingItem.Input is MouseButtonEventArgs { ChangedButton: MouseButton.Left } mouse
            && mouse.RoutedEvent == Mouse.PreviewMouseDownEvent
            && new Rect(trigger.RenderSize).Contains(mouse.GetPosition(trigger)))
        {
            // Consume the press before the context menu dismisses and forwards it to the button.
            e.Cancel();
            CloseFilterMenu();
        }
    }

    private void CloseFilterMenu()
    {
        if (_filterMenu is not { } menu)
        {
            return;
        }
        _filterMenu = null;
        InputManager.Current.PreProcessInput -= OnFilterMenuInput;
        menu.IsOpen = false;
    }

    private MenuItem NewSourceMenuItem(string header, string glyph, ClipboardSourceSelection selection,
        ClipboardSourceAppOption? app = null)
    {
        var item = new MenuItem
        {
            Style = (Style)FindResource("ListMenuEntry"),
            Header = header,
            Icon = SourceIcon.Create(app, 18, glyph),
            IsChecked = _sourceSelection.Equals(selection),
        };
        item.Click += (_, _) =>
        {
            _sourceSelection = selection;
            UpdateSourceMenuLabel();
            ResetResults();
        };
        return item;
    }

    // ---- search ------------------------------------------------------------------------------

    private void OnSearchSurfaceClick(object sender, MouseButtonEventArgs e) => SearchBox.Focus();

    private void OnSettings(object sender, RoutedEventArgs e) => _app.Coordinator.ShowSettings();
    private void OnTransfers(object sender, RoutedEventArgs e) => _app.Coordinator.ShowTransfers();

    private void OnStatistics(object sender, RoutedEventArgs e) => _app.Coordinator.ShowStatistics();

    private void ShowDetails(ClipboardItem item)
    {
        CancelPendingPrimaryAction();
        if (_popoverMode) CloseRequested?.Invoke();
        _app.Coordinator.OpenPreview(item);
    }

    internal void ToggleSearch() => ToggleSearch(SearchBar.Visibility != Visibility.Visible);

    private void ToggleSearch(bool open)
    {
        CancelPendingPrimaryAction();
        SearchBar.Visibility = open || !_popoverMode ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }
        _searchDebounce?.Stop();
        _suppressSearchCallback = true;
        SearchBox.Clear();
        _suppressSearchCallback = false;
        _query = new SearchQuery(string.Empty);
        UpdateSearchVisibility();
        if (_popoverMode) Focus();
        else SearchBox.Focus();
        ResetResults();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchCallback) return;
        CancelPendingPrimaryAction();
        UpdateSearchVisibility();
        if (_searchDebounce is null)
        {
            _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _searchDebounce.Tick += (_, _) => ApplyPendingSearch();
        }
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void ApplyPendingSearch()
    {
        if (_searchDebounce?.IsEnabled != true) return;
        _searchDebounce.Stop();
        _query = new SearchQuery(SearchBox.Text);
        ResetResults();
    }

    private void ResetResults()
    {
        CancelPendingPrimaryAction();
        _selectedItemId = null;
        ContentScroll.ScrollToTop();
        Rebuild();
    }

    private void OnSearchFilters(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("ListMenu"), PlacementTarget = SearchFilters,
            Placement = PlacementMode.Bottom, MaxHeight = 400,
        };
        var tokens = SearchQuery.Tokens(SearchBox.Text).ToList();
        void Option(string token, string key)
        {
            var index = tokens.FindIndex(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));
            AddMenuItem(menu, index < 0 ? "\uE710" : "\uE73E", L10n.T(key), () =>
            {
                if (index < 0) tokens.Add(token);
                else tokens.RemoveAt(index);
                SearchBox.Text = string.Join(" ", tokens);
                ApplyPendingSearch();
                SearchBox.Focus();
                SearchBox.CaretIndex = SearchBox.Text.Length;
            });
        }
        Option("fav", "filter.favorites");
        Option("today", "section.today");
        Option("yesterday", "section.yesterday");
        Option("date:7d", "history.week");
        menu.Items.Add(new Separator { Style = (Style)FindResource("ListMenuSeparator") });
        Option("source:local", "history.local");
        Option("source:phone", "filter.source_device");
        Option("source:desktop", "clipboard.source.desktop");
        menu.Items.Add(new Separator { Style = (Style)FindResource("ListMenuSeparator") });
        foreach (var type in new[] { "text", "image", "file", "folder", "code", "url", "email" })
            Option("type:" + type, "filter." + type);
        OpenFilterMenu(menu);
    }

    private void OnSearchClearClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        ApplyPendingSearch();
        SearchBox.Focus();
    }

    private void OnFilterScroll(object sender, MouseWheelEventArgs e)
    {
        var scrollViewer = (ScrollViewer)sender;
        scrollViewer.ScrollToHorizontalOffset(scrollViewer.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void UpdateSearchVisibility()
    {
        var empty = SearchBox.Text.Length == 0;
        SearchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        SearchPlaceholder.Visibility = SearchShortcut.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- batch mode ---------------------------------------------------------------------------

    private void OnBatchToggleClick(object sender, RoutedEventArgs e) => ToggleBatchMode();

    private void ToggleBatchMode()
    {
        CancelPendingPrimaryAction();
        _batchMode = !_batchMode;
        Focus();
        _batchSelection.Clear();
        if (_batchMode && _selectedItemId is { } id)
        {
            _batchSelection.Add(id);
        }
        Rebuild();
    }

    private void UpdateFooter()
    {
        HeaderHint.Visibility = _popoverMode || _batchMode ? Visibility.Collapsed : Visibility.Visible;
        SetIconLabel(BatchToggle, _batchMode ? "panel.batch_done" : "panel.batch_select");
        _primaryButton = null;
        _copyButton = null;
        FooterNormal.Children.Clear();
        TrayFooter.Children.Clear();
        FooterBatch.Children.Clear();
        FooterNormal.Visibility = !_batchMode && !_popoverMode ? Visibility.Visible : Visibility.Collapsed;
        TrayFooter.Visibility = !_batchMode && _popoverMode ? Visibility.Visible : Visibility.Collapsed;
        FooterBatch.Visibility = _batchMode ? Visibility.Visible : Visibility.Collapsed;

        if (_batchMode)
        {
            FooterBatch.Children.Add(new TextBlock
            {
                Text = $"{_batchSelection.Count} / {_flatRows.Count}",
                Foreground = (Brush)FindResource("Text.Secondary"),
                Margin = new Thickness(0, 0, 12, 4),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var allSelected = _flatRows.Count > 0
                              && _flatRows.All(r => _batchSelection.Contains(r.Item.Id));
            var selectAllButton = NewFooterButton(
                allSelected ? L10n.T("panel.batch_clear_selection") : L10n.T("panel.batch_select_all"),
                () =>
                {
                    if (allSelected)
                    {
                        _batchSelection.Clear();
                    }
                    else
                    {
                        foreach (var row in _flatRows)
                        {
                            _batchSelection.Add(row.Item.Id);
                        }
                    }
                    Rebuild();
                });
            selectAllButton.IsEnabled = _flatRows.Count > 0;
            FooterBatch.Children.Add(selectAllButton);
            var allFavorited = _batchSelection.Count > 0
                               && _flatRows.Where(r => _batchSelection.Contains(r.Item.Id)).All(r => r.Item.IsFavorite);
            var favoriteButton = NewFooterButton(
                allFavorited ? L10n.T("panel.batch_unfavorite_selected") : L10n.T("panel.batch_favorite_selected"),
                () =>
                {
                    var ids = _batchSelection.ToList();
                    var favorite = !allFavorited;
                    ShowBatchBanner(_app.Store.SetFavorites(ids, favorite)
                        ? L10n.Format(favorite ? "panel.batch_favorite_success" : "panel.batch_unfavorite_success", ids.Count)
                        : L10n.T("menu.favorite_failed"));
                });
            favoriteButton.IsEnabled = _batchSelection.Count > 0;
            FooterBatch.Children.Add(favoriteButton);
            var deleteButton = NewFooterButton(L10n.T("panel.batch_delete_selected"), () =>
            {
                var ids = _batchSelection.ToList();
                ShowOverlay(BuildConfirmDialog(L10n.T("panel.batch_delete_selected"),
                    L10n.Format("panel.confirm_delete_count", ids.Count), L10n.T("menu.delete"), () =>
                    {
                        if (!_app.Store.DeleteItems(ids))
                        {
                            ShowBatchBanner(L10n.T("menu.delete_failed"));
                            return;
                        }
                        ToggleBatchMode();
                    }));
            }, danger: true);
            deleteButton.IsEnabled = _batchSelection.Count > 0;
            FooterBatch.Children.Add(deleteButton);
            FooterBatch.Children.Add(NewFooterButton(L10n.T("panel.batch_done"), () =>
            {
                _batchMode = false;
                _batchSelection.Clear();
                Rebuild();
            }));
        }
        else
        {
            var primaryButton = NewFooterButton(string.Empty, () =>
            {
                CancelPendingPrimaryAction();
                if (SelectedRow is { } row) RunPrimaryAction(row.Item);
            });
            _primaryButton = primaryButton;
            if (_popoverMode)
            {
                TrayFooter.Children.Add(primaryButton);
                TrayFooter.Children.Add(NewFooterButton(L10n.T("menu.open_panel"), () =>
                {
                    CloseRequested?.Invoke();
                    _app.Coordinator.ShowPanel();
                }));
                TrayFooter.Children.Add(NewFooterButton(L10n.T("menu.preferences"), () =>
                {
                    CloseRequested?.Invoke();
                    _app.Coordinator.ShowSettingsAfterMenu();
                }));
                TrayFooter.Children.Add(NewFooterButton(L10n.T("menu.quit"), () => _app.Quit()));
                var trayButtonStyle = (Style)FindResource("TrayFooterButton");
                for (var i = 0; i < TrayFooter.Children.Count; i++)
                {
                    var button = (Button)TrayFooter.Children[i];
                    button.Style = trayButtonStyle;
                    button.ClearValue(MarginProperty);
                    Grid.SetColumn(button, i * 2);
                    button.Content = new TextBlock
                    {
                        Text = (string)button.Content,
                        TextAlignment = TextAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                    };
                }
            }
            else
            {
                var copyButton = NewFooterButton(L10n.T("menu.copy"), () =>
                {
                    CancelPendingPrimaryAction();
                    if (SelectedRow is { } row)
                    {
                        _app.Coordinator.CopyOnly(row.Item);
                    }
                });
                _copyButton = copyButton;
                FooterNormal.Children.Add(copyButton);
                primaryButton.SetResourceReference(BackgroundProperty, "AccentBrush");
                primaryButton.SetResourceReference(ForegroundProperty, "Text.OnAccent");
                primaryButton.SetResourceReference(BorderBrushProperty, "AccentBrush");
                primaryButton.Margin = new Thickness(0, 0, 0, 4);
                FooterNormal.Children.Add(primaryButton);
            }
            UpdatePrimaryButton();
        }
    }

    private Button? _primaryButton;
    private Button? _copyButton;

    private void UpdatePrimaryButton()
    {
        if (_primaryButton is null) return;
        var row = SelectedRow;
        var incoming = row?.Item.Content.FileOffer is not null;
        UpdateShortcutHint();
        var label = L10n.T(incoming ? "transfer.title" : _popoverMode ? "menu.copy_selected"
            : _app.Settings.AutoPasteEnabled ? "panel.paste_selected" : "menu.copy_and_close");
        if (_primaryButton.Content is TextBlock text) text.Text = label;
        else _primaryButton.Content = label;
        AutomationProperties.SetName(_primaryButton, label);
        _primaryButton.IsEnabled = row is not null;
        if (_copyButton is not null)
        {
            _copyButton.Visibility = incoming ? Visibility.Collapsed : Visibility.Visible;
            _copyButton.IsEnabled = row is not null && !incoming;
        }
    }

    private Button NewFooterButton(string text, Action onClick, bool danger = false)
    {
        var button = new Button
        {
            Style = (Style)FindResource("CapsuleButton"),
            Content = text,
            Margin = new Thickness(0, 0, 7, 4),
        };
        if (danger)
        {
            button.Foreground = (Brush)FindResource("Danger");
        }
        button.Click += (_, _) => onClick();
        return button;
    }

    // ---- context menu ------------------------------------------------------------------------------

    private void PopulateRowMenu(ContextMenu menu, ClipboardItem item)
    {
        void AddNoteAction() => AddMenuItem(menu, "\uE70B",
            L10n.T(item.Note.Length == 0 ? "note.add" : "note.edit"),
            () => Dispatcher.BeginInvoke(DispatcherPriority.Background,
                () => NoteEditorWindow.Edit(_app, this, item.Fingerprint)));

        if (item.Content.FileOffer is not null)
        {
            AddMenuItem(menu, "\uE896", L10n.T("transfer.title"), () => ShowDetails(item));
            AddNoteAction();
            AddMenuItem(menu, "\uE74D", L10n.T("menu.delete"), () => { if (!_app.Store.DeleteItem(item)) _app.Toast.Show(L10n.T("menu.delete_failed")); });
            return;
        }
        AddMenuItem(menu, "\uE8C8", L10n.T("menu.copy"), () => _app.Coordinator.CopyOnly(item));
        AddMenuItem(menu, "\uE72D", L10n.T("menu.share"), () =>
        {
            if (Window.GetWindow(this) is { } owner)
            {
                _app.Coordinator.Share(owner, item);
            }
        });
        if (item.IsFileCollection || item.IsImage)
        {
            AddMenuItem(menu, "\uE74E", L10n.T("menu.save_as"), () => RunSaveAs(item));
        }

        if (item.IsFileCollection)
        {
            AddMenuItem(menu, "\uE838", item.OpenActionTitle, () => OpenItem(item));
            if (item.IsSingleFile)
            {
                AddMenuItem(menu, "\uE8AD", L10n.T("menu.reveal_in_explorer"), () =>
                    _app.Coordinator.RevealInExplorer(new[] { item.SingleFilePath! }));
            }
            AddMenuItem(menu, "\uE8C4", L10n.T("menu.copy_path"), () =>
                _app.Coordinator.CopyPaths(item.Content.FilePaths ?? Array.Empty<string>()));
        }

        if (item.IsCode)
        {
            AddMenuItem(menu, "\uE70F", L10n.T("menu.open_in_editor"), () => _app.Coordinator.OpenInEditor(item));
        }

        if (item.IsUrl)
        {
            AddMenuItem(menu, "\uE774", L10n.T("menu.open_in_browser"), () =>
                _app.Coordinator.OpenInBrowser(item.BrowserUrl));
        }

        if (item.IsEmail)
        {
            AddMenuItem(menu, "\uE715", L10n.T("menu.open_email"), () =>
                _app.Coordinator.OpenEmail(item.MailtoUrl));
        }

        if (item.IsFileCollection)
        {
            AddMenuItem(menu, "\uE946", L10n.T("preview.file_system_section_info"), () => ShowDetails(item));
        }
        if (item.IsImage)
        {
            AddMenuItem(menu, "\uE91B", L10n.T("preview.open"), () => ShowDetails(item));
        }

        if (item.SupportsTextPreview)
        {
            AddMenuItem(menu, "\uE8A5", L10n.T("preview.text_open"), () => ShowDetails(item));
        }
        if (AppCoordinator.CanTranslate(item))
        {
            AddMenuItem(menu, "\uE8C1", L10n.T("menu.translate"), () => _app.Coordinator.OpenTranslator(item));
        }

        AddMenuItem(menu,
            item.IsFavorite ? "\uE718" : "\uE735",
            item.IsFavorite ? L10n.T("menu.unfavorite") : L10n.T("menu.favorite"),
            () => _app.Store.SetFavorite(item, !item.IsFavorite));
        AddNoteAction();

        menu.Items.Add(new Separator { Style = (Style)FindResource("ListMenuSeparator") });
        AddMenuItem(menu, "\uE74D", L10n.T("menu.delete"), () =>
        {
            if (!_app.Store.DeleteItem(item))
            {
                _app.Toast.Show(L10n.T("menu.delete_failed"));
            }
        }, danger: true);
    }

    private void OpenItem(ClipboardItem item) =>
        _app.Coordinator.OpenPaths(item.Content.FilePaths ?? Array.Empty<string>());

    private void RunSaveAs(ClipboardItem item)
    {
        var owner = Window.GetWindow(this);
        void Save()
        {
            if (item.IsImage)
            {
                SaveAsService.SaveImage(owner, _app.Store.RestoreFullResolutionItem(item));
            }
            else if (item.Content.FilePaths is { Count: 1 } single)
            {
                SaveAsService.SaveSingleFile(owner, single[0]);
            }
            else if (item.Content.FilePaths is { Count: > 1 } many)
            {
                SaveAsService.SaveMultipleFiles(owner, many);
            }
        }
        if (owner is TrayPopoverWindow popover)
        {
            popover.RunDialog(Save);
        }
        else
        {
            Save();
        }
    }

    private void AddMenuItem(ContextMenu menu, string glyph, string header, Action onClick, bool danger = false)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = (Style)FindResource("ListMenuEntry"),
            Icon = new TextBlock { Text = glyph, FontSize = 14, FontFamily = GlyphFont },
        };
        if (danger)
        {
            item.SetResourceReference(Control.ForegroundProperty, "Danger");
        }
        item.Click += (_, _) => onClick();
        menu.Items.Add(item);
    }

    // ---- icons ---------------------------------------------------------------------------

    private static string IconGlyphFor(ClipboardItem item) =>
        item switch
        {
            _ when item.IsEmail => "\uE715",
            _ when item.IsUrl => "\uE71B",
            _ when item.IsCode => "\uE943",
            _ when item.ContainsFolders => "\uE8B7",
            _ when item.Content.FileOffer is not null => "\uE896",
            _ when item.IsFileCollection => "\uE8A5",
            _ => "\uE8D2",
        };

    private Brush IconBrushFor(ClipboardItem item)
    {
        var dark = _app.Theme.IsDarkMode;
        var color = item switch
        {
            _ when item.IsEmail => dark ? Colors.LightPink : Color.FromRgb(183, 54, 97),
            _ when item.IsUrl => dark ? Colors.LightSkyBlue : Color.FromRgb(0, 112, 165),
            _ when item.IsCode => dark ? Colors.Turquoise : Color.FromRgb(0, 125, 112),
            _ when item.ContainsFolders => dark ? Colors.SandyBrown : Color.FromRgb(166, 98, 0),
            _ when item.IsFileCollection => dark ? Colors.Plum : Color.FromRgb(111, 73, 184),
            _ => dark ? Color.FromRgb(152, 184, 255) : Color.FromRgb(49, 93, 181),
        };
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
