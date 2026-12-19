using System.Runtime.InteropServices;

namespace Blackbox.Core;

public sealed class DisplayColors
{
    public double Brightness { get; set; }
    public double Contrast { get; set; } = 1;
    public double Gamma { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public double Warmth { get; set; }

    public DisplayColors Copy() => (DisplayColors)MemberwiseClone();
}

/// <summary>
/// Changes how the screen looks with Windows' own gamma ramp (brightness, contrast, gamma, warmth) and its
/// full-screen colour effect (colour strength). Both are put back when switched off or when the app closes.
/// </summary>
public static class Display
{
    public static readonly (string Name, DisplayColors Colors)[] Presets =
    [
        ("Normal", new()),
        ("Movie", new() { Brightness = -0.01, Contrast = 1.10, Gamma = 0.90, Saturation = 1.22 }),
        ("Vivid", new() { Contrast = 1.06, Gamma = 1.0, Saturation = 1.40 }),
        ("See in the dark", new() { Brightness = 0.03, Contrast = 1.0, Gamma = 1.35, Saturation = 1.10 }),
        ("Night", new() { Brightness = -0.06, Contrast = 0.95, Gamma = 0.97, Saturation = 0.95, Warmth = 0.6 })
    ];

    /// <summary>Red, green and blue curves of 256 steps each.</summary>
    public static ushort[] Ramp(DisplayColors c)
    {
        var ramp = new ushort[768];
        var warmth = Math.Clamp(c.Warmth, 0, 1);
        double[] channel = [1, 1 - 0.14 * warmth, 1 - 0.40 * warmth];
        for (var i = 0; i < 256; i++)
        {
            var v = Math.Pow(i / 255.0, 1 / Math.Clamp(c.Gamma, 0.5, 2));
            v = (v - 0.5) * Math.Clamp(c.Contrast, 0.7, 1.4) + 0.5 + Math.Clamp(c.Brightness, -0.2, 0.2);
            for (var k = 0; k < 3; k++)
            {
                // Windows refuses curves too far from a straight line, so stay inside what it accepts.
                var value = Math.Clamp(Math.Clamp(v, 0, 1) * channel[k] * 65535, i * 256 - 32768, i * 256 + 32768);
                ramp[k * 256 + i] = (ushort)Math.Clamp(value, 0, 65535);
            }
        }
        return ramp;
    }

    /// <summary>The 5x5 colour matrix for a colour strength; 1 leaves the picture as it is.</summary>
    public static float[] Matrix(double saturation)
    {
        var s = (float)Math.Clamp(saturation, 0, 2);
        float[] light = [0.2126f, 0.7152f, 0.0722f];
        var m = new float[25];
        for (var from = 0; from < 3; from++)
            for (var to = 0; to < 3; to++)
                m[from * 5 + to] = (1 - s) * light[from] + (from == to ? s : 0);
        m[18] = m[24] = 1;
        return m;
    }

    private static string Saved => Path.Combine(AppPaths.Data, "gamma.bin");
    private static bool _magnifier;

    public static ushort[]? Current()
    {
        var ramp = new ushort[768];
        var screen = MainScreen();
        try { return GetDeviceGammaRamp(screen, ramp) ? ramp : null; }
        finally { DeleteDC(screen); }
    }

    public static bool SetRamp(ushort[] ramp)
    {
        var screen = MainScreen();
        try { return SetDeviceGammaRamp(screen, ramp); }
        finally { DeleteDC(screen); }
    }

    public static bool SetSaturation(double saturation)
    {
        if (!_magnifier && !(_magnifier = MagInitialize())) return false;
        return MagSetFullscreenColorEffect(Matrix(saturation));
    }

    /// <returns>False if Windows refused part of it.</returns>
    public static bool Apply(DisplayColors colors)
    {
        // Keep what the screen had before, so calibration survives, even across a crash.
        if (!File.Exists(Saved) && Current() is { } before)
            File.WriteAllBytes(Saved, MemoryMarshal.AsBytes(before.AsSpan()).ToArray());
        var curve = SetRamp(Ramp(colors));
        var strength = SetSaturation(colors.Saturation);
        return curve && strength;
    }

    public static void Restore()
    {
        try
        {
            if (_magnifier) MagSetFullscreenColorEffect(Matrix(1));
            if (!File.Exists(Saved)) return;
            var bytes = File.ReadAllBytes(Saved);
            if (bytes.Length == 1536 && SetRamp(MemoryMarshal.Cast<byte, ushort>(bytes).ToArray())) File.Delete(Saved);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Restoring colours: " + e.Message); }
    }

    /// <summary>A drawing handle for the main screen, asked for by name: some PCs refuse gamma on the desktop as a whole.</summary>
    private static IntPtr MainScreen()
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var name = GetMonitorInfo(MonitorFromPoint(0, 1), ref info) ? info.Device : "DISPLAY";
        return CreateDC(null, name, null, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(long point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateDCW")] private static extern IntPtr CreateDC(string? driver, string device, string? output, IntPtr mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);
    [DllImport("gdi32.dll")] private static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
    [DllImport("Magnification.dll")] private static extern bool MagInitialize();
    [DllImport("Magnification.dll")] private static extern bool MagSetFullscreenColorEffect(float[] effect);
}
