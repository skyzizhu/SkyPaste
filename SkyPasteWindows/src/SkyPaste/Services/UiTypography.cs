using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using SkyPaste.Core.Localization;

namespace SkyPaste.Services;

internal static class UiTypography
{
    // WPF otherwise defaults to en-US, even on a Chinese Windows installation.
    // Keep CJK fallback explicit so adjacent Han characters use the same typeface.
    private static string LocalFont => L10n.Culture.Name.ToLowerInvariant() switch
    {
        "zh-hant" or "zh-tw" or "zh-hk" or "zh-mo" => "Microsoft JhengHei UI",
        "ja" or "ja-jp" => "Yu Gothic UI",
        "ko" or "ko-kr" => "Malgun Gothic",
        _ => "Microsoft YaHei UI",
    };

    public static string TrayMenuFont => L10n.Culture.TwoLetterISOLanguageName is "zh" or "ja" or "ko"
        ? LocalFont : "Segoe UI";

    public static void Refresh()
    {
        if (Application.Current is not { } app) return;
        var fallback = $"{LocalFont}, Global User Interface";
        app.Resources["UiFont"] = new FontFamily($"Segoe UI Variable Text, Segoe UI, {fallback}");
        app.Resources["CodeFont"] = new FontFamily($"Cascadia Mono, Consolas, {fallback}");
        app.Resources["UiLanguage"] = XmlLanguage.GetLanguage(L10n.Culture.IetfLanguageTag);
    }

    public static void ApplyContent(FrameworkElement text, bool isCode)
    {
        text.SetResourceReference(Control.FontFamilyProperty, isCode ? "CodeFont" : "UiFont");
        // Use outline smoothing for body text at fractional DPI. Keep code aligned
        // to the pixel grid, including when the preview switches back to code.
        TextOptions.SetTextFormattingMode(text, isCode ? TextFormattingMode.Display : TextFormattingMode.Ideal);
        TextOptions.SetTextHintingMode(text, isCode ? TextHintingMode.Fixed : TextHintingMode.Animated);
    }

    public static void Apply(Control root)
    {
        root.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        root.SetResourceReference(FrameworkElement.LanguageProperty, "UiLanguage");
        root.UseLayoutRounding = true;
        root.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
    }
}
