using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Blackbox.Core.Controllers;

public abstract class Device : IDisposable
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required ControllerKind Kind { get; init; }
    public string Connection { get; protected set; } = "Unknown";
    public int? Battery { get; protected set; }
    public bool Charging { get; protected set; }
    public bool Connected { get; protected set; } = true;
    public string Limitation { get; protected set; } = "";
    /// <summary>Device instance ids that can be hidden from games.</summary>
    public List<string> InstanceIds { get; } = [];
    public abstract PadState Read();
    public virtual void Rumble(byte large, byte small) { }
    /// <summary>Colours the light bar, on controllers that have one.</summary>
    public virtual void Light(byte red, byte green, byte blue) { }
    public virtual void Dispose() { }
}

// ---------------------------------------------------------------- PlayStation over HID

public sealed class SonyDevice : Device
{
    private readonly FileStream _stream;
    private readonly bool _bluetooth;
    private readonly Thread _reader;
    private readonly AutoResetEvent _signal;
    private readonly object _gate = new();
    private PadState _state;
    private volatile bool _closing;
    public long Reports { get; private set; }

    private readonly int _outputLength, _featureLength;
    private int _basic;

    public SonyDevice(FileStream stream, bool bluetooth, int reportLength, int outputLength, int featureLength, AutoResetEvent signal)
    {
        (_outputLength, _featureLength) = (outputLength, featureLength);
        _stream = stream;
        _bluetooth = bluetooth;
        _signal = signal;
        Connection = bluetooth ? "Bluetooth" : "USB";
        _reader = new Thread(() => Loop(reportLength)) { IsBackground = true, Name = "HID reader", Priority = ThreadPriority.AboveNormal };
    }

    public void Start() => _reader.Start();

