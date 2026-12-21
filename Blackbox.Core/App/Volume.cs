using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Blackbox.Core;

/// <summary>
/// Volume of the music player alone, so a game stays as loud as it was. Falls back to the
/// Windows volume when the player's audio stream cannot be identified.
/// </summary>
public static class Volume
{
    /// <summary>Does this audio process belong to the media app Windows named?</summary>
    public static bool Matches(string appId, string processName)
    {
        var id = appId.ToLowerInvariant();
        var name = processName.ToLowerInvariant();
        if (id.Contains("308046b0af4a39cb")) return name == "firefox"; // Firefox reports a hash
        return name.Length >= 3 && id.Contains(name);
    }

    /// <returns>Level 0..1 and whether it is the player's own volume; null if audio is unavailable.</returns>
    public static (float Level, bool AppOnly)? Get(string appId)
    {
        try
        {
            var sessions = Find(appId);
            if (sessions.Count > 0 && sessions[0].GetMasterVolume(out var level) == 0) return (level, true);
            return Endpoint() is { } e && e.GetMasterVolumeLevelScalar(out var master) == 0 ? (master, false) : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
    }

    public static void Set(string appId, float level)
    {
        level = Math.Clamp(level, 0, 1);
        var context = Guid.Empty;
        try
        {
            var sessions = Find(appId);
            foreach (var s in sessions) s.SetMasterVolume(level, ref context);
            if (sessions.Count == 0) Endpoint()?.SetMasterVolumeLevelScalar(level, ref context);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { Log.Warn("Volume not changed: " + e.Message); }
    }

    /// <summary>The PC's own volume (or, with microphone, the default mic). Null means there is no such device.</summary>
    public static (float Level, bool Muted)? System(bool microphone)
    {
        try
        {
            if (Endpoint(microphone) is not { } e || e.GetMasterVolumeLevelScalar(out var level) != 0 || e.GetMute(out var muted) != 0) return null;
            return (level, muted);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return null; }
    }

    public static void SetSystem(bool microphone, float? level, bool? muted)
    {
        var context = Guid.Empty;
        try
        {
            if (Endpoint(microphone) is not { } e) return;
            if (level is { } l) e.SetMasterVolumeLevelScalar(Math.Clamp(l, 0, 1), ref context);
            if (muted is { } m) e.SetMute(m, ref context);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { Log.Warn("Volume not changed: " + e.Message); }
    }

    private static IAudioEndpointVolume? Endpoint(bool microphone)
    {
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        if (enumerator.GetDefaultAudioEndpoint(microphone ? 1 : 0, 1, out var device) != 0) return null;
        var iid = typeof(IAudioEndpointVolume).GUID;
        return device.Activate(ref iid, 23, IntPtr.Zero, out var o) == 0 ? (IAudioEndpointVolume)o : null;
    }

    private static IMMDevice? Device()
    {
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        return enumerator.GetDefaultAudioEndpoint(0, 1, out var device) == 0 ? device : null;
    }

    private static T? Activate<T>() where T : class
    {
        var iid = typeof(T).GUID;
        return Device() is { } d && d.Activate(ref iid, 23, IntPtr.Zero, out var o) == 0 ? (T)o : null;
    }

    private static IAudioEndpointVolume? Endpoint() => Activate<IAudioEndpointVolume>();

    private static List<ISimpleAudioVolume> Find(string appId)
    {
        var found = new List<ISimpleAudioVolume>();
        if (appId.Length == 0 || Activate<IAudioSessionManager2>() is not { } manager) return found;
        if (manager.GetSessionEnumerator(out var list) != 0 || list.GetCount(out var count) != 0) return found;
        for (var i = 0; i < count; i++)
        {
            if (list.GetSession(i, out var session) != 0 || session.GetProcessId(out var pid) != 0 || pid == 0) continue;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (Matches(appId, process.ProcessName)) found.Add((ISimpleAudioVolume)session);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // it just exited
        }
        return found;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr id, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr id, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(IntPtr group, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out int processId);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float decibels, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float decibels);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float decibels, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float decibels);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
