using System.Collections;
using System.Drawing;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Services;
using Xunit;

namespace SkyPaste.Tests;

public class PresentationTests
{
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("ko")]
    [InlineData("ja")]
    public void ResourcesAreCompleteWithoutEnglishFallback(string language)
    {
        var manager = new ResourceManager("SkyPaste.Core.Localization.Strings", typeof(L10n).Assembly);
        Dictionary<string, string> Read(CultureInfo culture)
        {
            var set = manager.GetResourceSet(culture, true, false);
            Assert.NotNull(set);
            return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        }

        var english = Read(CultureInfo.InvariantCulture);
        var localized = Read(CultureInfo.GetCultureInfo(language));
        Assert.Equal(english.Keys.Order(), localized.Keys.Order());
        foreach (var (key, value) in localized)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), $"{language}: {key}");
            Assert.Equal(Arguments(english[key]), Arguments(value));
        }

        static IEnumerable<string> Arguments(string value) =>
            Regex.Matches(L10n.ConvertPrintfFormat(value), @"\{\d+\}").Select(m => m.Value).Order();
    }

    [Fact]
    public void BothThemesProvideMatchingResourcesAndReadableLabels()
    {
        XName key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
        Dictionary<string, XElement> Read(string theme) =>
            XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Themes", $"Theme.{theme}.xaml"))
                .Root!.Elements().ToDictionary(e => e.Attribute(key)!.Value);

        var light = Read("Light");
        var dark = Read("Dark");
        Assert.Equal(light.Keys.Order(), dark.Keys.Order());
        foreach (var theme in new[] { light, dark })
        {
            void Check(string foreground, string background)
            {
                var a = Luminance(theme[foreground].Attribute("Color")!.Value);
                var b = Luminance(theme[background].Attribute("Color")!.Value);
                var ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
                Assert.True(ratio >= 4.5, $"{foreground} on {background}: {ratio:F2}");
            }
            foreach (var surface in new[] { "Window.Background", "SectionCard.Background", "Row.Selected.Background", "Row.Hover" })
            {
                foreach (var text in new[] { "Text.Primary", "Text.Secondary", "AccentTextBrush", "Danger", "Favorite" })
                    Check(text, surface);
            }
            Check("AccentTextBrush", "AccentSoftBrush");
            Check("Chip.Selected.Foreground", "Chip.Selected.Background");
            Check("Text.OnAccent", "AccentBrush");
        }
    }

    private static double Luminance(string hex)
    {
        Assert.Equal(7, hex.Length);
        double Component(int start)
        {
            var value = Convert.ToByte(hex.Substring(start, 2), 16) / 255.0;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        return .2126 * Component(1) + .7152 * Component(3) + .0722 * Component(5);
    }

    [Theory]
    [InlineData(1, 880, 660)]
    [InlineData(1.25, 1100, 825)]
    [InlineData(1.5, 1320, 990)]
    [InlineData(2, 1760, 1000)]
    public void PanelFitsAboveTaskbarOnLeftHandMonitor(double scale, int width, int height)
    {
        var work = new Rectangle(-1920, -100, 1920, 1000);
        var desired = new Size((int)(880 * scale), (int)(660 * scale));
        var saved = WindowPlacement.Fit(work, desired, new Point(3500, 900));
        Assert.Equal(new Rectangle(-width, 900 - height, width, height), saved);
        var centered = WindowPlacement.Fit(work, desired);
        Assert.Equal(new Point(-960 - width / 2, -100 + (1000 - height) / 2), centered.Location);
        Assert.Equal(work, WindowPlacement.Fit(work, new Size(2400, 1600)));
    }
}
