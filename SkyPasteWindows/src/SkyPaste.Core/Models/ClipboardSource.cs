namespace SkyPaste.Core.Models;

/// <summary>Where a clipboard item came from. Mirrors macOS ClipboardSource (cloudKit merged into LanDevice).</summary>
public enum ClipboardSource
{
    Local = 0,
    LanDevice = 1,
    DesktopDevice = 2,
}

public static class ClipboardSourceExtensions
{
    public static bool IsDeviceSynced(this ClipboardSource source) => source == ClipboardSource.LanDevice;

    public static string? DeviceIconGlyph(this ClipboardSource source) =>
        source switch
        {
            ClipboardSource.LanDevice => "\uD83D\uDCF1", // phone emoji fallback; UI replaces with vector
            _ => null,
        };

    public static string BadgeText(this ClipboardSource source) =>
        source switch
        {
            ClipboardSource.Local => SkyPaste.Core.Localization.L10n.T("preview.source_local"),
            ClipboardSource.LanDevice => SkyPaste.Core.Localization.L10n.T("clipboard.source.device"),
            ClipboardSource.DesktopDevice => SkyPaste.Core.Localization.L10n.T("clipboard.source.desktop"),
            _ => string.Empty,
        };

    public static IReadOnlyList<string> SearchKeywords(this ClipboardSource source) =>
        source switch
        {
            ClipboardSource.Local => new[] { "local", "mac", "this mac", "pc", "本机", "本地", "这台电脑" },
            ClipboardSource.LanDevice => new[] { "phone", "iphone", "universal", "universal clipboard", "手机", "iphone 剪贴板", "通用剪贴板", "icloud", "cloud", "sync", "云", "云同步", "icloud sync", "lan", "device", "局域网", "设备", "同步" },
            ClipboardSource.DesktopDevice => new[] { "desktop", "lan", "device", "电脑", "局域网", "同步" },
            _ => Array.Empty<string>(),
        };
}

/// <summary>Bundle/process identity of the app that produced a local clipboard item.</summary>
public sealed record ClipboardSourceApp(string ProcessId, string Name, string? ExecutablePath = null)
{
    public bool IsPhoneClipboard => IsPhoneClipboardProcess(ProcessId, ExecutablePath);

    public string DisplayName => DisplayNameFor(ProcessId, Name, ExecutablePath);

    public static string DisplayNameFor(string processId, string name, string? executablePath) =>
        IsPhoneClipboardProcess(processId, executablePath)
            ? SkyPaste.Core.Localization.L10n.T("clipboard.source.phone_link")
            : name;

    public static bool IsPhoneClipboardProcess(string processId, string? executablePath)
    {
        if (!string.Equals(processId, "CrossDeviceService.exe", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        var packagePath = Path.GetDirectoryName(executablePath.Replace('\\', '/'));
        var package = Path.GetFileName(packagePath);
        var appsFolder = Path.GetFileName(Path.GetDirectoryName(packagePath));
        return package is not null
            && string.Equals(appsFolder, "WindowsApps", StringComparison.OrdinalIgnoreCase)
            && package.StartsWith("MicrosoftWindows.CrossDevice_", StringComparison.OrdinalIgnoreCase)
            && package.EndsWith("_cw5n1h2txyewy", StringComparison.OrdinalIgnoreCase);
    }
}
