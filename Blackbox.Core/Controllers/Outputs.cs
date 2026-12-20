using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.DualShock4;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace Blackbox.Core.Controllers;

public interface IVirtualPad : IDisposable
{
    int? Slot { get; }
    void Send(in PadState state);
}

public interface IOutputBackend
{
    bool Available { get; }
    IVirtualPad? Create(Action<byte, byte> rumble, bool playStation);
}

/// <summary>Virtual Xbox 360 controllers through the ViGEmBus driver.</summary>
public sealed class VigemBackend : IOutputBackend, IDisposable
{
    private ViGEmClient? _client;

    public bool Available
    {
        get
        {
            if (_client != null) return true;
            try { _client = new ViGEmClient(); return true; }
            catch (Exception) { return false; } // bus driver missing or incompatible
        }
    }

    public IVirtualPad? Create(Action<byte, byte> rumble, bool playStation)
    {
        if (!Available) return null;
        try
        {
            if (playStation)
            {
                var ds4 = _client!.CreateDualShock4Controller();
                ds4.AutoSubmitReport = false;
#pragma warning disable CS0618 // still the simplest way to receive rumble
                ds4.FeedbackReceived += (_, e) => rumble(e.LargeMotor, e.SmallMotor);
#pragma warning restore CS0618
                ds4.Connect();
                return Settle(new VirtualDs4(ds4));
            }
            var pad = _client!.CreateXbox360Controller();
            pad.AutoSubmitReport = false;
            pad.FeedbackReceived += (_, e) => rumble(e.LargeMotor, e.SmallMotor);
            pad.Connect();
            return Settle(new VirtualXbox(pad));
        }
        catch (Exception) { return null; }
    }

    /// <summary>A new pad shows leftover axis values until a report differs from its cache.</summary>
    private static IVirtualPad Settle(IVirtualPad pad)
    {
        Thread.Sleep(300);
        pad.Send(new PadState { LX = 0.01f, LY = 0.01f, RX = 0.01f, RY = 0.01f, LT = 0.01f, RT = 0.01f });
        Thread.Sleep(30);
        pad.Send(default);
        return pad;
    }

    public void Dispose() { _client?.Dispose(); _client = null; }

    private sealed class VirtualDs4(IDualShock4Controller pad) : IVirtualPad
    {
        public int? Slot => null; // not an XInput device

        public void Send(in PadState s)
        {
            var b = s.Buttons;
            bool Has(Pad p) => (b & p) != 0;
            pad.SetButtonState(DualShock4Button.Cross, Has(Pad.South));
            pad.SetButtonState(DualShock4Button.Circle, Has(Pad.East));
            pad.SetButtonState(DualShock4Button.Square, Has(Pad.West));
            pad.SetButtonState(DualShock4Button.Triangle, Has(Pad.North));
            pad.SetButtonState(DualShock4Button.ShoulderLeft, Has(Pad.LB));
            pad.SetButtonState(DualShock4Button.ShoulderRight, Has(Pad.RB));
            pad.SetButtonState(DualShock4Button.TriggerLeft, s.LT > 0);
            pad.SetButtonState(DualShock4Button.TriggerRight, s.RT > 0);
            pad.SetButtonState(DualShock4Button.ThumbLeft, Has(Pad.L3));
            pad.SetButtonState(DualShock4Button.ThumbRight, Has(Pad.R3));
            pad.SetButtonState(DualShock4Button.Share, Has(Pad.Back));
            pad.SetButtonState(DualShock4Button.Options, Has(Pad.Start));
            pad.SetButtonState(DualShock4SpecialButton.Ps, Has(Pad.Guide));
            pad.SetButtonState(DualShock4SpecialButton.Touchpad, Has(Pad.Touchpad));
            var (u, d, l, r) = (Has(Pad.Up), Has(Pad.Down), Has(Pad.Left), Has(Pad.Right));
            pad.SetDPadDirection(
                u && r ? DualShock4DPadDirection.Northeast : u && l ? DualShock4DPadDirection.Northwest :
                d && r ? DualShock4DPadDirection.Southeast : d && l ? DualShock4DPadDirection.Southwest :
                u ? DualShock4DPadDirection.North : d ? DualShock4DPadDirection.South :
                l ? DualShock4DPadDirection.West : r ? DualShock4DPadDirection.East : DualShock4DPadDirection.None);
            static byte Axis(float v) => (byte)Math.Clamp(Math.Round(128 + v * 127), 0, 255);
            pad.SetAxisValue(DualShock4Axis.LeftThumbX, Axis(s.LX));
            pad.SetAxisValue(DualShock4Axis.LeftThumbY, Axis(-s.LY));
            pad.SetAxisValue(DualShock4Axis.RightThumbX, Axis(s.RX));
            pad.SetAxisValue(DualShock4Axis.RightThumbY, Axis(-s.RY));
            pad.SetSliderValue(DualShock4Slider.LeftTrigger, (byte)Math.Round(s.LT * 255));
            pad.SetSliderValue(DualShock4Slider.RightTrigger, (byte)Math.Round(s.RT * 255));
            pad.SubmitReport();
        }

