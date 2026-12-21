using System.Diagnostics;

namespace Blackbox.Core.Controllers;

public sealed record EngineStatus(string? ProfileName, bool VirtualActive, bool PhysicalHidden, string Message);

/// <summary>
/// The translation pipeline: physical controller → profile → virtual controller / keyboard / mouse.
/// One dedicated thread owns all output, so activation, updates and release cannot race.
/// </summary>
public sealed class ControllerEngine : IDisposable
{
    private readonly IOutputBackend _backend;
    private readonly KeyState _keys;
    private readonly AutoResetEvent _signal = new(false);
    private readonly IDeviceSource _devices;
    private readonly Dictionary<string, (PadHandle? Handle, Output Output, GyroAim Gyro)> _routes = [];
    /// <summary>Virtual pads whose physical controller is unplugged. They stay connected so games keep the same one.</summary>
    private readonly List<PadHandle> _parked = [];

    private sealed class PadHandle(bool playStation)
    {
        public IVirtualPad Pad = null!;
        public bool PlayStation => playStation;
        public Device? Owner; // who receives rumble
    }
    private readonly Dictionary<string, TurboGate> _turbo = [];
    private readonly Dictionary<string, MacroRunner> _macros = [];
    private MacroRunner _desk = new();
    private readonly Output _deskOut = new();
    /// <summary>Is this keyboard key or mouse button down? Replaced by tests.</summary>
    public Func<int, bool> KeyDown { get; set; } = vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
    private readonly Stopwatch _time = Stopwatch.StartNew();
    private readonly Thread _thread;
    private volatile bool _stop;
    private Profile? _requested;
    private bool _changed;
    private Profile? _active;
    private bool _hidden, _hidePhysical;
    private readonly object _gate = new();
    private readonly HashSet<int> _virtualSlots = [];
    private bool _activeHide;
    private VirtualType _activeType;
    /// <summary>Set before Activate.</summary>
    public VirtualType OutputType { get; set; } = VirtualType.Auto;

    public EngineStatus Status { get; private set; } = new(null, false, false, "Controller translation is off.");
    public IReadOnlyList<Device> Devices => _devices.Devices;
    public bool ViGEmAvailable => _backend.Available;
    public Pad ShortcutHold { get; set; }
    public Pad ShortcutButtons { get; set; }
    /// <summary>Set while a controller page is visible so the UI stays responsive.</summary>
    public bool Watching { get; set; }

    public event Action<Device, bool>? DeviceChanged;
    public event Action<EngineStatus>? StatusChanged;

    public ControllerEngine(IOutputBackend? backend = null, IKeyboardMouse? keyboard = null, IDeviceSource? devices = null)
    {
        _backend = backend ?? new VigemBackend();
        _keys = new KeyState(keyboard ?? new SendInputKeyboardMouse());
        _devices = devices ?? new DeviceManager(_signal);
        _thread = new Thread(Loop) { IsBackground = true, Name = "Controller engine", Priority = ThreadPriority.AboveNormal };
    }

    public void Start()
    {
        if (_backend is VigemBackend) HidHide.Restore(); // never from tests: it would unhide a running app's controller
        _thread.Start();
    }

    /// <summary>Pass null to stop translating. The profile is copied, so later edits need another call.</summary>
    public void Activate(Profile? profile, bool hidePhysical)
    {
        lock (_gate)
        {
            _requested = profile == null ? null : ProfileStore.Clone(profile);
            _hidePhysical = hidePhysical;
            _changed = true;
        }
        _signal.Set();
    }

    /// <summary>Does this profile need a virtual controller, or only keyboard/mouse output?</summary>
    public static bool NeedsVirtualPad(Profile p) => !(
        !p.Macros.Any(m => m.Ready && ((m.Key == 0 && m.Block) || m.Steps.Any(s => s.Buttons != Pad.None || s.Left != null || s.Right != null)))
        && p.Map.Values.All(v => v.All(b => b.Kind != BindKind.Pad)) && !p.SwapSticks && IsNeutral(p.Tuning));

