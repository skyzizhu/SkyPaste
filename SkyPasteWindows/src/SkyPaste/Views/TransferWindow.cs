using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Services;
using SkyPaste.Services;
using SkyPaste.Views.Controls;

namespace SkyPaste;

internal sealed class TransferWindow : Window
{
    private readonly App _app;
    private readonly TransferCenter _center;
    private readonly StackPanel _cards = new();
    private readonly WrapPanel _filters = new();
    private readonly StackPanel _location = new();
    private readonly Dictionary<Guid, (Border card, Action refresh)> _visible = new();
    private readonly HashSet<Guid> _expanded = [];
    private int _selected;
    private Guid? _focus;
    private static readonly string[] Filters = ["transfer.all", "file_sync.pending", "transfer.active", "transfer.done"];

    internal TransferWindow(App app)
    {
        _app = app;
        _center = app.Transfers;
        Width = 760;
        Height = 560;
        MinWidth = 610;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Window.Background");
        SetResourceReference(ForegroundProperty, "Text.Primary");
        WindowWorkArea.Track(this);
        WindowCloseShortcut.Enable(this);
        Loaded += (_, _) => WindowEffectsService.EnableRoundedCorners(this);
        var layout = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(_filters, Dock.Top);
        DockPanel.SetDock(_location, Dock.Bottom);
        layout.Children.Add(_filters);
        layout.Children.Add(_location);
        layout.Children.Add(new ScrollViewer { Content = _cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 14, 0, 14) });
        Content = layout;
        _center.Changed += Refresh;
        _center.Advanced += UpdateProgress;
        L10n.LanguageChanged += Refresh;
        Closed += (_, _) =>
        {
            _center.Changed -= Refresh;
            _center.Advanced -= UpdateProgress;
            L10n.LanguageChanged -= Refresh;
        };
    }

    public void ShowJob(Guid? id)
    {
        _focus = id;
        _selected = 0;
        Refresh();
        if (id is Guid key && _visible.TryGetValue(key, out var entry))
            Dispatcher.InvokeAsync(() => entry.card.BringIntoView());
    }

    private void UpdateProgress(TransferJob job)
    {
        if (_visible.TryGetValue(job.Record.Id, out var entry)) entry.refresh();
    }

    private static Button ActionButton(string key, Action action, bool primary = false)
    {
        var button = new Button { Content = L10n.T(key), Margin = new Thickness(0, 0, 7, 0) };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButton" : "CapsuleButton");
        button.Click += (_, _) => action();
        return button;
    }

    private static TextBlock Label(string text, bool heading = false)
    {
        var label = new TextBlock { Text = text, FontSize = heading ? 15 : 12,
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 3) };
        label.SetResourceReference(ForegroundProperty, heading ? "Text.Primary" : "Text.Secondary");
        return label;
    }

    private static int Group(TransferJob job) => job.Phase switch
    {
        TransferPhase.Pending or TransferPhase.Failed or TransferPhase.Paused => 1,
        TransferPhase.Complete => 3,
        _ => 2
    };

    private void Refresh()
    {
        Title = L10n.T("transfer.title");
        _filters.Children.Clear();
        foreach (var i in Enumerable.Range(0, Filters.Length))
        {
            var filter = ActionButton(Filters[i], () => { _selected = i; Refresh(); }, i == _selected);
            var count = _center.Jobs.Count(j => i == 0 || Group(j) == i);
            filter.Content = $"{L10n.T(Filters[i])}  {count.ToString("N0", L10n.Culture)}";
            _filters.Children.Add(filter);
        }
        var clearable = _center.ClearableJobs();
        if (clearable.Length > 0)
        {
            _filters.Children.Add(ActionButton("transfer.clear", () =>
            {
                if (MessageBox.Show(this, L10n.Format("transfer.clearPrompt", clearable.Length), Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    _center.ClearRecords(clearable);
            }));
        }
        _location.Children.Clear();
        var bottom = new DockPanel();
        var choose = ActionButton("transfer.choose", () => ChooseFolder(this, _center));
        DockPanel.SetDock(choose, Dock.Right);
        bottom.Children.Add(choose);
        if (_center.Preferences.Folder is not null)
        {
            var reset = ActionButton("transfer.reset", () => _center.Configure(_center.Preferences with { Folder = null }));
            DockPanel.SetDock(reset, Dock.Right);
            bottom.Children.Add(reset);
        }
        var destination = Label(_center.Preferences.Folder ?? L10n.T("transfer.default"));
        destination.ToolTip = destination.Text;
        destination.TextWrapping = TextWrapping.NoWrap;
        destination.TextTrimming = TextTrimming.CharacterEllipsis;
        bottom.Children.Add(destination);
        _location.Children.Add(bottom);
        _cards.Children.Clear();
        _visible.Clear();
        foreach (var job in _center.Jobs)
        {
            if (_selected == 0 || _selected == Group(job)) BuildCard(job);
        }
        if (_visible.Count != 0) return;
        _cards.Children.Add(Label(L10n.T("transfer.empty"), true));
        _cards.Children.Add(Label(L10n.T("file_sync.hint")));
    }

    public static void ChooseFolder(Window owner, TransferCenter center)
    {
        var dialog = new OpenFolderDialog { Title = L10n.T("transfer.choose") };
        if (dialog.ShowDialog(owner) == true) center.Configure(center.Preferences with { Folder = dialog.FolderName });
    }

    internal static void Receive(Window owner, TransferCenter center, TransferJob job)
    {
        if (center.Preferences.Ask && job.Phase != TransferPhase.Paused)
        {
            var dialog = new OpenFolderDialog { Title = L10n.T("transfer.choose") };
            if (dialog.ShowDialog(owner) == true && center.CanReceive(job)) center.Enqueue(job, dialog.FolderName);
        }
        else center.Enqueue(job);
    }

    private void BuildCard(TransferJob job)
    {
        var record = job.Record;
        var entries = record.Offer.Entries;
        var body = new StackPanel();
        var card = new Border { Padding = new Thickness(14), Margin = new Thickness(0, 0, 6, 10),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = body };
        card.SetResourceReference(Border.BackgroundProperty, "Card.Background");
        card.SetResourceReference(Border.BorderBrushProperty, _focus == record.Id ? "AccentBrush" : "Divider");
        var head = new DockPanel();
        var glyph = new TextBlock { Text = entries.Any(e => e.Directory) ? "\uE8B7" : "\uE8A5", FontSize = 23,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(FontFamilyProperty, "GlyphFont");
        glyph.SetResourceReference(ForegroundProperty, "AccentTextBrush");
        var badge = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(10),
            Child = glyph, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        badge.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        head.Children.Add(badge);
        if (job.Phase != TransferPhase.Running)
        {
            var dismiss = new Button { ToolTip = L10n.T(job.Phase == TransferPhase.Complete
                ? "transfer.removeHint" : "transfer.dismiss"),
                Content = new TextBlock { Text = "\uE711", FontFamily = (FontFamily)FindResource("GlyphFont"), FontSize = 12 } };
            dismiss.SetResourceReference(StyleProperty, "IconIconButton");
            System.Windows.Automation.AutomationProperties.SetName(dismiss, L10n.T("transfer.dismiss"));
            dismiss.Click += (_, _) => _center.Remove(job);
            DockPanel.SetDock(dismiss, Dock.Right);
            head.Children.Add(dismiss);
        }
        var header = new StackPanel();
        var title = Label(entries.Length == 1 ? entries[0].Path : L10n.Format("clipboard.file_count", entries.Length), true);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.ToolTip = title.Text;
        header.Children.Add(title);
        long? size = record.Size ?? (entries.Any(e => e.Directory) ? null : entries.Sum(e => e.Size));
        var device = string.Join(" · ", new[] { record.PlatformLabel, record.Device,
            record.Date.ToLocalTime().ToString("g", L10n.Culture),
            L10n.Format("preview.file_system_item_count", entries.Length),
            size.HasValue ? FilePreviewSnapshot.FormatSize(size.Value) : null,
            job.Phase == TransferPhase.Complete || !_center.Enabled ? null : L10n.T(_center.Online(job) ? "transfer.online" : "settings.desktop_sync_offline")
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        header.Children.Add(Label(device));
        head.Children.Add(header);
        body.Children.Add(head);
        var note = NoteButton.Create(_app, record.AsItem());
        note.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(note);
        if (entries.Length > 1)
        {
            var expander = new Expander { Header = L10n.T("transfer.contents") + "  " + entries.Length.ToString("N0", L10n.Culture),
                Margin = new Thickness(0, 8, 0, 0), IsExpanded = _expanded.Contains(record.Id) };
            // Large selections should not create a visual per file on each status change.
            void ShowContents()
            {
                if (expander.Content != null) return;
                var list = new ListBox { MaxHeight = 180, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
                list.SetResourceReference(ForegroundProperty, "Text.Primary");
                VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
                list.ItemsSource = entries.Select(entry => entry.Directory ? entry.Path + "/" :
                    entry.Path + "   " + FilePreviewSnapshot.FormatSize(entry.Size)).ToArray();
                expander.Content = list;
            }
            if (expander.IsExpanded) ShowContents();
            expander.Expanded += (_, _) => { _expanded.Add(record.Id); ShowContents(); };
            expander.Collapsed += (_, _) => _expanded.Remove(record.Id);
            body.Children.Add(expander);
        }
        var bar = new ProgressBar { Height = 5, Maximum = 1, Margin = new Thickness(0, 12, 0, 6) };
        var detail = Label("");
        body.Children.Add(bar);
        body.Children.Add(detail);
        if (record.Paths.Length > 0)
        {
            var location = Label(Path.GetDirectoryName(record.Paths[0]) ?? "");
            location.ToolTip = location.Text;
            location.TextWrapping = TextWrapping.NoWrap;
            location.TextTrimming = TextTrimming.CharacterEllipsis;
            body.Children.Add(location);
        }
        var actions = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, IsEnabled = !job.Stopping };
        DockPanel.SetDock(buttons, Dock.Right);
        actions.Children.Add(buttons);
        var status = Label("");
        actions.Children.Add(status);
        body.Children.Add(actions);
        switch (job.Phase)
        {
            case TransferPhase.Running:
            case TransferPhase.Queued:
                buttons.Children.Add(ActionButton("transfer.pause", () => _center.Stop(job, true)));
                buttons.Children.Add(ActionButton("file_sync.cancel", () => _center.Stop(job, false)));
                break;
            case TransferPhase.Complete:
                buttons.Children.Add(ActionButton("menu.copy", () => _app.Coordinator.CopyOnly(record.AsItem())));
                buttons.Children.Add(ActionButton("menu.reveal_in_explorer", () => _app.Coordinator.RevealInExplorer(record.Paths)));
                buttons.Children.Add(ActionButton("transfer.preview", () => _app.Coordinator.OpenPreview(
                    _app.Store.Items.FirstOrDefault(i => i.Id == record.Id && i.Content.FileOffer is null) ?? record.AsItem()), true));
                break;
            default:
                if (job.Phase == TransferPhase.Paused || job.Progress != null)
                    buttons.Children.Add(ActionButton("file_sync.cancel", () => _center.Stop(job, false)));
                if (_center.CanReceive(job))
                    buttons.Children.Add(ActionButton(job.Phase == TransferPhase.Paused ? "transfer.resume"
                        : job.Phase == TransferPhase.Failed ? "file_sync.retry" : "file_sync.receive",
                        () => Receive(this, _center, job), true));
                else if (!_center.Enabled && !job.Expired)
                    buttons.Children.Add(ActionButton("menu.preferences", () =>
                    {
                        _app.Coordinator.ShowSettings();
                        (_app.Coordinator.SettingsWindowView as SettingsWindow)?.SelectSync();
                    }));
                break;
        }

        void Update()
        {
            status.Text = L10n.T(_center.StatusKey(job));
            var p = job.Progress;
            var show = job.Phase != TransferPhase.Complete && (p != null || job.Phase == TransferPhase.Running);
            bar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            detail.Visibility = show && p != null ? Visibility.Visible : Visibility.Collapsed;
            bar.IsIndeterminate = p == null;
            if (!show || p == null) return;
            bar.Value = p.Total == 0 ? 0 : (double)p.Received / p.Total;
            var rate = "";
            if (job.Speed >= 1 && job.Phase == TransferPhase.Running)
            {
                var speed = FilePreviewSnapshot.FormatSize((long)job.Speed);
                var remaining = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, p.Total - p.Received) / job.Speed));
                rate = "  ·  " + L10n.Format("transfer.rate", speed)
                     + "  ·  " + L10n.Format("transfer.remaining", remaining.ToString("g", L10n.Culture));
            }
            var file = p.Count > 0 ? $"{p.Index}/{p.Count}  ·  {p.Path}\n" : "";
            detail.Text = string.Create(L10n.Culture,
                $"{file}{FilePreviewSnapshot.FormatSize(p.Received)} / {FilePreviewSnapshot.FormatSize(p.Total)}  ·  {bar.Value:P0}{rate}");
        }

        _cards.Children.Add(card);
        _visible[record.Id] = (card, Update);
        Update();
    }
}
