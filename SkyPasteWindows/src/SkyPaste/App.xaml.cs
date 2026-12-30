using System.IO;
using System.Threading;
using System.Windows;
using SkyPaste.Core.Data;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Services;
using SkyPaste.Services;

namespace SkyPaste;

/// <summary>
/// Composition root: single instance guard, settings, store, clipboard monitor,
/// hotkey, theme, tray, and the window coordinator.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = "Local\\SkyPasteSingleInstance";

    public AppSettingsService Settings { get; private set; } = null!;
    public ClipboardStore Store { get; private set; } = null!;
    public StatisticsDatabase Statistics { get; private set; } = null!;
    public ClipboardMonitorService Monitor { get; private set; } = null!;
    public GlobalHotKeyService HotKeys { get; private set; } = null!;
    public ThemeService Theme { get; private set; } = null!;
    public ToastService Toast { get; private set; } = null!;
    public TransferCenter Transfers { get; private set; } = null!;
    public DesktopClipboardSync DesktopSync { get; private set; } = null!;
    public AppCoordinator Coordinator { get; private set; } = null!;
    public TrayIconService TrayIcon { get; private set; } = null!;

    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Exercise the bundled resources and native SQLite without opening the user's library.
        if (e.Args is ["--verify-package"])
        {
            try
            {
                using var probe = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
                probe.Open();
                var resources = new System.Resources.ResourceManager(
                    "SkyPaste.Core.Localization.Strings", typeof(L10n).Assembly);
                foreach (var language in new[] { "en", "zh-Hans", "zh-Hant", "ja", "ko", "fr" })
                {
                    var culture = language == "en" ? System.Globalization.CultureInfo.InvariantCulture
                        : System.Globalization.CultureInfo.GetCultureInfo(language);
                    if (resources.GetResourceSet(culture, true, false)?.GetString("section.today") is null)
                    {
                        Shutdown(1);
                        return;
                    }
                }
                Shutdown(TryFindResource("Text.Primary") != null ? 0 : 1);
            }
            catch (Exception)
            {
                Shutdown(1);
            }
            return;
        }

        if (e.Args is ["--set-launch-at-login=on"] or ["--set-launch-at-login=off"])
        {
            Settings = new AppSettingsService();
            Settings.LaunchAtLogin = e.Args[0] == "--set-launch-at-login=on";
            ApplyLaunchAtLogin();
            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isNewInstance);
        if (!isNewInstance)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            UiLog("EXCEPTION " + args.Exception);
            try
            {
                var logDir = System.IO.Path.Combine(
                    AppSettingsService.DefaultDirectory, "logs");
                System.IO.Directory.CreateDirectory(logDir);
                var file = System.IO.Path.Combine(
                    logDir, $"ui-{DateTime.Now:yyyyMMdd}.log");
                System.IO.File.AppendAllText(file,
                    $"[{DateTime.Now:HH:mm:ss}] {args.Exception}\n\n");
            }
            catch
            {
                // Logging must never throw.
            }
        };

        Settings = new AppSettingsService();
        L10n.SetLanguage(Settings.LanguageCode);
        Settings.LanguageSettingsChanged += () => L10n.SetLanguage(Settings.LanguageCode);

        var database = new ClipboardDatabase(ClipboardDatabase.DefaultPath);
        Statistics = new StatisticsDatabase(StatisticsDatabase.DefaultPath);
        if (Statistics.RecoveryBackupDirectory is { } statisticsBackup)
        {
            UiLog($"The statistics database was rebuilt. Backup directory: {statisticsBackup}");
        }
        Store = new ClipboardStore(database, Statistics, Settings, ImageOptimizerService.MemoryOptimize);
        DesktopSync = new DesktopClipboardSync(AppSettingsService.DefaultDirectory,
            new System.Windows.Threading.DispatcherSynchronizationContext(Dispatcher));
        DesktopSync.Received += Store.AddDesktopText;
        DesktopSync.ImageReceived += Store.AddDesktopImage;
        Transfers = new TransferCenter(DesktopSync, Store, AppSettingsService.DefaultDirectory);
        DesktopSync.FileOffered += (id, offer, device, platform) =>
        {
            Store.AddDesktopFileOffer(id, offer, device, platform);
            if (Store.Items.FirstOrDefault(i => i.Id == id && i.Content.FileOffer == offer) is { } item)
                Transfers.Register(item, incoming: true);
        };
        DesktopSync.CanDecodeImage = png => ClipboardWriter.DecodeBitmap(png) is not null;
        Store.LocalTextCopied += DesktopSync.SendText;
        Store.LocalImageCopied += DesktopSync.SendImage;
        Store.LocalFilesCopied += DesktopSync.OfferFiles;

        Theme = new ThemeService(Settings);
        Toast = new ToastService();
        Monitor = new ClipboardMonitorService(Settings);
        HotKeys = new GlobalHotKeyService(Settings);
        Coordinator = new AppCoordinator(this);
        TrayIcon = new TrayIconService(this);
        Transfers.Completed += job => TrayIcon.NotifyTransfer(job.Record.AsItem().Title);

        Theme.ApplyCurrentSetting();

        DesktopSync.ImageSkipped += key => Toast.Show(L10n.T(key));
        Monitor.ClipboardCaptured += OnClipboardCaptured;

        HotKeys.Pressed += Coordinator.TogglePanel;
        HotKeys.TrayPressed += Coordinator.ToggleTrayPopoverFromHotKey;
        HotKeys.RegistrationChanged += () =>
        {
            if (HotKeys.IsRegistered && HotKeys.IsTrayRegistered) return;
            var tray = !HotKeys.IsTrayRegistered;
            var shortcut = tray ? Settings.TrayHotKey : Settings.MainPanelHotKey;
            var reason = !shortcut.HasModifier ? "hotkey.requires_modifier"
                : Settings.TrayHotKey == Settings.MainPanelHotKey ? "hotkey.duplicate" : "hotkey.register_failed";
            Toast.Show($"{shortcut.DisplayText} · {L10n.T(reason)}");
        };
        HotKeys.Initialize();
        Monitor.Start();
        DesktopSync.ApplySetting();
        DesktopSync.CleanReceivedFiles(Store.Items.SelectMany(item => item.FilePaths ?? Array.Empty<string>())
            .Concat(Transfers.Jobs.SelectMany(job => job.Record.Paths)).ToArray());

        ApplyLaunchAtLogin();
        Settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AppSettingsService.LaunchAtLogin))
            {
                ApplyLaunchAtLogin();
            }
        };

        DragOutService.CleanupTempDirectory();
        TrayIcon.Initialize();

        Coordinator.PreloadMainWindow();
        if (e.Args.Contains("--show-panel", StringComparer.OrdinalIgnoreCase))
        {
            Coordinator.ShowPanel();
        }

        // CI smoke test hook: --uitesting[:main|settings|statistics] shows the
        // corresponding window so headless environments can screenshot it.
        var uitesting = e.Args.FirstOrDefault(a =>
            a.StartsWith("--uitesting", StringComparison.OrdinalIgnoreCase));
        if (uitesting is not null)
        {
            var scenario = uitesting.Contains(':')
                ? uitesting.Split(':', 2)[1].ToLowerInvariant()
                : "main";
            System.Windows.Window? target;
            switch (scenario)
            {
                case "settings":
                    try
                    {
                        target = VerifySettingsWindowLifecycle();
                    }
                    catch (Exception error)
                    {
                        UiLog($"Preferences smoke test failed: {error}");
                        Shutdown(1);
                        return;
                    }
                    break;
                case "statistics":
                    Coordinator.ShowStatistics();
                    target = Coordinator.StatisticsWindowView;
                    break;
                default:
                    Coordinator.ShowPanel();
                    target = Coordinator.MainWindowView;
                    break;
            }

            var smokeTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(6),
            };
            smokeTimer.Tick += (_, _) =>
            {
                smokeTimer.Stop();
                if (target is not null)
                {
                    Coordinator.CaptureWindowScreenshot(
                        target,
                        System.IO.Path.Combine(AppContext.BaseDirectory, $"smoke-{scenario}.png"));
                }
            };
            smokeTimer.Start();
        }
    }

    private Window VerifySettingsWindowLifecycle()
    {
        var language = Settings.LanguageCode;
        Coordinator.ShowPanel();
        Coordinator.ShowSettings();
        var first = Coordinator.SettingsWindowView;
        if (first is not { IsVisible: true } || first.Owner != Coordinator.MainWindowView)
        {
            throw new InvalidOperationException("Preferences did not open above the main panel.");
        }

        first.WindowState = WindowState.Minimized;
        Coordinator.ShowSettings();
        if (first.WindowState == WindowState.Minimized || Coordinator.SettingsWindowView != first)
        {
            throw new InvalidOperationException("Preferences did not restore the existing window.");
        }

        first.Close();
        Coordinator.ClosePanel();
        Coordinator.ShowSettings();
        var reopened = Coordinator.SettingsWindowView;
        if (reopened is not { IsVisible: true } || reopened == first || reopened.Owner is not null
            || Settings.LanguageCode != language)
        {
            throw new InvalidOperationException("Preferences did not reopen independently with the saved language.");
        }
        return reopened;
    }

    private void ApplyLaunchAtLogin() => LaunchAtLoginService.Apply(Settings.LaunchAtLogin);

    private void OnClipboardCaptured(Core.Models.ClipboardItem item, bool isStartupCapture) =>
        Store.Add(item, publishLocalCopy: !isStartupCapture);

    protected override void OnExit(ExitEventArgs e)
    {
        TrayIcon?.Dispose();
        Monitor?.Dispose();
        Store?.DiscardUndo();
        HotKeys?.Dispose();
        DesktopSync?.Dispose();
        Transfers?.Flush();
        Theme?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private bool _quitting;

    public async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        if (Transfers.HasActiveTransfers)
        {
            if (MessageBox.Show(L10n.T("transfer.quit"), L10n.T("transfer.title"), MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                _quitting = false;
                return;
            }
            await Transfers.PauseForExitAsync();
        }
        Shutdown();
    }

    /// <summary>Diagnostics sink for the exception handler and window lifecycle notes.</summary>
    public static void UiLog(string line)
    {
        try
        {
            var logDir = System.IO.Path.Combine(
                AppSettingsService.DefaultDirectory, "logs");
            System.IO.Directory.CreateDirectory(logDir);
            var file = System.IO.Path.Combine(
                logDir, $"ui-{DateTime.Now:yyyyMMdd}.log");
            System.IO.File.AppendAllText(file,
                $"[{DateTime.Now:HH:mm:ss}] {line}\n\n");
        }
        catch
        {
            // Logging must never throw.
        }
    }
}
