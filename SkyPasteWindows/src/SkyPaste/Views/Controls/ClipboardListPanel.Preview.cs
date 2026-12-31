using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Services;
using SkyPaste.Services;

namespace SkyPaste.Views.Controls;

public partial class ClipboardListPanel
{
    private void OnQuickOpen(object sender, RoutedEventArgs e)
    {
        if (SelectedRow is { } row) ShowDetails(row.Item);
    }

    private void OnQuickAction(object sender, RoutedEventArgs e)
    {
        CancelPendingPrimaryAction();
        if (SelectedRow?.Item is not { } item) return;
        if (item.Content.FileOffer != null)
        {
            var job = _app.Transfers.Register(item);
            if (job.Phase is TransferPhase.Queued or TransferPhase.Running)
                _app.Transfers.Stop(job, true);
            else if (_app.Transfers.CanReceive(job))
                TransferWindow.Receive(Window.GetWindow(this), _app.Transfers, job);
            return;
        }
        if (item.IsUrl) _app.Coordinator.OpenInBrowser(item.BrowserUrl);
        else if (item.IsEmail) _app.Coordinator.OpenEmail(item.MailtoUrl);
        else if (item.IsCode) _app.Coordinator.OpenInEditor(item);
        else if (item.SupportsSaveAs) RunSaveAs(item);
    }

    private void OnQuickImageClick(object sender, MouseButtonEventArgs e) => OnQuickOpen(sender, e);

    private void OnQuickFavorite(object sender, RoutedEventArgs e)
    {
        CancelPendingPrimaryAction();
        if (SelectedRow is { } row) _app.Store.SetFavorite(row.Item, !row.Item.IsFavorite);
    }

    private RowModel? _previewRow;

    private void OnTransferProgress(TransferJob job)
    {
        if (_previewRow?.Item.Id == job.Record.Id) UpdateTransferPreview();
    }

    private void UpdateTransferPreview()
    {
        if (_previewRow?.Item is not { Content.FileOffer: not null } item) return;
        var job = _app.Transfers.Jobs.FirstOrDefault(j => j.Record.Id == item.Id);
        var active = job?.Phase is TransferPhase.Running or TransferPhase.Queued;
        var status = L10n.T(job is null ? "file_sync.pending" : _app.Transfers.StatusKey(job));
        if (job?.Progress is { Total: > 0 } p)
            status += $" · {FilePreviewSnapshot.FormatSize(p.Received)} / {FilePreviewSnapshot.FormatSize(p.Total)}";
        PreviewMeta.Text = status;
        QuickAction.Visibility = job != null && (active || _app.Transfers.CanReceive(job))
            ? Visibility.Visible : Visibility.Collapsed;
        QuickAction.IsEnabled = job?.Stopping != true;
        QuickAction.Content = L10n.T(active ? "transfer.pause" : job?.Phase == TransferPhase.Paused
            ? "transfer.resume" : job?.Phase == TransferPhase.Failed ? "file_sync.retry" : "file_sync.receive");
    }

    private async void UpdatePreviewLayout()
    {
        if (_popoverMode) return;
        var row = !_batchMode && ActualWidth >= 740 ? SelectedRow : null;
        QuickPreview.Width = Math.Clamp(ActualWidth * 0.39, 284, 520);
        QuickPreview.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        if (ReferenceEquals(_previewRow, row)) return;
        _previewRow = row;
        QuickImage.Source = null;
        QuickImage.Visibility = Visibility.Collapsed;
        QuickText.Visibility = Visibility.Visible;
        QuickText.Text = string.Empty;
        if (row is null) return;

        var item = row.Item;
        PreviewHeading.Text = L10n.T(item.IsImage ? "preview.title"
            : item.IsCode ? "preview.code_title"
            : item.IsUrl ? "preview.url_title"
            : item.IsEmail ? "preview.email_title"
            : item.TextValue is not null ? "preview.text_title" : "preview.file_system_title");
        PreviewMeta.Text = $"{row.Subtitle}  ·  {item.CreatedAt.ToLocalTime().ToString("g", L10n.Culture)}";
        PreviewOrigin.Content = SourceIcon.CreatePreviewLabel(item);
        QuickNote.Content = NoteButton.Create(_app, item);
        QuickOpen.Visibility = item.Content.FileOffer is null ? Visibility.Visible : Visibility.Collapsed;
        QuickOpen.Content = L10n.T("preview.file_system_section_info");
        QuickAction.Visibility = item.IsUrl || item.IsEmail || item.IsCode || item.SupportsSaveAs ? Visibility.Visible : Visibility.Collapsed;
        QuickAction.Content = L10n.T(item.IsUrl ? "menu.open_in_browser" : item.IsEmail ? "menu.open_email"
            : item.IsCode ? "menu.open_in_editor" : "menu.save_as");
        QuickFavorite.Visibility = item.Content.FileOffer is null ? Visibility.Visible : Visibility.Collapsed;
        SetIconLabel(QuickFavorite, item.IsFavorite ? "menu.unfavorite" : "menu.favorite");
        FavoriteGlyph.Text = item.IsFavorite ? "\uE735" : "\uE734";
        FavoriteGlyph.Foreground = (Brush)FindResource(item.IsFavorite ? "Favorite" : "Text.Secondary");
        UiTypography.ApplyContent(QuickText, item.IsCode);
        if (item.Content.FileOffer is { } offer)
        {
            PreviewHeading.Text = row.Title;
            QuickText.Text = string.Join("\n\n", offer.Entries.Select(e => e.Directory
                ? e.Path + "/" : $"{e.Path}   ·   {FilePreviewSnapshot.FormatSize(e.Size)}"));
            UpdateTransferPreview();
        }
        else QuickText.Text = item.PreviewText ?? row.Title;
        QuickText.ScrollToHome();
        if (!row.ShowThumbnail) return;

        // Skip disk reads for intermediate selections when the user holds an arrow key.
        await Task.Delay(80);
        if (!ReferenceEquals(_previewRow, row)) return;
        var bitmap = await Task.Run(() => LoadPreviewImage(row));
        if (bitmap is null) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_previewRow, row)) return;
            QuickImage.Source = bitmap;
            QuickImage.Visibility = Visibility.Visible;
            QuickText.Visibility = Visibility.Collapsed;
        });
    }

    private BitmapSource? LoadPreviewImage(RowModel row)
    {
        var item = row.Item;
        if (item.IsImage)
        {
            var bytes = _app.Store.RestoreFullResolutionItem(item).Content.ImageData;
            var preview = bytes is null ? null : ImageOptimizerService.CreateThumbnail(bytes, 960);
            return preview is null ? null : ClipboardWriter.DecodeBitmap(preview);
        }
        if (item.SingleFilePath is not { } path) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand).Frames[0];
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (width >= height) image.DecodePixelWidth = Math.Min(width, 960);
            else image.DecodePixelHeight = Math.Min(height, 960);
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or FormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
