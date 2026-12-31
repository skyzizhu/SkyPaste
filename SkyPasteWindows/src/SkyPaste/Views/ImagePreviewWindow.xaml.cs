using System.Windows;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Services;
using SkyPaste.Views.Controls;

namespace SkyPaste;

public partial class ImagePreviewWindow : Window
{
    public ImagePreviewWindow(App app, ClipboardItem item)
    {
        InitializeComponent();
        Title = L10n.T("preview.title");
        Width = 1000;
        Height = 700;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var workspace = new ImagePreviewWorkspace(app, item);
        workspace.AttachWindow(this);
        Content = workspace;
        L10n.LanguageChanged += ApplyLocalization;
        Closed += (_, _) => L10n.LanguageChanged -= ApplyLocalization;

        SourceInitialized += (_, _) => WindowEffectsService.EnableRoundedCorners(this);
        WindowWorkArea.Track(this);
        WindowCloseShortcut.Enable(this, workspace.CancelAnnotationGesture);
    }

    private void ApplyLocalization() => Title = L10n.T("preview.title");
}