        public void Dispose() { try { pad.Disconnect(); } catch (Exception) { } }
    }

    private sealed class VirtualXbox(IXbox360Controller pad) : IVirtualPad
    {
        public int? Slot { get { try { return pad.UserIndex; } catch (Exception) { return null; } } }

        public void Send(in PadState s)
        {
            ushort buttons = 0;
            foreach (var (bit, button) in XInputDevice.Bits)
                if ((s.Buttons & button) != 0) buttons |= bit;
            static short Axis(float v) => (short)Math.Round(Math.Clamp(v, -1, 1) * 32767);
            pad.SetButtonsFull(buttons);
            pad.SetSliderValue(Xbox360Slider.LeftTrigger, (byte)Math.Round(s.LT * 255));
            pad.SetSliderValue(Xbox360Slider.RightTrigger, (byte)Math.Round(s.RT * 255));
            pad.SetAxisValue(Xbox360Axis.LeftThumbX, Axis(s.LX));
            pad.SetAxisValue(Xbox360Axis.LeftThumbY, Axis(s.LY));
            pad.SetAxisValue(Xbox360Axis.RightThumbX, Axis(s.RX));
            pad.SetAxisValue(Xbox360Axis.RightThumbY, Axis(s.RY));
            pad.SubmitReport();
        }

        public void Dispose() { try { pad.Disconnect(); } catch (Exception) { } }
    }
}

public interface IKeyboardMouse
{
    void Key(int vk, bool down);
    void Button(int button, bool down);
    void Move(int dx, int dy);
}

public sealed class SendInputKeyboardMouse : IKeyboardMouse
{
    private static void Send(Native.Input input) => Native.SendInput(1, [input], Marshal.SizeOf<Native.Input>());

    public void Key(int vk, bool down)
    {
        var extended = vk is >= 0x21 and <= 0x2E or 0x5B or 0x5C or 0xA3 or 0xA5;
        Send(new() { Type = 1, U = new() { Key = new() { Vk = (ushort)vk, Scan = (ushort)Native.MapVirtualKey((uint)vk, 0), Flags = (down ? 0 : 2) | (extended ? 1 : 0) } } });
    }

    public void Button(int button, bool down)
    {
        var flag = button switch { 1 => down ? 0x08 : 0x10, 2 => down ? 0x20 : 0x40, _ => down ? 0x02 : 0x04 };
        Send(new() { Type = 0, U = new() { Mouse = new() { Flags = flag } } });
    }

    public void Move(int dx, int dy) => Send(new() { Type = 0, U = new() { Mouse = new() { DX = dx, DY = dy, Flags = 1 } } });
}

/// <summary>Sends key and mouse changes only on edges, and can always release everything it pressed.</summary>
public sealed class KeyState(IKeyboardMouse sink)
{
    private readonly HashSet<int> _keys = [], _buttons = [];
    private double _x, _y;

    public void Update(IReadOnlySet<int> keys, IReadOnlySet<int> buttons, double dx, double dy)
    {
        Diff(_keys, keys, sink.Key);
        Diff(_buttons, buttons, sink.Button);
        _x += dx; _y += dy;
        var (mx, my) = ((int)_x, (int)_y);
        if (mx != 0 || my != 0) { sink.Move(mx, my); _x -= mx; _y -= my; }
    }

    /// <summary>Is this virtual key or mouse button one that was pressed from here?</summary>
    public bool Holds(int vk) => _keys.Contains(vk) || vk switch { 1 => _buttons.Contains(0), 2 => _buttons.Contains(1), 4 => _buttons.Contains(2), _ => false };

