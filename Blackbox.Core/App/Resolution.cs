using System.Runtime.InteropServices;

namespace Blackbox.Core;

/// <summary>Screen resolutions, through Windows' own display settings. Only sizes the screen itself lists are used.</summary>
public static class Resolution
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public ushort Spec, Driver, Size, Extra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TtOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public ushort LogPixels;
        public uint Bits, Width, Height, Flags, Frequency, IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanWidth, PanHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")] private static extern bool Enum(string device, int index, ref Mode mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")] private static extern int Change(string device, ref Mode mode, IntPtr window, uint flags, IntPtr extra);

    private static List<Mode> Modes(string device)
    {
        var all = new List<Mode>();
        var mode = new Mode { Size = (ushort)Marshal.SizeOf<Mode>() };
        for (var i = 0; Enum(device, i, ref mode); i++) if (mode.Bits == 32 && mode.Width >= 1024) all.Add(mode);
        return all;
    }

    public static List<(int Width, int Height)> List(string device) =>
        Modes(device).Select(m => ((int)m.Width, (int)m.Height)).Distinct().OrderByDescending(m => m.Item1 * m.Item2).Take(12).ToList();

    /// <summary>Not saved to Windows: a restart puts the usual resolution back.</summary>
    public static bool Set(string device, int width, int height)
    {
        var found = Modes(device).Where(m => m.Width == width && m.Height == height).OrderByDescending(m => m.Frequency).ToList();
        if (found.Count == 0) return false;
        var mode = found[0];
        return Change(device, ref mode, IntPtr.Zero, 4, IntPtr.Zero) == 0; // 4: only for now
    }
}
