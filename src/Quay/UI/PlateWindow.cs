using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Quay.Interop;

namespace Quay.UI;

/// <summary>
/// The blurred glass under the icons. It is a separate, click-through window because blur-behind applies to a whole
/// window: the icon window is taller than the bar (room for magnification) and must stay clear above the bar.
/// </summary>
internal sealed class PlateWindow : Window
{
    private IntPtr _hwnd;
    private int _w = -1, _h = -1, _r = -1;

    public PlateWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = false;
        IsHitTestVisible = false;
        Left = -32000; Top = -32000; Width = 8; Height = 8;
        Title = "Quay Glass";
    }

    public bool AcrylicGlass { get; set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Win32.AddExStyle(_hwnd, Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT);
        ApplyGlass();
    }

    public void ApplyGlass()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!Glass.Enable(_hwnd, AcrylicGlass, 0x10101010))
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x20, 0x20, 0x24)); // no blur available: solid fallback
    }

    /// <summary>Place the plate in physical pixels with a rounded region.</summary>
    public void Place(int x, int y, int w, int h, int radius)
    {
        if (_hwnd == IntPtr.Zero || w <= 0 || h <= 0) return;
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
        if (w == _w && h == _h && radius == _r) return;
        IntPtr rgn = Win32.CreateRoundRectRgn(0, 0, w + 1, h + 1, radius * 2, radius * 2);
        if (Win32.SetWindowRgn(_hwnd, rgn, true) == 0) Win32.DeleteObject(rgn); // on success the system owns the region
        _w = w; _h = h; _r = radius;
    }
}
