using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using Xunit;

namespace SkyPaste.Tests;

public sealed class ClipboardSourceAppTests
{
    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\MicrosoftWindows.CrossDevice_1.26101.77.0_x64__cw5n1h2txyewy\CrossDeviceService.exe", true)]
    [InlineData(@"C:\Program Files\WindowsApps\MicrosoftWindows.CrossDevice_2.0.0.0_arm64__cw5n1h2txyewy\CrossDeviceService.exe", true)]
    [InlineData(@"C:\OtherApp\CrossDeviceService.exe", false)]
    [InlineData(@"C:\OtherApp\MicrosoftWindows.CrossDevice_2.0.0.0_arm64__cw5n1h2txyewy\CrossDeviceService.exe", false)]
    [InlineData(null, false)]
    public void CrossDeviceClipboardUsesPhoneLabelOnlyForWindowsPackage(string? path, bool isPhoneClipboard)
    {
        var source = new ClipboardSourceApp("crossdeviceservice.exe", "CrossDeviceService", path);

        Assert.Equal(isPhoneClipboard, source.IsPhoneClipboard);
        Assert.Equal(isPhoneClipboard ? L10n.T("clipboard.source.phone_link") : source.Name, source.DisplayName);
    }
}
