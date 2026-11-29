using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Services;
using SkyPaste.Views.Controls;

namespace SkyPaste;

/// <summary>
/// File/folder preview (mac FileSystemPreviewView): details, directory contents,
/// missing-path banner, and a preview/details switch for image files.
/// </summary>
public partial class FilePreviewWindow : Window
{
    private readonly App _app;
    private ClipboardItem _item;
    private readonly CancellationTokenSource _detailsCancellation = new();
    private CancellationTokenSource? _download;
    private string _transferStatus = "file_sync.pending";
    private ProgressBar? _transferProgress;
    private FilePreviewSnapshot? _snapshot;
    private bool _loadingDetails;
    private bool _loadingImage;
    private bool _closed;

    public FilePreviewWindow(App app, ClipboardItem item)
    {
        InitializeComponent();
        _app = app;
        _item = item;
        Width = 880;
        Height = 660;
        MinWidth = 700;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        SetResourceReference(BackgroundProperty, "Window.Background");

        SelectDefaultPreviewMode();
        ApplyLocalization();
        L10n.LanguageChanged += ApplyLocalization;

        Loaded += (_, _) => WindowEffectsService.EnableRoundedCorners(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };

        Loaded += async (_, _) => await LoadPreviewModeAsync();
        Activated += (_, _) => UpdateFavoriteLabel();
        _app.Theme.ThemeChanged += BuildDetails;
        Closed += (_, _) =>
        {
            _closed = true;
            _detailsCancellation.Cancel();
            _detailsCancellation.Dispose();
            _download?.Cancel();
            _app.Theme.ThemeChanged -= BuildDetails;
            L10n.LanguageChanged -= ApplyLocalization;
        };
    }

    private void ApplyLocalization()
    {
        Title = L10n.T("preview.file_system_title");
        PreviewTitle.Text = Title;
        PreviewSource.Content = SourceIcon.CreatePreviewLabel(_item);
        CopyLabel.Text = L10n.T("menu.copy");
        ShareLabel.Text = L10n.T("menu.share");
        SaveAsLabel.Text = L10n.T("menu.save_as");
        CopyPathLabel.Text = L10n.T("menu.copy_path");
        RevealLabel.Text = L10n.T("menu.reveal_in_explorer");
        OpenLabel.Text = _item.OpenActionTitle;
        UpdateFavoriteLabel();
        LoadingDetails.Text = L10n.T("preview.file_system_loading");
        UpdatePreviewModeLabel();
        if (ImageModeHost.Content is TextBlock unavailable)
        {
            unavailable.Text = L10n.T("preview.unavailable");
        }
        BuildDetails();
    }