    private static bool IsNeutral(Tuning t) =>
        new[] { t.LeftStick, t.RightStick }.All(s => s.Inner == 0 && s.Outer == 0 && s.Sensitivity == 1 && s.AntiDeadzone == 0 && s.Curve == CurveType.Linear)
        && new[] { t.LeftTrigger, t.RightTrigger }.All(x => x.Deadzone == 0 && x.Sensitivity == 1);

    private void Loop()
    {
        Native.timeBeginPeriod(1);
        var clock = Stopwatch.StartNew();
        double lastScan = -10, last = 0;
        try
        {
            while (!_stop)
            {
                var idle = _active == null && !Watching;
                _signal.WaitOne(idle ? 100 : 4);
                var now = clock.Elapsed.TotalSeconds;
                var dt = now - last;
                last = now;

                bool apply;
                Profile? next;
                lock (_gate) { apply = _changed; next = _requested; _changed = false; }
                if (apply) Update(next);

                if (now - lastScan >= 1 || _devices.Devices.Any(d => !d.Connected))
                {
                    lastScan = now;
                    Rescan();
                }
                if (_active != null) Pump(_active, dt);
                Lights();
            }
        }
        catch (Exception e) { Publish(new(null, false, false, "Controller engine stopped: " + e.Message)); }
        finally
        {
            Teardown();
            Native.timeEndPeriod(1);
        }
    }

    private void Rescan()
    {
        var slots = _routes.Values.Select(r => r.Handle).Concat(_parked).Select(h => h?.Pad.Slot).OfType<int>().Concat(_virtualSlots).ToHashSet();
        var (added, removed) = _devices.Scan(slots);
        foreach (var d in removed)
        {
            if (_routes.Remove(d.Id, out var route) && route.Handle is { } handle)
            {
                handle.Pad.Send(default); // nothing stays held while unplugged
                handle.Owner = null;
                _parked.Add(handle);
            }
            _turbo.Remove(d.Id);
            _macros.Remove(d.Id);
            _keys.ReleaseAll();
            Log($"removed {d.Name} ({d.Id})");
            DeviceChanged?.Invoke(d, false);
        }
        foreach (var d in added)
        {
            Log($"added {d.Name} ({d.Id})");
            DeviceChanged?.Invoke(d, true);
        }
        // Route the change without tearing anything down: no unplug for the game, no un-hiding.
        if ((added.Count > 0 || removed.Count > 0) && _active != null) Attach(_active);
    }

    /// <summary>Edits to a live profile swap in place, so games never see the controller unplug.</summary>
    private void Update(Profile? profile)
    {
        var hasPad = _parked.Count > 0 || _routes.Values.Any(r => r.Handle != null);
        if (profile != null && _active != null && (_routes.Count > 0 || _parked.Count > 0) && _activeHide == _hidePhysical && _activeType == OutputType
            && NeedsVirtualPad(profile) == NeedsVirtualPad(_active) && _backend.Available == hasPad)
        {
            _active = profile;
            _macros.Clear();
            _desk = new();
            _keys.ReleaseAll();
            Publish(Status with { ProfileName = profile.Name });
            return;
        }
        Switch(profile);
    }

    private static HashSet<int> OccupiedSlots() => Enumerable.Range(0, 4).Where(i => Native.XInputGetState(i, out _) == 0).ToHashSet();

    private void Switch(Profile? profile)
    {
        Teardown();
        _activeHide = _hidePhysical;
        _activeType = OutputType;
        _active = profile;
        if (profile == null) { Publish(new(null, false, false, "Controller translation is off.")); return; }
        Attach(profile);
    }

