using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SkyPaste.Core.Core;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Core.Services;
using SkyPaste.Services;

namespace SkyPaste.Views.Controls;

/// <summary>
/// Shared clipboard list UI for the main panel and the tray popover
/// (mirrors SkyPanelView + SkyMenuBarClipboardView): header, deferred search,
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
    private ContextMenu? _sourceMenu;
    private bool _suppressSearchCallback;
    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    private static System.Windows.Media.FontFamily GlyphFont =>
        (System.Windows.Media.FontFamily)System.Windows.Application.Current.TryFindResource("GlyphFont");

    private List<RowModel> _flatRows = new();
    private readonly Dictionary<Guid, Border> _rowBorders = new();
    private int _rebuildGeneration;
    private const int RowBuildChunkSize = 60;

    public event Action? CloseRequested;

    public ClipboardListPanel(App app, bool popoverMode)
    {
        InitializeComponent();
        _app = app;
        _popoverMode = popoverMode;

        if (popoverMode)
        {
            PanelHeader.Visibility = Visibility.Collapsed;
        }

        _app.Settings.FilterOrderSettingsChanged += RebuildChips;
        _app.Settings.PropertyChanged += OnSettingsChanged;
        L10n.LanguageChanged += RefreshLocalization;
        _app.Theme.ThemeChanged += RefreshTheme;
        Loaded += (_, _) => { RefreshLocalization(); ShowStartupNotice(); };
        Unloaded += (_, _) =>
        {
            CancelPendingPrimaryAction();
            CloseSourceMenu();
        };
    }

    // ---- public API -------------------------------------------------------------

    public void OnStoreChanged() => Dispatcher.BeginInvoke(Rebuild);

    internal bool IsSearchFocused => SearchBox.IsKeyboardFocusWithin;
    internal bool IsConfirmationOpen => OverlayHost.Visibility == Visibility.Visible;

    internal void ReleaseSubscriptions()
    {
        _app.Settings.FilterOrderSettingsChanged -= RebuildChips;
        _app.Settings.PropertyChanged -= OnSettingsChanged;
        L10n.LanguageChanged -= RefreshLocalization;
        _app.Theme.ThemeChanged -= RefreshTheme;
        CancelPendingPrimaryAction();
        CloseSourceMenu();
        _searchDebounce?.Stop();
        _batchBannerTimer?.Stop();
        _rebuildGeneration++;
    }

    public void RefreshLocalization()
    {
        HeaderTitle.Text = "SkyPaste";
        SetIconLabel(SearchToggle, "menu.search");
        SetIconLabel(BatchToggle, "panel.batch_select");
        SetIconLabel(SearchClear, "panel.clear_search");
        UpdateSourceMenuLabel();
        UpdateShortcutHint();
        RebuildChips();
        Rebuild();
    }

    private void UpdateShortcutHint() =>
        HeaderHint.Text = _popoverMode
            ? L10n.T("menu.clipboard_manager")
            : (_app.Settings.AutoPasteEnabled
                ? L10n.T("panel.shortcut_hint")
                : L10n.T("panel.shortcut_hint_copy_only"));

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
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
        if (IsSearchFocused)
        {
            return false;
        }
        switch (key)
        {
            case Key.Escape when !_popoverMode:
                CancelPendingPrimaryAction();
                CloseRequested?.Invoke();
                return true;
            case Key.Enter when !_batchMode:
                CancelPendingPrimaryAction();
                var selected = SelectedRow;
                if (selected is not null)
                {
                    RunPrimaryAction(selected.Item);
                }
                return true;
            case Key.C when !_batchMode && modifiers.HasFlag(ModifierKeys.Control):
                CancelPendingPrimaryAction();
                if (SelectedRow is { } copyRow)
                {
                    _app.Coordinator.CopyOnly(copyRow.Item);
                }
                return true;
            case Key.Up when modifiers == ModifierKeys.None:
                MoveSelection(-1);
                return true;
            case Key.Down when modifiers == ModifierKeys.None:
                MoveSelection(1);
                return true;
        }

        if (!_batchMode && modifiers.HasFlag(ModifierKeys.Control) && key is >= Key.D1 and <= Key.D9)
        {
            var index = key - Key.D1;
            if (index < _flatRows.Count)
            {
                CancelPendingPrimaryAction();
                var row = _flatRows[index];
                SelectRow(row.Item.Id);
                _app.Coordinator.CopyOnly(row.Item);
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
        public required string Title { get; init; }
        public required string Subtitle { get; init; }
        public required string Time { get; init; }
        public required string IconGlyph { get; init; }
        public required Brush IconBrush { get; init; }
        public required string? IconBackground { get; init; }
        public Border? Border { get; set; }
        internal TextBlock? CopyHint { get; set; }
        public bool IsFavorite => Item.IsFavorite;
        public bool ShowThumbnail => Item.IsImage || Item.IsSingleImageFile;
        public byte[]? ThumbBytes;
    }

    private RowModel? SelectedRow =>
        _selectedItemId is { } id ? _flatRows.FirstOrDefault(r => r.Item.Id == id) : null;

    private IReadOnlyList<ClipboardItem> CurrentItems =>
        _app.Store.FilteredItemsByFilter.TryGetValue(_selectedFilter, out var items)
            ? items.Where(item => _sourceSelection.Matches(item) && _query.Matches(item)).ToList()
            : Array.Empty<ClipboardItem>();

    // ---- rebuild --------------------------------------------------------------------

    /// <summary>
    /// Rebuilds the list. Rows are appended in small chunks across dispatcher
    /// yields so a 1000-item history paints the first screen immediately
    /// instead of blocking the UI thread on one giant layout pass.
    /// </summary>
    private async void Rebuild()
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
            if (_popoverMode && _selectedFilter != ClipboardFilter.Favorites)
            {
                items = items.Take(80).ToList();
            }

            SectionHost.Children.Clear();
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

            var rowCounter = new StrongBox<int>();
            foreach (var (title, sectionItems, allowDayDelete) in sections)
            {
                var stack = await BuildSectionAsync(title, sectionItems, allowDayDelete, generation, rowCounter);
                if (Volatile.Read(ref _rebuildGeneration) != generation)
                {
                    return; // superseded by a newer rebuild
                }
                SectionHost.Children.Add(stack);
            }

            if (sections.Count == 0 && Volatile.Read(ref _rebuildGeneration) == generation)
            {
                AddEmptyState();
            }

            _batchSelection.IntersectWith(_flatRows.Select(row => row.Item.Id));
            RestoreSelectionBaseline();

            UpdateFooter();
            UpdateSearchVisibility();
        }
        catch (Exception)
        {
            // Layout races during teardown are ignored.
        }
    }

    private void SelectFirstRowBaseline()
    {
        var items = CurrentItems;
        _selectedItemId = items.Count > 0 ? items[0].Id : null;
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

    /// <summary>Builds one day/favorites card, yielding between row chunks.</summary>
    private async Task<Border> BuildSectionAsync(
        string title, IReadOnlyList<ClipboardItem> items, bool allowDayDelete,
        int generation, StrongBox<int> rowCounter)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = (Brush)FindResource("SectionCard.Background"),
            BorderBrush = (Brush)FindResource("Card.Border"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7),
            Margin = new Thickness(0, 0, 0, _popoverMode ? 8 : 12),
        };
        var stack = new StackPanel();

        var header = new Grid
        {
            Margin = _popoverMode ? new Thickness(9, 1, 8, 2) : new Thickness(9, 4, 8, 6),
            MinHeight = _popoverMode ? 26 : 30,
        };
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11,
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
                ToolTip = L10n.T("menu.delete"),
            };
            deleteDay.Click += (_, _) => ShowDeleteDayConfirm(items);
            header.Children.Add(deleteDay);
        }
        stack.Children.Add(header);

        var index = 0;
        while (index < items.Count)
        {
            var chunkEnd = Math.Min(index + RowBuildChunkSize, items.Count);
            for (; index < chunkEnd; index++)
            {
                var row = BuildRow(items[index], rowCounter.Value++);
                _flatRows.Add(row);
                stack.Children.Add(row.Border!);
            }
            if (index < items.Count)
            {
                await Task.Yield();
                if (Volatile.Read(ref _rebuildGeneration) != generation)
                {
                    return card; // superseded; caller discards
                }
            }
        }

        card.Child = stack;
        return card;
    }

    private RowModel BuildRow(ClipboardItem item, int index)
    {
        var row = new RowModel
        {
            Item = item,
            Title = item.Title,
            Subtitle = item.Subtitle,
            Time = L10n.TimeText(item.CreatedAt),
            IconGlyph = IconGlyphFor(item),
            IconBrush = IconBrushFor(item),
            IconBackground = null,
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = _popoverMode ? new Thickness(9, 6, 9, 6) : new Thickness(9, 8, 9, 8),
            Tag = (row, index),
            Cursor = Cursors.Hand,
            ContextMenu = BuildRowContextMenu(item),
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
                Width = 44,
                Height = 44,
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
            LoadThumbnail(row, thumbBorder, placeholder);
        }
        else
        {
            var iconBorder = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(4),
                Background = (Brush)FindResource("IconBlock.Background"),
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = row.IconGlyph,
                    FontSize = 9,
                    FontFamily = GlyphFont,
                    Foreground = row.IconBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            grid.Children.Add(iconBorder);
        }

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleBlock = new TextBlock
        {
            Text = row.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Text.Primary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 32,
        };
        if (item.IsCode)
        {
            titleBlock.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            titleBlock.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        textStack.Children.Add(titleBlock);

        var metaStack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        metaStack.Children.Add(new TextBlock
        {
            Text = row.Subtitle + "  ·  " + row.Time,
            FontSize = 11,
            Foreground = (Brush)FindResource("Text.Secondary"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (item.IsDeviceContent || item.Source == ClipboardSource.DesktopDevice || item.SourceApp is not null)
        {
            var sourceApp = !item.IsDeviceContent && item.SourceApp is { } app
                ? new ClipboardSourceAppOption(app.ProcessId, app.Name, app.ExecutablePath)
                : null;
            var icon = SourceIcon.Create(sourceApp, 14, item.IsDeviceContent ? SourceIcon.DeviceGlyph : SourceIcon.DesktopGlyph);
            icon.Margin = new Thickness(6, 0, 0, 0);
            icon.SetResourceReference(TextElement.ForegroundProperty, "Text.Secondary");
            AutomationProperties.SetName(icon, item.SourceApp?.DisplayName ?? item.DeviceName ?? item.Source.BadgeText());
            metaStack.Children.Add(icon);
            if (item.DesktopPlatformLabel is { } platform)
            {
                metaStack.Children.Add(new TextBlock
                {
                    Text = platform,
                    Margin = new Thickness(4, 0, 0, 0),
                    FontSize = 11,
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
        if (!_batchMode)
        {
            row.CopyHint = new TextBlock
            {
                Text = L10n.T("menu.command_c_copy"),
                FontSize = 8.5,
                Foreground = (Brush)FindResource("Text.Secondary"),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = _popoverMode ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 6, 0),
                Visibility = Visibility.Collapsed,
            };
            if (_popoverMode)
            {
                row.CopyHint.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(row.CopyHint, 2);
                grid.Children.Add(row.CopyHint);
            }
            else
            {
                tailStack.Children.Add(row.CopyHint);
            }
        }
        if (_batchMode)
        {
            if (item.IsFavorite)
            {
                tailStack.Children.Add(new TextBlock
                {
                    Text = "\uE735",
                    FontSize = 11,
                    Foreground = (Brush)FindResource("Favorite"),
                });
            }
            tailStack.Children.Add(new TextBlock
            {
                Name = "BatchGlyph",
                Text = _batchSelection.Contains(item.Id) ? "\uE73E" : "\uE739",
                FontSize = 13,
                FontFamily = GlyphFont,
                Foreground = _batchSelection.Contains(item.Id)
                    ? (Brush)FindResource("AccentTextBrush")
                    : (Brush)FindResource("Text.Secondary"),
            });
        }
        else if (item.IsFavorite)
        {
            tailStack.Children.Add(new TextBlock
            {
                Text = "\uE735",
                FontSize = 11,
                FontFamily = GlyphFont,
                Foreground = (Brush)FindResource("Favorite"),
            });
        }
        Grid.SetColumn(tailStack, 2);
        grid.Children.Add(tailStack);

        border.Child = grid;

        border.MouseEnter += (_, _) =>
        {
            if (_selectedItemId != item.Id)
            {
                border.Background = (System.Windows.Media.Brush)FindResource("Row.Hover");
            }
        };
        border.MouseLeave += (_, _) => UpdateRowVisual(item.Id);
        Point? dragOrigin = null;
        var suppressRelease = false;
        border.PreviewMouseLeftButtonDown += (_, e) =>
        {
            CancelPendingPrimaryAction();
            suppressRelease = e.ClickCount > 1;
            if (suppressRelease)
            {
                dragOrigin = null;
                if (!_batchMode && e.ClickCount == 2)
                {
                    SelectRow(item.Id);
                    if (_popoverMode)
                    {
                        CloseRequested?.Invoke();
                    }
                    _app.Coordinator.OpenPreview(item);
                }
                return;
            }
            SelectRow(item.Id);
            dragOrigin = DragOutService.CanDrag(item) ? e.GetPosition(border) : null;
        };
        border.PreviewMouseRightButtonDown += (_, _) =>
        {
            CancelPendingPrimaryAction();
            if (!_batchMode)
            {
                SelectRow(item.Id);
            }
        };
        border.PreviewMouseLeftButtonUp += (_, _) =>
        {
            dragOrigin = null;
            if (!suppressRelease && !_batchMode)
            {
                SchedulePendingPrimaryAction(item);
            }
        };
        border.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                dragOrigin = null;
                return;
            }
            if (_batchMode || dragOrigin is not Point origin)
            {
                return;
            }
            var position = e.GetPosition(border);
            if (Math.Abs(position.X - origin.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(position.Y - origin.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            dragOrigin = null;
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
            DragPreviewService.AttachPreview(full, data);
            DragOutService.StartDrag(border, data);
        };

        row.Border = border;
        UpdateRowVisual(item.Id);
        return row;
    }

    private void LoadThumbnail(RowModel row, Border thumbBorder, FrameworkElement placeholder)
    {
        Task.Run(() =>
        {
            try
            {
                if (row.Item.IsImage)
                {
                    return ThumbnailProvider.Shared.GetImageThumbnail(row.Item);
                }
                return row.Item.SingleFilePath is { } path
                    ? ThumbnailProvider.Shared.GetFileThumbnail(path)
                    : null;
            }
            catch (Exception)
            {
                return null;
            }
        }).ContinueWith(task =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_flatRows.All(r => r.Item.Id != row.Item.Id))
                {
                    return;
                }
                if (task.Result is not { Length: > 0 } bytes)
                {
                    return;
                }
                var image = new BitmapImage();
                using var stream = new MemoryStream(bytes);
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                thumbBorder.Child = new Image
                {
                    Source = image,
                    Stretch = Stretch.UniformToFill,
                    MaxWidth = 44,
                    MaxHeight = 44,
                };
            });
        });
        _ = placeholder;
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

    private void RunPrimaryAction(ClipboardItem item)
    {
        if (_popoverMode)
        {
            _app.Coordinator.CopyOnly(item);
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
            if (!_batchSelection.Add(batchId))
            {
                _batchSelection.Remove(batchId);
            }
            if (_rowBorders.TryGetValue(batchId, out var border))
            {
                foreach (var glyph in FindVisualChildren<TextBlock>(border)
                    .Where(t => t.Text == "\uE73E" || t.Text == "\uE739"))
                {
                    glyph.Text = _batchSelection.Contains(batchId) ? "\uE73E" : "\uE739";
                    glyph.Foreground = _batchSelection.Contains(batchId)
                        ? (System.Windows.Media.Brush)FindResource("AccentTextBrush")
                        : (System.Windows.Media.Brush)FindResource("Text.Secondary");
                }
            }
            UpdateFooter();
            return;
        }
        _selectedItemId = id;
        foreach (var (itemId, border) in _rowBorders)
        {
            UpdateRowVisual(itemId);
        }
    }

    private void UpdateRowVisual(Guid itemId)
    {
        if (!_rowBorders.TryGetValue(itemId, out var border))
        {
            return;
        }
        var isSelected = _selectedItemId == itemId;
        if (border.Tag is ValueTuple<RowModel, int> rowTag && rowTag.Item1.CopyHint is { } copyHint)
        {
            copyHint.Visibility = isSelected && !_batchMode ? Visibility.Visible : Visibility.Collapsed;
        }
        var inBatch = _batchSelection.Contains(itemId);
        border.Background = _batchMode && inBatch
            ? (Brush)FindResource("Row.Selected.Background")
            : isSelected
                ? (Brush)FindResource("Row.Selected.Background")
                : Brushes.Transparent;
        border.BorderBrush = isSelected
            ? (Brush)FindResource("Row.Selected.Border")
            : Brushes.Transparent;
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
        _selectedItemId = _flatRows[nextIndex].Item.Id;
        foreach (var itemId in _rowBorders.Keys)
        {
            UpdateRowVisual(itemId);
        }
        var border = _rowBorders[_selectedItemId.Value];
        border.BringIntoView();
    }

    // ---- sections helpers -------------------------------------------------------------

    private void AddEmptyState()
    {
        var searching = !_query.IsEmpty;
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
        if (searching)
        {
            var clearButton = new Button
            {
                Style = (Style)FindResource("CapsuleButton"),
                Content = L10n.T("panel.clear_search"),
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            clearButton.Click += (_, _) => ToggleSearch(open: false);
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
        var day = items.Count > 0 ? items[0].CreatedAt.ToLocalTime().Date : DateTime.Today;
        var overlay = BuildConfirmDialog(
            title: L10n.T("menu.delete_day_title"),
            message: L10n.Format("menu.delete_day_message", L10n.SectionTitle(day)),
            confirmText: L10n.T("menu.delete"),
            onConfirm: () =>
            {
                var deleted = _app.Store.DeleteAllItemsOnDay(day);
                _app.Toast.Show(deleted is { } count
                    ? L10n.Format("panel.batch_delete_success", count)
                    : L10n.T("menu.delete_failed"));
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

    private void RebuildChips()
    {
        if (FilterChips is null)
        {
            return;
        }
        FilterChips.Children.Clear();
        var order = ClipboardFilterExtensions.FullDisplayOrder(_app.Settings.FilterOrder
            .Select(s => Enum.TryParse<ClipboardFilter>(s, out var f) ? f : ClipboardFilter.Text));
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
                        FontSize = 11,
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

        chip.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 1)
            {
                SelectFilter(filter);
            }
        };

        var menu = new ContextMenu();
        var moveFirst = new MenuItem { Header = L10n.T("filter.move_first") };
        moveFirst.Click += (_, _) => MoveChip(filter, toFront: true);
        var moveLast = new MenuItem { Header = L10n.T("filter.move_last") };
        moveLast.Click += (_, _) => MoveChip(filter, toFront: false);
        var reset = new MenuItem { Header = L10n.T("filter.reset_order") };
        reset.Click += (_, _) =>
        {
            _app.Settings.FilterOrder = new List<string>();
            RebuildChips();
        };
        menu.Items.Add(moveFirst);
        menu.Items.Add(moveLast);
        menu.Items.Add(reset);
        chip.ContextMenu = menu;

        chip.AllowDrop = true;
        chip.MouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed
                && ClipboardFilterExtensions.ReorderableCases.Contains(filter))
            {
                DragDrop.DoDragDrop(chip, filter.ToString(), DragDropEffects.Move);
            }
        };
        chip.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DataFormats.StringFormat))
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
            if (e.Data.GetData(DataFormats.StringFormat) is string raw
                && Enum.TryParse<ClipboardFilter>(raw, out var dragged)
                && dragged != filter
                && ClipboardFilterExtensions.ReorderableCases.Contains(dragged))
            {
                var orderList = _app.Settings.FilterOrder.Select(s =>
                    Enum.TryParse<ClipboardFilter>(s, out var f) ? f : ClipboardFilter.Text).ToList();
                var targetList = new List<ClipboardFilter>(ClipboardFilterExtensions.ReorderableCases);
                targetList.Remove(dragged);
                var insertIndex = filter == ClipboardFilter.All || filter == ClipboardFilter.Favorites
                    ? targetList.Count
                    : targetList.IndexOf(filter);
                targetList.Insert(Math.Max(0, insertIndex), dragged);
                _app.Settings.FilterOrder = targetList.Select(f => f.ToString()).ToList();
                RebuildChips();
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

    private void MoveChip(ClipboardFilter filter, bool toFront)
    {
        var current = _app.Settings.FilterOrder
            .Select(s => Enum.TryParse<ClipboardFilter>(s, out var f) ? f : ClipboardFilter.Text)
            .ToList();
        current.Remove(filter);
        if (toFront)
        {
            current.Insert(0, filter);
        }
        else
        {
            current.Add(filter);
        }
        _app.Settings.FilterOrder = current.Select(f => f.ToString()).ToList();
        RebuildChips();
    }

    private void SelectFilter(ClipboardFilter filter)
    {
        _selectedFilter = filter;
        ValidateSourceSelection();
        SelectFirstRowBaseline();
        RebuildChips();
        if (_popoverMode)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, CenterSelectedFilter);
        }
        Rebuild();
        UpdateSourceMenuLabel();
    }

    private void CenterSelectedFilter()
    {
        if (FilterScroll.ScrollableWidth <= 0)
        {
            return;
        }

        var chip = FilterChips.Children.OfType<Border>()
            .FirstOrDefault(child => Equals(child.Tag, _selectedFilter));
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
        if (_sourceMenu is { IsOpen: true })
        {
            CloseSourceMenu();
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
        _sourceMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (_sourceMenu == menu)
            {
                CloseSourceMenu();
            }
        };
        InputManager.Current.PreProcessInput += OnSourceMenuInput;
        menu.IsOpen = true;
    }

    private void OnSourceMenuInput(object sender, PreProcessInputEventArgs e)
    {
        if (_sourceMenu is { IsOpen: true }
            && e.StagingItem.Input is MouseButtonEventArgs { ChangedButton: MouseButton.Left } mouse
            && mouse.RoutedEvent == Mouse.PreviewMouseDownEvent
            && new Rect(SourceMenuButton.RenderSize).Contains(mouse.GetPosition(SourceMenuButton)))
        {
            // Consume the press before the context menu dismisses and forwards it to the button.
            e.Cancel();
            CloseSourceMenu();
        }
    }

    private void CloseSourceMenu()
    {
        if (_sourceMenu is not { } menu)
        {
            return;
        }
        _sourceMenu = null;
        InputManager.Current.PreProcessInput -= OnSourceMenuInput;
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
            SelectFirstRowBaseline();
            Rebuild();
        };
        return item;
    }

    // ---- search ------------------------------------------------------------------------------

    private void OnSearchToggleClick(object sender, RoutedEventArgs e) => ToggleSearch();

    internal void ToggleSearch() => ToggleSearch(SearchBar.Visibility != Visibility.Visible);

    private void ToggleSearch(bool open)
    {
        SearchBar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open)
        {
            SearchBox.Focus();
        }
        else
        {
            _suppressSearchCallback = true;
            SearchBox.Text = string.Empty;
            _suppressSearchCallback = false;
            _searchDebounce?.Stop();
            _query = new SearchQuery(string.Empty);
            Dispatcher.BeginInvoke(Rebuild);
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchCallback)
        {
            return;
        }
        SearchClear.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchDebounce?.Stop();
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce?.Stop();
            _query = new SearchQuery(SearchBox.Text);
            Rebuild();
        };
        _searchDebounce.Start();
    }

    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ToggleSearch(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            SearchBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Down));
            e.Handled = true;
        }
    }

    private void OnSearchClearClick(object sender, RoutedEventArgs e) => ToggleSearch(false);

    private void OnFilterScroll(object sender, MouseWheelEventArgs e)
    {
        var scrollViewer = (ScrollViewer)sender;
        scrollViewer.ScrollToHorizontalOffset(scrollViewer.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void UpdateSearchVisibility()
    {
        SearchClear.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- batch mode ---------------------------------------------------------------------------

    private void OnBatchToggleClick(object sender, RoutedEventArgs e) => ToggleBatchMode();

    private void ToggleBatchMode()
    {
        CancelPendingPrimaryAction();
        _batchMode = !_batchMode;
        _batchSelection.Clear();
        if (_batchMode && _selectedItemId is { } id)
        {
            _batchSelection.Add(id);
        }
        Rebuild();
    }

    private void UpdateFooter()
    {
        FooterNormal.Children.Clear();
        TrayFooter.Children.Clear();
        FooterBatch.Children.Clear();
        FooterNormal.Visibility = !_batchMode && !_popoverMode ? Visibility.Visible : Visibility.Collapsed;
        TrayFooter.Visibility = !_batchMode && _popoverMode ? Visibility.Visible : Visibility.Collapsed;
        FooterBatch.Visibility = _batchMode ? Visibility.Visible : Visibility.Collapsed;

        if (_batchMode)
        {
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
                var count = _batchSelection.Count;
                if (!_app.Store.DeleteItems(_batchSelection.ToList()))
                {
                    ShowBatchBanner(L10n.T("menu.delete_failed"));
                    return;
                }
                _batchSelection.Clear();
                ShowBatchBanner(L10n.Format("panel.batch_delete_success", count));
                if (_flatRows.Count == 0)
                {
                    _batchMode = false;
                }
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
            var primaryLabel = _popoverMode
                ? L10n.T("menu.copy_selected")
                : _app.Settings.AutoPasteEnabled
                    ? L10n.T("panel.paste_selected")
                    : L10n.T("menu.copy_and_close");
            var primaryButton = NewFooterButton(primaryLabel, () =>
            {
                if (SelectedRow is { } row)
                {
                    RunPrimaryAction(row.Item);
                }
            });
            primaryButton.IsEnabled = SelectedRow is not null;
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
                FooterNormal.Children.Add(primaryButton);
                var copyButton = NewFooterButton(L10n.T("menu.copy"), () =>
                {
                    if (SelectedRow is { } row)
                    {
                        _app.Coordinator.CopyOnly(row.Item);
                    }
                });
                copyButton.IsEnabled = SelectedRow is not null;
                FooterNormal.Children.Add(copyButton);
            }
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

    private ContextMenu BuildRowContextMenu(ClipboardItem item)
    {
        var menu = new ContextMenu();
        if (_popoverMode)
        {
            menu.Style = (Style)FindResource("ListMenu");
        }
        if (item.Content.FileOffer is not null)
        {
            AddMenuItem(menu, "\uE896", L10n.T("file_sync.receive"), () => _app.Coordinator.OpenPreview(item));
            AddMenuItem(menu, "\uE74D", L10n.T("menu.delete"), () => _app.Store.DeleteItem(item));
            return menu;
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

        if (item.IsImage)
        {
            AddMenuItem(menu, "\uE91B", L10n.T("preview.open"), () => _app.Coordinator.OpenPreview(item));
        }

        if (item.SupportsTextPreview)
        {
            AddMenuItem(menu, "\uE8A5", L10n.T("preview.text_open"), () => _app.Coordinator.OpenPreview(item));
        }
        if (AppCoordinator.CanTranslate(item))
        {
            AddMenuItem(menu, "\uE8C1", L10n.T("menu.translate"), () => _app.Coordinator.OpenTranslator(item));
        }

        AddMenuItem(menu,
            item.IsFavorite ? "\uE718" : "\uE735",
            item.IsFavorite ? L10n.T("menu.unfavorite") : L10n.T("menu.favorite"),
            () => _app.Store.SetFavorite(item, !item.IsFavorite));

        if (_popoverMode)
        {
            menu.Items.Add(new Separator { Style = (Style)FindResource("ListMenuSeparator") });
        }
        AddMenuItem(menu, "\uE74D", L10n.T("menu.delete"), () =>
        {
            if (!_app.Store.DeleteItem(item))
            {
                _app.Toast.Show(L10n.T("menu.delete_failed"));
            }
        }, danger: true);
        return menu;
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
            Icon = new TextBlock { Text = glyph, FontSize = _popoverMode ? 14 : 11, FontFamily = GlyphFont },
        };
        if (_popoverMode)
        {
            item.Style = (Style)FindResource("ListMenuEntry");
        }
        if (danger)
        {
            item.SetResourceReference(Control.ForegroundProperty, "Danger");
        }
        item.Click += (_, _) => onClick();
        menu.Items.Add(item);
    }

    // ---- icons ---------------------------------------------------------------------------

    private static System.Collections.Generic.IEnumerable<T> FindVisualChildren<T>(System.Windows.DependencyObject root)
        where T : System.Windows.DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }
            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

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

    private static Brush IconBrushFor(ClipboardItem item)
    {
        var color = item switch
        {
            _ when item.IsEmail => Color.FromRgb(0x1A, 0x6B, 0xE8),
            _ when item.IsUrl => Color.FromRgb(0x1F, 0xA3, 0xD1),
            _ when item.IsCode => Color.FromRgb(0x1F, 0x9E, 0x8C),
            _ when item.IsFileCollection && item.ContainsFolders => Color.FromRgb(0xFF, 0x95, 0x00),
            _ when item.IsFileCollection => Color.FromRgb(0x58, 0x56, 0xD6),
            _ => Color.FromRgb(0x8A, 0x8A, 0x8E),
        };
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
