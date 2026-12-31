using System.Text.Json;
using SkyPaste.Core.Services;
using Xunit;

namespace SkyPaste.Tests;

public class AppSettingsServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "skypaste-settings-" + Guid.NewGuid().ToString("N"));

    public AppSettingsService MakeSettings() => new(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void DefaultsMatchWindowsApp()
    {
        var settings = MakeSettings();
        Assert.Equal(200, settings.HistoryLimit);
        Assert.Equal("V", settings.HotKeyKey);
        Assert.True(settings.HotKeyCtrl);
        Assert.True(settings.HotKeyShift);
        Assert.False(settings.HotKeyAlt);
        Assert.Equal("Ctrl+Alt+Z", settings.TrayHotKey.DisplayText);
        Assert.True(settings.LaunchAtLogin);
        Assert.False(settings.AutoPasteEnabled);
        Assert.False(settings.PrivacyFilteringEnabled);
        Assert.True(settings.CapturePhoneClipboard);
        Assert.Equal("system", settings.LanguageCode);
        Assert.Equal("system", settings.AppearanceMode);
        Assert.Equal("center", settings.PanelPosition);
    }

    [Fact]
    public void TrayShortcutPersistsIndependentlyOfTheMainPanel()
    {
        var settings = MakeSettings();
        settings.TrayHotKey = new ClipboardHotKey("k", true, true, false, false);
        var reopened = MakeSettings();
        Assert.Equal("Ctrl+Shift+K", reopened.TrayHotKey.DisplayText);
        Assert.Equal("Ctrl+Shift+V", reopened.HotKeyDisplayText);
    }

    [Fact]
    public void MissingAutoPasteSettingDefaultsToOff()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), """{"HistoryLimit":80}""");

        var settings = MakeSettings();
        Assert.Equal(80, settings.HistoryLimit);
        Assert.False(settings.AutoPasteEnabled);
        Assert.True(settings.CapturePhoneClipboard);
    }

    [Fact]
    public void LoadingOldSettingsRemovesOnlyTheRetiredPairingFields()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, """
            {
              "HistoryLimit": 80,
              "LanguageCode": "zh-Hans",
              "FutureSetting": true,
              "LanSyncEnabled": true,
              "LanSyncUploadEnabled": true,
              "LanSyncReceiveEnabled": true,
              "LanSyncPort": 27000,
              "LanSyncToken": "old-test-token",
              "DeviceName": "Old Device",
              "LanSyncHintShown": true
            }
            """);

        var settings = MakeSettings();
        Assert.Equal(80, settings.HistoryLimit);
        Assert.Equal("zh-Hans", settings.LanguageCode);
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(new[] { "FutureSetting", "HistoryLimit", "LanguageCode" },
            saved.RootElement.EnumerateObject().Select(property => property.Name).Order());
        Assert.True(saved.RootElement.GetProperty("FutureSetting").GetBoolean());
    }

    [Fact]
    public void HistoryLimitClamped()
    {
        Assert.Equal(20, AppSettingsService.ClampHistoryLimit(1));
        Assert.Equal(200, AppSettingsService.ClampHistoryLimit(0));
        Assert.Equal(1000, AppSettingsService.ClampHistoryLimit(5000));
        Assert.Equal(60, AppSettingsService.ClampHistoryLimit(60));
    }

    [Fact]
    public void PanelPositionNormalized()
    {
        var settings = MakeSettings();
        settings.PanelPosition = "cursor";
        Assert.Equal("cursor", settings.PanelPosition);
        settings.PanelPosition = "remember";
        Assert.Equal("remember", settings.PanelPosition);
        settings.PanelPosition = "bogus";
        Assert.Equal("center", settings.PanelPosition);
    }

    [Fact]
    public void RoundTripPersists()
    {
        var settings = MakeSettings();
        settings.HistoryLimit = 500;
        settings.PanelPosition = "cursor";
        settings.LanguageCode = "zh-Hans";
        settings.AppearanceMode = "dark";
        settings.AutoPasteEnabled = true;
        settings.CapturePhoneClipboard = false;
        settings.HotKeyKey = "P";
        settings.HotKeyAlt = true;
        settings.HotKeyCtrl = false;
        settings.IgnoredAppsInput = "notepad, 1password.exe";
        settings.FilterOrder = new List<string> { "Url", "Text" };

        var reopened = new AppSettingsService(_directory);
        Assert.Equal(500, reopened.HistoryLimit);
        Assert.Equal("cursor", reopened.PanelPosition);
        Assert.Equal("zh-Hans", reopened.LanguageCode);
        Assert.Equal("dark", reopened.AppearanceMode);
        Assert.True(reopened.AutoPasteEnabled);
        Assert.False(reopened.CapturePhoneClipboard);
        Assert.Equal("P", reopened.HotKeyKey);
        Assert.False(reopened.HotKeyCtrl);
        Assert.True(reopened.HotKeyAlt);
        Assert.Equal("notepad, 1password.exe", reopened.IgnoredAppsInput);
    }

    [Fact]
    public void FilterOrderNormalizedOnSet()
    {
        var settings = MakeSettings();
        settings.FilterOrder = new List<string> { "Url", "Url", "All", "Favorites", "Text" };
        // Only All is fixed. Keep Favorites in the user's chosen position.
        Assert.Equal(new[] { "Url", "Favorites", "Text", "Image", "File", "Folder", "Code", "Email" },
            settings.FilterOrder);
        Assert.Equal(settings.FilterOrder, new AppSettingsService(_directory).FilterOrder);
    }

    [Fact]
    public void FavoritesCanMoveToFrontAndResetToLast()
    {
        var settings = MakeSettings();
        settings.FilterOrder = ["Favorites", "Text", "Favorites"];
        var reopened = new AppSettingsService(_directory);
        Assert.Equal("Favorites", reopened.FilterOrder[0]);
        Assert.Single(reopened.FilterOrder, name => name == "Favorites");
        reopened.FilterOrder = [];
        Assert.Equal("Favorites", new AppSettingsService(_directory).FilterOrder[^1]);
    }

    [Fact]
    public void HotKeyDisplayText()
    {
        var settings = MakeSettings();
        Assert.Equal("Ctrl+Shift+V", settings.HotKeyDisplayText);
        settings.HotKeyCtrl = false;
        settings.HotKeyAlt = true;
        settings.HotKeyKey = "K";
        Assert.Equal("Shift+Alt+K", settings.HotKeyDisplayText);
    }

    [Fact]
    public void IgnoredAppsParsing()
    {
        var settings = MakeSettings();
        settings.IgnoredAppsInput = "Notepad.exe, \n  1password  ,";
        Assert.Equal(new HashSet<string> { "notepad.exe", "1password" }, settings.IgnoredApps);
    }

    [Fact]
    public void CorruptSettingsFileFallsBackToDefaults()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), "{ not valid json !!");
        var settings = new AppSettingsService(_directory);
        Assert.Equal(200, settings.HistoryLimit);
        Assert.Equal("system", settings.LanguageCode);
    }
}