    /// <summary>Gives every connected controller a route, reusing a parked virtual pad where there is one.</summary>
    private void Attach(Profile profile)
    {
        var devices = _devices.Devices;
        var needPad = NeedsVirtualPad(profile);
        if (needPad && !_backend.Available)
        {
            var extra = profile.Map.Values.Any(v => v.Any(b => b.Kind != BindKind.Pad)) || profile.Gyro.Mode != GyroMode.Off
                ? " Keyboard, mouse and gyro bindings are still applied." : "";
            foreach (var d in devices) _routes.TryAdd(d.Id, (null, new Output(), new GyroAim()));
            Publish(new(profile.Name, false, false,
                "Stick, trigger and button changes are NOT applied: the ViGEmBus virtual controller driver is not installed." + extra));
            return;
        }

        var message = "";
        var reconnect = false;
        if (needPad && _hidePhysical && devices.Count > 0)
        {
            var ids = devices.SelectMany(d => d.InstanceIds).ToList();
            reconnect = HidHide.Cli() != null && !ids.All(HidHide.IsAttached);
            if (!reconnect && HidHide.Hide(ids)) _hidden = true;
        }
        foreach (var d in devices.Take(4))
        {
            if (_routes.ContainsKey(d.Id)) continue;
            PadHandle? handle = null;
            if (needPad)
            {
                var playStation = _activeType == VirtualType.PlayStation
                    || (_activeType == VirtualType.Auto && d.Kind is ControllerKind.DualSense or ControllerKind.DualShock4);
                handle = _parked.FirstOrDefault(h => h.PlayStation == playStation);
                if (handle != null) { _parked.Remove(handle); Log($"reusing virtual controller for {d.Name}"); }
                else handle = CreatePad(d, playStation);
                if (handle == null) message = "Windows refused to create a virtual controller. ";
                else handle.Owner = d;
            }
            _routes[d.Id] = (handle, new Output(), new GyroAim());
        }
        var virtualActive = _parked.Count > 0 || _routes.Values.Any(r => r.Handle != null);
        if (devices.Count == 0) message += "Waiting for a controller.";
        else if (virtualActive && reconnect) message += "Unplug and reconnect your controller (or restart Windows) once so HidHide can hide it. Until then games may get double input.";
        else if (virtualActive && !_hidden) message += "Warning: the physical controller is still visible to games (HidHide not in use), so input may be doubled.";
        else message += "Profile is applied.";
        Publish(new(profile.Name, virtualActive, _hidden, message.Trim()));
    }

    /// <summary>A virtual Xbox pad driven by the linked phone. Its slot is noted so it is never read back as a real controller.</summary>
    public IVirtualPad? RemotePad()
    {
        lock (_gate)
        {
            var before = OccupiedSlots();
            var pad = _backend.Create((_, _) => { }, false);
            for (var i = 0; pad != null && i < 25; i++)
            {
                var appeared = OccupiedSlots().Except(before).ToList();
                if (appeared.Count > 0) { _virtualSlots.UnionWith(appeared); break; }
                Thread.Sleep(20);
            }
            return pad;
        }
    }

    private PadHandle? CreatePad(Device device, bool playStation)
    {
        var handle = new PadHandle(playStation);
        var before = OccupiedSlots();
        var pad = _backend.Create((large, small) =>
        {
            var strength = _active?.Vibration ?? 1;
            handle.Owner?.Rumble((byte)(large * strength), (byte)(small * strength));
        }, playStation);
        if (pad == null) return null;
        handle.Pad = pad;
        Log($"virtual {(playStation ? "DualShock 4" : "Xbox 360")} for {device.Name}");
        // Note which XInput slot the new pad takes, so it is never mistaken for a physical controller.
        for (var i = 0; !playStation && i < 25; i++)
        {
            var appeared = OccupiedSlots().Except(before).ToList();
            if (appeared.Count > 0) { _virtualSlots.UnionWith(appeared); break; }
            Thread.Sleep(20);
        }
        return handle;
    }

