using System.Windows;
using System.Windows.Input;

namespace SkyPaste.Services;

internal static class WindowCloseShortcut
{
    internal static bool IsPressed(KeyEventArgs e) => e.Key == Key.W && e.KeyboardDevice.Modifiers == ModifierKeys.Control;

    internal static void Enable(Window window, Func<bool>? cancelGesture = null)
    {
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape || IsPressed(e))
            {
                e.Handled = true;
                if (e.Key != Key.Escape || cancelGesture?.Invoke() != true) window.Close();
            }
        };
    }
}
