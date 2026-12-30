using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using SkyPaste.Core.Models;
using SkyPaste.Core.Services;
using SkyPaste.Interop;

namespace SkyPaste.Services;

/// <summary>
/// Port of macOS ClipboardMonitor: event-driven via WM_CLIPBOARDUPDATE with a
/// 1s sequence-number poll as a safety net (delayed-render apps). Captures the
/// clipboard owner process so local items carry a source app badge.
/// </summary>
public sealed class ClipboardMonitorService : IDisposable
{
    private const int FallbackPollIntervalMs = 1000;

    private readonly AppSettingsService _settings;
    private readonly SynchronizationContext? _ui;
    private HwndSource? _hwndSource;
    private DispatcherTimer? _pollTimer;
    private uint _lastSequenceNumber;
    private int _writeDepth;
    private int _captureGeneration;
    private bool _started;
    private int _decodeRetries;
    private DispatcherTimer? _decodeRetryTimer;

    // Delayed-render apps (Excel, Photoshop...) place content lazily; retry reads.
    private const int MaxDecodeRetries = 2;
    private static readonly TimeSpan DecodeRetryDelay = TimeSpan.FromMilliseconds(300);

    public uint WriteWithoutCapture(Action write)
    {
        var before = NativeMethods.GetClipboardSequenceNumber();
        _writeDepth++;
        try
        {
            write();
            var after = NativeMethods.GetClipboardSequenceNumber();
            if (after != before)
            {
                _lastSequenceNumber = after;
                _decodeRetries = 0;
                _decodeRetryTimer?.Stop();
            }
            return after;
        }
        finally
        {
            _writeDepth--;
        }
    }

    public event Action<ClipboardItem, bool>? ClipboardCaptured;

    public ClipboardMonitorService(AppSettingsService settings)
    {
        _settings = settings;
        _ui = SynchronizationContext.Current;
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }
        _started = true;
        _settings.PropertyChanged += CaptureSettingChanged;

        var parameters = new HwndSourceParameters("SkyPasteClipboardMonitor")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0,
            ParentWindow = IntPtr.Zero,
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        if (!NativeMethods.AddClipboardFormatListener(_hwndSource.Handle))
        {
            Debug.WriteLine("AddClipboardFormatListener failed; falling back to polling");
        }

        _lastSequenceNumber = NativeMethods.GetClipboardSequenceNumber();
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FallbackPollIntervalMs) };
        _pollTimer.Tick += (_, _) => CheckSequence();
        _pollTimer.Start();

        CaptureStartupClipboard();
    }

    public void Dispose()
    {
        if (!_started)
        {
            return;
        }
        _started = false;
        _captureGeneration++;
        _settings.PropertyChanged -= CaptureSettingChanged;
        if (_hwndSource is not null)
        {
            NativeMethods.RemoveClipboardFormatListener(_hwndSource.Handle);
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
        _pollTimer?.Stop();
        _pollTimer = null;
        _decodeRetryTimer?.Stop();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            CheckSequence();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void CaptureSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppSettingsService.CapturePaused)) return;
        _captureGeneration++;
        _decodeRetryTimer?.Stop();
        _decodeRetries = 0;
        // Resume from the current sequence, without importing anything copied while paused.
        _lastSequenceNumber = NativeMethods.GetClipboardSequenceNumber();
    }

    private void CheckSequence()
    {
        var sequence = NativeMethods.GetClipboardSequenceNumber();
        if (_writeDepth > 0 || sequence == _lastSequenceNumber)
        {
            return;
        }
        _lastSequenceNumber = sequence;
        _decodeRetryTimer?.Stop();
        _decodeRetries = 0;
        CaptureClipboard();
    }

    /// <summary>Immediately records whatever is on the clipboard (mirrors macOS startup capture).</summary>
    public void CaptureStartupClipboard() => CaptureClipboard(isStartupCapture: true);

    private void CaptureClipboard(bool isStartupCapture = false)
    {
        if (_settings.CapturePaused || _writeDepth > 0)
        {
            return;
        }

        var sequence = NativeMethods.GetClipboardSequenceNumber();
        var generation = _captureGeneration;
        var ownerWindow = NativeMethods.GetClipboardOwner();
        var owner = GetClipboardOwnerApp(ownerWindow);
        if (owner is not null && (IsIgnored(owner) || (!_settings.CapturePhoneClipboard && owner.IsPhoneClipboard)))
        {
            return;
        }

        ClipboardItem? item;
        try
        {
            item = ClipboardDecoder.Decode();
        }
        catch (COMException)
        {
            item = null; // clipboard momentarily locked by another app
        }
        if (item is null || NativeMethods.GetClipboardOwner() != ownerWindow ||
            NativeMethods.GetClipboardSequenceNumber() != sequence)
        {
            ScheduleDecodeRetry(isStartupCapture);
            return;
        }
        _decodeRetries = 0;
        _lastSequenceNumber = sequence;

        if (owner is not null)
        {
            item = new ClipboardItem(
                item.Id, item.CreatedAt, item.Content, item.Fingerprint,
                ClipboardSource.Local, owner, item.IsFavorite);
        }

        void Publish()
        {
            if (generation == _captureGeneration && !_settings.CapturePaused)
                ClipboardCaptured?.Invoke(item, isStartupCapture);
        }
        if (_ui is not null) _ui.Post(_ => Publish(), null);
        else Publish();
    }

    private void ScheduleDecodeRetry(bool isStartupCapture)
    {
        if (_decodeRetries >= MaxDecodeRetries)
        {
            _decodeRetries = 0;
            return;
        }
        _decodeRetries += 1;
        _decodeRetryTimer?.Stop();
        _decodeRetryTimer = new DispatcherTimer { Interval = DecodeRetryDelay };
        _decodeRetryTimer.Tick += (_, _) =>
        {
            _decodeRetryTimer?.Stop();
            if (NativeMethods.GetClipboardSequenceNumber() != _lastSequenceNumber)
            {
                CheckSequence();
            }
            else
            {
                CaptureClipboard(isStartupCapture);
            }
        };
        _decodeRetryTimer.Start();
    }

    private static ClipboardSourceApp? GetClipboardOwnerApp(IntPtr ownerWindow)
    {
        try
        {
            if (ownerWindow == IntPtr.Zero)
            {
                return null;
            }
            NativeMethods.GetWindowThreadProcessId(ownerWindow, out var processId);
            if (processId == 0)
            {
                return null;
            }
            var processName = QueryProcessName(processId);
            if (string.IsNullOrEmpty(processName))
            {
                return null;
            }
            var exeName = Path.GetFileName(processName);
            var friendlyName = GetFileDescription(processName) ?? Path.GetFileNameWithoutExtension(exeName);
            if (string.Equals(friendlyName, "skypaste", StringComparison.OrdinalIgnoreCase))
            {
                return null; // our own writes
            }
            return new ClipboardSourceApp(exeName.ToLowerInvariant(), friendlyName, processName);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? QueryProcessName(uint processId)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        var handle = NativeMethods.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var buffer = new System.Text.StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return NativeMethods.QueryFullProcessImageName(handle, 0, buffer, ref size)
                ? buffer.ToString(0, (int)size)
                : null;
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private static string? GetFileDescription(string exePath)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(exePath).FileDescription;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool IsIgnored(ClipboardSourceApp app)
    {
        foreach (var ignored in _settings.IgnoredApps)
        {
            if (app.ProcessId.Contains(ignored) || Fold(app.Name).Contains(ignored))
            {
                return true;
            }
        }
        return false;
    }

    private static string Fold(string value) => value.Trim().ToLowerInvariant();
}