    private async Task LoadDetailsAsync()
    {
        if (_loadingDetails || _snapshot is not null) return;
        _loadingDetails = true;
        var paths = _item.FilePaths ?? Array.Empty<string>();
        var token = _detailsCancellation.Token;
        try
        {
            var snapshot = await Task.Run(() => FilePreviewSnapshot.Build(paths, token), token);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested)
                {
                    _snapshot = snapshot;
                    BuildDetails();
                }
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            _loadingDetails = false;
        }
    }

    private void BuildDetails()
    {
        if (_item.Content.FileOffer is { } offer)
        {
            BuildOffer(offer);
            return;
        }
        FileActions.Visibility = Visibility.Visible;
        if (_snapshot is not { } snapshot)
        {
            return;
        }

        InfoHost.Children.Clear();
        var missing = snapshot.Selection.Where(entry => !entry.Exists).Select(entry => entry.Path).ToArray();
        if (missing.Length != 0)
        {
            InfoHost.Children.Add(WrapCard(new TextBlock
            {
                Text = L10n.T("preview.file_system_not_found") + "\n" + string.Join("\n", missing),
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Primary"),
                TextWrapping = TextWrapping.Wrap,
            }, new SolidColorBrush(Color.FromArgb(40, 0xE0, 0xA3, 0x29))));
        }

        var single = snapshot.Selection.Count == 1 ? snapshot.Selection[0] : null;
        var files = snapshot.Selection.Count(entry => !entry.IsFolder);
        var size = snapshot.Selection.Where(entry => entry.Size.HasValue).Select(entry => entry.Size!.Value).ToArray();
        var type = files == 0 ? "folder" : files == snapshot.Selection.Count ? "file" : "mixed";
        var rows = new List<(string Label, string Value)>
        {
            (L10n.T("preview.file_system_label_name"), single?.Name ?? _item.Title),
            (L10n.T("preview.file_system_label_type"), L10n.T($"preview.file_system_type_{type}")),
        };
        if (single is { IsFolder: false } && Path.GetExtension(single.Name) is { Length: > 1 } extension)
        {
            rows.Add((L10n.T("preview.file_system_label_extension"), extension[1..].ToUpperInvariant()));
        }

        rows.Add((L10n.T("preview.file_system_label_size"), size.Length > 0
            ? FilePreviewSnapshot.FormatSize(size.Sum()) : L10n.T("preview.file_system_unavailable")));
        if (single?.Modified is DateTime modified)
        {
            rows.Add((L10n.T("preview.file_system_label_modified"), modified.ToString("g", L10n.Culture)));
        }
        rows.Add((L10n.T("preview.file_system_label_path"), single?.Path ?? L10n.T("preview.file_system_multiple_locations")));
        if (snapshot.Selection.Count > 1)
        {
            rows.Add((L10n.T("preview.file_system_label_items"), L10n.Format("preview.file_system_item_count", snapshot.Selection.Count)));
        }
        else if (single is { Exists: true, IsFolder: true })
        {
            var folders = snapshot.Contents.Count(entry => entry.IsFolder);
            rows.Add((L10n.T("preview.file_system_label_items"), L10n.Format("preview.file_system_item_count", snapshot.Contents.Count)));
            rows.Add((L10n.T("preview.file_system_label_files"), L10n.Format("preview.file_system_file_count", snapshot.Contents.Count - folders)));
            rows.Add((L10n.T("preview.file_system_label_folders"), L10n.Format("preview.file_system_folder_count", folders)));
        }
        InfoHost.Children.Add(BuildInfoCard(rows));
        if (single is { IsFolder: true } || snapshot.Selection.Count > 1)
        {
            InfoHost.Children.Add(BuildContentsCard(snapshot.Contents));
        }
    }

    private void BuildOffer(DesktopFileOffer offer)
    {
        FileActions.Visibility = Visibility.Collapsed;
        InfoHost.Children.Clear();
        var panel = new StackPanel { Margin = new Thickness(12) };
        var status = new TextBlock { Text = L10n.T(_transferStatus), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
        panel.Children.Add(status);
        foreach (var entry in offer.Entries)
        {
            var title = new TextBlock
            {
                Text = entry.Directory ? entry.Path + "/" : entry.Path + "   " + FilePreviewSnapshot.FormatSize(entry.Size),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");
            panel.Children.Add(title);
        }
        var button = new Button { Content = L10n.T(_download is null ? "file_sync.receive" : "file_sync.cancel"),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        button.SetResourceReference(StyleProperty, "CapsuleButton");
        button.Click += async (_, _) =>
        {
            if (_download is { } active) active.Cancel();
            else await ReceiveOfferAsync(offer);
        };
        panel.Children.Add(button);
        if (_download is not null)
        {
            _transferProgress = new ProgressBar { Height = 5, Maximum = 1, Margin = new Thickness(0, 10, 0, 0) };
            panel.Children.Add(_transferProgress);
        }
        else _transferProgress = null;
        InfoHost.Children.Add(WrapCard(panel));
    }

    private async Task ReceiveOfferAsync(DesktopFileOffer offer)
    {
        using var download = new CancellationTokenSource();
        _download = download;
        _transferStatus = "file_sync.receiving";
        BuildDetails();
        try
        {
            var paths = await _app.DesktopSync.ReceiveFilesAsync(_item.Id, offer,
                new Progress<double>(value => { if (_transferProgress is { } bar) bar.Value = value; }), download.Token);
            var item = _app.Store.CompleteDesktopFileOffer(_item.Id, paths);
            if (item is null)
            {
                _app.DesktopSync.DiscardReceivedFiles(paths);
                throw new IOException("missing");
            }
            _item = item;
            if (!_closed)
            {
                SelectDefaultPreviewMode();
                ApplyLocalization();
                await LoadPreviewModeAsync();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException
            or System.Net.Sockets.SocketException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            _transferStatus = download.IsCancellationRequested ? "file_sync.pending" : error.Message switch
            {
                "offline" or "disabled" => "file_sync.offline",
                "missing" => "file_sync.missing",
                "name" or "limit" => "file_sync.unsupported",
                _ => "file_sync.failed",
            };
        }
        finally
        {
            _download = null;
            if (!_closed) BuildDetails();
        }
    }

    private FrameworkElement BuildInfoCard(List<(string Label, string Value)> rows)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = L10n.T("preview.file_system_section_info"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Text.Secondary"),
            Margin = new Thickness(0, 0, 0, 8),
        });
        foreach (var (label, value) in rows)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Secondary"),
            });
            var valueText = new TextBox
            {
                Text = value,
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Primary"),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
            };
            if (label == L10n.T("preview.file_system_label_path"))
            {
                valueText.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            }
            Grid.SetColumn(valueText, 1);
            row.Children.Add(valueText);
            stack.Children.Add(row);
        }
        return WrapCard(stack);
    }

    private FrameworkElement BuildContentsCard(IReadOnlyList<FilePreviewEntry> entries)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = L10n.T("preview.file_system_section_contents"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("Text.Secondary"),
            Margin = new Thickness(0, 0, 0, 8),
        });
        if (entries.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = L10n.T("preview.file_system_empty_directory"),
                FontSize = 12,
                Foreground = (Brush)FindResource("Text.Secondary"),
            });
        }
        else
        {
            var list = new ListBox
            {
                ItemsSource = entries,
                ItemTemplate = (DataTemplate)FindResource("FileEntryTemplate"),
                MaxHeight = 340,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetCanContentScroll(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            stack.Children.Add(list);
        }
        return WrapCard(stack);
    }

    private FrameworkElement WrapCard(FrameworkElement content, Brush? background = null) => new Border
    {
        Background = background ?? (Brush)FindResource("SectionCard.Background"),
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(16, 12, 16, 12),
        Margin = new Thickness(0, 0, 0, 12),
        Child = content,
    };

    // ---- dual image-file view ----------------------------------------------------------

    private bool ShowsImage => ImageModeHost.Visibility == Visibility.Visible;

    private void SelectDefaultPreviewMode()
    {
        var isImage = _item.IsSingleImageFile;
        TogglePreviewMode.Visibility = isImage ? Visibility.Visible : Visibility.Collapsed;
        ShowPreviewMode(isImage);
    }

    private async void OnTogglePreviewMode(object sender, RoutedEventArgs e)
    {
        ShowPreviewMode(!ShowsImage);
        UpdateFavoriteLabel();
        await LoadPreviewModeAsync();
    }

    private void ShowPreviewMode(bool showImage)
    {
        ImageModeHost.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
        InfoScroll.Visibility = showImage ? Visibility.Collapsed : Visibility.Visible;
        UpdatePreviewModeLabel();
    }

    private void UpdatePreviewModeLabel()
    {
        PreviewModeLabel.Text = L10n.T(ShowsImage ? "preview.title" : "preview.file_system_show_info");
        var targetLabel = L10n.T(ShowsImage ? "preview.file_system_show_info" : "preview.file_system_show_image");
        TogglePreviewMode.ToolTip = targetLabel;
        AutomationProperties.SetName(TogglePreviewMode, PreviewModeLabel.Text);
        AutomationProperties.SetHelpText(TogglePreviewMode, targetLabel);
    }

    private Task LoadPreviewModeAsync() => ShowsImage
        ? LoadImagePreviewAsync()
        : _item.Content.FileOffer is null ? LoadDetailsAsync() : Task.CompletedTask;

    private async Task LoadImagePreviewAsync()
    {
        if (_loadingImage || ImageModeHost.Content is ImagePreviewWorkspace || _item.SingleFilePath is not { } path)
        {
            return;
        }
        _loadingImage = true;
        ImageModeHost.Content = new ProgressBar
        {
            IsIndeterminate = true, Width = 160,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var (bytes, bitmap) = await Task.Run(() => ReadImageFile(path));
        await Dispatcher.InvokeAsync(() =>
        {
            _loadingImage = false;
            if (_closed)
            {
                return;
            }
            if (bytes is null || bitmap is null)
            {
                ShowImageUnavailable();
                return;
            }
            var image = new ClipboardItem(
                Guid.NewGuid(), _item.CreatedAt,
                ClipboardContent.FromImage(bytes, Path.GetFileNameWithoutExtension(path), bytes.LongLength, previewOnly: false),
                _item.Fingerprint, _item.Source, _item.SourceApp);
            ImageModeHost.Content = new ImagePreviewWorkspace(_app, image, _item, bitmap);
        });
    }

    private static (byte[]? Bytes, System.Windows.Media.Imaging.BitmapSource? Bitmap) ReadImageFile(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            return (bytes, ClipboardWriter.DecodeBitmap(bytes));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            App.UiLog($"Image-file preview failed: {error.GetType().Name}");
            return (null, null);
        }
    }

    private void ShowImageUnavailable()
    {
        var message = new TextBlock
        {
            Text = L10n.T("preview.unavailable"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        message.SetResourceReference(TextBlock.ForegroundProperty, "Text.Secondary");
        ImageModeHost.Content = message;
    }

    // ---- actions -------------------------------------------------------------------------

    private void OnCopy(object sender, RoutedEventArgs e) => _app.Coordinator.CopyOnly(_item);

    private void OnShare(object sender, RoutedEventArgs e) => _app.Coordinator.Share(this, _item);

    private void OnSaveAs(object sender, RoutedEventArgs e)
    {
        var paths = _item.Content.FilePaths ?? Array.Empty<string>();
        switch (paths.Count)
        {
            case 0:
                return;
            case 1:
                SaveAsService.SaveSingleFile(this, paths[0]);
                break;
            default:
                SaveAsService.SaveMultipleFiles(this, paths);
                break;
        }
    }

    private void OnCopyPath(object sender, RoutedEventArgs e) =>
        _app.Coordinator.CopyPaths(_item.Content.FilePaths ?? Array.Empty<string>());

    private void OnReveal(object sender, RoutedEventArgs e) =>
        _app.Coordinator.RevealInExplorer(_item.Content.FilePaths ?? Array.Empty<string>());

    private void OnOpen(object sender, RoutedEventArgs e) =>
        _app.Coordinator.OpenPaths(_item.Content.FilePaths ?? Array.Empty<string>());

    private void OnFavorite(object sender, RoutedEventArgs e)
    {
        _app.Store.SetFavorite(_item, !_app.Store.IsFavorite(_item));
        UpdateFavoriteLabel();
    }

    private void UpdateFavoriteLabel() =>
        FavoriteLabel.Text = _app.Store.IsFavorite(_item) ? L10n.T("menu.unfavorite") : L10n.T("menu.favorite");
}
