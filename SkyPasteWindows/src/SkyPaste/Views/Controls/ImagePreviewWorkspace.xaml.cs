using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkyPaste.Core.Core;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Models;
using SkyPaste.Services;

namespace SkyPaste.Views.Controls;

public partial class ImagePreviewWorkspace : UserControl
{
    private readonly App _app;
    private readonly ClipboardItem _item;
    private readonly ClipboardItem _favoriteTarget;
    private BitmapSource? _source;
    private bool _annotating;
    private AnnotationScene? _scene;
    private ImageTool _tool;
    private int? _selectedText;
    private TextDrag? _textDrag;
    private (TextMark? Mark, double Scale, DrawingImage? Image) _selectionOutline;
    private readonly List<Point> _points = new();
    private readonly List<ImageEdit> _history = new();
    private int _cursor;
    private ImageEdit? _savedEdit;
    private double _fitScale = 1.0;
    private double _zoom = 1.0;
    private AnnotationColor _color = AnnotationColor.Red;
    private double _penWidth = 4;
    private Point? _dragStart;
    private Point? _panPoint;
    private bool _dragImageOut;
    private byte[]? _annotatedPng;

    private enum AnnotationColor { Black, Red, Yellow, Blue, Green }

    private static Color StrokeColor(AnnotationColor color) => color switch
    {
        AnnotationColor.Red => Color.FromRgb(0xE0, 0x45, 0x3A),
        AnnotationColor.Yellow => Color.FromRgb(0xF5, 0xB8, 0x25),
        AnnotationColor.Blue => Color.FromRgb(0x14, 0x6B, 0xF0),
        AnnotationColor.Green => Color.FromRgb(0x1F, 0x9E, 0x8C),
        _ => Color.FromRgb(0x11, 0x11, 0x11),
    };

    public ImagePreviewWorkspace(App app, ClipboardItem item, ClipboardItem? fileItem = null, BitmapSource? bitmap = null)
    {
        InitializeComponent();
        _app = app;
        _item = item;
        if (fileItem is null) NoteHost.Content = NoteButton.Create(app, item);
        _favoriteTarget = fileItem ?? item;
        WorkspaceHeader.Visibility = fileItem is null ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetLabeledBy(PenWidthSlider, PenWidthLabel);
        foreach (var choice in ColorHost.Children.OfType<RadioButton>())
        {
            choice.IsChecked = Equals(choice.Tag, _color.ToString());
            choice.Checked += OnPickColor;
        }
        foreach (var choice in Tools.Children.OfType<RadioButton>())
        {
            choice.IsChecked = Equals(choice.Tag, _tool.ToString());
            choice.Checked += OnSelectTool;
        }
        LoadImage(bitmap ?? ClipboardWriter.DecodeBitmap(_item.Content.ImageData ?? Array.Empty<byte>()));
        ApplyLocalization();
        Loaded += (_, _) =>
        {
            L10n.LanguageChanged += ApplyLocalization;
            ApplyLocalization();
        };
        Unloaded += (_, _) => L10n.LanguageChanged -= ApplyLocalization;
        PreviewScroll.ScrollChanged += (_, args) =>
        {
            if (args.ViewportWidthChange != 0 || args.ViewportHeightChange != 0)
            {
                FitImageToViewport();
            }
        };
        PreviewScroll.LostMouseCapture += (_, _) => ClearPointerGesture();
    }

