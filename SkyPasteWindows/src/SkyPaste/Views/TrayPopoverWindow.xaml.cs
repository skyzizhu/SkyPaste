using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SkyPaste.Core.Localization;
using SkyPaste.Interop;
using SkyPaste.Views.Controls;

using SkyPaste.Services;

namespace SkyPaste;

/// <summary>
/// Tray clipboard list, anchored to the display that contains the tray click.
/// </summary>
public partial class TrayPopoverWindow : Window
{
    private const double DefaultWidth = 470;
    private const double DefaultHeight = 624;
    private const double MinimumWidth = 360;
    private const double MinimumHeight = 460;
    private readonly App _app;
    private readonly IntPtr _trayMonitor;
    private readonly ClipboardListPanel _panel;
    private readonly DispatcherTimer _dismissTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(120),
    };
    private bool _showingDialog;
    private bool _openingShare;
    private bool _closing;

    internal enum TaskbarEdge { Bottom, Top, Left, Right }

    public TrayPopoverWindow(App app, IntPtr trayMonitor = default)
    {
        InitializeComponent();
        UiTypography.Apply(this);
        _app = app;
        app.Transfers.Changed += RefreshBadge;
        Closed += (_, _) => app.Transfers.Changed -= RefreshBadge;
        _trayMonitor = trayMonitor;
        Title = "SkyPaste";
        Width = DefaultWidth;
        Height = DefaultHeight;
        MinWidth = MinimumWidth;
        MinHeight = MinimumHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;

        _panel = new ClipboardListPanel(app, popoverMode: true);
        PanelHost.Content = _panel;
        _panel.CloseRequested += () => Close();
        UpdateCaptionLabels();
        L10n.LanguageChanged += UpdateCaptionLabels;
        _app.Theme.ThemeChanged += UpdateCaptionTheme;

        Deactivated += (_, _) =>
        {
            if (_openingShare)
            {
                _openingShare = false;
                return;
            }
            if (!_showingDialog && !_closing)
            {
                // The shell can deactivate this window on mouse-down before
                // NotifyIcon delivers the click on mouse-up.
                _dismissTimer.Start();
            }
        };
        _dismissTimer.Tick += (_, _) =>
        {
            const int leftButton = 0x01;
            const int rightButton = 0x02;
            if (_panel.IsContextMenuOpen
                || NativeMethods.GetAsyncKeyState(leftButton) < 0 || NativeMethods.GetAsyncKeyState(rightButton) < 0)
            {
                return;
            }
            _dismissTimer.Stop();
            if (!_showingDialog && !_closing && !IsActive)
            {
                Close();
            }
        };
        Activated += (_, _) =>
        {
            _dismissTimer.Stop();
            Topmost = true;
        };
        ContentRendered += (_, _) => AlignCaptionActions();
        SizeChanged += (_, _) => AlignCaptionActions();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, AlignCaptionActions);
        Closed += (_, _) =>
        {
            L10n.LanguageChanged -= UpdateCaptionLabels;
            _app.Theme.ThemeChanged -= UpdateCaptionTheme;
            _panel.ReleaseSubscriptions();
        };
    }

    private void AlignCaptionActions()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !IsVisible || PresentationSource.FromVisual(PopoverLayout) is null
            || !WindowEffectsService.TryGetCloseButtonBounds(hwnd, out var closeBounds))
        {
            return;
        }

        var topLeft = PopoverLayout.PointFromScreen(new Point(closeBounds.Left, closeBounds.Top));
        var bottomRight = PopoverLayout.PointFromScreen(new Point(closeBounds.Right, closeBounds.Bottom));
        CaptionActions.Width = 3 * (bottomRight.X - topLeft.X);
        CaptionBar.Height = bottomRight.Y - topLeft.Y;
        CaptionBar.Margin = new Thickness(CaptionBar.Margin.Left, topLeft.Y,
            PopoverLayout.ActualWidth - topLeft.X, 0);
    }

    private void UpdateCaptionLabels()
    {
        SetCaptionLabel(CaptionSearch, "menu.search");
        SetCaptionLabel(CaptionTransfers, "transfer.title");
        RefreshBadge();
        SetCaptionLabel(CaptionStatistics, "stats.title");
    }

    private void UpdateCaptionTheme()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }
        var highContrast = SystemParameters.HighContrast;
        var background = (SolidColorBrush)FindResource("TrayCaption.Background");
        var foreground = (SolidColorBrush)FindResource("Text.Primary");
        var applied = WindowEffectsService.TrySetCaptionColors(hwnd,
            highContrast ? null : background.Color, highContrast ? null : foreground.Color);
        var text = highContrast ? SystemColors.ActiveCaptionTextBrush
            : applied ? foreground : SystemColors.WindowTextBrush;
        CaptionTitle.Foreground = CaptionSearch.Foreground = CaptionTransfers.Foreground = CaptionStatistics.Foreground = text;
    }

    private static void SetCaptionLabel(Button button, string key)
    {
        var label = L10n.T(key);
        var tip = new ToolTip { Content = label };
        UiTypography.Apply(tip);
        button.ToolTip = tip;
        AutomationProperties.SetName(button, label);
    }

    private void OnCaptionSearchClick(object sender, RoutedEventArgs e)
    {
        if (!_panel.IsConfirmationOpen)
        {
            _panel.ToggleSearch();
        }
    }

    private void RefreshBadge()
    {
        var count = _app.Transfers.Jobs.Count(j => !j.Expired && j.Record.Paths.Length == 0);
        TransferCount.Text = count > 99 ? "99+" : count.ToString();
        TransferBadge.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnTransfers(object sender, RoutedEventArgs e)
    {
        if (_panel.IsConfirmationOpen) return;
        Close();
        Dispatcher.InvokeAsync(() => _app.Coordinator.ShowTransfers(), DispatcherPriority.Background);
    }

    private void OnCaptionStatisticsClick(object sender, RoutedEventArgs e)
    {
        if (_panel.IsConfirmationOpen)
        {
            return;
        }
        Close();
        Dispatcher.InvokeAsync(_app.Coordinator.ShowStatistics, DispatcherPriority.Background);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        // Keep the native close button and resizable edges while removing the
        // two caption buttons whose space is used by the tray actions.
        const int styleIndex = -16;
        const int minimizeBox = 0x00020000;
        const int maximizeBox = 0x00010000;
        var style = NativeMethods.GetWindowLong(hwnd, styleIndex);
        NativeMethods.SetWindowLong(hwnd, styleIndex, style & ~(minimizeBox | maximizeBox));
        const int refreshFrame = 0x0020 | 0x0010 | 0x0004 | 0x0002 | 0x0001;
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, refreshFrame);
        WindowEffectsService.EnableRoundedCorners(this);
        UpdateCaptionTheme();
        var monitor = _trayMonitor != IntPtr.Zero
            ? _trayMonitor
            : NativeMethods.MonitorFromPoint(default, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return;
        }
        NativeMethods.RECT? taskbar = NativeMethods.TryGetTaskbarBounds(out var taskbarBounds)
            && NativeMethods.MonitorFromRect(ref taskbarBounds, NativeMethods.MONITOR_DEFAULTTONEAREST) == monitor
            ? taskbarBounds : null;
        var (work, edge) = GetTrayWorkArea(info.rcMonitor, info.rcWork, taskbar);
        var workWidth = work.Right - work.Left;
        var workHeight = work.Bottom - work.Top;
        if (workWidth <= 0 || workHeight <= 0 || !NativeMethods.GetWindowRect(hwnd, out var bounds))
        {
            return;
        }

        const int noActivateOrReorder = 0x0004 | 0x0010;
        const int noSize = 0x0001;
        // Move the hidden window to the target monitor before querying its DPI.
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
            work.Left + (workWidth - (bounds.Right - bounds.Left)) / 2,
            work.Top + (workHeight - (bounds.Bottom - bounds.Top)) / 2,
            0, 0, noActivateOrReorder | noSize);
        var dpi = NativeMethods.GetDpiForWindow(hwnd);
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;
        var size = GetDefaultSize(workWidth / scale, workHeight / scale);
        MinWidth = Math.Min(MinimumWidth, size.Width);
        MinHeight = Math.Min(MinimumHeight, size.Height);
        Width = size.Width;
        Height = size.Height;

        var width = Math.Min((int)Math.Round(size.Width * scale), workWidth);
        var height = Math.Min((int)Math.Round(size.Height * scale), workHeight);
        var origin = GetTrayOrigin(work, edge, width, height, (int)Math.Round(8 * scale));
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, origin.X, origin.Y, width, height, noActivateOrReorder);
    }

    internal static (NativeMethods.RECT Work, TaskbarEdge Edge) GetTrayWorkArea(
        NativeMethods.RECT monitor, NativeMethods.RECT work, NativeMethods.RECT? taskbar)
    {
        if (taskbar is not { } bar || work.Right <= work.Left || work.Bottom <= work.Top)
        {
            var insets = new[]
            {
                (monitor.Bottom - work.Bottom, TaskbarEdge.Bottom),
                (work.Top - monitor.Top, TaskbarEdge.Top),
                (work.Left - monitor.Left, TaskbarEdge.Left),
                (monitor.Right - work.Right, TaskbarEdge.Right),
            };
            return (work, insets.MaxBy(inset => inset.Item1).Item2);
        }

        // An auto-hidden taskbar can be visible over the reported work area.
        if (bar.Right - bar.Left >= bar.Bottom - bar.Top)
        {
            if (bar.Top - monitor.Top < monitor.Bottom - bar.Bottom)
            {
                work.Top = Math.Clamp(bar.Bottom, work.Top, work.Bottom - 1);
                return (work, TaskbarEdge.Top);
            }
            work.Bottom = Math.Clamp(bar.Top, work.Top + 1, work.Bottom);
            return (work, TaskbarEdge.Bottom);
        }
        if (bar.Left - monitor.Left < monitor.Right - bar.Right)
        {
            work.Left = Math.Clamp(bar.Right, work.Left, work.Right - 1);
            return (work, TaskbarEdge.Left);
        }
        work.Right = Math.Clamp(bar.Left, work.Left + 1, work.Right);
        return (work, TaskbarEdge.Right);
    }

    internal static NativeMethods.POINT GetTrayOrigin(NativeMethods.RECT work, TaskbarEdge edge,
        int width, int height, int gap) =>
        new()
        {
            X = edge == TaskbarEdge.Left ? Math.Min(work.Left + gap, work.Right - width)
                : Math.Max(work.Left, work.Right - width - gap),
            Y = edge == TaskbarEdge.Top ? Math.Min(work.Top + gap, work.Bottom - height)
                : Math.Max(work.Top, work.Bottom - height - gap),
        };

    internal static Size GetDefaultSize(double workWidth, double workHeight) =>
        new(
            Math.Min(workWidth, DefaultWidth + Math.Clamp((workWidth - 1600) * 0.14, 0, 120)),
            Math.Min(workHeight, DefaultHeight + Math.Clamp((workHeight - 920) * 0.375, 0, 180)));

    public void OnStoreChanged() => _panel.OnStoreChanged();

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        _dismissTimer.Stop();
        base.OnClosing(e);
        _closing = !e.Cancel;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_panel.HandleKeyDown(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && !_panel.IsSearchFocused)
        {
            Close();
            e.Handled = true;
        }
    }

    internal void RunDialog(Action showDialog)
    {
        _showingDialog = true;
        try
        {
            showDialog();
        }
        finally
        {
            _showingDialog = false;
        }
    }

    internal void ShowSystemShare(Action showShare)
    {
        _openingShare = true;
        Topmost = false;
        try
        {
            showShare();
        }
        catch
        {
            _openingShare = false;
            Topmost = true;
            throw;
        }
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timeout.Tick += (_, _) =>
        {
            timeout.Stop();
            if (_openingShare)
            {
                _openingShare = false;
                if (IsActive)
                {
                    Topmost = true;
                }
            }
        };
        timeout.Start();
    }
}