    private void Pump(Profile profile, double dt)
    {
        var keys = new HashSet<int>();
        var mouse = new HashSet<int>();
        double dx = 0, dy = 0;
        // keyboard and mouse macros play with or without a controller plugged in
        _desk.Begin(default, profile, _time.Elapsed.TotalSeconds, vk => _keys.Holds(vk) ? null : KeyDown(vk));
        _deskOut.Pad = default;
        _deskOut.Keys.Clear();
        _deskOut.Mouse.Clear();
        _desk.Finish(_deskOut);
        keys.UnionWith(_deskOut.Keys);
        mouse.UnionWith(_deskOut.Mouse);
        var shared = false;
        foreach (var d in _devices.Devices)
        {
            if (!_routes.TryGetValue(d.Id, out var route)) continue;
            var input = d.Read();
            // a shortcut's second button is for STXCORE, not the game
            if (ShortcutHold != Pad.None && (input.Buttons & ShortcutHold) != 0) input.Buttons &= ~ShortcutButtons;
            if (!_turbo.TryGetValue(d.Id, out var turbo)) _turbo[d.Id] = turbo = new TurboGate();
            if (!_macros.TryGetValue(d.Id, out var macros)) _macros[d.Id] = macros = new MacroRunner();
            var seconds = _time.Elapsed.TotalSeconds;
            var played = macros.Begin(input, profile, seconds);
            Transform.Apply(turbo.Step(played, profile, seconds), profile, route.Output);
            macros.Finish(route.Output);
            if (!shared && route.Handle != null) { _desk.Finish(route.Output); shared = true; }
            route.Handle?.Pad.Send(route.Output.Pad);
            keys.UnionWith(route.Output.Keys);
            mouse.UnionWith(route.Output.Mouse);
            var (x, y) = route.Gyro.Step(input, profile.Gyro, dt);
            dx += x; dy += y;
        }
        _keys.Update(keys, mouse, dx, dy);
    }

    private readonly Dictionary<string, (string Colour, long At)> _lit = [];

    /// <summary>The global default profile's colour, used by profiles that have none of their own.</summary>
    public string DefaultLight { get; set; } = "";

    /// <summary>What the light should be: the profile's colour, else the default profile's, else the usual blue
    /// once a colour has been set. Empty means the light was never asked for and is left alone.</summary>
    public static string LightFor(string own, string fallback, bool setBefore) =>
        own.Length > 0 ? own : fallback.Length > 0 ? fallback : setBefore ? "#0040FF" : "";

    private void Lights()
    {
        foreach (var d in _devices.Devices)
        {
            var had = _lit.TryGetValue(d.Id, out var last);
            var next = LightFor(_active?.LightBar ?? "", DefaultLight, had);
            // said again every couple of seconds: reconnecting or another program can turn it off
            if (next.Length == 0 || (had && next == last.Colour && Environment.TickCount64 - last.At < 2000)) continue;
            if (!TryColour(next, out var red, out var green, out var blue)) continue;
            d.Light(red, green, blue);
            if (!had || next != last.Colour) Log($"light {next} for {d.Name}");
            _lit[d.Id] = (next, Environment.TickCount64);
        }
        // a controller that comes back is told at once
        if (_lit.Count > 0)
            foreach (var gone in _lit.Keys.Where(id => _devices.Devices.All(d => d.Id != id)).ToList()) _lit.Remove(gone);
    }

    public static bool TryColour(string hex, out byte red, out byte green, out byte blue)
    {
        red = green = blue = 0;
        if (hex is not ['#', ..] || hex.Length != 7 || !int.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var v)) return false;
        (red, green, blue) = ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    private void Teardown()
    {
        _keys.ReleaseAll();
        var pads = _routes.Values.Select(r => r.Handle).Concat(_parked).OfType<PadHandle>().ToList();
        foreach (var handle in pads)
        {
            handle.Pad.Send(default);
            handle.Pad.Dispose();
        }
        if (pads.Count > 0) Thread.Sleep(250); // let Windows remove the virtual pads
        _routes.Clear();
        _macros.Clear();
        _desk = new();
        _parked.Clear();
        _virtualSlots.Clear();
        if (_hidden) HidHide.Restore();
        _hidden = false;
    }

    /// <summary>Short history of connects and virtual pad changes, for diagnosing games that miss the controller.</summary>
    private void Log(string line)
    {
        if (_backend is VigemBackend) Blackbox.Core.Log.Info("Controller: " + line);
    }

    private void Publish(EngineStatus status)
    {
        Log($"{status.ProfileName ?? "off"} | virtual={status.VirtualActive} hidden={status.PhysicalHidden} | {status.Message}");
        Status = status;
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        if (_thread.IsAlive) _thread.Join(3000);
        _devices.Dispose();
        (_backend as IDisposable)?.Dispose();
    }
}
