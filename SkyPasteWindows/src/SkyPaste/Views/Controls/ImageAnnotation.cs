using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Services;

namespace SkyPaste.Views.Controls;

internal enum ImageTool { Pen, Rectangle, Ellipse, Arrow, Text, Mosaic, Blur, Crop, Clear }

/// <summary>Coordinates are pixels of the image after all preceding edits, including crops.</summary>
internal sealed record ImageEdit(ImageTool Tool, Point[] Points, Color Color, double Width, string Text, int? Replaces = null)
{
    private Rect Selection => new(Points[0], Points[^1]);

    public bool IsValid => Tool switch
    {
        ImageTool.Pen or ImageTool.Clear => true,
        ImageTool.Text => !string.IsNullOrWhiteSpace(Text),
        ImageTool.Arrow => (Points[^1] - Points[0]).Length >= 1,
        _ => Selection.Width >= 1 && Selection.Height >= 1,
    };

    public Drawing Preview(Rect bounds, double scale)
    {
        var layer = new DrawingGroup { ClipGeometry = new RectangleGeometry(bounds) };
        using var dc = layer.Open();
        dc.DrawRectangle(Brushes.Transparent, null, bounds);
        if (Tool is ImageTool.Crop or ImageTool.Blur or ImageTool.Mosaic)
        {
            var rect = Selection;
            var unit = 1 / scale;
            if (Tool == ImageTool.Crop)
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(115, 0, 0, 0)), null,
                    new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(bounds), new RectangleGeometry(rect)));
            dc.DrawRectangle(null, new Pen(Brushes.White, 3 * unit), rect);
            dc.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 1.6 * unit), rect);
        }
        else Draw(dc, bounds);
        return layer;
    }

    public void Draw(DrawingContext dc, Rect bounds)
    {
        var brush = new SolidColorBrush(Color);
        var pen = new Pen(brush, Width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var start = Points[0];
        var end = Points[^1];
        switch (Tool)
        {
            case ImageTool.Pen:
                if (Points.Length == 1)
                {
                    dc.DrawEllipse(brush, null, start, Width / 2, Width / 2);
                    break;
                }
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(start, false, false);
                    for (int i = 1; i < Points.Length; i++) path.LineTo(Points[i], true, true);
                }
                dc.DrawGeometry(null, pen, geometry);
                break;
            case ImageTool.Rectangle:
                dc.DrawRectangle(null, pen, Selection);
                break;
            case ImageTool.Ellipse:
                dc.DrawGeometry(null, pen, new EllipseGeometry(Selection));
                break;
            case ImageTool.Arrow:
                var axis = end - start;
                if (axis.Length < 1) break;
                var length = Math.Min(axis.Length * 0.55, Width * 4);
                axis.Normalize();
                var side = new Vector(-axis.Y, axis.X) * length * 0.55;
                var head = end - axis * length;
                dc.DrawLine(pen, start, end);
                dc.DrawLine(pen, head - side, end);
                dc.DrawLine(pen, head + side, end);
                break;
            case ImageTool.Text:
                var (label, frame) = TextLayout(bounds);
                dc.DrawText(label, frame.TopLeft);
                break;
        }
    }

    // Drawing, hit testing and export share the same clamped origin and font metrics.
    public (FormattedText Label, Rect Frame) TextLayout(Rect bounds)
    {
        var label = new FormattedText(Text, L10n.Culture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            Math.Min(Width * 6, 3500), new SolidColorBrush(Color), 1);
        var origin = Points[0];
        var frame = new Rect(Math.Clamp(origin.X, 0, Math.Max(0, bounds.Width - label.Width)),
            Math.Clamp(origin.Y, 0, Math.Max(0, bounds.Height - label.Height)), label.Width, label.Height);
        return (label, frame);
    }

    public Int32Rect PixelRegion()
    {
        var r = Selection;
        int x = (int)Math.Floor(r.Left), y = (int)Math.Floor(r.Top);
        return new Int32Rect(x, y, (int)Math.Ceiling(r.Right) - x, (int)Math.Ceiling(r.Bottom) - y);
    }
}

internal sealed record TextMark(int Index, ImageEdit Edit, Rect Frame)
{
    public Point Handle(Rect bounds, double scale)
    {
        var inset = Math.Min(6 / scale, Math.Min(bounds.Width, bounds.Height) / 2);
        return new Point(Math.Clamp(Frame.Right + 3 / scale, inset, bounds.Width - inset),
            Math.Clamp(Frame.Bottom + 3 / scale, inset, bounds.Height - inset));
    }

    public bool OnHandle(Point point, Rect bounds, double scale) =>
        (Handle(bounds, scale) - point).Length * scale <= 10;

