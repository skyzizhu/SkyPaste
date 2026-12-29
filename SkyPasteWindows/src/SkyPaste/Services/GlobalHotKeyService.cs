using System.Runtime.InteropServices;
using System.Windows.Interop;
using SkyPaste.Core.Services;
using SkyPaste.Interop;

namespace SkyPaste.Services;

/// <summary>
/// Port of macOS HotKeyManager on RegisterHotKey: A-Z plus Ctrl/Shift/Alt/Win
/// modifier toggles, default Ctrl+Shift+V, re-registered whenever settings change.
/// </summary>
public sealed class GlobalHotKeyService : IDisposable
{
    private const int HotKeyId = 1;
    private const int TrayHotKeyId = 2;

    private readonly AppSettingsService _settings;
    private HwndSource? _hwndSource;
    private bool _registered;

    public bool IsRegistered => _registered;
    public bool IsTrayRegistered { get; private set; }

    /// <summary>Raised after each (re-)registration attempt so UI can show conflicts.</summary>
    public event Action? RegistrationChanged;
    public event Action? Pressed;
    public event Action? TrayPressed;

    public GlobalHotKeyService(AppSettingsService settings)
    {
        _settings = settings;
        _settings.HotKeySettingsChanged += ApplyCurrentSetting;
    }

    public void Initialize()
    {
        if (_hwndSource is not null)
        {
            return;
        }
        var parameters = new HwndSourceParameters("SkyPasteHotKey")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        ApplyCurrentSetting();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt64() is HotKeyId or TrayHotKeyId)
        {
            var id = wParam.ToInt32();
            handled = true;
            if (_hwndSource is not null)
            {
                _hwndSource.Dispatcher.BeginInvoke(() =>
                {
                    if (id == HotKeyId) Pressed?.Invoke();
                    else TrayPressed?.Invoke();
                });
            }
        }
        return IntPtr.Zero;
    }

    public void ApplyCurrentSetting()
    {
        if (_hwndSource is null)
        {
            return;
        }
        Unregister();
        _registered = Register(_hwndSource.Handle, HotKeyId, _settings.MainPanelHotKey);
        IsTrayRegistered = _settings.TrayHotKey != _settings.MainPanelHotKey
            && Register(_hwndSource.Handle, TrayHotKeyId, _settings.TrayHotKey);
        RegistrationChanged?.Invoke();
    }

    private static bool Register(IntPtr handle, int id, ClipboardHotKey shortcut)
    {
        if (!shortcut.HasModifier || !TryGetVirtualKey(shortcut.Key, out var virtualKey))
        {
            return false;
        }
        var modifiers = NativeMethods.MOD_NOREPEAT;
        if (shortcut.Ctrl)
        {
            modifiers |= NativeMethods.MOD_CONTROL;
        }
        if (shortcut.Shift)
        {
            modifiers |= NativeMethods.MOD_SHIFT;
        }
        if (shortcut.Alt)
        {
            modifiers |= NativeMethods.MOD_ALT;
        }
        if (shortcut.Win)
        {
            modifiers |= NativeMethods.MOD_WIN;
        }
        return NativeMethods.RegisterHotKey(handle, id, modifiers, virtualKey);
    }

    private void Unregister()
    {
        if (_registered && _hwndSource is not null)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, HotKeyId);
        }
        _registered = false;
        if (IsTrayRegistered && _hwndSource is not null)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, TrayHotKeyId);
        }
        IsTrayRegistered = false;
    }

    private static bool TryGetVirtualKey(string key, out uint virtualKey)
    {
        if (key.Length == 1 && key[0] is >= 'A' and <= 'Z')
        {
            virtualKey = key[0]; // 'A'..'Z' map directly to VK codes
            return true;
        }
        virtualKey = 0;
        return false;
    }

    public void Dispose()
    {
        _settings.HotKeySettingsChanged -= ApplyCurrentSetting;
        Unregister();
        _hwndSource?.Dispose();
        _hwndSource = null;
    }
}

/// <summary>
/// Port of the macOS paste-back flow: activate the previous app, then inject
/// Ctrl+V via SendInput (the Windows equivalent of CGEvent Cmd+V).
/// </summary>
public static class PasteBackService
{
    public static IntPtr CaptureForeground() => NativeMethods.GetForegroundWindow();

    /// <summary>
    /// Restores the previous window and injects Ctrl+V. Returns false when the
    /// foreground could not be restored (e.g. elevated target windows) — in that
    /// case nothing is sent so the paste never lands in the wrong window.
    /// Call from a background thread; sleeps while waiting for focus.
    /// </summary>
    public static bool RestoreAndPaste(IntPtr previousWindow, uint clipboardSequence, int delayMs = 80)
    {
        if (clipboardSequence == 0 || NativeMethods.GetClipboardSequenceNumber() != clipboardSequence)
        {
            return false;
        }
        var foregroundRestored = false;
        if (previousWindow != IntPtr.Zero)
        {
            if (NativeMethods.IsIconic(previousWindow))
            {
                NativeMethods.ShowWindow(previousWindow, 9 /* SW_RESTORE */);
            }
            for (var attempt = 0; attempt < 3 && !foregroundRestored; attempt++)
            {
                NativeMethods.SetForegroundWindow(previousWindow);
                Thread.Sleep(60);
                foregroundRestored = NativeMethods.GetForegroundWindow() == previousWindow;
            }
        }

        if (!foregroundRestored)
        {
            return false;
        }

        Thread.Sleep(delayMs);
        return NativeMethods.GetForegroundWindow() == previousWindow
            && NativeMethods.GetClipboardSequenceNumber() == clipboardSequence
            && SendCtrlV();
    }

    private static bool SendCtrlV()
    {
        var inputs = new NativeMethods.INPUT[4];
        const ushort VK_CONTROL = 0x11;
        const ushort VK_V = 0x56;

        inputs[0].type = NativeMethods.INPUT_KEYBOARD;
        inputs[0].U.ki.wVk = VK_CONTROL;

        inputs[1].type = NativeMethods.INPUT_KEYBOARD;
        inputs[1].U.ki.wVk = VK_V;

        inputs[2].type = NativeMethods.INPUT_KEYBOARD;
        inputs[2].U.ki.wVk = VK_V;
        inputs[2].U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;

        inputs[3].type = NativeMethods.INPUT_KEYBOARD;
        inputs[3].U.ki.wVk = VK_CONTROL;
        inputs[3].U.ki.dwFlags = NativeMethods.KEYEVENTF_KEYUP;

        return NativeMethods.SendInput((uint)inputs.Length, inputs, NativeMethods.INPUT.Size) == inputs.Length;
    }
}
