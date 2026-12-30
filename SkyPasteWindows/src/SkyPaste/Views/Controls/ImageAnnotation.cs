using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkyPaste.Core.Localization;
using SkyPaste.Core.Services;

namespace SkyPaste.Views.Controls;

internal enum ImageTool { Pen, Rectangle, Ellipse, Arrow, Text, Mosaic, Blur, Crop, Clear }

/// <summary>Coordinates are pixels of the image after all preceding edits, including crops.</summary>
internal sealed record ImageEdit(ImageTool Tool, Point[] Points, Color Color, double Width, string Text)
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
                var label = new FormattedText(Text, L10n.Culture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    Math.Min(Width * 6, 3500), brush, 1);
                dc.DrawText(label, new Point(Math.Max(0, Math.Min(start.X, bounds.Width - label.Width)),
                    Math.Max(0, Math.Min(start.Y, bounds.Height - label.Height))));
                break;
        }
    }

    public Int32Rect PixelRegion()
    {
        var r = Selection;
        int x = (int)Math.Floor(r.Left), y = (int)Math.Floor(r.Top);
        return new Int32Rect(x, y, (int)Math.Ceiling(r.Right) - x, (int)Math.Ceiling(r.Bottom) - y);
    }
}

/// <summary>Keep vector marks until a pixel operation or export. History stores commands only.</summary>
internal sealed class AnnotationScene
{
    private readonly BitmapSource _source;
    private BitmapSource _base;

    public AnnotationScene(BitmapSource source) => _base = _source = source;

    private DrawingGroup _marks = new();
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
        }
        else
        {
            using var dc = _marks.Append();
            edit.Draw(dc, Bounds);
        }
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
