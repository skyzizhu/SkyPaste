using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SkyPaste.Interop;

namespace SkyPaste.Services;

/// <summary>
/// Windows 11 rounded window corners via DWM (DWMWA_WINDOW_CORNER_PREFERENCE).
/// No-ops automatically on Windows 10 where the attribute is unsupported.
/// </summary>
public static class WindowEffectsService
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    internal static bool TrySetCaptionColors(IntPtr hwnd, Color? background, Color? foreground)
    {
        const int captionColor = 35;
        const int textColor = 36;
        var backgroundRef = ToColorRef(background);
        var foregroundRef = ToColorRef(foreground);
        var result = DwmSetWindowAttribute(hwnd, captionColor, ref backgroundRef, sizeof(int));
        if (result == 0)
        {
            DwmSetWindowAttribute(hwnd, textColor, ref foregroundRef, sizeof(int));
        }
        return result == 0;

        static int ToColorRef(Color? color) => color is { } value
            ? value.R | (value.G << 8) | (value.B << 16)
            : -1;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, ref TitleBarInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct TitleBarInfo
    {
        public int Size;
        public NativeMethods.RECT TitleBar;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public uint[] States;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
        public NativeMethods.RECT[] Bounds;
    }

    internal static bool TryGetCloseButtonBounds(IntPtr hwnd, out NativeMethods.RECT bounds)
    {
        const uint getTitleBarInfo = 0x033F;
        const int closeButton = 5;
        const uint invisibleOrOffscreen = 0x00008000 | 0x00010000;
        var info = new TitleBarInfo
        {
            Size = Marshal.SizeOf<TitleBarInfo>(),
            States = new uint[6],
            Bounds = new NativeMethods.RECT[6],
        };
        SendMessage(hwnd, getTitleBarInfo, IntPtr.Zero, ref info);
        bounds = info.Bounds[closeButton];
        return (info.States[closeButton] & invisibleOrOffscreen) == 0
            && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top;
    }

    /// <summary>Call from OnSourceInitialized; safe on Win10 (call just fails).</summary>
    public static void EnableRoundedCorners(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }
            var preference = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch (Exception)
        {
            // Older systems or headless sessions: ignore.
        }
    }
}
