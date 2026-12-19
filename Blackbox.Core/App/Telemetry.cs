using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace Blackbox.Core;

public sealed record HardwareSample(double? Cpu, double RamUsedGb, double RamTotalGb, double? Gpu, double? GpuTemp, double? VramUsedGb, string? GpuName);

/// <summary>CPU, memory and NVIDIA GPU readings from Windows and the graphics driver. No extra drivers.</summary>
public sealed class Sensors
{
    private long _idle, _total;
    private IntPtr _gpu;
    private bool _nvml;
    private string? _gpuName;

    public Sensors()
    {
        try
        {
            if (nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out _gpu) == 0)
            {
                _nvml = true;
                var name = new byte[96];
                if (nvmlDeviceGetName(_gpu, name, name.Length) == 0) _gpuName = System.Text.Encoding.ASCII.GetString(name).TrimEnd('\0');
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    public HardwareSample Read()
    {
        double? cpu = null;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel + user; // kernel time includes idle
            if (_total > 0 && total > _total) cpu = Math.Clamp(100.0 * (1 - (double)(idle - _idle) / (total - _total)), 0, 100);
            (_idle, _total) = (idle, total);
        }
        var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref mem);
        const double gb = 1 << 30;

        double? gpu = null, temp = null, vram = null;
        if (_nvml)
        {
            if (nvmlDeviceGetUtilizationRates(_gpu, out var u) == 0) gpu = u.Gpu;
            if (nvmlDeviceGetTemperature(_gpu, 0, out var t) == 0) temp = t;
            if (nvmlDeviceGetMemoryInfo(_gpu, out var m) == 0) vram = m.Used / gb;
        }
        return new(cpu, (mem.TotalPhys - mem.AvailPhys) / gb, mem.TotalPhys / gb, gpu, temp, vram, _gpuName);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct MemoryInfo { public ulong Total, Free, Used; }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, int length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization u);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo info);
}

public enum FramePermission { NotGranted, NeedsSignIn, Active }

public sealed record FrameStats(double Fps, double FrameMs, double LowFps, float[] Recent);

/// <summary>
/// Frame timing from Windows' own graphics events (ETW). Nothing is injected into the game.
/// Needs membership of "Performance Log Users" (or admin). DirectX games only.
/// </summary>
public sealed class FrameMonitor : IDisposable
{
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const string SessionName = "BLACKBOX-FrameTiming";

    private TraceEventSession? _session;
    private readonly object _gate = new();
    private readonly Dictionary<int, (double Last, Queue<(double At, float Ms)> Frames)> _processes = [];
    private HashSet<int> _watch = [];

    public bool Running => _session != null;
    public string Problem { get; private set; } = "";

    public bool Start()
    {
        if (_session != null) return true;
        try
        {
            var session = new TraceEventSession(SessionName) { StopOnDispose = true };
            session.EnableProvider(Dxgi, TraceEventLevel.Informational);
            session.EnableProvider(D3D9, TraceEventLevel.Informational);
            session.Source.AllEvents += OnEvent;
            new Thread(() =>
            {
                try { session.Source.Process(); }
                catch (Exception e) { Log.Warn("Frame timing stopped: " + e.Message); }
            }) { IsBackground = true, Name = "Frame timing" }.Start();
            _session = session;
            Problem = "";
            return true;
        }
        catch (Exception e)
        {
            Problem = e is UnauthorizedAccessException || (uint)e.HResult == 0x80070005
                ? "Windows has not allowed BLACKBOX to read frame timing yet."
                : "Frame timing could not start: " + e.Message;
            return false;
        }
    }

    public void Stop()
    {
        _session?.Dispose();
        _session = null;
        lock (_gate) _processes.Clear();
    }

    public void Watch(IEnumerable<int> processIds)
    {
        lock (_gate)
        {
            _watch = processIds.ToHashSet();
            foreach (var id in _processes.Keys.Where(k => !_watch.Contains(k)).ToList()) _processes.Remove(id);
        }
    }

    private void OnEvent(TraceEvent e)
    {
        var present = (e.ProviderGuid == Dxgi && (int)e.ID == 42) || (e.ProviderGuid == D3D9 && (int)e.ID == 1);
        if (!present) return;
        lock (_gate)
        {
            if (!_watch.Contains(e.ProcessID)) return;
            Add(e.ProcessID, e.TimeStampRelativeMSec);
        }
    }

    internal void Add(int process, double atMs)
    {
        if (!_processes.TryGetValue(process, out var p)) p = (atMs, new Queue<(double, float)>());
        var delta = atMs - p.Last;
        if (delta is > 0 and < 1000) p.Frames.Enqueue((atMs, (float)delta));
        while (p.Frames.Count > 0 && atMs - p.Frames.Peek().At > 10_000) p.Frames.Dequeue();
        _processes[process] = (atMs, p.Frames);
    }

    public FrameStats? Read()
    {
        lock (_gate)
        {
            var frames = _processes.Values.Select(v => v.Frames).OrderByDescending(f => f.Count).FirstOrDefault();
            return frames is { Count: > 10 } ? Summarize(frames.Select(f => f.Ms).ToArray()) : null;
        }
    }

    /// <summary>FPS over the last second of frames; "low" is the average of the slowest 1%.</summary>
    public static FrameStats Summarize(float[] ms)
    {
        double sum = 0;
        var count = 0;
        for (var i = ms.Length - 1; i >= 0 && sum < 1000; i--, count++) sum += ms[i];
        var slow = ms.OrderByDescending(x => x).Take(Math.Max(1, ms.Length / 100)).Average();
        return new(1000.0 * count / sum, sum / count, 1000.0 / slow, ms.TakeLast(240).ToArray());
    }

    private static string GroupName() => ((System.Security.Principal.NTAccount)new System.Security.Principal.SecurityIdentifier("S-1-5-32-559")
        .Translate(typeof(System.Security.Principal.NTAccount))).Value.Split('\\').Last();

    /// <summary>Membership only takes effect in a sign-in started after it was granted.</summary>
    public static FramePermission Permission()
    {
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (me.Groups?.Any(g => g.Value == "S-1-5-32-559") == true) return FramePermission.Active;
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "net.exe"))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            psi.ArgumentList.Add("localgroup");
            psi.ArgumentList.Add(GroupName());
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return IsMember(output, me.Name) ? FramePermission.NeedsSignIn : FramePermission.NotGranted;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return FramePermission.NotGranted; }
    }

    /// <summary>Looks for the account in "net localgroup" output, which lists members with or without the machine name.</summary>
    public static bool IsMember(string listing, string account)
    {
        var shortName = account.Split('\\').Last();
        return listing.Split('\n').Select(l => l.Trim()).SkipWhile(l => !l.StartsWith("---")).Skip(1)
            .Any(l => l.Equals(account, StringComparison.OrdinalIgnoreCase) || l.Equals(shortName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds the current user to Performance Log Users. Shows the Windows admin prompt.</summary>
    public static bool RequestPermission()
    {
        var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "net.exe")) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        // the group's well-known SID is localised by name, so ask Windows for its local name
        foreach (var a in new[] { "localgroup", GroupName(), user, "/add" }) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode == 0 || Permission() != FramePermission.NotGranted; // already a member also fails "add"
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // prompt declined
    }

    public void Dispose() => Stop();
}
