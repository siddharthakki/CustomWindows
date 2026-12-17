using System.Runtime.InteropServices;

namespace Quay.Interop;

/// <summary>
/// Blur-behind for a window, using the accent policy that the Windows shell itself uses for its flyouts.
/// Unlike Mica/Acrylic system backdrops, this keeps working while the window is inactive, which a dock always is.
/// </summary>
internal static class Glass
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0, ACCENT_ENABLE_BLURBEHIND = 3, ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    /// <param name="acrylic">Acrylic adds DWM tint and noise but can lag while the window resizes; plain blur is the safe default.</param>
    /// <param name="tintAbgr">Acrylic tint in 0xAABBGGRR. Ignored for plain blur.</param>
    public static bool Enable(IntPtr hwnd, bool acrylic, uint tintAbgr = 0x01000000)
    {
        var policy = new AccentPolicy
        {
            AccentState = acrylic ? ACCENT_ENABLE_ACRYLICBLURBEHIND : ACCENT_ENABLE_BLURBEHIND,
            GradientColor = tintAbgr,
        };
        return Apply(hwnd, policy);
    }

    public static bool Disable(IntPtr hwnd) => Apply(hwnd, new AccentPolicy { AccentState = ACCENT_DISABLED });

    private static bool Apply(IntPtr hwnd, AccentPolicy policy)
    {
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(policy, ptr, false);
            var data = new WindowCompositionAttributeData { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
            return SetWindowCompositionAttribute(hwnd, ref data) != 0;
        }
        catch (EntryPointNotFoundException) { return false; }
        finally { Marshal.FreeHGlobal(ptr); }
    }
}
