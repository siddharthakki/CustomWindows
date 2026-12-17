using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Quay.Core;

namespace Quay.Services;

/// <summary>
/// The last few text items copied, kept in memory only (never written to disk). Content that password managers
/// mark as private to clipboard watchers is skipped.
/// </summary>
internal sealed class ClipboardHistory
{
    private const int WM_CLIPBOARDUPDATE = 0x031D, MaxItems = 8, MaxChars = 20_000;
    private readonly List<string> _items = new();
    private HwndSource? _source;
    private string? _ignoreNext;

    public IReadOnlyList<string> Items => _items;
    public event Action? Changed;

    public void Attach(IntPtr hwnd)
    {
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
        if (!AddClipboardFormatListener(hwnd)) Log.Error("Clipboard listener could not be added");
    }

    public void Detach()
    {
        if (_source is null) return;
        RemoveClipboardFormatListener(_source.Handle);
        _source.RemoveHook(WndProc);
        _source = null;
    }

    /// <summary>Put an earlier item back on the clipboard (it moves to the top, not duplicated).</summary>
    public void CopyBack(string text)
    {
        try
        {
            _ignoreNext = text;
            Clipboard.SetText(text);
            _items.Remove(text);
            _items.Insert(0, text);
            Changed?.Invoke();
        }
        catch (Exception ex) { Log.Error("Copying to the clipboard failed", ex); }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Read after the message returns: the app that copied may still hold the clipboard open.
        if (msg == WM_CLIPBOARDUPDATE) Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, Read);
        return IntPtr.Zero;
    }

    private void Read()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || !data.GetDataPresent(DataFormats.UnicodeText)) return;
            // Password managers flag secrets so history tools leave them alone.
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return;
            if (data.GetDataPresent("CanIncludeInClipboardHistory") && data.GetData("CanIncludeInClipboardHistory") is MemoryStream flag
                && flag.Length >= 4 && BitConverter.ToInt32(flag.ToArray(), 0) == 0) return;
            if (data.GetData(DataFormats.UnicodeText) is not string text || string.IsNullOrWhiteSpace(text)) return;
            if (text == _ignoreNext) { _ignoreNext = null; return; }
            if (text.Length > MaxChars) text = text[..MaxChars];
            _items.Remove(text);
            _items.Insert(0, text);
            if (_items.Count > MaxItems) _items.RemoveRange(MaxItems, _items.Count - MaxItems);
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is COMException or ExternalException) { /* clipboard busy; skip this copy */ }
        catch (Exception ex) { Log.Error("Reading the clipboard failed", ex); }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}

/// <summary>A countdown for focus sessions. Time is measured against the clock, so a busy UI never drifts it.</summary>
internal sealed class FocusTimer
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private TimeSpan _length = TimeSpan.FromMinutes(25), _left = TimeSpan.FromMinutes(25);
    private DateTime _endsAt;

    public FocusTimer() => _timer.Tick += (_, _) => Check();

    public bool IsRunning => _timer.IsEnabled;
    public TimeSpan Remaining => IsRunning ? Max(_endsAt - DateTime.UtcNow) : _left;
    public event Action? Finished;

    public void Set(TimeSpan length)
    {
        _timer.Stop();
        _length = _left = length;
    }

    public void Start()
    {
        if (IsRunning) return;
        if (_left <= TimeSpan.Zero) _left = _length;
        _endsAt = DateTime.UtcNow + _left;
        _timer.Start();
    }

    public void Pause()
    {
        if (!IsRunning) return;
        _left = Remaining;
        _timer.Stop();
    }

    public void Reset()
    {
        _timer.Stop();
        _left = _length;
    }

    private void Check()
    {
        if (DateTime.UtcNow < _endsAt) return;
        _timer.Stop();
        _left = _length;
        Finished?.Invoke();
    }

    private static TimeSpan Max(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Ceiling(t.TotalSeconds));
}
