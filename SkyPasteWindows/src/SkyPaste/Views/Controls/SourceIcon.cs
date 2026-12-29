using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using SkyPaste.Core.Core;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Services;

namespace SkyPaste.Views.Controls;

internal static class SourceIcon
{
    internal const string AllAppsGlyph = "\uE8A9";
    internal const string DeviceGlyph = "\uE717";
    internal const string DesktopGlyph = "\uE7F4";

    private static readonly Geometry PhoneOutline = Geometry.Parse(
        "M4,1 H10 A1.5,1.5 0 0 1 11.5,2.5 V11.5 A1.5,1.5 0 0 1 10,13 H4 A1.5,1.5 0 0 1 2.5,11.5 V2.5 A1.5,1.5 0 0 1 4,1 Z M6,11 H8");

    internal static FrameworkElement Create(ClipboardSourceAppOption? app, double size, string fallbackGlyph)
    {
        if (app?.IsPhoneClipboard == true)
        {
            app = null;
            fallbackGlyph = DeviceGlyph;
        }
        var host = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        if (app is null && fallbackGlyph == DeviceGlyph)
        {
            var phone = new System.Windows.Shapes.Path
            {
                Data = PhoneOutline,
                StrokeThickness = 1.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            phone.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Text.Secondary");
            host.Children.Add(new Viewbox
            {
                Stretch = Stretch.Uniform,
                Margin = new Thickness(1),
                Child = phone,
            });
            return host;
        }
        var fallback = new TextBlock
        {
            FontSize = size - 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (app is not null && !string.IsNullOrWhiteSpace(app.Name))
        {
            fallback.Text = StringInfo.GetNextTextElement(app.Name.TrimStart()).ToUpperInvariant();
            fallback.FontSize = size * 0.65;
            fallback.FontWeight = FontWeights.SemiBold;
            var background = new Border { CornerRadius = new CornerRadius(4) };
            background.SetResourceReference(Border.BackgroundProperty, "Row.Hover");
            host.Children.Add(background);
        }
        else
        {
            fallback.Text = fallbackGlyph;
            fallback.SetResourceReference(TextBlock.FontFamilyProperty, "GlyphFont");
        }
        host.Children.Add(fallback);
        if (app is not null)
        {
            host.Loaded += Load;
        }
        return host;

        async void Load(object sender, RoutedEventArgs args)
        {
            host.Loaded -= Load;
            try
            {
                var icon = await FileIconProvider.GetApplicationIconAsync(app!);
                if (icon is not null)
                {
                    host.Children.Clear();
                    var cornerRadius = size * 0.22;
                    host.Children.Add(new Image
                    {
                        Source = icon,
                        Width = size,
                        Height = size,
                        Stretch = Stretch.Uniform,
                        Clip = new RectangleGeometry(new Rect(0, 0, size, size), cornerRadius, cornerRadius),
                    });
                }
            }
            catch (Exception error)
            {
                App.UiLog($"Source app icon unavailable: {error.GetType().Name}");
            }
        }
    }

    internal static FrameworkElement CreatePreviewLabel(ClipboardItem item)
    {
        var app = !item.Source.IsDeviceSynced() && item.SourceApp is { } source
            ? new ClipboardSourceAppOption(source.ProcessId, source.Name, source.ExecutablePath)
            : null;
        var label = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        var icon = Create(app, 14, item.Source.IsDeviceSynced() ? DeviceGlyph : DesktopGlyph);
        icon.SetResourceReference(TextElement.ForegroundProperty, "Text.Secondary");
        icon.Margin = new Thickness(0, 0, 5, 0);
        label.Children.Add(icon);

        var sourceName = item.SourceApp?.DisplayName ?? item.DeviceName ?? item.Source.BadgeText();
        if (item.DesktopPlatformLabel is { } platform) sourceName = $"{platform} · {sourceName}";
        var text = new TextBlock
        {
            Text = $"{L10n.T("preview.source_label")} {sourceName}",
            ToolTip = sourceName,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        text.SetResourceReference(TextElement.ForegroundProperty, "Text.Secondary");
        label.Children.Add(text);
        return label;
    }
}
