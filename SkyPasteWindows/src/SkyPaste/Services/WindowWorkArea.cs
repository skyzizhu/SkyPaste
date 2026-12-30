using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SkyPaste.Core.Services;
using SkyPaste.Interop;
using Drawing = System.Drawing;

namespace SkyPaste.Services;

internal static class WindowWorkArea
{
    public static void Track(Window window)
    {
        var minWidth = window.MinWidth;
        var minHeight = window.MinHeight;
        window.UseLayoutRounding = true;
        window.Loaded += (_, _) => Fit();
        // WPF applies the suggested DPI rectangle after DpiChanged returns.
        window.DpiChanged += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Fit);

        void Fit()
        {
            if (!window.IsVisible || window.WindowState != WindowState.Normal) return;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (!NativeMethods.GetWindowRect(hwnd, out var rect)) return;
            var monitor = NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return;
            var work = WorkRect(info.rcWork);
            var scale = Math.Max(1, NativeMethods.GetDpiForWindow(hwnd) / 96.0);
            window.MinWidth = Math.Min(minWidth, Math.Floor(work.Width / scale));
            window.MinHeight = Math.Min(minHeight, Math.Floor(work.Height / scale));
            var bounds = WorkRect(rect);
            var size = new Drawing.Size(Math.Max(bounds.Width, (int)Math.Ceiling(window.MinWidth * scale)),
                Math.Max(bounds.Height, (int)Math.Ceiling(window.MinHeight * scale)));
            var fitted = WindowPlacement.Fit(work, size, bounds.Location);
            if (bounds != fitted) Apply(hwnd, fitted);
        }
    }

    public static void CenterToast(Window window, IntPtr monitor)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!window.IsVisible || !NativeMethods.GetMonitorInfo(monitor, ref info)
            || !NativeMethods.GetWindowRect(hwnd, out var bounds)) return;
        Apply(hwnd, WindowPlacement.Fit(WorkRect(info.rcWork), WorkRect(bounds).Size));
    }

    public static Drawing.Rectangle WorkRect(NativeMethods.RECT r) =>
        Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);

    public static void Apply(IntPtr hwnd, Drawing.Rectangle rect) =>
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height,
            0x0004 | 0x0010); // SWP_NOZORDER | SWP_NOACTIVATE
}