    private void Loop(int length)
    {
        var buffer = new byte[Math.Max(length, 64)];
        try
        {
            while (!_closing)
            {
                var n = _stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                if (!SonyReport.Parse(buffer.AsSpan(0, n), Kind, _bluetooth, out var s, out var battery, out var charging)) continue;
                lock (_gate) { _state = s; Reports++; }
                if (battery != null) { Battery = battery; Charging = charging; }
                if (!s.HasGyro)
                {
                    Limitation = "Bluetooth basic mode: no gyro or battery data.";
                    // A pad that has just reconnected can miss the first request for full reports.
                    if (_bluetooth && ++_basic % 250 == 0 && _basic <= 2000) Hid.Feature(_stream.SafeFileHandle, 0x05, Math.Max(_featureLength, 41));
                }
                else Limitation = "";
                _signal.Set();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or UnauthorizedAccessException) { }
        Connected = false;
        lock (_gate) _state = default; // never leave a button held
        if (!_closing) _signal.Set();
    }

    public override PadState Read() { lock (_gate) return _state; }

    public override void Rumble(byte large, byte small) => Send(() => SonyOutput.Rumble(Kind, _bluetooth, large, small, _outputLength));

    private bool _lightTaken;

    public override void Light(byte red, byte green, byte blue)
    {
        // over Bluetooth a DualSense keeps its own blue light until told to let go of it
        if (_bluetooth && Kind == ControllerKind.DualSense && !_lightTaken) Send(() => SonyOutput.ReleaseLight(_outputLength));
        _lightTaken = true;
        Send(() => SonyOutput.Light(Kind, _bluetooth, red, green, blue, _outputLength));
    }

    private void Send(Func<byte[]> make)
    {
        if (!Connected) return;
        try
        {
            var report = make();
            lock (_stream)
            {
                _stream.Write(report, 0, report.Length);
                _stream.Flush();
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException or NotSupportedException)
        {
            if (!_writeFailed) Log.Warn($"{Name}: could not send to the controller: {e.Message}");
            _writeFailed = true;
        }
    }

    private bool _writeFailed;

    public override void Dispose()
    {
        _closing = true;
        Native.CancelIoEx(_stream.SafeFileHandle, IntPtr.Zero);
        _reader.Join(500);
        _stream.Dispose();
    }
}

// ---------------------------------------------------------------- XInput

public sealed class XInputDevice : Device
{
    public int Slot { get; init; }
    private PadState _state;

    public XInputDevice() => Refresh();

    public void Refresh()
    {
        if (Native.XInputGetBatteryInformation(Slot, 0, out var b) != 0) return;
        Connection = b.Type == 1 ? "Wired (USB)" : b.Type is 2 or 3 ? "Wireless" : "Unknown";
        Battery = b.Type is 2 or 3 ? new[] { 5, 30, 65, 100 }[Math.Min(b.Level, (byte)3)] : null;
    }

    public override PadState Read()
    {
        if (Native.XInputGetState(Slot, out var x) != 0) { Connected = false; return _state = default; }
        Connected = true;
        return _state = FromRaw(x.Gamepad.Buttons, x.Gamepad.LT, x.Gamepad.RT, x.Gamepad.LX, x.Gamepad.LY, x.Gamepad.RX, x.Gamepad.RY);
    }

    public static readonly (ushort Bit, Pad Pad)[] Bits =
    [
        (0x0001, Pad.Up), (0x0002, Pad.Down), (0x0004, Pad.Left), (0x0008, Pad.Right), (0x0010, Pad.Start), (0x0020, Pad.Back),
        (0x0040, Pad.L3), (0x0080, Pad.R3), (0x0100, Pad.LB), (0x0200, Pad.RB), (0x0400, Pad.Guide),
        (0x1000, Pad.South), (0x2000, Pad.East), (0x4000, Pad.West), (0x8000, Pad.North)
    ];

    public static PadState FromRaw(ushort buttons, byte lt, byte rt, short lx, short ly, short rx, short ry)
    {
        static float Axis(short v) => Math.Max(v / 32767f, -1);
        var s = new PadState { LT = lt / 255f, RT = rt / 255f, LX = Axis(lx), LY = Axis(ly), RX = Axis(rx), RY = Axis(ry) };
        foreach (var (bit, pad) in Bits)
            if ((buttons & bit) != 0) s.Buttons |= pad;
        if (s.LT > 0.25f) s.Buttons |= Pad.LT;
        if (s.RT > 0.25f) s.Buttons |= Pad.RT;
        return s;
    }

    public override void Rumble(byte large, byte small)
    {
        var v = new Native.Vibration { Left = (ushort)(large * 257), Right = (ushort)(small * 257) };
        Native.XInputSetState(Slot, ref v);
    }
}

// ---------------------------------------------------------------- Other DirectInput-class pads

public sealed class GenericDevice : Device
{
    public int Index { get; init; }
    public bool HasZR { get; init; }

    public GenericDevice()
    {
        Connection = "Unknown";
        Limitation = "Generic controller: button order varies by maker. Check it in the tester and remap as needed.";
    }

    public override PadState Read()
    {
        var info = new Native.JoyInfoEx { Size = Marshal.SizeOf<Native.JoyInfoEx>(), Flags = 0xFF };
        if (Native.joyGetPosEx(Index, ref info) != 0) { Connected = false; return default; }
        Connected = true;
        static float Axis(int v) => Math.Clamp(v / 32767.5f - 1, -1, 1);
        var s = new PadState { LX = Axis(info.X), LY = -Axis(info.Y), RX = Axis(info.Z), RY = HasZR ? -Axis(info.R) : 0 };
        Pad[] order = [Pad.South, Pad.East, Pad.West, Pad.North, Pad.LB, Pad.RB, Pad.LT, Pad.RT, Pad.Back, Pad.Start, Pad.L3, Pad.R3];
        for (var i = 0; i < order.Length; i++)
            if ((info.Buttons & (1 << i)) != 0) s.Buttons |= order[i];
        s.LT = (s.Buttons & Pad.LT) != 0 ? 1 : 0;
        s.RT = (s.Buttons & Pad.RT) != 0 ? 1 : 0;
        if (info.Pov != 0xFFFF)
        {
            var a = info.Pov / 100;
            if (a >= 315 || a <= 45) s.Buttons |= Pad.Up;
            if (a is >= 45 and <= 135) s.Buttons |= Pad.Right;
            if (a is >= 135 and <= 225) s.Buttons |= Pad.Down;
            if (a is >= 225 and <= 315) s.Buttons |= Pad.Left;
        }
        return s;
    }
}

// ---------------------------------------------------------------- discovery

public interface IDeviceSource : IDisposable
{
    IReadOnlyList<Device> Devices { get; }
    (List<Device> Added, List<Device> Removed) Scan(IReadOnlySet<int> virtualSlots);
}

/// <summary>Keeps the list of physical controllers current. Virtual pads created by STXCORE are excluded.</summary>
public sealed class DeviceManager : IDeviceSource
{
    private readonly List<Device> _devices = [];
    private readonly AutoResetEvent _signal;

    public DeviceManager(AutoResetEvent signal) => _signal = signal;

    public IReadOnlyList<Device> Devices { get { lock (_devices) return _devices.ToList(); } }

    /// <returns>Controllers that appeared and disappeared since the last scan.</returns>
    public (List<Device> Added, List<Device> Removed) Scan(IReadOnlySet<int> virtualSlots)
    {
        var added = new List<Device>();
        var removed = new List<Device>();
        lock (_devices)
        {
            var hid = Hid.Enumerate().ToList();

            foreach (var d in _devices.ToList())
            {
                var gone = !d.Connected
                           || (d is SonyDevice && hid.All(h => h.Path != d.Id))
                           || (d is XInputDevice x && (virtualSlots.Contains(x.Slot) || Native.XInputGetState(x.Slot, out _) != 0));
                if (!gone) continue;
                _devices.Remove(d);
                removed.Add(d);
                d.Dispose();
            }

            foreach (var h in hid.Where(h => !h.Virtual && h.Vendor == 0x054C && SonyKind(h.Product) != null))
            {
                if (_devices.Any(d => d.Id == h.Path) || Hid.Open(h.Path) is not { } stream) continue;
                var kind = SonyKind(h.Product)!.Value;
                var bt = h.Path.Contains("00001124-0000-1000-8000-00805f9b34fb", StringComparison.OrdinalIgnoreCase);
                if (!Hid.Describe(stream.SafeFileHandle, out var length, out var outLength, out var featureLength)) { stream.Dispose(); continue; }
                // Reading this feature report switches Bluetooth pads into full reports.
                if (bt) Hid.Feature(stream.SafeFileHandle, 0x05, Math.Max(featureLength, 41));
                var device = new SonyDevice(stream, bt, length, outLength, featureLength, _signal)
                {
                    Id = h.Path, Kind = kind,
                    Name = kind == ControllerKind.DualSense ? (h.Product == 0x0DF2 ? "DualSense Edge" : "DualSense") : "DualShock 4"
                };
                device.InstanceIds.Add(h.InstanceId);
                device.Start();
                _devices.Add(device);
                added.Add(device);
            }

            for (var slot = 0; slot < 4; slot++)
            {
                if (virtualSlots.Contains(slot) || _devices.Any(d => d is XInputDevice x && x.Slot == slot)) continue;
                if (Native.XInputGetState(slot, out _) != 0) continue;
                var device = new XInputDevice { Slot = slot, Id = $"xinput{slot}", Kind = ControllerKind.Xbox, Name = $"Xbox / XInput controller {slot + 1}" };
                device.Refresh();
                device.InstanceIds.AddRange(hid.Where(h => h.Path.Contains("ig_", StringComparison.OrdinalIgnoreCase) && !h.Virtual).Select(h => h.InstanceId));
                _devices.Add(device);
                added.Add(device);
            }
            foreach (var x in _devices.OfType<XInputDevice>()) x.Refresh();

            var handled = hid.Where(h => h.Path.Contains("ig_", StringComparison.OrdinalIgnoreCase)).Select(h => (h.Vendor, h.Product)).ToHashSet();
            for (var i = 0; i < Native.joyGetNumDevs() && i < 16; i++)
            {
                if (_devices.Any(d => d is GenericDevice g && g.Index == i)) continue;
                if (Native.joyGetDevCaps(i, out var caps, Marshal.SizeOf<Native.JoyCaps>()) != 0) continue;
                if (caps.Vendor is 0x054C or 0x045E || handled.Contains((caps.Vendor, caps.Product))) continue;
                var info = new Native.JoyInfoEx { Size = Marshal.SizeOf<Native.JoyInfoEx>(), Flags = 0xFF };
                if (Native.joyGetPosEx(i, ref info) != 0) continue;
                var device = new GenericDevice
                {
                    Index = i, Id = $"joy{i}", Kind = ControllerKind.Generic, HasZR = caps.NumAxes >= 4,
                    Name = $"Controller {caps.Vendor:X4}:{caps.Product:X4}"
                };
                device.InstanceIds.AddRange(hid.Where(h => h.Vendor == caps.Vendor && h.Product == caps.Product).Select(h => h.InstanceId));
                _devices.Add(device);
                added.Add(device);
            }
        }
        return (added, removed);
    }

    public static ControllerKind? SonyKind(int product) => product switch
    {
        0x05C4 or 0x09CC or 0x0BA0 => ControllerKind.DualShock4,
        0x0CE6 or 0x0DF2 => ControllerKind.DualSense,
        _ => null
    };

    public void Dispose()
    {
        lock (_devices)
        {
            foreach (var d in _devices) d.Dispose();
            _devices.Clear();
        }
    }
}

public sealed record HidInfo(string Path, string InstanceId, int Vendor, int Product, bool Virtual);

public static class Hid
{
    public static IEnumerable<HidInfo> Enumerate()
    {
        Native.HidD_GetHidGuid(out var guid);
        var set = Native.SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12); // present | interface
        if (set == new IntPtr(-1)) yield break;
        try
        {
            for (var i = 0; ; i++)
            {
                var data = new Native.InterfaceData { Size = Marshal.SizeOf<Native.InterfaceData>() };
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data)) break;
                var dev = new Native.DevInfo { Size = Marshal.SizeOf<Native.DevInfo>() };
                Native.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var needed, IntPtr.Zero);
                if (needed <= 0) continue;
                var detail = Marshal.AllocHGlobal(needed);
                string? path = null;
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (Native.SetupDiGetDeviceInterfaceDetail(set, ref data, detail, needed, out _, ref dev))
                        path = Marshal.PtrToStringUni(detail + 4);
                }
                finally { Marshal.FreeHGlobal(detail); }
                if (path == null) continue;
                var id = new char[512];
                if (!Native.SetupDiGetDeviceInstanceId(set, ref dev, id, id.Length, out var length)) continue;
                var instance = new string(id, 0, Math.Max(0, length - 1));
                if (ParseIds(path) is not var (vendor, product)) continue;
                yield return new(path, instance, vendor, product, IsVirtual(dev.DevInst));
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
    }

    /// <summary>USB paths say VID_054C; Bluetooth ones prefix the id source, as in VID&amp;0002054C.</summary>
    public static (int Vendor, int Product)? ParseIds(string path)
    {
        var m = Regex.Match(path, @"vid(?:_|&[0-9a-f]*?)([0-9a-f]{4})(?![0-9a-f]).*?pid[_&]([0-9a-f]{4})", RegexOptions.IgnoreCase);
        return m.Success ? (Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16)) : null;
    }

    private static bool IsVirtual(int devInst)
    {
        // Walk up the device tree looking for the ViGEm bus. Its instance id is just ROOT\SYSTEM\000x,
        // so it has to be recognised by the service that drives it.
        var current = devInst;
        for (var i = 0; i < 6 && Native.CM_Get_Parent(out var parent, current, 0) == 0; i++)
        {
            var key = new Native.PropertyKey { Id = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 6 }; // service
            var buffer = new byte[512];
            var size = buffer.Length;
            if (Native.CM_Get_DevNode_Property(parent, ref key, out _, buffer, ref size, 0) == 0
                && System.Text.Encoding.Unicode.GetString(buffer, 0, size).StartsWith("ViGEmBus", StringComparison.OrdinalIgnoreCase)) return true;
            current = parent;
        }
        return false;
    }

    public static FileStream? Open(string path)
    {
        var handle = Native.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        return new FileStream(handle, FileAccess.ReadWrite, 1, true);
    }

    public static bool Describe(SafeFileHandle handle, out int inputLength, out int outputLength, out int featureLength)
    {
        inputLength = outputLength = featureLength = 0;
        if (!Native.HidD_GetPreparsedData(handle, out var data)) return false;
        var ok = Native.HidP_GetCaps(data, out var caps) == 0x00110000;
        Native.HidD_FreePreparsedData(data);
        (inputLength, outputLength, featureLength) = (caps.InputReportByteLength, caps.OutputReportByteLength, caps.FeatureReportByteLength);
        // usage page 1, usage 4/5 = joystick / gamepad
        return ok && caps.UsagePage == 1 && caps.Usage is 4 or 5;
    }

    public static void Feature(SafeFileHandle handle, byte id, int length)
    {
        var buffer = new byte[length];
        buffer[0] = id;
        Native.HidD_GetFeature(handle, buffer, buffer.Length);
    }
}
