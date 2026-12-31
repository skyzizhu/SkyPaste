using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Core.Services;
using SkyPaste.Services;

namespace SkyPaste;

public partial class NoteEditorWindow : Window
{
    private readonly ClipboardStore _store;
    private readonly string _fingerprint;
    private readonly string _original;
    private bool _confirming;

    private NoteEditorWindow(ClipboardStore store, ClipboardItem item)
    {
        _store = store;
        _fingerprint = item.Fingerprint;
        _original = item.Note;
        InitializeComponent();
        Title = L10n.T(_original.Length == 0 ? "note.add" : "note.edit");
        ItemTitle.Text = item.Title.ReplaceLineEndings(" ");
        Draft.Text = _original;
        System.Windows.Automation.AutomationProperties.SetName(Draft, Title);
        CancelButton.Content = L10n.T("menu.cancel");
        DeleteButton.Content = L10n.T("note.delete");
        SetConfirming(false);
        WindowWorkArea.Track(this);
        Loaded += (_, _) =>
        {
            WindowEffectsService.EnableRoundedCorners(this);
            Draft.Focus();
            Draft.CaretIndex = Draft.Text.Length;
        };
    }

    internal static void Edit(App app, FrameworkElement source, string fingerprint)
    {
        var owner = GetWindow(source);
        if (owner is null || !owner.IsVisible) return;
        var item = app.Store.FindByContent(fingerprint);
        if (item is null)
        {
            app.Toast.Show(L10n.T("note.missing"));
            return;
        }
        void ShowEditor() => new NoteEditorWindow(app.Store, item) { Owner = owner }.ShowDialog();
        if (owner is TrayPopoverWindow tray) tray.RunDialog(ShowEditor);
        else ShowEditor();
    }

    private void SetConfirming(bool value)
    {
        _confirming = value;
        Heading.Text = value ? L10n.T("note.confirm_delete") : Title;
        Draft.IsReadOnly = value;
        DeleteButton.Visibility = !value && _original.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ErrorLabel.Visibility = Visibility.Collapsed;
        SaveButton.Content = L10n.T(value ? "note.delete" : "note.save");
        SaveButton.SetResourceReference(StyleProperty, value ? "CapsuleButton" : "PrimaryButton");
        if (value) SaveButton.SetResourceReference(ForegroundProperty, "Danger");
        else SaveButton.ClearValue(ForegroundProperty);
        UpdateSave();
    }

    private void UpdateSave()
    {
        var text = Draft.Text.Trim();
        SaveButton.IsEnabled = _confirming || (text.Length > 0 && text != _original);
    }

    private void OnDraftChanged(object sender, TextChangedEventArgs e)
    {
        if (SaveButton != null) UpdateSave();
    }

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape || WindowCloseShortcut.IsPressed(e))
        {
            e.Handled = true;
            OnCancel(sender, e);
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && !_confirming)
        {
            e.Handled = true;
            if (SaveButton.IsEnabled) OnSave(sender, e);
        }
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        SetConfirming(true);
        CancelButton.Focus();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (!_confirming) { Close(); return; }
        SetConfirming(false);
        Draft.Focus();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var result = _store.UpdateNote(_fingerprint, _original, _confirming ? "" : Draft.Text);
        if (result == ClipboardStore.NoteResult.Saved) { DialogResult = true; return; }
        ErrorLabel.Text = L10n.T(result switch
        {
            ClipboardStore.NoteResult.Missing => "note.missing",
            ClipboardStore.NoteResult.Changed => "note.changed",
            _ => "note.failed"
        });
        ErrorLabel.Visibility = Visibility.Visible;
    }
}