    public DrawingImage Outline(Rect bounds, double scale)
    {
        var layer = new DrawingGroup { ClipGeometry = new RectangleGeometry(bounds) };
        using var dc = layer.Open();
        dc.DrawRectangle(Brushes.Transparent, null, bounds);
        var frame = Rect.Inflate(Frame, 3 / scale, 3 / scale);
        var blue = Brushes.DodgerBlue;
        dc.DrawRectangle(null, new Pen(Brushes.White, 3 / scale), frame);
        dc.DrawRectangle(null, new Pen(blue, 1.5 / scale), frame);
        dc.DrawEllipse(blue, new Pen(Brushes.White, 2 / scale), Handle(bounds, scale), 5 / scale, 5 / scale);
        return new DrawingImage(layer);
    }
}

internal sealed record TextDrag(TextMark Mark, Point Start, bool Resize)
{
    public ImageEdit? Change(Point point, Rect bounds, double scale)
    {
        var delta = point - Start;
        if (delta.Length * scale < 2) return null;
        var frame = Mark.Frame;
        var origin = frame.TopLeft;
        var width = Mark.Edit.Width;
        if (Resize)
        {
            // Project the pointer onto the diagonal so the font scales uniformly.
            var diagonal = frame.BottomRight - origin;
            if (diagonal.LengthSquared < 0.01) return null;
            var ratio = 1 + Vector.Multiply(delta, diagonal) / diagonal.LengthSquared;
            var maxRatio = Math.Min((bounds.Width - origin.X) / Math.Max(1, frame.Width),
                (bounds.Height - origin.Y) / Math.Max(1, frame.Height));
            var maxWidth = Math.Min(3500.0 / 6, width * maxRatio);
            width = Math.Clamp(width * ratio, Math.Min(maxWidth, 8 / (6 * scale)), maxWidth);
        }
        else origin += delta;
        return Mark.Edit with { Points = [origin], Width = width, Replaces = Mark.Index };
    }
}

/// <summary>Keep vector marks until a pixel operation or export. History stores commands only.</summary>
internal sealed class AnnotationScene
{
    private readonly BitmapSource _source;
    private BitmapSource _base;

    public AnnotationScene(BitmapSource source) => _base = _source = source;

    private DrawingGroup _marks = new();
    private readonly Dictionary<int, TextMark> _labels = new();
    public TextMark? LabelAt(int index) => _labels.GetValueOrDefault(index);

    public TextMark? HitText(Point point, double scale)
    {
        TextMark? hit = null;
        foreach (var label in _labels.Values)
        {
            if ((hit == null || label.Index > hit.Index) && Rect.Inflate(label.Frame, 3 / scale, 3 / scale).Contains(point))
                hit = label;
        }
        return hit;
    }

    public int MarkCount => _marks.Children.Count;

    public Rect Bounds => new(0, 0, _base.PixelWidth, _base.PixelHeight);
    public BitmapSource Background => _base;
    public DrawingImage Overlay => new(new DrawingGroup
    {
        ClipGeometry = new RectangleGeometry(Bounds),
        Children = { new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(Bounds)), _marks }
    });

    public void Apply(ImageEdit edit)
    {
        if (edit.Tool == ImageTool.Clear)
        {
            _base = _source;
            _marks = new();
            _labels.Clear();
        }
        else if (edit.Tool is ImageTool.Mosaic or ImageTool.Blur or ImageTool.Crop)
        {
            var region = edit.PixelRegion();
            if (edit.Tool == ImageTool.Crop)
            {
                _base = Render(region);
            }
            else
            {
                var pixels = new byte[checked(region.Width * region.Height * 4)];
                var bitmap = new WriteableBitmap(Render());
                bitmap.CopyPixels(region, pixels, region.Width * 4, 0);
                AnnotationPixels.Apply(pixels, region.Width, region.Height,
                    (int)Math.Round(edit.Width * 3), edit.Tool == ImageTool.Blur);
                bitmap.WritePixels(region, pixels, region.Width * 4, 0);
                bitmap.Freeze();
                _base = bitmap;
            }
            _marks = new();
            _labels.Clear();
        }
        else
        {
            var layer = new DrawingGroup();
            using (var dc = layer.Open()) edit.Draw(dc, Bounds);
            int index = edit.Replaces ?? MarkCount;
            if (edit.Replaces.HasValue) _marks.Children[index] = layer;
            else _marks.Children.Add(layer);
            if (edit.Tool == ImageTool.Text)
                _labels[index] = new TextMark(index, edit, edit.TextLayout(Bounds).Frame);
        }
    }

    // Preview a replacement in its original z-order, without touching history or the export bitmap.
    public DrawingImage PreviewTextChange(ImageEdit change)
    {
        var layers = new DrawingGroup { ClipGeometry = new RectangleGeometry(Bounds) };
        using (var dc = layers.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, Bounds);
            for (int index = 0; index < MarkCount; index++)
            {
                if (index == change.Replaces) change.Draw(dc, Bounds);
                else dc.DrawDrawing(_marks.Children[index]);
            }
        }
        return new DrawingImage(layers);
    }

    public BitmapSource Render(Int32Rect? selection = null)
    {
        var region = selection ?? new Int32Rect(0, 0, _base.PixelWidth, _base.PixelHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-region.X, -region.Y));
            dc.DrawImage(_base, Bounds);
            dc.DrawDrawing(_marks);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(region.Width, region.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