    private void ApplyLocalization()
    {
        PreviewTitle.Text = L10n.T("preview.title");
        if (WorkspaceHeader.Visibility == Visibility.Visible)
        {
            PreviewSubtitle.Text = $"{FilePreviewSnapshot.FormatSize(_item.Content.OriginalByteCount)} ·";
            PreviewSource.Content = SourceIcon.CreatePreviewLabel(_item);
        }
        CopyButton.Content = L10n.T("menu.copy");
        ShareButton.Content = L10n.T("menu.share");
        OpenImageButton.Content = L10n.T("preview.open_image");
        SaveAsButton.Content = L10n.T("menu.save_as");
        AnnotateButtonLabel.Text = L10n.T(_annotating ? "preview.annotation_done" : "preview.annotate");
        FavoriteButton.Content = L10n.T(_app.Store.IsFavorite(_favoriteTarget) ? "menu.unfavorite" : "menu.favorite");
        UndoLabel.Text = L10n.T("preview.annotation_undo");
        RedoLabel.Text = L10n.T("preview.annotation_redo");
        UndoButton.ToolTip = "Ctrl+Z";
        RedoButton.ToolTip = "Ctrl+Y";
        ClearLabel.Text = L10n.T("preview.annotation_clear");
        foreach (var choice in Tools.Children.OfType<RadioButton>())
            SetControlLabel(choice, ToolKey(Enum.Parse<ImageTool>((string)choice.Tag)));
        SetControlLabel(StampText, "preview.mark_text_hint");
        UpdateTool();
        PreviewText.Text = L10n.T("preview.unavailable");
        SetControlLabel(ZoomOutButton, "preview.zoom_out");
        SetControlLabel(ZoomResetButton, "preview.zoom_reset");
        SetControlLabel(ZoomInButton, "preview.zoom_in");
        foreach (var choice in ColorHost.Children.OfType<RadioButton>())
        {
            SetControlLabel(choice, $"preview.annotation_color_{((string)choice.Tag).ToLowerInvariant()}");
        }
        UpdateZoomLabel();
        UpdateDragHint();
    }

    private static void SetControlLabel(FrameworkElement element, string key)
    {
        var text = L10n.T(key);
        element.ToolTip = text;
        AutomationProperties.SetName(element, text);
    }

    private void LoadImage(BitmapSource? bitmap)
    {
        if (bitmap is null)
        {
            PreviewText.Visibility = Visibility.Visible;
            AnnotateButton.IsEnabled = false;
            return;
        }
        _source = bitmap;
        _scene = new AnnotationScene(bitmap);
        RefreshScene();
        FitImageToViewport();
    }

    // ---- zoom & pan ------------------------------------------------------------------

    private void FitImageToViewport()
    {
        if (_scene is null || PreviewScroll.ViewportWidth <= 0 || PreviewScroll.ViewportHeight <= 0)
        {
            return;
        }
        _fitScale = Math.Min(1, Math.Min(PreviewScroll.ViewportWidth / _scene.Bounds.Width,
            PreviewScroll.ViewportHeight / _scene.Bounds.Height));
        UpdateImageScale();
    }

    private void UpdateImageScale()
    {
        ImageScale.ScaleX = ImageScale.ScaleY = _fitScale * _zoom;
        if (_selectedText != null) ShowTextSelection();
    }

    private void ApplyZoom(double newZoom, Point? anchor = null)
    {
        var before = anchor is Point point && AnnotationHost.ActualWidth > 0 && AnnotationHost.ActualHeight > 0
            ? PreviewScroll.TranslatePoint(point, AnnotationHost)
            : (Point?)null;
        _zoom = Math.Clamp(newZoom, 0.4, 5.0);
        UpdateImageScale();
        UpdateZoomLabel();
        UpdateDragHint();
        if (before is Point imagePoint && anchor is Point target)
        {
            PreviewScroll.UpdateLayout();
            var current = AnnotationHost.TranslatePoint(imagePoint, PreviewScroll);
            PreviewScroll.ScrollToHorizontalOffset(PreviewScroll.HorizontalOffset + current.X - target.X);
            PreviewScroll.ScrollToVerticalOffset(PreviewScroll.VerticalOffset + current.Y - target.Y);
        }
    }

    private void UpdateZoomLabel()
    {
        ZoomText.Text = Math.Abs(_zoom - 1.0) < 0.01 ? L10n.T("preview.fit") : _zoom.ToString("P0", L10n.Culture);
        ZoomOutButton.IsEnabled = _source != null && _zoom > 0.401;
        ZoomInButton.IsEnabled = _source != null && _zoom < 4.999;
        ZoomResetButton.IsEnabled = _source != null;
    }

