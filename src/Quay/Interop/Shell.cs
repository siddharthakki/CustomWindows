using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Quay.Interop;

/// <summary>Shell helpers: high-resolution icons, display names and shell properties (AppUserModelID, .lnk targets).</summary>
internal static class Shell
{
    public static readonly PROPERTYKEY PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    public static readonly PROPERTYKEY PKEY_Link_TargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);

    private static Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    private const uint SIGDN_NORMALDISPLAY = 0;
    private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;
    private const ushort VT_LPWSTR = 31;

    /// <summary>Icon for a file, .lnk, or shell parsing name such as shell:AppsFolder\{AUMID}. Must run on an STA thread.</summary>
    public static BitmapSource? GetIcon(string parsingName, int sizePx)
    {
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref IID_IShellItem, out IShellItem? item) != 0 || item is null)
            return null;
        try
        {
            if (item is not IShellItemImageFactory factory) return null;
            if (factory.GetImage(new SIZE(sizePx, sizePx), SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY, out IntPtr hbmp) != 0 || hbmp == IntPtr.Zero)
                return null;
            try { return Bitmaps.FromHBitmap(hbmp); }
            finally { Win32.DeleteObject(hbmp); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    public static string? GetDisplayName(string parsingName)
    {
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref IID_IShellItem, out IShellItem? item) != 0 || item is null)
            return null;
        try
        {
            if (item.GetDisplayName(SIGDN_NORMALDISPLAY, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    /// <summary>
    /// Every app in Start's "All apps" (classic and Store apps alike): display name and its parsing name inside
    /// shell:AppsFolder, which both launches it and gives its icon. Must run on an STA thread.
    /// </summary>
    public static List<(string Name, string ParsingName)> EnumerateAppsFolder()
    {
        var apps = new List<(string, string)>();
        if (SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref IID_IShellItem, out IShellItem? folder) != 0 || folder is null)
            return apps;
        IEnumShellItems? items = null;
        try
        {
            var bhid = new Guid("94f60519-2850-4924-aa5a-d15e84868039");   // BHID_EnumItems
            var iid = new Guid("70629033-e363-4a28-a567-0db78006e6d7");    // IEnumShellItems
            if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out IntPtr pEnum) != 0 || pEnum == IntPtr.Zero) return apps;
            items = (IEnumShellItems)Marshal.GetObjectForIUnknown(pEnum);
            Marshal.Release(pEnum);
            while (items.Next(1, out IShellItem? item, out uint fetched) == 0 && fetched == 1 && item is not null)
            {
                try
                {
                    string? name = Read(item, SIGDN_NORMALDISPLAY), parsing = Read(item, SIGDN_PARENTRELATIVEPARSING);
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(parsing)) apps.Add((name, parsing));
                }
                finally { Marshal.ReleaseComObject(item); }
            }
        }
        finally
        {
            if (items is not null) Marshal.ReleaseComObject(items);
            Marshal.ReleaseComObject(folder);
        }
        return apps;

        static string? Read(IShellItem item, uint sigdn)
        {
            if (item.GetDisplayName(sigdn, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
    }

    private const uint SIGDN_PARENTRELATIVEPARSING = 0x80018001;

    /// <summary>Read a string property of a file through the shell's property system (works for .lnk files).</summary>
    public static string? GetFileProperty(string path, PROPERTYKEY key)
    {
        if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref IID_IPropertyStore, out IPropertyStore? store) != 0 || store is null)
            return null;
        return ReadString(store, key);
    }

    /// <summary>The AppUserModelID a window declares, if any. Packaged apps and many Win32 apps (browsers) set one.</summary>
    public static string? GetWindowAppId(IntPtr hwnd)
    {
        if (SHGetPropertyStoreForWindow(hwnd, ref IID_IPropertyStore, out IPropertyStore? store) != 0 || store is null)
            return null;
        return ReadString(store, PKEY_AppUserModel_ID);
    }

    private static string? ReadString(IPropertyStore store, PROPERTYKEY key)
    {
        try
        {
            if (store.GetValue(ref key, out PROPVARIANT pv) != 0) return null;
            try { return pv.vt == VT_LPWSTR && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) : null; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem? item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr pbc, int flags, ref Guid riid, out IPropertyStore? store);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, out IPropertyStore? store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pv);
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
    public PROPERTYKEY(Guid f, uint p) { fmtid = f; pid = p; }
}

[StructLayout(LayoutKind.Sequential)]
internal struct PROPVARIANT
{
    public ushort vt;
    private ushort r1, r2, r3;
    public IntPtr p;
    private IntPtr p2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SIZE
{
    public int cx, cy;
    public SIZE(int x, int y) { cx = x; cy = y; }
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetParent(out IShellItem parent);
    [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
    [PreserveSig] int GetAttributes(uint mask, out uint attribs);
    [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
}

[ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IEnumShellItems
{
    [PreserveSig] int Next(uint count, out IShellItem? item, out uint fetched);
}

[ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemImageFactory
{
    [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
    [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
    [PreserveSig] int Commit();
}

/// <summary>Converts a 32-bit shell HBITMAP (premultiplied alpha) into a frozen WPF bitmap without losing transparency.</summary>
internal static class Bitmaps
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr obj, int size, out BITMAP bmp);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);

    public static BitmapSource? FromHBitmap(IntPtr hbmp)
    {
        if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, // negative = top-down rows
            biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        var px = new byte[w * h * 4];
        IntPtr hdc = Win32.GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(hdc, hbmp, 0, (uint)h, px, ref header, 0) == 0) return null;
        }
        finally { Win32.ReleaseDC(IntPtr.Zero, hdc); }

        // Legacy icons sometimes come back with an all-zero alpha channel: treat them as opaque.
        bool anyAlpha = false;
        for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
        src.Freeze();
        return src;
    }
}
