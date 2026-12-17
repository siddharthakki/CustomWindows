using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Quay.Core;

namespace Quay.Services;

/// <summary>
/// CPU, memory and network throughput, sampled every two seconds while something listens. Keeps a minute of history
/// for the sparklines. Everything is read locally; nothing leaves the PC.
/// </summary>
internal sealed class SystemStats
{
    public const int HistoryLength = 30; // 30 samples × 2 s = one minute

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private ulong _idle, _kernel, _user;
    private long _rx, _tx;
    private DateTime _netAt;
    private int _listeners;

    public double Cpu { get; private set; }               // 0..1
    public double Memory { get; private set; }            // 0..1
    public ulong MemoryUsed { get; private set; }
    public ulong MemoryTotal { get; private set; }
    public double DownBytesPerSec { get; private set; }
    public double UpBytesPerSec { get; private set; }
    public Queue<double> CpuHistory { get; } = new();
    public Queue<double> MemoryHistory { get; } = new();

    public event Action? Updated;

    public SystemStats() => _timer.Tick += (_, _) => Sample();

    public void Subscribe()
    {
        if (_listeners++ == 0)
        {
            Sample();
            _timer.Start();
        }
    }

    public void Unsubscribe()
    {
        if (--_listeners <= 0) { _listeners = 0; _timer.Stop(); }
    }

    private void Sample()
    {
        try
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                ulong i = ToUlong(idle), k = ToUlong(kernel), u = ToUlong(user);
                if (_kernel != 0) Cpu = CpuLoad(i - _idle, k - _kernel, u - _user);
                _idle = i; _kernel = k; _user = u;
            }

            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                MemoryTotal = mem.ullTotalPhys;
                MemoryUsed = mem.ullTotalPhys - mem.ullAvailPhys;
                Memory = MemoryTotal == 0 ? 0 : (double)MemoryUsed / MemoryTotal;
            }

            long rx = 0, tx = 0;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var st = nic.GetIPStatistics();
                rx += st.BytesReceived; tx += st.BytesSent;
            }
            var now = DateTime.UtcNow;
            if (_netAt != default)
            {
                double secs = Math.Max(0.5, (now - _netAt).TotalSeconds);
                DownBytesPerSec = Math.Max(0, (rx - _rx) / secs);
                UpBytesPerSec = Math.Max(0, (tx - _tx) / secs);
            }
            _rx = rx; _tx = tx; _netAt = now;

            Push(CpuHistory, Cpu);
            Push(MemoryHistory, Memory);
            Updated?.Invoke();
        }
        catch (Exception ex) { Log.Error("System stats sample failed", ex); }
    }

    /// <summary>Busy share of CPU time between two samples. Kernel time includes idle time, as Windows reports it.</summary>
    internal static double CpuLoad(ulong idleDelta, ulong kernelDelta, ulong userDelta)
    {
        ulong total = kernelDelta + userDelta;
        if (total == 0) return 0;
        return Math.Clamp(1.0 - (double)idleDelta / total, 0, 1);
    }

    private static void Push(Queue<double> q, double v)
    {
        q.Enqueue(v);
        while (q.Count > HistoryLength) q.Dequeue();
    }

    internal static string Bytes(double b)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
        return i == 0 ? $"{b:0} {units[i]}" : b >= 100 ? $"{b:0} {units[i]}" : $"{b:0.#} {units[i]}";
    }

    internal static string Speed(double bytesPerSec) => Bytes(bytesPerSec) + "/s";

    /// <summary>The processes using the most CPU over a short window. Slow-ish: call off the UI thread.</summary>
    public static List<(string Name, double Cpu, long Memory)> TopProcesses(int count, TimeSpan window)
    {
        var first = new Dictionary<int, (string Name, TimeSpan Cpu)>();
        foreach (var p in Process.GetProcesses())
        {
            try { first[p.Id] = (p.ProcessName, p.TotalProcessorTime); }
            catch { /* protected or gone */ }
            finally { p.Dispose(); }
        }
        Thread.Sleep(window);
        var result = new List<(string, double, long)>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == 0 || !first.TryGetValue(p.Id, out var before)) continue;
                double share = (p.TotalProcessorTime - before.Cpu).TotalMilliseconds / (window.TotalMilliseconds * Environment.ProcessorCount);
                result.Add((before.Name, Math.Clamp(share, 0, 1), p.WorkingSet64));
            }
            catch { }
            finally { p.Dispose(); }
        }
        return result
            .GroupBy(r => r.Item1, StringComparer.OrdinalIgnoreCase)        // browsers run many processes: show them as one
            .Select(g => (g.Key, g.Sum(x => x.Item2), g.Sum(x => x.Item3)))
            .OrderByDescending(r => r.Item2).ThenByDescending(r => r.Item3)
            .Take(count)
            .ToList();
    }

    private static ulong ToUlong(FILETIME f) => ((ulong)f.dwHighDateTime << 32) | f.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime, dwHighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
}
