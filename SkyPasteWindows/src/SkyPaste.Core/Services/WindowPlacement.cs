using System.Drawing;

namespace SkyPaste.Core.Services;

/// <summary>All coordinates are physical screen pixels, including negative monitor origins.</summary>
public static class WindowPlacement
{
    public static Rectangle Fit(Rectangle work, Size size, Point? origin = null)
    {
        var width = Math.Min(size.Width, work.Width);
        var height = Math.Min(size.Height, work.Height);
        var x = origin?.X ?? work.Left + (work.Width - width) / 2;
        var y = origin?.Y ?? work.Top + (work.Height - height) / 2;
        return new Rectangle(Math.Clamp(x, work.Left, work.Right - width),
            Math.Clamp(y, work.Top, work.Bottom - height), width, height);
    }
}