    public void ReleaseAll()
    {
        var none = new HashSet<int>();
        Diff(_keys, none, sink.Key);
        Diff(_buttons, none, sink.Button);
        _x = _y = 0;
    }

    private static void Diff(HashSet<int> held, IReadOnlySet<int> wanted, Action<int, bool> send)
    {
        foreach (var k in held.Where(k => !wanted.Contains(k)).ToList()) { send(k, false); held.Remove(k); }
        foreach (var k in wanted) if (held.Add(k)) send(k, true);
    }
}

/// <summary>Optional HidHide integration so games see only the virtual controller.</summary>
public static class HidHide
{
    private static string StateFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BLACKBOX", "hidden-devices.json");

    public static string? Cli()
    {
        // The installer lets the folder be chosen, so ask the registry first.
        var roots = new[]
        {
            Win.Reg(Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\Nefarius Software Solutions e.U.\HidHide", "Path"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Nefarius Software Solutions", "HidHide")
        };
        return roots.Where(r => !string.IsNullOrEmpty(r))
            .SelectMany(r => new[] { Path.Combine(r!, "x64", "HidHideCLI.exe"), Path.Combine(r!, "HidHideCLI.exe") })
            .FirstOrDefault(File.Exists);
    }

    private static (bool Ok, string Text) Run(params string[] args)
    {
        var cli = Cli();
        if (cli == null) return (false, "");
        var psi = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { p.Kill(); return (false, ""); }
            return (p.ExitCode == 0, output.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return (false, ""); }
    }

    /// <summary>
    /// The filter only joins a device when the device (re)starts. Until then HidHide accepts the
    /// settings but hides nothing, so this must be checked before claiming a controller is hidden.
    /// </summary>
    public static bool IsAttached(string instanceId)
    {
        if (Native.CM_Locate_DevNode(out var node, instanceId, 0) != 0) return false;
        for (var depth = 0; depth < 3; depth++)
        {
            var key = new Native.PropertyKey { Id = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Pid = 14 }; // device stack
            var buffer = new byte[4096];
            var size = buffer.Length;
            if (Native.CM_Get_DevNode_Property(node, ref key, out _, buffer, ref size, 0) == 0
                && System.Text.Encoding.Unicode.GetString(buffer, 0, size).Contains("HidHide", StringComparison.OrdinalIgnoreCase)) return true;
            if (Native.CM_Get_Parent(out node, node, 0) != 0) break;
        }
        return false;
    }

    /// <summary>Hides the devices from other programs. Remembers exactly what it changed.</summary>
    public static bool Hide(IEnumerable<string> instanceIds)
    {
        var ids = instanceIds.Distinct().ToList();
        if (ids.Count == 0 || Cli() == null || !Run("--app-reg", Environment.ProcessPath!).Ok) return false;
        var wasCloaked = Run("--cloak-state").Text.Contains("--cloak-on");
        var already = Run("--dev-list").Text;
        var mine = ids.Where(i => !already.Contains(i, StringComparison.OrdinalIgnoreCase)).ToList();
        // Hiding again (a controller replugged or added) must not forget what an earlier call changed.
        HiddenState? earlier = null;
        try { if (File.Exists(StateFile)) earlier = JsonSerializer.Deserialize<HiddenState>(File.ReadAllText(StateFile)); }
        catch (JsonException) { }
        Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
        File.WriteAllText(StateFile, JsonSerializer.Serialize(new HiddenState(
            (earlier?.Devices ?? []).Union(mine).ToList(), (earlier?.TurnedCloakOn ?? false) || !wasCloaked)));
        foreach (var id in mine) if (!Run("--dev-hide", id).Ok) { Restore(); return false; }
        if (!Run("--cloak-on").Ok) { Restore(); return false; }
        return true;
    }

    /// <summary>Undoes Hide. Also called at startup in case STXCORE was killed.</summary>
    public static void Restore()
    {
        try
        {
            if (!File.Exists(StateFile) || Cli() == null) return;
            var state = JsonSerializer.Deserialize<HiddenState>(File.ReadAllText(StateFile));
            if (state != null)
            {
                foreach (var id in state.Devices) Run("--dev-unhide", id);
                if (state.TurnedCloakOn) Run("--cloak-off");
            }
            File.Delete(StateFile);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    private sealed record HiddenState(List<string> Devices, bool TurnedCloakOn);
}