    private void OnZoomOut(object sender, RoutedEventArgs e) => ApplyZoom(_zoom - 0.2);
    private void OnZoomIn(object sender, RoutedEventArgs e) => ApplyZoom(_zoom + 0.2);
    private void OnZoomReset(object sender, RoutedEventArgs e) => ApplyZoom(1.0);

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ApplyZoom(_zoom + (e.Delta > 0 ? 0.12 : -0.12), e.GetPosition(PreviewScroll));
            e.Handled = true;
        }
    }

    private void OnPreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_annotating || e.ChangedButton != MouseButton.Left)
        {
            return;
        }
        _dragStart = null;
        _panPoint = null;
        ApplyZoom(_zoom > 1.01 ? 1.0 : 3.0, e.GetPosition(PreviewScroll));
        e.Handled = true;
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_annotating || e.LeftButton != MouseButtonState.Pressed)
        {
            EndPointerGesture();
            return;
        }
        if (_dragStart is Point start)
        {
            var scroll = (ScrollViewer)sender;
            var position = e.GetPosition(scroll);
            if (_dragImageOut)
            {
                if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
                    && Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
                {
                    return;
                }
                EndPointerGesture();
                var dragItem = _favoriteTarget.IsFileCollection && !HasAnnotations
                    ? _favoriteTarget : ImageForExport();
                var missing = dragItem is null ? null : DragOutService.MissingFiles(dragItem).FirstOrDefault();
                if (dragItem is null || missing != null || DragOutService.BuildDataObject(dragItem) is not { } data)
                {
                    _app.Toast.Show(missing is not null
                        ? L10n.Format("drag.missing_item_message", missing)
                        : L10n.T("preview.unavailable_message"));
                    return;
                }
                using var dragPreview = DragPreviewService.AttachPreview(dragItem, data, PreviewImage);
                DragOutService.StartDrag(PreviewImage, data);
                return;
            }
            if (_panPoint is Point last)
            {
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - (position.X - last.X));
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - (position.Y - last.Y));
                _panPoint = position;
            }
        }
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_annotating)
        {
            return;
        }
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1 && PreviewImage.IsMouseOver
            && Mouse.Capture(PreviewScroll, CaptureMode.SubTree))
        {
            var scroll = (ScrollViewer)sender;
            _dragStart = _panPoint = e.GetPosition(scroll);
            _dragImageOut = _zoom <= 1.01 || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        }
    }

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            EndPointerGesture();
        }
    }

    private void EndPointerGesture()
    {
        ClearPointerGesture();
        if (PreviewScroll.IsMouseCaptured)
        {
            PreviewScroll.ReleaseMouseCapture();
        }
    }

    private void ClearPointerGesture()
    {
        _dragStart = null;
        _panPoint = null;
    }

    // ---- annotation ---------------------------------------------------------------------

    private static string ToolKey(ImageTool tool) => $"preview.mark_{tool.ToString().ToLowerInvariant()}";

    private void OnSelectTool(object sender, RoutedEventArgs e)
    {
        _selectedText = null;
        CancelGesture();
        AnnotationCanvas.Cursor = Cursors.Cross;
        _tool = Enum.Parse<ImageTool>((string)((RadioButton)sender).Tag);
        UpdateTool();
        if (_tool == ImageTool.Text)
        {
            StampText.Focus();
            StampText.SelectAll();
        }
    }

    private void UpdateTool()
    {
        bool filter = _tool is ImageTool.Mosaic or ImageTool.Blur;
        ToolName.Text = L10n.T(ToolKey(_tool));
        StampText.Visibility = _tool == ImageTool.Text ? Visibility.Visible : Visibility.Collapsed;
        ColorHost.Visibility = filter || _tool == ImageTool.Crop ? Visibility.Collapsed : Visibility.Visible;
        PenWidthLabel.Text = L10n.T(filter ? "preview.mark_strength" :
            _tool == ImageTool.Text ? "preview.mark_size" : "preview.annotation_width");
        PenWidthSlider.Visibility = PenWidthLabel.Visibility = WidthValue.Visibility =
            _tool == ImageTool.Crop ? Visibility.Collapsed : Visibility.Visible;
        WidthValue.Text = (_penWidth * (_tool == ImageTool.Text ? 6 : 1)).ToString("0", L10n.Culture);
        UpdateDragHint();
    }

    private Point Position(MouseEventArgs e)
    {
        var p = e.GetPosition(AnnotationCanvas);
        var bounds = _scene!.Bounds;
        return new Point(Math.Clamp(p.X, 0, bounds.Width), Math.Clamp(p.Y, 0, bounds.Height));
    }

    private double Scale => _fitScale * _zoom;
    private ImageEdit NewEdit(Point[] points) =>
        new(_tool, points, StrokeColor(_color), _penWidth / Scale, _tool == ImageTool.Text ? StampText.Text.Trim() : "");

    private void OnDrawStart(object sender, MouseButtonEventArgs e)
    {
        if (!_annotating || _scene is null) return;
        e.Handled = true;
        if (_tool == ImageTool.Text)
        {
            StartTextGesture(Position(e));
            return;
        }
        AnnotationCanvas.Focus();
        if (!AnnotationCanvas.CaptureMouse()) return;
        _points.Clear();
        _points.Add(Position(e));
    }

    private TextMark? SelectedLabel => _selectedText is int index ? _scene?.LabelAt(index) : null;

    private void ShowTextSelection()
    {
        if (_scene is null || SelectedLabel is not { } label)
        {
            _selectionOutline = default;
            DraftImage.Source = null;
            return;
        }
        if (_selectionOutline.Mark != label || _selectionOutline.Scale != Scale)
            _selectionOutline = (label, Scale, label.Outline(_scene.Bounds, Scale));
        DraftImage.Source = _selectionOutline.Image;
    }

    private void StartTextGesture(Point point)
    {
        if (_scene is null) return;
        var resize = SelectedLabel?.OnHandle(point, _scene.Bounds, Scale) == true;
        var hit = resize ? SelectedLabel : _scene.HitText(point, Scale);
        _selectedText = hit?.Index;
        ShowTextSelection();
        if (hit != null)
        {
            AnnotationCanvas.Focus();
            if (AnnotationCanvas.CaptureMouse())
                _textDrag = new TextDrag(hit, point, resize);
            return;
        }
        var edit = NewEdit([point]);
        if (!edit.IsValid)
        {
            StampText.Focus();
            return;
        }
        AnnotationCanvas.Focus();
        if (Commit(edit))
        {
            // One draft places exactly one label. Another click only selects or deselects.
            StampText.Clear();
            _selectedText = _scene.MarkCount - 1;
            ShowTextSelection();
        }
    }

    private void PreviewTextGesture(Point point)
    {
        if (_scene is null) return;
        var bounds = _scene.Bounds;
        if (_textDrag is { } drag)
        {
            var change = drag.Change(point, bounds, Scale);
            MarksImage.Source = change == null ? _scene.Overlay : _scene.PreviewTextChange(change);
            var preview = change == null ? drag.Mark : new TextMark(drag.Mark.Index, change, change.TextLayout(bounds).Frame);
            DraftImage.Source = preview.Outline(bounds, Scale);
            return;
        }
        var resize = SelectedLabel?.OnHandle(point, bounds, Scale) == true;
        var overText = resize || _scene.HitText(point, Scale) != null;
        AnnotationCanvas.Cursor = resize ? Cursors.SizeNWSE : overText ? Cursors.SizeAll : Cursors.Cross;
        if (!overText && !string.IsNullOrWhiteSpace(StampText.Text))
            DraftImage.Source = new DrawingImage(NewEdit([point]).Preview(bounds, Scale));
        else ShowTextSelection();
    }

    private void EndTextGesture(Point point)
    {
        if (_scene is null || _textDrag is not { } drag) return;
        var change = drag.Change(point, _scene.Bounds, Scale);
        CancelGesture();
        if (change == null) return;
        var frame = change.TextLayout(_scene.Bounds).Frame;
        if ((frame.BottomRight - drag.Mark.Frame.BottomRight).Length * Scale > 0.5)
            Commit(change);
        ShowTextSelection();
    }

    private void Extend(Point point)
    {
        if (_tool is ImageTool.Rectangle or ImageTool.Ellipse && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var origin = _points[0];
            var delta = point - origin;
            var side = Math.Min(Math.Abs(delta.X), Math.Abs(delta.Y));
            point = new Point(origin.X + Math.CopySign(side, delta.X), origin.Y + Math.CopySign(side, delta.Y));
        }
        if (_points[^1] == point) return;
        if (_points.Count == 1 || _tool == ImageTool.Pen) _points.Add(point);
        else _points[1] = point;
    }

    private void OnDrawMove(object sender, MouseEventArgs e)
    {
        if (!_annotating || _scene is null) return;
        if (_tool == ImageTool.Text)
        {
            PreviewTextGesture(Position(e));
            return;
        }
        if (_points.Count == 0) return;
        Extend(Position(e));
        DraftImage.Source = new DrawingImage(NewEdit(_points.ToArray()).Preview(_scene.Bounds, Scale));
    }

    private void OnDrawEnd(object sender, MouseButtonEventArgs e)
    {
        if (_textDrag != null)
        {
            EndTextGesture(Position(e));
            e.Handled = true;
            return;
        }
        if (_points.Count == 0) return;
        Extend(Position(e));
        var edit = NewEdit(_points.ToArray());
        CancelGesture();
        if (edit.IsValid) Commit(edit);
        e.Handled = true;
    }

    private void OnDrawLeave(object sender, MouseEventArgs e)
    {
        if (_points.Count == 0 && _textDrag == null) ShowTextSelection();
    }

    private void OnDrawCaptureLost(object sender, MouseEventArgs e) => CancelGesture();

    private void CancelGesture()
    {
        _points.Clear();
        if (_textDrag != null)
        {
            _textDrag = null;
            MarksImage.Source = _scene?.Overlay;
        }
        ShowTextSelection();
        if (AnnotationCanvas.IsMouseCaptured) AnnotationCanvas.ReleaseMouseCapture();
    }

    private void OnToggleAnnotate(object sender, RoutedEventArgs e)
    {
        if (_source is null)
        {
            return;
        }
        _annotating = !_annotating;
        _dragStart = null;
        _panPoint = null;
        _selectedText = null;
        AnnotationCanvas.IsHitTestVisible = _annotating;
        CancelGesture();
        AnnotationToolbar.Visibility = _annotating ? Visibility.Visible : Visibility.Collapsed;
        AnnotateGlyph.Text = _annotating ? "\uE73E" : "\uE70F";
        AnnotateButtonLabel.Text = _annotating ? L10n.T("preview.annotation_done") : L10n.T("preview.annotate");
        UpdateDragHint();
    }

    private void UpdateDragHint() => DragHint.Text = L10n.T(_annotating
        ? _tool switch
        {
            ImageTool.Rectangle or ImageTool.Ellipse => "preview.mark_square_hint",
            ImageTool.Text => "preview.mark_text_hint",
            ImageTool.Crop => "preview.mark_crop_hint",
            ImageTool.Mosaic or ImageTool.Blur => "preview.mark_region_hint",
            _ => "preview.annotation_drag_hint",
        }
        : _zoom > 1.01 ? "preview.drag_zoomed_hint" : "preview.drag_hint");

    private void OnPickColor(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string raw } && Enum.TryParse(raw, out AnnotationColor color))
        {
            _color = color;
        }
    }

    private void OnPenWidthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _penWidth = e.NewValue;
        if (WidthValue != null) UpdateTool();
    }

    private ImageEdit? Current => _cursor == 0 ? null : _history[_cursor - 1];

    private void RefreshScene()
    {
        if (_scene == null) return;
        _annotatedPng = null;
        PreviewImage.Source = _scene.Background;
        MarksImage.Source = _scene.Overlay;
        if (AnnotationHost.Width != _scene.Bounds.Width || AnnotationHost.Height != _scene.Bounds.Height)
        {
            AnnotationHost.Width = _scene.Bounds.Width;
            AnnotationHost.Height = _scene.Bounds.Height;
            ApplyZoom(1);
            FitImageToViewport();
        }
        UndoButton.IsEnabled = _cursor > 0;
        RedoButton.IsEnabled = _cursor < _history.Count;
        ClearButton.IsEnabled = HasAnnotations;
    }

    private bool Commit(ImageEdit edit)
    {
        if (_scene is null) return false;
        try { _scene.Apply(edit); }
        catch (Exception) { ShowRenderError(); return false; }
        if (edit.Tool != ImageTool.Text)
        {
            _selectedText = null;
            DraftImage.Source = null;
        }
        _history.RemoveRange(_cursor, _history.Count - _cursor);
        _history.Add(edit);
        _cursor++;
        RefreshScene();
        return true;
    }

    private void OnUndoStroke(object sender, RoutedEventArgs e) => MoveTo(_cursor - 1);
    private void OnRedoStroke(object sender, RoutedEventArgs e) => MoveTo(_cursor + 1);

    private void MoveTo(int cursor)
    {
        if (_source is null || cursor < 0 || cursor > _history.Count) return;
        _selectedText = null;
        CancelGesture();
        var scene = new AnnotationScene(_source);
        int start = cursor;
        while (start > 0 && _history[start - 1].Tool != ImageTool.Clear) start--;
        try
        {
            for (int i = start; i < cursor; i++) scene.Apply(_history[i]);
        }
        catch (Exception) { ShowRenderError(); return; }
        _scene = scene;
        _cursor = cursor;
        RefreshScene();
        if (_annotating && _tool == ImageTool.Text && Current is { Tool: ImageTool.Text } text)
        {
            _selectedText = text.Replaces ?? scene.MarkCount - 1;
            ShowTextSelection();
        }
    }

    internal bool CancelAnnotationGesture()
    {
        if (!IsVisible || (_points.Count == 0 && _selectedText == null)) return false;
        if (_textDrag == null) _selectedText = null;
        CancelGesture();
        return true;
    }

    internal void AttachWindow(Window owner)
    {
        owner.PreviewKeyDown += (_, e) =>
        {
            if (!IsVisible) return;
            if (Keyboard.Modifiers != ModifierKeys.Control || StampText.IsKeyboardFocusWithin) return;
            if (e.Key == Key.Z) OnUndoStroke(this, e);
            else if (e.Key == Key.Y) OnRedoStroke(this, e);
            else return;
            e.Handled = true;
        };
        owner.Closing += (_, e) =>
        {
            if (!e.Cancel && HasAnnotations && !ReferenceEquals(Current, _savedEdit))
                e.Cancel = MessageBox.Show(owner, L10n.T("preview.annotation_discard"), L10n.T("preview.annotate"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
        };
    }

    internal void MarkSaved() => _savedEdit = Current;

    private void OnClearStrokes(object sender, RoutedEventArgs e)
    {
        if (HasAnnotations) Commit(new ImageEdit(ImageTool.Clear, [], default, 0, ""));
    }

    // ---- actions ---------------------------------------------------------------------------

    internal bool HasAnnotations => Current is { Tool: not ImageTool.Clear };

    internal ClipboardItem? ImageForExport()
    {
        if (!HasAnnotations)
        {
            return _source is null ? null : _item;
        }
        var exportBytes = RenderAnnotatedPng();
        if (exportBytes is null)
        {
            return null;
        }
        return new ClipboardItem(
            Guid.NewGuid(), DateTime.UtcNow,
            ClipboardContent.FromImage(exportBytes, _favoriteTarget.IsFileCollection
                ? _item.Content.ImageName + "-annotated.png"
                : System.IO.Path.ChangeExtension(_item.Content.ImageName, ".png"), exportBytes.LongLength, previewOnly: false),
            Fingerprint.ForImage(exportBytes), ClipboardSource.Local, null);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (ImageForExport() is { } item)
        {
            _app.Coordinator.CopyOnly(item);
        }
    }

    private void OnShare(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } owner && ImageForExport() is { } item)
        {
            _app.Coordinator.Share(owner, item);
        }
    }

    private void OnOpenImage(object sender, RoutedEventArgs e)
    {
        if (ImageForExport() is not { } item)
        {
            return;
        }
        if (DragOutService.MaterializeImage(item) is { } path)
        {
            _app.Coordinator.OpenPaths(new[] { path });
        }
        else
        {
            _app.Toast.Show(L10n.T("preview.unavailable_message"));
        }
    }

    private void OnSaveAs(object sender, RoutedEventArgs e)
    {
        if (ImageForExport() is { } item)
        {
            if (SaveAsService.SaveImage(Window.GetWindow(this), item)) MarkSaved();
        }
    }

    private void OnFavorite(object sender, RoutedEventArgs e)
    {
        _app.Store.SetFavorite(_favoriteTarget, !_app.Store.IsFavorite(_favoriteTarget));
        FavoriteButton.Content = _app.Store.IsFavorite(_favoriteTarget) ? L10n.T("menu.unfavorite") : L10n.T("menu.favorite");
    }

    private static void ShowRenderError() =>
        MessageBox.Show(L10n.T("preview.annotation_export_error_message"),
            L10n.T("preview.annotation_export_error_title"), MessageBoxButton.OK, MessageBoxImage.Warning);

    private byte[]? RenderAnnotatedPng()
    {
        if (_scene is null) return null;
        try { return _annotatedPng ??= ClipboardDecoder.EncodePng(_scene.Render()); }
        catch (Exception) { ShowRenderError(); return null; }
    }
}
