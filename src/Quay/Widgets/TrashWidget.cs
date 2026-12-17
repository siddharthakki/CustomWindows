using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Quay.Interop;
using Quay.Services;
using Quay.UI;

namespace Quay.Widgets;

/// <summary>
/// The Recycle Bin: shows empty/full, opens on click, accepts dropped files (moved to the bin, undoable),
/// and offers Empty Recycle Bin, which goes through Windows' own confirmation.
/// </summary>
internal sealed class TrashWidget : DockWidget
{
    private const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private long _items = -1;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };

    public override string Key => "trash";
    public override bool CanSitOnDesktop => false;
    public override string DisplayName => "Recycle Bin";
    public override string Title => _items switch
    {
        <= 0 => "Recycle Bin",
        1 => "Recycle Bin · 1 item",
        _ => $"Recycle Bin · {_items:N0} items",
    };

    public override void Start()
    {
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Canvas.Children.Add(_image);
        _poll.Tick += (_, _) => Refresh();
        _poll.Start();
        Refresh();
    }

    public override void Dispose() => _poll.Stop();

    private void Refresh()
    {
        long count = QueryCount();
        if (count == _items) return;
        bool wasEmpty = _items <= 0;
        _items = count;
        if (_image.Source is null || wasEmpty != (count <= 0)) Redraw();
        RaiseChanged();
    }

    /// <summary>The shell draws the bin itself, so it matches Windows and switches between empty and full.</summary>
    protected override void Redraw()
    {
        try { _image.Source = Shell.GetIcon(RecycleBin, 256); }
        catch (Exception ex) { Quay.Core.Log.Error("Recycle Bin icon failed", ex); }
    }

    public override bool Click(Point anchorPx, Action closed)
    {
        Launcher.Start("shell:RecycleBinFolder");
        return false;
    }

    public override IEnumerable<MenuEntry> MenuEntries()
    {
        yield return MenuEntry.Action("Open", () => Launcher.Start("shell:RecycleBinFolder"));
        if (_items > 0)
            yield return MenuEntry.Action("Empty Recycle Bin…", () =>
            {
                SHEmptyRecycleBin(IntPtr.Zero, null, 0); // Windows asks for confirmation itself
                Refresh();
            });
    }

    public override bool CanDrop(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop);

    public override void Drop(IDataObject data)
    {
        if (data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = string.Join('\0', paths) + "\0\0",
            fFlags = FOF_ALLOWUNDO, // to the Recycle Bin, never a permanent delete
        };
        int rc = SHFileOperation(ref op);
        if (rc != 0) Quay.Core.Log.Error($"Moving {paths.Length} item(s) to the Recycle Bin failed: 0x{rc:X}");
        Refresh();
    }

    private static long QueryCount()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? info.i64NumItems : 0;
    }

    // ---------------------------------------------------------------- interop

    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x40;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)] // natural 8-byte packing on x64 and arm64
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);
}
