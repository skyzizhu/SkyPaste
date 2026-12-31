using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;

namespace SkyPaste.Views.Controls;

internal static class NoteButton
{
    // List rows already rebuild on store changes. Only persistent preview headers need a subscription.
    public static Button Create(App app, ClipboardItem item, bool row = false)
    {
        var content = new DockPanel();
        var icon = new TextBlock { Text = "\uE70B", Margin = new Thickness(0, 0, 5, 0),
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "GlyphFont");
        content.Children.Add(icon);
        var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(label);
        var button = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, row ? 3 : 0, 0, 0),
            Padding = row ? new Thickness(0) : new Thickness(9, 4, 9, 4),
            MinHeight = row ? 17 : 28, BorderThickness = new Thickness(0)
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "CapsuleButton");
        button.SetResourceReference(Control.ForegroundProperty, "AccentTextBrush");
        if (row) button.Background = Brushes.Transparent;
        else button.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
        var fingerprint = item.Fingerprint;
        void Refresh()
        {
            if (!button.Dispatcher.CheckAccess())
            {
                button.Dispatcher.BeginInvoke(Refresh);
                return;
            }
            var live = app.Store.FindByContent(fingerprint);
            button.Visibility = live == null ? Visibility.Collapsed : Visibility.Visible;
            if (live != null) Display(live);
        }
        void Display(ClipboardItem live)
        {
            var empty = live.Note.Length == 0;
            var action = L10n.T(empty ? "note.add" : "note.edit");
            label.Text = empty ? action : live.NoteSummary;
            button.ToolTip = new TextBlock { Text = empty ? action : live.Note, MaxWidth = 390,
                MaxHeight = 280, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
            AutomationProperties.SetName(button, action);
            AutomationProperties.SetHelpText(button, live.Note);
        }
        Display(item);
        if (!row)
        {
            button.Loaded += (_, _) =>
            {
                app.Store.ItemsChanged += Refresh;
                L10n.LanguageChanged += Refresh;
                Refresh();
            };
            button.Unloaded += (_, _) =>
            {
                app.Store.ItemsChanged -= Refresh;
                L10n.LanguageChanged -= Refresh;
            };
        }
        button.Click += (_, _) => NoteEditorWindow.Edit(app, button, fingerprint);
        return button;
    }
}
