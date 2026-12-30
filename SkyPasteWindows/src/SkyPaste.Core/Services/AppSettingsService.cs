using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SkyPaste.Core.Models;

namespace SkyPaste.Core.Services;

public enum AppAppearanceMode
{
    System,
    Light,
    Dark,
}

public sealed record ClipboardHotKey(string Key, bool Ctrl, bool Shift, bool Alt, bool Win)
{
    public static ClipboardHotKey DefaultTray { get; } = new("Z", true, false, true, false);
    public bool HasModifier => Ctrl || Shift || Alt || Win;
    public string DisplayText => string.Join("+", new[] { Ctrl ? "Ctrl" : null, Shift ? "Shift" : null,
        Alt ? "Alt" : null, Win ? "Win" : null, Key }.OfType<string>());
}

/// <summary>
/// Port of macOS AppSettings (UserDefaults settings.* keys) to a JSON file at
/// %APPDATA%\SkyPaste\settings.json. Change events mirror the macOS notification names.
/// </summary>
public sealed class AppSettingsService : INotifyPropertyChanged
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly string[] RemovedPairingKeys =
    [
        "LanSyncEnabled", "LanSyncUploadEnabled", "LanSyncReceiveEnabled", "LanSyncPort",
        "LanSyncToken", "DeviceName", "LanSyncHintShown",
    ];

    private readonly object _saveLock = new();

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SkyPaste");

    public string FilePath { get; }

    public AppSettingsService(string? directory = null)
    {
        var dir = directory ?? DefaultDirectory;
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, "settings.json");
        Load();
    }

    // ---- stored properties ----------------------------------------------

    private int _historyLimit = 200;
    public int HistoryLimit
    {
        get => _historyLimit;
        set
        {
            var clamped = ClampHistoryLimit(value);
            if (Set(ref _historyLimit, clamped, nameof(HistoryLimit)))
            {
                HistoryLimitChanged?.Invoke();
                Save();
            }
        }
    }

    private string _hotKeyKey = "V";
    public string HotKeyKey
    {
        get => _hotKeyKey;
        set => SetAndSave(ref _hotKeyKey, NormalizeKey(value), nameof(HotKeyKey), HotKeySettingsChanged);
    }

    private bool _hotKeyCtrl = true;
    public bool HotKeyCtrl
    {
        get => _hotKeyCtrl;
        set => SetAndSave(ref _hotKeyCtrl, value, nameof(HotKeyCtrl), HotKeySettingsChanged);
    }

    private bool _hotKeyShift = true;
    public bool HotKeyShift
    {
        get => _hotKeyShift;
        set => SetAndSave(ref _hotKeyShift, value, nameof(HotKeyShift), HotKeySettingsChanged);
    }

    private bool _hotKeyAlt;
    public bool HotKeyAlt
    {
        get => _hotKeyAlt;
        set => SetAndSave(ref _hotKeyAlt, value, nameof(HotKeyAlt), HotKeySettingsChanged);
    }

    private bool _hotKeyWin;
    public bool HotKeyWin
    {
        get => _hotKeyWin;
        set => SetAndSave(ref _hotKeyWin, value, nameof(HotKeyWin), HotKeySettingsChanged);
    }

    private string _ignoredAppsInput = string.Empty;
    private ClipboardHotKey _trayHotKey = ClipboardHotKey.DefaultTray;
    public ClipboardHotKey TrayHotKey
    {
        get => _trayHotKey;
        set => SetAndSave(ref _trayHotKey, NormalizeTrayHotKey(value), nameof(TrayHotKey), HotKeySettingsChanged);
    }

    private static ClipboardHotKey NormalizeTrayHotKey(ClipboardHotKey? value) =>
        value is { Key.Length: 1 } && char.ToUpperInvariant(value.Key[0]) is >= 'A' and <= 'Z'
            ? value with { Key = value.Key.ToUpperInvariant() }
            : ClipboardHotKey.DefaultTray;
    public string IgnoredAppsInput
    {
        get => _ignoredAppsInput;
        set => SetAndSave(ref _ignoredAppsInput, value, nameof(IgnoredAppsInput));
    }

    private bool _launchAtLogin = true;
    public bool LaunchAtLogin
    {
        get => _launchAtLogin;
        set => SetAndSave(ref _launchAtLogin, value, nameof(LaunchAtLogin));
    }

    private bool _autoPasteEnabled;
    public bool AutoPasteEnabled
    {
        get => _autoPasteEnabled;
        set => SetAndSave(ref _autoPasteEnabled, value, nameof(AutoPasteEnabled));
    }

    private bool _capturePaused;
    public bool CapturePaused
    {
        get => _capturePaused;
        set => SetAndSave(ref _capturePaused, value, nameof(CapturePaused));
    }

    private bool _privacyFilteringEnabled;
    public bool PrivacyFilteringEnabled
    {
        get => _privacyFilteringEnabled;
        set => SetAndSave(ref _privacyFilteringEnabled, value, nameof(PrivacyFilteringEnabled));
    }

    private bool _capturePhoneClipboard = true;
    public bool CapturePhoneClipboard
    {
        get => _capturePhoneClipboard;
        set => SetAndSave(ref _capturePhoneClipboard, value, nameof(CapturePhoneClipboard));
    }

    private string _languageCode = "system";
    public string LanguageCode
    {
        get => _languageCode;
        set => SetAndSave(ref _languageCode, NormalizeLanguage(value), nameof(LanguageCode), LanguageSettingsChanged);
    }

    private string _panelPosition = "center";
    public string PanelPosition
    {
        get => _panelPosition;
        set => SetAndSave(ref _panelPosition, NormalizePanelPosition(value), nameof(PanelPosition));
    }

    public sealed record PanelLocation(int X, int Y);

    private PanelLocation? _lastPanelLocation;
    public PanelLocation? LastPanelLocation
    {
        get => _lastPanelLocation;
        set => SetAndSave(ref _lastPanelLocation, value, nameof(LastPanelLocation));
    }

    private string _appearanceMode = "system";
    public string AppearanceMode
    {
        get => _appearanceMode;
        set => SetAndSave(ref _appearanceMode, NormalizeAppearance(value), nameof(AppearanceMode), AppearanceSettingsChanged);
    }

    private List<string> _filterOrder = new();
    public IReadOnlyList<string> FilterOrder
    {
        get => _filterOrder;
        set
        {
            var normalized = ClipboardFilterExtensions
                .NormalizeReorderableOrder(value.Select(f => Enum.TryParse<ClipboardFilter>(f, out var parsed) ? parsed : ClipboardFilter.All))
                .Select(f => f.ToString())
                .ToList();
            if (Set(ref _filterOrder, normalized, nameof(FilterOrder)))
            {
                FilterOrderSettingsChanged?.Invoke();
                Save();
            }
        }
    }

    // ---- derived helpers --------------------------------------------------

    public static int ClampHistoryLimit(int value)
    {
        if (value <= 0)
        {
            return 200;
        }
        return Math.Clamp(value, 20, 1000);
    }

    private static string NormalizeKey(string value)
    {
        var c = (value ?? "V").Trim().ToUpperInvariant();
        return c.Length == 1 && c[0] is >= 'A' and <= 'Z' ? c : "V";
    }

    private static string NormalizeLanguage(string value) =>
        value is "en" or "zh-Hans" or "zh-Hant" or "ja" or "ko" or "fr" ? value : "system";

    private static string NormalizeAppearance(string value) =>
        value is "light" or "dark" ? value : "system";

    private static string NormalizePanelPosition(string value) =>
        value is "cursor" or "remember" ? value : "center";

    public AppAppearanceMode Appearance => AppearanceMode switch
    {
        "light" => AppAppearanceMode.Light,
        "dark" => AppAppearanceMode.Dark,
        _ => AppAppearanceMode.System,
    };

    /// <summary>Ignored apps parsed from comma/newline separated input, folded for matching.</summary>
    public HashSet<string> IgnoredApps =>
        IgnoredAppsInput
            .Split(['\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.Trim().ToLowerInvariant())
            .Where(s => s.Length > 0)
            .ToHashSet();

    public ClipboardHotKey MainPanelHotKey => new(HotKeyKey, HotKeyCtrl, HotKeyShift, HotKeyAlt, HotKeyWin);
    public bool HasHotKeyModifier => MainPanelHotKey.HasModifier;

    public string HotKeyDisplayText => MainPanelHotKey.DisplayText;

    // ---- events -----------------------------------------------------------

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? HotKeySettingsChanged;
    public event Action? LanguageSettingsChanged;
    public event Action? AppearanceSettingsChanged;
    public event Action? FilterOrderSettingsChanged;
    public event Action? HistoryLimitChanged;

    private bool Set<T>(ref T field, T value, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    private void SetAndSave<T>(ref T field, T value, string propertyName, Action? extraEvent = null)
    {
        if (!Set(ref field, value, propertyName))
        {
            return;
        }
        extraEvent?.Invoke();
        Save();
    }

    // ---- persistence ------------------------------------------------------

    private void Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }
            JsonObject? settings;
            using (var stream = File.OpenRead(FilePath))
            {
                settings = JsonNode.Parse(stream) as JsonObject;
            }
            if (settings is null || settings.Deserialize<SettingsDto>(SerializerOptions) is not { } doc)
            {
                return;
            }
            _historyLimit = ClampHistoryLimit(doc.HistoryLimit);
            _hotKeyKey = NormalizeKey(doc.HotKeyKey);
            _hotKeyCtrl = doc.HotKeyCtrl;
            _hotKeyShift = doc.HotKeyShift;
            _hotKeyAlt = doc.HotKeyAlt;
            _hotKeyWin = doc.HotKeyWin;
            _trayHotKey = NormalizeTrayHotKey(doc.TrayHotKey);
            _ignoredAppsInput = doc.IgnoredAppsInput ?? string.Empty;
            _launchAtLogin = doc.LaunchAtLogin;
            _autoPasteEnabled = doc.AutoPasteEnabled;
            _capturePaused = doc.CapturePaused;
            _privacyFilteringEnabled = doc.PrivacyFilteringEnabled;
            _capturePhoneClipboard = doc.CapturePhoneClipboard;
            _languageCode = NormalizeLanguage(doc.LanguageCode);
            _appearanceMode = NormalizeAppearance(doc.AppearanceMode);
            _panelPosition = NormalizePanelPosition(doc.PanelPosition);
            _lastPanelLocation = doc.LastPanelLocation;
            _filterOrder = (doc.FilterOrder ?? new List<string>()).ToList();

            // Drop the retired pairing credentials without changing the rest of the file.
            var removedPairingSettings = false;
            foreach (var key in RemovedPairingKeys)
            {
                removedPairingSettings |= settings.Remove(key);
            }
            if (removedPairingSettings)
            {
                WriteSettings(settings);
            }
        }
        catch (Exception)
        {
            // Corrupt settings file: start with defaults rather than crashing.
        }
    }

    public void Save()
    {
        lock (_saveLock)
        {
            try
            {
                var dto = new SettingsDto
                {
                    HistoryLimit = _historyLimit,
                    HotKeyKey = _hotKeyKey,
                    HotKeyCtrl = _hotKeyCtrl,
                    HotKeyShift = _hotKeyShift,
                    HotKeyAlt = _hotKeyAlt,
                    HotKeyWin = _hotKeyWin,
                    TrayHotKey = _trayHotKey,
                    IgnoredAppsInput = _ignoredAppsInput,
                    LaunchAtLogin = _launchAtLogin,
                    AutoPasteEnabled = _autoPasteEnabled,
                    CapturePaused = _capturePaused,
                    PrivacyFilteringEnabled = _privacyFilteringEnabled,
                    CapturePhoneClipboard = _capturePhoneClipboard,
                    LanguageCode = _languageCode,
                    AppearanceMode = _appearanceMode,
                    PanelPosition = _panelPosition,
                    LastPanelLocation = _lastPanelLocation,
                    FilterOrder = _filterOrder,
                };
                WriteSettings(dto);
            }
            catch (IOException)
            {
                // Best-effort persistence; transient IO errors are ignored.
            }
        }
    }

    private void WriteSettings<T>(T settings)
    {
        var temporaryPath = FilePath + ".tmp";
        using (var stream = File.Create(temporaryPath))
        {
            JsonSerializer.Serialize(stream, settings, SerializerOptions);
        }
        File.Move(temporaryPath, FilePath, overwrite: true);
    }

    private sealed class SettingsDto
    {
        public int HistoryLimit { get; set; } = 200;
        public string HotKeyKey { get; set; } = "V";
        public bool HotKeyCtrl { get; set; } = true;
        public bool HotKeyShift { get; set; } = true;
        public bool HotKeyAlt { get; set; }
        public bool HotKeyWin { get; set; }
        public ClipboardHotKey? TrayHotKey { get; set; }
        public string? IgnoredAppsInput { get; set; }
        public bool LaunchAtLogin { get; set; } = true;
        public bool AutoPasteEnabled { get; set; }
        public bool CapturePaused { get; set; }
        public bool PrivacyFilteringEnabled { get; set; }
        public bool CapturePhoneClipboard { get; set; } = true;
        public string LanguageCode { get; set; } = "system";
        public string AppearanceMode { get; set; } = "system";
        public string PanelPosition { get; set; } = "center";
        public PanelLocation? LastPanelLocation { get; set; }
        public List<string>? FilterOrder { get; set; }
    }
}
