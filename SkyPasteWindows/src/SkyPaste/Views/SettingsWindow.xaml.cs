using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkyPaste.Core.Core;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Services;
using SkyPaste.Views.Controls;

namespace SkyPaste;

/// <summary>
/// Preferences (mac SkySettingsView): general / hotkey / sync &amp; privacy /
/// library / about, one column, bound to AppSettingsService.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly App _app;
    private bool _loading = true;
    private bool _draggingHistoryLimit;

    private sealed record SupportRecommendation(string Title, string Subtitle, string Action, Uri Destination,
        BitmapImage Icon, bool HasDivider, double IconSize = 52)
    {
        public static SupportRecommendation Localized(string title, string subtitle, string action, string destination,
            string asset, bool hasDivider = true) =>
            new(L10n.T(title), L10n.T(subtitle), L10n.T(action), new Uri(destination),
                new BitmapImage(new Uri($"pack://application:,,,/SkyPaste;component/Assets/{asset}")), hasDivider,
                asset == "launchspace-icon.png" ? 64 : 52);
    }

    public SettingsWindow(App app)
    {
        _app = app;
        InitializeComponent();
        Width = 860;
        Height = 660;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        ShowActivated = true;
        SetResourceReference(BackgroundProperty, "Window.Background");

        WindowWorkArea.Track(this);
        WindowCloseShortcut.Enable(this);

        PauseCapture.DataContext = _app.Settings;
        BuildLanguageOptions();
        BuildKeyOptions();
        ApplyLocalization();
        LoadSettings();
        GeneralNavigation.IsChecked = true;
        BuildRecentAppChips();

        _app.HotKeys.RegistrationChanged += UpdateHotKeyDisplay;
        _app.DesktopSync.DevicesChanged += RefreshDesktopDevices;
        _app.Transfers.Changed += UpdateDestination;
        L10n.LanguageChanged += ApplyLocalization;
        _app.Theme.ThemeChanged += RefreshDesktopDevices;
        Closed += (_, _) =>
        {
            _app.HotKeys.RegistrationChanged -= UpdateHotKeyDisplay;
            _app.DesktopSync.DevicesChanged -= RefreshDesktopDevices;
            _app.Transfers.Changed -= UpdateDestination;
            L10n.LanguageChanged -= ApplyLocalization;
            _app.Theme.ThemeChanged -= RefreshDesktopDevices;
        };

    }

    private void ApplyLocalization()
    {
        Title = L10n.T("menu.preferences");
        SectionGeneral.Header = L10n.T("settings.general");
        SectionHotkey.Header = L10n.T("settings.hotkey");
        SectionSync.Header = L10n.T("settings.sync");
        SectionLibrary.Header = L10n.T("settings.library");
        SectionAbout.Header = L10n.T("settings.support");

        AppearanceLabel.Text = L10n.T("settings.appearance");
        LanguageLabel.Text = L10n.T("settings.language");
        LaunchAtLoginLabel.Text = L10n.T("settings.launch_at_login");
        LaunchAtLoginHint.Text = L10n.T("settings.launch_at_login_hint");
        AutoPasteLabel.Text = L10n.T("settings.auto_paste");
        AutoPasteHint.Text = L10n.T("settings.auto_paste_hint");
        PanelPositionLabel.Text = L10n.T("settings.panel_position");

        KeyLabel.Text = L10n.T("settings.key");
        CtrlToggleLabel.Text = L10n.T("settings.ctrl");
        ShiftToggleLabel.Text = L10n.T("settings.shift");
        AltToggleLabel.Text = L10n.T("settings.alt");
        WinToggleLabel.Text = L10n.T("settings.win");
        TrayKeyLabel.Text = L10n.T("settings.tray_hotkey");
        TrayCtrlToggleLabel.Text = CtrlToggleLabel.Text;
        TrayShiftToggleLabel.Text = ShiftToggleLabel.Text;
        TrayAltToggleLabel.Text = AltToggleLabel.Text;
        TrayWinToggleLabel.Text = WinToggleLabel.Text;

        WindowsClipboardSettingsButton.Content = L10n.T("settings.windows_clipboard");
        WindowsClipboardSettingsHint.Text = L10n.T("settings.windows_clipboard_hint");
        DesktopSyncLabel.Text = L10n.T("settings.desktop_sync");
        DesktopSyncHint.Text = L10n.T("transfer.deviceHint");
        TransferHeading.Text = L10n.T("transfer.title");
        TransferModeLabel.Text = L10n.T("transfer.mode");
        ManualMode.Content = L10n.T("transfer.manual");
        AskMode.Content = L10n.T("transfer.askMode");
        AskMode.ToolTip = L10n.T("transfer.ask");
        AutomaticMode.Content = L10n.T("transfer.autoMode");
        AutoHint.Text = L10n.T("transfer.autoHint");
        LocationLabel.Text = L10n.T("transfer.location");
        TransferNotifyLabel.Text = L10n.T("transfer.notify");
        TransferLimitLabel.Text = L10n.T("transfer.parallel");
        ChooseDirectory.Content = L10n.T("transfer.change");
        ResetDirectory.ToolTip = L10n.T("transfer.reset");
        System.Windows.Automation.AutomationProperties.SetName(ResetDirectory, L10n.T("transfer.reset"));
        UpdateDestination();
        RefreshDesktopDevices();
        PhoneClipboardLabel.Text = L10n.T("settings.capture_phone_clipboard");
        PhoneClipboardHint.Text = L10n.T("settings.capture_phone_clipboard_hint");
        PrivacyFilterLabel.Text = L10n.T("settings.privacy_filter");
        PrivacyFilterHint.Text = L10n.T("settings.privacy_filter_hint");

        PauseCapture.Content = L10n.T("history.pause");
        PauseHint.Text = L10n.T("history.pause_hint");
        StorageTitle.Text = L10n.T("library.storage");
        ClearCache.Content = L10n.T("library.clear");
        CacheHint.Text = L10n.T("library.cache_hint");
        if (SectionLibrary.IsVisible) RefreshStorage();
        HistoryHint.Text = L10n.T("settings.history_hint");
        IgnoreAppsLabel.Text = L10n.T("settings.ignore_apps");
        IgnoreAppsHint.Text = L10n.T("settings.ignore_apps_hint");
        IgnoreAppsExample.Text = L10n.T("settings.ignore_apps_example");
        RecentLabel.Text = L10n.T("settings.ignore_apps_suggestions");

        var launchSpacePath = L10n.Culture.TwoLetterISOLanguageName switch
        {
            "zh" => L10n.Culture.Name.ToLowerInvariant() switch
            {
                "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant" => "zh-hant/",
                _ => "zh-hans/"
            },
            "ja" or "ko" or "fr" => L10n.Culture.TwoLetterISOLanguageName + "/",
            _ => ""
        };
        SupportRecommendations.ItemsSource = new[]
        {
            SupportRecommendation.Localized("app.title", "settings.website_subtitle", "settings.website_action",
                "https://skypaste.yourtools.xyz/", "icon.png", hasDivider: false),
            SupportRecommendation.Localized("yourtools.title", "yourtools.subtitle", "yourtools.open",
                "https://apps.apple.com/us/app/your-tools-ai-toolbox/id6670400942", "yourtools-logo.jpg"),
            SupportRecommendation.Localized("wenpai.title", "wenpai.subtitle", "wenpai.open",
                "https://wol.yourtools.xyz/", "wenpai-icon.png"),
            SupportRecommendation.Localized("launchspace.title", "launchspace.subtitle", "launchspace.open",
                "https://microqtum.com/" + launchSpacePath, "launchspace-icon.png"),
        };

        SetComboItemsText(AppearanceMode,
            "appearance.system", "appearance.light", "appearance.dark");
        SetComboItemsText(LanguageMode,
            "language.system", "language.en", "language.zh-Hans", "language.zh-Hant", "language.ja", "language.ko", "language.fr");
        SetComboItemsText(PanelPosition,
            "panel_position.center", "panel_position.cursor", "panel_position.remember");

        var version = typeof(App).Assembly.GetName().Version;
        VersionText.Text = L10n.Format("settings.version_format",
            version?.ToString() ?? "0.1.0", "Windows\u00A010/11");
        MaxRecordsValue.Text = L10n.Format("settings.max_records", _app.Settings.HistoryLimit);
        UpdateHotKeyDisplay();
    }

    private static void SetComboItemsText(System.Windows.Controls.ComboBox combo, params string[] keys)
    {
        for (var i = 0; i < keys.Length && i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is System.Windows.Controls.ComboBoxItem item)
            {
                item.Content = L10n.T(keys[i]);
            }
        }
    }

    private void LoadSettings()
    {
        var settings = _app.Settings;
        AppearanceMode.SelectedIndex = settings.AppearanceMode switch
        {
            "light" => 1,
            "dark" => 2,
            _ => 0,
        };
        LanguageMode.SelectedIndex = settings.LanguageCode switch
        {
            "en" => 1,
            "zh-Hans" => 2,
            "zh-Hant" => 3,
            "ja" => 4,
            "ko" => 5,
            "fr" => 6,
            _ => 0,
        };
        PanelPosition.SelectedIndex = settings.PanelPosition switch
        {
            "cursor" => 1,
            "remember" => 2,
            _ => 0,
        };
        LaunchAtLoginToggle.IsChecked = settings.LaunchAtLogin;
        AutoPasteToggle.IsChecked = settings.AutoPasteEnabled;
        KeyMode.SelectedItem = settings.HotKeyKey;
        CtrlToggle.IsChecked = settings.HotKeyCtrl;
        ShiftToggle.IsChecked = settings.HotKeyShift;
        AltToggle.IsChecked = settings.HotKeyAlt;
        WinToggle.IsChecked = settings.HotKeyWin;
        TrayKeyMode.SelectedItem = settings.TrayHotKey.Key;
        TrayCtrlToggle.IsChecked = settings.TrayHotKey.Ctrl;
        TrayShiftToggle.IsChecked = settings.TrayHotKey.Shift;
        TrayAltToggle.IsChecked = settings.TrayHotKey.Alt;
        TrayWinToggle.IsChecked = settings.TrayHotKey.Win;
        PrivacyFilterToggle.IsChecked = settings.PrivacyFilteringEnabled;
        PhoneClipboardToggle.IsChecked = settings.CapturePhoneClipboard;
        DesktopSyncToggle.IsChecked = _app.DesktopSync.Enabled;
        FileSyncToggle.IsChecked = _app.DesktopSync.Enabled && _app.DesktopSync.FilesEnabled;
        var preferences = _app.Transfers.Preferences;
        TransferMode.SelectedItem = preferences.Ask ? AskMode : preferences.Automatic ? AutomaticMode : ManualMode;
        UpdateDestination();
        TransferNotify.IsChecked = preferences.Notify;
        TransferLimit.SelectedIndex = preferences.Parallel - 1;
        HistoryLimitSlider.Value = settings.HistoryLimit;
        MaxRecordsValue.Text = L10n.Format("settings.max_records", settings.HistoryLimit);
        IgnoreAppsBox.Text = settings.IgnoredAppsInput;
        UpdateHotKeyDisplay();
        _loading = false;
    }

    private void BuildLanguageOptions()
    {
        LanguageMode.Items.Add(new ComboBoxItem { Content = L10n.T("language.system") });
        LanguageMode.Items.Add(new ComboBoxItem { Content = L10n.T("language.en") });
        LanguageMode.Items.Add(new ComboBoxItem { Content = L10n.T("language.zh-Hans") });
        LanguageMode.Items.Add(new ComboBoxItem { Content = L10n.T("language.zh-Hant") });
        LanguageMode.Items.Add(new ComboBoxItem { Content = L10n.T("language.ja") });
        LanguageMode.Items.Add(new ComboBoxItem { Content = L10n.T("language.ko") });
        LanguageMode.Items.Add(new ComboBoxItem { Content = L10n.T("language.fr") });
    }

    private void BuildKeyOptions()
    {
        for (var c = 'A'; c <= 'Z'; c++)
        {
            KeyMode.Items.Add(c.ToString());
            TrayKeyMode.Items.Add(c.ToString());
        }
    }

    internal void SelectSync() => SyncNavigation.IsChecked = true;

    private void OnSectionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { CommandParameter: GroupBox selected })
        {
            foreach (var section in SettingsSections.Children.OfType<GroupBox>())
            {
                section.Visibility = section == selected ? Visibility.Visible : Visibility.Collapsed;
            }
            if (selected == SectionLibrary) RefreshStorage();
            SettingsScroll.ScrollToTop();
        }
    }

    private void OnClearCache(object sender, RoutedEventArgs e) => RefreshStorage(clear: true);

    private async void RefreshStorage(bool clear = false)
    {
        if (!ClearCache.IsEnabled) return;
        ClearCache.IsEnabled = false;
        try
        {
            if (clear) ThumbnailProvider.Shared.Clear();
            var usage = await Task.Run(() => _app.Store.InspectStorage(DragOutService.TempDirectory, clear));
            StorageSummary.Text = L10n.Format("library.summary", FilePreviewSnapshot.FormatSize(usage.History),
                FilePreviewSnapshot.FormatSize(usage.Statistics), FilePreviewSnapshot.FormatSize(usage.Cache),
                FilePreviewSnapshot.FormatSize(usage.Reclaimable));
            CacheHint.Text = L10n.T(usage.Failures > 0 ? "library.partial" : clear ? "library.cleared" : "library.cache_hint");
        }
        finally { ClearCache.IsEnabled = true; }
    }

    private void BuildRecentAppChips()
    {
        RecentHost.Children.Clear();
        var ignored = _app.Settings.IgnoredApps;
        var recent = _app.Store.Items
            .Select(item => item.SourceApp)
            .OfType<ClipboardSourceApp>()
            .Where(app => !string.IsNullOrWhiteSpace(app.Name) && !ignored.Contains(app.Name.ToLowerInvariant()))
            .GroupBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .Select(group => group.FirstOrDefault(app => app.ExecutablePath is not null) ?? group.First())
            .ToList();
        RecentLabel.Visibility = RecentHost.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var app in recent)
        {
            var content = new DockPanel();
            var icon = SourceIcon.Create(new ClipboardSourceAppOption(app.ProcessId, app.Name, app.ExecutablePath), 15, "\uE7F4");
            icon.Margin = new Thickness(0, 0, 6, 0);
            content.Children.Add(icon);
            content.Children.Add(new TextBlock
            {
                Text = app.Name,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var chip = new Button
            {
                Style = (Style)FindResource("CapsuleButton"),
                Content = content,
                Margin = new Thickness(0, 0, 7, 6),
                MaxWidth = 264,
                ToolTip = app.Name,
            };
            System.Windows.Automation.AutomationProperties.SetName(chip, app.Name);
            chip.Click += (_, _) =>
            {
                IgnoreAppsBox.Text = string.IsNullOrWhiteSpace(IgnoreAppsBox.Text)
                    ? app.Name
                    : IgnoreAppsBox.Text.TrimEnd() + ", " + app.Name;
            };
            RecentHost.Children.Add(chip);
        }
    }

    // ---- handlers ---------------------------------------------------------------------------

    private void OnAppearanceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _app.Settings.AppearanceMode = AppearanceMode.SelectedIndex switch
        {
            1 => "light",
            2 => "dark",
            _ => "system",
        };
    }

    private void OnPanelPositionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _app.Settings.PanelPosition = PanelPosition.SelectedIndex switch
        {
            1 => "cursor",
            2 => "remember",
            _ => "center",
        };
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        _app.Settings.LanguageCode = LanguageMode.SelectedIndex switch
        {
            1 => "en",
            2 => "zh-Hans",
            3 => "zh-Hant",
            4 => "ja",
            5 => "ko",
            6 => "fr",
            _ => "system",
        };
    }

    private async void OnOpenWindowsClipboardSettings(object sender, RoutedEventArgs e)
    {
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:clipboard"));
    }

    private void OnOpenRecommendation(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: Uri destination })
        {
            _app.Coordinator.OpenInBrowser(destination);
        }
    }

    private void UpdateDestination()
    {
        DestinationRow.Visibility = AskMode.IsSelected ? Visibility.Collapsed : Visibility.Visible;
        AutoHint.Visibility = AutomaticMode.IsSelected ? Visibility.Visible : Visibility.Collapsed;
        var folder = _app.Transfers.Preferences.Folder;
        var name = folder == null ? null : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder));
        DestinationPath.Text = string.IsNullOrEmpty(name) ? folder ?? L10n.T("transfer.default") : name;
        DestinationPath.ToolTip = folder ?? DestinationPath.Text;
        ResetDirectory.Visibility = folder == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPickDirectory(object sender, RoutedEventArgs e) => TransferWindow.ChooseFolder(this, _app.Transfers);
    private void OnResetDirectory(object sender, RoutedEventArgs e) =>
        _app.Transfers.Configure(_app.Transfers.Preferences with { Folder = null });

    private void OnTransferSettings(object sender, RoutedEventArgs e)
    {
        if (_loading || TransferMode.SelectedItem == null || TransferLimit.SelectedIndex < 0) return;
        _app.Transfers.Configure(_app.Transfers.Preferences with
        {
            Ask = AskMode.IsSelected,
            Automatic = AutomaticMode.IsSelected,
            Notify = TransferNotify.IsChecked == true,
            Parallel = TransferLimit.SelectedIndex + 1
        });
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        var settings = _app.Settings;
        if (sender == LaunchAtLoginToggle)
        {
            settings.LaunchAtLogin = LaunchAtLoginToggle.IsChecked == true;
        }
        else if (sender == AutoPasteToggle)
        {
            settings.AutoPasteEnabled = AutoPasteToggle.IsChecked == true;
        }
        else if (sender == DesktopSyncToggle)
        {
            _app.DesktopSync.SetEnabled(DesktopSyncToggle.IsChecked == true);
        }
        else if (sender == PhoneClipboardToggle)
        {
            settings.CapturePhoneClipboard = PhoneClipboardToggle.IsChecked == true;
        }
        else if (sender == FileSyncToggle)
        {
            _app.DesktopSync.SetFilesEnabled(FileSyncToggle.IsChecked == true);
        }
        else if (sender == PrivacyFilterToggle)
        {
            settings.PrivacyFilteringEnabled = PrivacyFilterToggle.IsChecked == true;
        }
        else if (sender == CtrlToggle || sender == ShiftToggle || sender == AltToggle || sender == WinToggle)
        {
            settings.HotKeyCtrl = CtrlToggle.IsChecked == true;
            settings.HotKeyShift = ShiftToggle.IsChecked == true;
            settings.HotKeyAlt = AltToggle.IsChecked == true;
            settings.HotKeyWin = WinToggle.IsChecked == true;
            UpdateHotKeyDisplay();
        }
    }

    private void RefreshDesktopDevices()
    {
        DesktopDevicesHost.Children.Clear();
        var sync = _app.DesktopSync;
        FileSyncHint.Text = L10n.T(sync.Enabled ? "transfer.syncHint" : "transfer.requiresSync");
        FileSyncToggle.IsEnabled = sync.Enabled;
        TransferOptions.Visibility = sync.Enabled && sync.FilesEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (FileSyncToggle.IsChecked != (sync.Enabled && sync.FilesEnabled))
        {
            var wasLoading = _loading;
            _loading = true;
            FileSyncToggle.IsChecked = sync.Enabled && sync.FilesEnabled;
            _loading = wasLoading;
        }
        if (!sync.Enabled)
        {
            DesktopDevicesHost.Visibility = Visibility.Collapsed;
            return;
        }
        DesktopDevicesHost.Visibility = Visibility.Visible;
        var devices = sync.Devices;
        if (sync.LocalIdentifier is { } identifier)
        {
            AddStatus(L10n.Format("settings.desktop_sync_this_device", identifier));
        }
        if (!sync.Running || !devices.Any(device => device.IsOnline))
        {
            AddStatus(L10n.T(sync.Running ? "settings.desktop_sync_searching" : "settings.desktop_sync_unavailable"));
        }
        if (sync.EnablesFilesOnTrust && devices.Any(device => !device.IsTrusted && device.IsOnline))
        {
            AddStatus(L10n.T("file_sync.trust_hint"));
        }
        foreach (var device in devices)
        {
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 2) };
            var action = new Button
            {
                Style = (Style)FindResource("CapsuleButton"),
                Content = L10n.T(device.IsTrusted ? "settings.desktop_sync_forget" : "settings.desktop_sync_trust"),
                Margin = new Thickness(12, 0, 0, 0),
            };
            action.Click += (_, _) => sync.SetTrusted(device.Key, !device.IsTrusted);
            DockPanel.SetDock(action, Dock.Right);
            row.Children.Add(action);
            row.Children.Add(new TextBlock
            {
                Text = device.IsTrusted ? "\uEA18" : SourceIcon.DesktopGlyph,
                FontFamily = (FontFamily)FindResource("GlyphFont"),
                FontSize = 16,
                Width = 30,
                Margin = new Thickness(0, 0, 10, 0),
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource(device.IsTrusted ? "AccentTextBrush" : "Text.Secondary"),
            });
            var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            identity.Children.Add(new TextBlock
            {
                Text = device.Name,
                ToolTip = device.Name,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)FindResource("Text.Primary"),
            });
            identity.Children.Add(new TextBlock
            {
                Text = $"{device.Identifier} · {L10n.T(device.IsOnline ? "transfer.online" : "settings.desktop_sync_offline")}",
                FontSize = 11,
                Foreground = (Brush)FindResource("Text.Secondary"),
            });
            row.Children.Add(identity);
            DesktopDevicesHost.Children.Add(row);
        }

        void AddStatus(string text)
        {
            DesktopDevicesHost.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("Text.Secondary"),
                Margin = new Thickness(0, 2, 0, 0),
            });
        }
    }

    private void OnKeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || KeyMode.SelectedItem is not string key)
        {
            return;
        }
        _app.Settings.HotKeyKey = key;
        UpdateHotKeyDisplay();
    }

    private void OnTrayHotKeyChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _app is null || TrayKeyMode.SelectedItem is not string key) return;
        _app.Settings.TrayHotKey = new(key, TrayCtrlToggle.IsChecked == true,
            TrayShiftToggle.IsChecked == true, TrayAltToggle.IsChecked == true, TrayWinToggle.IsChecked == true);
    }

    private void UpdateHotKeyDisplay()
    {
        HotKeyDisplay.Text = L10n.Format("settings.current", _app.Settings.HotKeyDisplayText);
        HotKeyWarning.Text = !_app.Settings.HasHotKeyModifier
            ? L10n.T("hotkey.requires_modifier")
            : _app.HotKeys.IsRegistered ? string.Empty : L10n.T("hotkey.register_failed");
        HotKeyWarning.Visibility = HotKeyWarning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var trayShortcut = _app.Settings.TrayHotKey;
        TrayHotKeyDisplay.Text = L10n.Format("settings.current", trayShortcut.DisplayText);
        TrayHotKeyWarning.Text = !trayShortcut.HasModifier ? L10n.T("hotkey.requires_modifier")
            : trayShortcut == _app.Settings.MainPanelHotKey ? L10n.T("hotkey.duplicate")
            : _app.HotKeys.IsTrayRegistered ? string.Empty : L10n.T("hotkey.register_failed");
        TrayHotKeyWarning.Visibility = TrayHotKeyWarning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHistoryLimitChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MaxRecordsValue is null || _app is null || _loading)
        {
            return;
        }
        // Snap to steps of 20 between 20 and 1000 (mac Stepper semantics).
        var snapped = Math.Max(20, (int)Math.Round(e.NewValue / 20.0) * 20);
        if (!_draggingHistoryLimit)
        {
            _app.Settings.HistoryLimit = snapped;
        }
        MaxRecordsValue.Text = L10n.Format("settings.max_records", snapped);
    }

    private void OnHistoryLimitDragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) =>
        _draggingHistoryLimit = true;

    private void OnHistoryLimitDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _draggingHistoryLimit = false;
        if (e.Canceled)
        {
            HistoryLimitSlider.Value = _app.Settings.HistoryLimit;
            return;
        }
        _app.Settings.HistoryLimit = (int)HistoryLimitSlider.Value;
    }

    private void SaveIgnoreApps()
    {
        _app.Settings.IgnoredAppsInput = IgnoreAppsBox.Text;
        BuildRecentAppChips();
    }

    private void OnIgnoreAppsChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }
        SaveIgnoreApps();
    }
}
