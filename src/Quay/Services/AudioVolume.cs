using System.Runtime.InteropServices;
using Quay.Core;

namespace Quay.Services;

/// <summary>Master volume and mute of the default playback device (Core Audio).</summary>
internal static class AudioVolume
{
    private static Guid _context = Guid.Empty;

    /// <summary>0..1, or null when there is no playback device.</summary>
    public static float? Get() => With(v => { v.GetMasterVolumeLevelScalar(out float level); return (float?)level; }, null);

    public static void Set(float level) => With(v => { v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref _context); return 0; }, 0);

    public static bool IsMuted() => With(v => { v.GetMute(out bool m); return m; }, false);

    public static void SetMuted(bool muted) => With(v => { v.SetMute(muted, ref _context); return 0; }, 0);

    private static T With<T>(Func<IAudioEndpointVolume, T> use, T fallback)
    {
        object? enumerator = null, device = null, endpoint = null;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!);
            ((IMMDeviceEnumerator)enumerator!).GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out var dev);
            device = dev;
            var iid = typeof(IAudioEndpointVolume).GUID;
            dev.Activate(ref iid, 1 /* CLSCTX_INPROC_SERVER */, IntPtr.Zero, out endpoint);
            return use((IAudioEndpointVolume)endpoint);
        }
        catch (Exception ex)
        {
            Log.Error("Volume control failed", ex);
            return fallback;
        }
        finally
        {
            foreach (var o in new[] { endpoint, device, enumerator })
                if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float levelDb, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float levelDb);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float levelDb);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
