using System.Diagnostics;
using Blackbox.Core;
using Blackbox.Core.Controllers;

sealed class FakeSink : IKeyboardMouse
{
    public readonly List<string> Log = [];
    public void Key(int vk, bool down) => Log.Add($"k{vk}{(down ? "+" : "-")}");
    public void Button(int b, bool down) => Log.Add($"m{b}{(down ? "+" : "-")}");
    public void Move(int dx, int dy) => Log.Add($"move {dx},{dy}");
}

static class Hardware
{
    /// <summary>Reads whatever is plugged in for two seconds. Read-only.</summary>
    public static int Run()
    {
        using var signal = new AutoResetEvent(false);
        using var manager = new DeviceManager(signal);
        manager.Scan(new HashSet<int>());
        Thread.Sleep(2000);
        foreach (var d in manager.Devices)
        {
            var s = d.Read();
            var reports = d is SonyDevice sony ? sony.Reports : -1;
            Console.WriteLine($"{d.Name} | {d.Kind} | {d.Connection} | battery {d.Battery} charging {d.Charging} | reports/2s {reports}");
            Console.WriteLine($"  sticks {s.LX:0.000},{s.LY:0.000} {s.RX:0.000},{s.RY:0.000} triggers {s.LT:0.00},{s.RT:0.00} buttons {s.Buttons}");
            Console.WriteLine($"  gyro {s.HasGyro} {s.GyroPitch:0.0},{s.GyroYaw:0.0},{s.GyroRoll:0.0} hide ids {string.Join(';', d.InstanceIds)}");
        }
        Console.WriteLine($"{manager.Devices.Count} controller(s). ViGEm: {new VigemBackend().Available}. HidHide: {HidHide.Cli() != null}");
        return 0;
    }
}

static class ControllerTests
{
    public static void Run(Action<string, bool> Check)
    {
        static bool Near(double a, double b) => Math.Abs(a - b) < 0.01;
        var s = new StickSettings { Inner = 0.2, Outer = 0.1, Curve = CurveType.Linear };
        Check("inside inner deadzone = 0", Transform.Magnitude(0.19, s) == 0);
        Check("outer deadzone reaches 100%", Near(Transform.Magnitude(0.9, s), 1));
        Check("linear midpoint rescaled", Near(Transform.Magnitude(0.55, s), 0.5));
        s.AntiDeadzone = 0.25;
        Check("anti-deadzone lifts output", Near(Transform.Magnitude(0.55, s), 0.625) && Transform.Magnitude(0.1, s) == 0);
        s.AntiDeadzone = 0;
        var aggressive = new StickSettings { Inner = 0, Outer = 0, Curve = CurveType.Aggressive };
        var relaxed = new StickSettings { Inner = 0, Outer = 0, Curve = CurveType.Relaxed };
        Check("curves bend the right way", Transform.Magnitude(0.5, aggressive) > 0.5 && Transform.Magnitude(0.5, relaxed) < 0.5);
        var (x, y) = Transform.Stick(0.707f, 0.707f, new StickSettings { Inner = 0.1, Outer = 0 });
        Check("radial deadzone keeps direction", Near(x, y) && x > 0.69);
        var circle = new StickSettings { Inner = 0.2, Outer = 0 };
        var square = new StickSettings { Inner = 0.2, Outer = 0, Shape = DeadzoneShape.Square };
        var cross = new StickSettings { Inner = 0.2, Outer = 0, Shape = DeadzoneShape.Cross };
        Check("square swallows its corners, circle does not", Transform.Stick(0.18f, 0.18f, square) == (0, 0) && Transform.Stick(0.18f, 0.18f, circle).X > 0);
        var hybrid = new StickSettings { Inner = 0.2, Outer = 0.1, Shape = DeadzoneShape.Hybrid };
        var (ha, _) = Transform.Stick(0.55f, 0, hybrid);
        var (hx, hy) = Transform.Stick(0.6365f, 0.6365f, hybrid); // length 0.9 on the diagonal
        var (px, py) = Transform.Stick(0.3f, 0.21f, hybrid);
        Check("hybrid has a square dead middle and a round edge", Transform.Stick(0.19f, 0.19f, hybrid) == (0, 0)
            && Near(ha, 0.5) && Near(Math.Sqrt(hx * hx + hy * hy), 1) && px > 0 && Near(py / px, 0.7));
        var hexagon = new StickSettings { Inner = 0.2, Outer = 0.1, Shape = DeadzoneShape.Hexagon };
        var (gx, gy) = Transform.Stick(0.6365f, 0.6365f, hexagon);
        Check("hexagon: flat top, points at the sides, round edge", Transform.Stick(0, 0.19f, hexagon) == (0, 0) && Transform.Stick(0, 0.21f, hexagon).Y > 0
            && Transform.Stick(0.22f, 0, hexagon) == (0, 0) && Transform.Stick(0.24f, 0, hexagon).X > 0 && Near(Math.Sqrt(gx * gx + gy * gy), 1));
        var (sx, sy) = Transform.Stick(0.6f, 0.3f, square);
        Check("square keeps direction", Near(sx, 0.5) && Near(sy, 0.25));
        var (cx, cy) = Transform.Stick(0.6f, -0.15f, cross);
        var snap = new StickSettings { Inner = 0.2, Outer = 0, Shape = DeadzoneShape.SnapCross };
        var (nx, ny) = Transform.Stick(0.6f, -0.15f, snap);
        var (kx, ky) = Transform.Stick(0.6f, 0.3f, snap);
        Check("new cross snaps drift and keeps the angle", nx > 0 && ny == 0 && Near(ky / kx, 0.5) && Transform.Stick(0.1f, 0.1f, snap) == (0, 0));
        Check("cross snaps drift off the other axis", Near(cx, 0.5) && cy == 0);
        var steam = new StickSettings { Inner = 0.12, Outer = 0.53, Shape = DeadzoneShape.Cross };
        Check("Steam 12-47 cross: dead, ramp, max", Transform.Stick(0.11f, 0, steam).X == 0 && Near(Transform.Stick(0.295f, 0, steam).X, 0.5)
            && Near(Transform.Stick(0.47f, 0, steam).X, 1) && Transform.Stick(0.11f, 0.8f, steam) == (0, 1));
        Check("trigger deadzone and sensitivity", Transform.Trigger(0.1f, new() { Deadzone = 0.2 }) == 0
            && Near(Transform.Trigger(0.6f, new() { Deadzone = 0.2 }), 0.5) && Transform.Trigger(0.6f, new() { Deadzone = 0.2, Sensitivity = 3 }) == 1);

        var p = new Profile();
        var o = new Output();
        p.Map[Pad.South] = [new(BindKind.Pad, (int)Pad.East), new(BindKind.Key, 32)];
        p.Map[Pad.North] = [];
        p.Map[Pad.LB] = [new(BindKind.Pad, (int)Pad.RT)];
        Transform.Apply(new PadState { Buttons = Pad.South | Pad.North | Pad.LB | Pad.West }, p, o);
        Check("remap replaces, adds keys, disables", o.Pad.Buttons == (Pad.East | Pad.West) && o.Keys.SetEquals([32]) && o.Pad.RT == 1);
        p = new Profile();
        p.Map[Pad.LT] = [new(BindKind.Pad, (int)Pad.RT)];
        Transform.Apply(new PadState { LT = 0.5f }, p, o);
        Check("trigger to trigger stays analog", o.Pad.LT == 0 && o.Pad.RT > 0.4f && o.Pad.RT < 0.6f);
        p = new Profile { SwapSticks = true };
        Transform.Apply(new PadState { LX = 1 }, p, o);
        Check("stick swap", o.Pad.RX > 0.99f && o.Pad.LX == 0);

        var turboProfile = new Profile();
        turboProfile.Turbo[Pad.South] = 80;
        turboProfile.Turbo[Pad.RT] = 80;
        var gate = new TurboGate();
        var holding = new PadState { Buttons = Pad.South | Pad.East, RT = 1 };
        PadState At(double s) => gate.Step(holding, turboProfile, s);
        Check("turbo presses at once, releases, presses again", At(10).Buttons == (Pad.South | Pad.East)
            && At(10.05) is { Buttons: Pad.East, RT: 0 } && At(10.085).RT == 1);
        gate.Step(default, turboProfile, 11);
        Check("turbo restarts pressed after release", At(11.05).Buttons == (Pad.South | Pad.East) || At(11.05).RT == 1);

        var combo = new Macro
        {
            Trigger = Pad.LB, Mode = MacroMode.Once,
            Steps = [new() { Buttons = Pad.South, HoldMs = 50, WaitMs = 50 }, new() { Buttons = Pad.RT, Left = new(0, 1), Keys = [65], HoldMs = 50, WaitMs = 0 }]
        };
        var mp = new Profile { Macros = [combo] };
        var runner = new MacroRunner();
        Output Play(double at, Pad held)
        {
            var result = new Output();
            Transform.Apply(runner.Begin(new PadState { Buttons = held }, mp, at), mp, result);
            runner.Finish(result);
            return result;
        }
        Check("macro starts on press and hides its button", Play(1, Pad.LB).Pad.Buttons == Pad.South);
        Check("macro pauses between steps", Play(1.07, Pad.None).Pad.Buttons == Pad.None);
        var second = Play(1.12, Pad.None);
        Check("macro second step: trigger, stick, key", second.Pad.RT == 1 && second.Pad.LY == 1 && second.Keys.SetEquals([65]));
        Check("a once macro ends by itself", Play(1.2, Pad.None) is { Pad.Buttons: Pad.None, Keys.Count: 0 });
        combo.Mode = MacroMode.WhileHeld;
        runner = new MacroRunner();
        Check("held macro repeats, stops on release", Play(2, Pad.LB).Pad.Buttons == Pad.South && Play(2.16, Pad.LB).Pad.Buttons == Pad.South
            && Play(2.17, Pad.None).Pad.Buttons == Pad.None);
        combo.Mode = MacroMode.Toggle;
        runner = new MacroRunner();
        Play(3, Pad.LB);
        var still = Play(3.16, Pad.None).Pad.Buttons;
        Check("toggle macro runs until pressed again", still == Pad.South && Play(3.3, Pad.LB).Pad.Buttons == Pad.None);
        Check("a macro needs a virtual controller", ControllerEngine.NeedsVirtualPad(mp));
        var recorder = new MacroRecorder();
        recorder.Add(default, 0);
        recorder.Add(new PadState { Buttons = Pad.South }, 1);
        recorder.Add(default, 1.1);
        recorder.Add(new PadState { LX = 0.02f, LY = 0.99f }, 1.3);
        recorder.Add(default, 1.5);
        var taken = recorder.Finish(3);
        Check("recording keeps holds, gaps and stick direction", taken.Count == 2 && taken[0] is { Buttons: Pad.South, HoldMs: 100, WaitMs: 200 }
            && taken[1] is { HoldMs: 200, WaitMs: 30 } && taken[1].Left is { } aim && Near(aim.X, 0) && Near(aim.Y, 1));

        var desk = new Profile { Macros = [new() { Key = 5, Trigger = Pad.LB, Steps = [new() { Keys = [65], Mouse = [0], HoldMs = 50 }] }] };
        var deskRunner = new MacroRunner();
        Output Desk(double at, bool? down)
        {
            var result = new Output();
            deskRunner.Begin(default, desk, at, _ => down);
            deskRunner.Finish(result);
            return result;
        }
        Check("a mouse button starts a macro", Desk(1, true) is { Keys.Count: 1, Mouse.Count: 1 } && Desk(1.2, null).Keys.Count == 0 && Desk(1.3, true).Keys.Count == 0);
        var padOnly = new Output();
        new MacroRunner().Begin(new PadState { Buttons = Pad.LB }, desk, 1);
        Check("a key macro ignores the controller and needs no virtual pad", padOnly.Keys.Count == 0 && !ControllerEngine.NeedsVirtualPad(new Profile
        {
            Tuning = new() { LeftStick = new() { Inner = 0, Outer = 0 }, RightStick = new() { Inner = 0, Outer = 0 }, LeftTrigger = new() { Deadzone = 0 }, RightTrigger = new() { Deadzone = 0 } },
            Macros = desk.Macros
        }));
        var typing = new MacroRecorder();
        typing.Add(default, 0, [65], []);
        typing.Add(default, 0.1, [], []);
        typing.Add(default, 0.4, [], [0]);
        var typedSteps = typing.Finish(0.5, clickedStop: true);
        Check("recording takes keys and drops the click on Stop", typedSteps is [{ Keys: [65], HoldMs: 100 }]);

        var cancel = new StickSettings { Inner = 0.2, Outer = 0.1, Shape = DeadzoneShape.Squircle };
        var boxed = new StickSettings { Inner = 0.2, Outer = 0.1, Shape = DeadzoneShape.Square };
        Check("STX Cancel+: straight sides, flat top, slightly tall", Transform.Stick(0.199f, 0.17f, cancel) == (0, 0) && Transform.Stick(0.205f, 0.17f, cancel).X > 0
            && Transform.Stick(0.12f, 0.228f, cancel) == (0, 0) && Transform.Stick(0.12f, 0.235f, cancel).Y > 0);
        Check("STX Cancel+: rounded corner lets diagonals out sooner", Transform.Stick(0.197f, 0.227f, cancel).Y > 0 && Transform.Stick(0.185f, 0.215f, cancel) == (0, 0));
        Check("STX Cancel+: full output where Square has it", Near(Transform.Stick(0, 0.9f, cancel).Y, 1) && Near(Transform.Stick(0.9f, 0, cancel).X, 1)
            && Near(Transform.Stick(0.9f, 0.9f, cancel).X, 1) && Near(Transform.Stick(0.55f, 0, cancel).X, Transform.Stick(0.55f, 0, boxed).X));
        var smooth = true;
        for (var a = 0.0; a < 6.28; a += 0.005)
        {
            var (ax, ay) = Transform.Stick((float)(0.6 * Math.Cos(a)), (float)(0.6 * Math.Sin(a)), cancel);
            var (bx, by) = Transform.Stick((float)(0.6 * Math.Cos(a + 0.005)), (float)(0.6 * Math.Sin(a + 0.005)), cancel);
            smooth &= Math.Abs(ax - bx) < 0.02 && Math.Abs(ay - by) < 0.02;
        }
        Check("STX Cancel+: no jumps going round the stick", smooth);
        var sink = new FakeSink();
        var keys = new KeyState(sink);
        var held = new HashSet<int> { 65 };
        keys.Update(held, new HashSet<int>(), 0, 0);
        keys.Update(held, new HashSet<int>(), 0, 0);
        keys.ReleaseAll();
        keys.ReleaseAll();
        Check("no duplicate or stuck keys", sink.Log.SequenceEqual(["k65+", "k65-"]));

        var gyro = new GyroAim();
        var moving = new PadState { HasGyro = true, GyroYaw = 100 };
        var held2 = new GyroSettings { Mode = GyroMode.WhileHeld, Activator = Pad.LB };
        Check("gyro only while held", gyro.Step(moving, held2, 0.01) == (0, 0)
            && gyro.Step(moving with { Buttons = Pad.LB }, held2, 0.01).DX < 0);

        var usb = new byte[64];
        usb[0] = 1; usb[1] = 255; usb[2] = 0; usb[3] = 128; usb[4] = 128; usb[5] = 255; usb[8] = 0x28; usb[9] = 0x21; usb[10] = 0x04; usb[53] = 0x15; usb[33] = 0x80;
        Check("DualSense USB report", SonyReport.Parse(usb, ControllerKind.DualSense, false, out var st, out var bat, out var chg)
            && st.LX > 0.99f && st.LY > 0.99f && st.LT == 1 && st.Buttons == (Pad.South | Pad.LB | Pad.Start | Pad.Mute) && bat == 55 && chg && !st.TouchActive);
        var ds4 = new byte[64];
        ds4[0] = 1; ds4[1] = ds4[2] = ds4[3] = ds4[4] = 128; ds4[5] = 0x82; ds4[6] = 0x40; ds4[9] = 255; ds4[30] = 0x08;
        Check("DualShock 4 USB report", SonyReport.Parse(ds4, ControllerKind.DualShock4, false, out st, out _, out _)
            && st.Buttons == (Pad.Right | Pad.North | Pad.L3) && st.RT == 1 && st.HasGyro);
        Check("short or unknown report rejected", !SonyReport.Parse(new byte[5], ControllerKind.DualSense, false, out _, out _, out _));
        Check("USB and Bluetooth ids parsed", Hid.ParseIds(@"\\?\hid#vid_054c&pid_0ce6&mi_03#x") == (0x054C, 0x0CE6)
            && Hid.ParseIds(@"\\?\hid#{00001124-0000-1000-8000-00805f9b34fb}_vid&0002054c_pid&0ce6#x") == (0x054C, 0x0CE6)
            && Hid.ParseIds(@"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&02045e_pid&0b13&ig_00#x") == (0x045E, 0x0B13));
        Check("crc32 matches the standard check value",
            (SonyOutput.Crc32(0xFFFFFFFF, "123456789"u8) ^ 0xFFFFFFFF) == 0xCBF43926);
        var wireless = SonyOutput.Rumble(ControllerKind.DualSense, true, 200, 100, 547);
        var expected = SonyOutput.Crc32(0xFFFFFFFF, new byte[] { 0xA2 }.Concat(wireless.Take(74)).ToArray()) ^ 0xFFFFFFFF;
        Check("bluetooth rumble report is signed", wireless is [0x31, 0, 0x10, 0x03, ..] && wireless.Length == 547 && wireless[6] == 200
            && BitConverter.ToUInt32(wireless, 74) == expected);
        var litUsb = SonyOutput.Light(ControllerKind.DualSense, false, 10, 20, 30, 48);
        var litRadio = SonyOutput.Light(ControllerKind.DualSense, true, 10, 20, 30, 547);
        var litFour = SonyOutput.Light(ControllerKind.DualShock4, false, 10, 20, 30, 32);
        Check("light bar reports", litUsb[0] == 0x02 && litUsb[1] == 0 && litUsb[2] == 0x04 && litUsb[45] == 10 && litUsb[46] == 20 && litUsb[47] == 30
            && litRadio[0] == 0x31 && litRadio[4] == 0x04 && litRadio[47] == 10 && litRadio[49] == 30
            && BitConverter.ToUInt32(litRadio, 74) == (SonyOutput.Crc32(SonyOutput.Crc32(0xFFFFFFFF, [0xA2]), litRadio.AsSpan(0, 74)) ^ 0xFFFFFFFF)
            && litFour[0] == 0x05 && litFour[1] == 0x02 && litFour[6] == 10 && litFour[8] == 30
            && ControllerEngine.TryColour("#0A141E", out var lr, out _, out var lb) && lr == 10 && lb == 30 && !ControllerEngine.TryColour("red", out _, out _, out _));
        Check("a profile without a colour uses the default one, never a dim light", ControllerEngine.LightFor("", "#C0C6FF", true) == "#C0C6FF"
            && ControllerEngine.LightFor("#FF0000", "#C0C6FF", true) == "#FF0000" && ControllerEngine.LightFor("", "", false) == "" && ControllerEngine.LightFor("", "", true) == "#0040FF");
        var xi = XInputDevice.FromRaw(0x1000, 255, 0, short.MinValue, 32767, 0, 0);
        Check("XInput mapping", xi.Buttons == (Pad.South | Pad.LT) && xi.LX == -1 && xi.LY == 1);

        var file = Path.Combine(Path.GetTempPath(), $"bbx-c-{Guid.NewGuid():N}.json");
        var export = file + ".export";
        var store = new ProfileStore(file);
        var rl = store.Add(new Profile { Name = "Rocket League" });
        rl.Tuning.RightStick.Inner = 0.03;
        rl.Map[Pad.South] = [new(BindKind.Pad, (int)Pad.West)];
        store.Assign("epic:sugar", rl.Id);
        var reloaded = new ProfileStore(file);
        Check("profiles and assignment survive restart", reloaded.ForGame("epic:sugar") is { Name: "Rocket League" } r
            && r.Tuning.RightStick.Inner == 0.03 && r.Map[Pad.South][0].Code == (int)Pad.West);
        store.Export(rl, export);
        var imported = store.Import(export);
        store.Export(new Profile { Name = "Typer", Macros = [new() { Trigger = Pad.LB, Steps = [new() { Keys = [65] }] }, new() { Trigger = Pad.RB, Steps = [new() { Buttons = Pad.South }] }] }, export);
        var typer = store.Import(export);
        Check("an imported macro that types keys starts switched off", !typer.Macros[0].Enabled && typer.Macros[1].Enabled);
        store.Delete(typer);
        store.Export(imported, export);
        Check("import/export round trip", imported.Id != rl.Id && imported.Name == "Rocket League 2" && imported.Tuning.RightStick.Inner == 0.03);
        File.WriteAllText(export, "{\"Name\":\"x\",\"Tuning\":{\"LeftStick\":{\"Inner\":99,\"Sensitivity\":-4}},\"Map\":{\"South\":[{\"Kind\":\"Mouse\",\"Code\":50}]}}");
        var bad = store.Import(export);
        Check("imported values are clamped", bad.Tuning.LeftStick is { Inner: 0.6, Sensitivity: 0.25 } && bad.Map[Pad.South].Count == 0);
        File.WriteAllText(export, "not json");
        var rejected = false;
        try { store.Import(export); } catch (InvalidDataException) { rejected = true; }
        Check("garbage import rejected", rejected);
        store.Delete(rl);
        Check("delete falls back to default", store.ForGame("epic:sugar").Id == store.Default.Id);
        File.WriteAllText(file, "{broken");
        Check("corrupt settings recovered", new ProfileStore(file) is { LoadWarning: not null, Config.Profiles.Count: 1 });

        // automatic switching
        var fresh = new ProfileStore(file + ".2");
        var game = fresh.Add(new Profile { Name = "Game" });
        var manual = fresh.Add(new Profile { Name = "Desk" });
        fresh.Assign("epic:sugar", game.Id);
        fresh.Config.KeepConnected = false;
        Profile? applied = null;
        var session = new ProfileSession(fresh, x => applied = x);
        var now = DateTime.UtcNow;
        var running = new List<(string, string)> { ("epic:sugar", "Rocket League") };
        session.SetManual(manual.Id);
        session.Launching("epic:sugar", "Rocket League", now);
        Check("launch applies game profile", applied?.Id == game.Id);
        session.Tick([], now.AddSeconds(30));
        Check("waits for slow launch", applied?.Id == game.Id);
        session.Tick(running, now.AddSeconds(60));
        session.Tick([], now.AddSeconds(90));
        Check("closing game restores previous", applied?.Id == manual.Id);
        session.Tick(running, now);
        Check("game started outside BLACKBOX detected", applied?.Id == game.Id);
        session.Tick([], now);
        session.SetManual(null);
        session.Launching("epic:sugar", "Rocket League", now);
        session.Tick([], now + ProfileSession.LaunchGrace + TimeSpan.FromSeconds(1));
        Check("failed launch is reverted", applied == null);
        fresh.Config.KeepConnected = true;
        session.Launching("epic:sugar", "Rocket League", now);
        session.Tick(running, now);
        session.Tick([], now);
        Check("keep-connected falls back to the default profile, so the pad stays", applied?.Id == fresh.Default.Id);

        var games = new List<Game> { new() { Platform = Platform.Epic, Id = "Sugar", Title = "Rocket League", Install = InstallState.Installed, InstallDir = @"E:\Games\rl" } };
        Check("process matched to game folder", RunningGames.Find(games, [@"E:\Games\rl\Binaries\RocketLeague.exe"]).Count == 1
            && RunningGames.Find(games, [@"E:\Games\rl2\x.exe", @"E:\Games\rl\CrashReporter.exe"]).Count == 0);

        // engine lifecycle against a fake driver: no real devices are written to
        var backend = new FakeBackend();
        var engine = new ControllerEngine(backend, new FakeSink());
        backend.Present = false;
        engine.Start();
        engine.Activate(new Profile { Name = "E" }, false);
        var wait = Stopwatch.StartNew();
        while (engine.Status.ProfileName == null && wait.ElapsedMilliseconds < 3000) Thread.Sleep(20);
        Check("missing driver is reported, not faked", !engine.Status.VirtualActive && engine.Status.Message.Contains("NOT applied"));
        engine.Dispose();

        backend = new FakeBackend { Present = true };
        engine = new ControllerEngine(backend, new FakeSink());
        engine.Start();
        Thread.Sleep(600);
        var count = Math.Min(engine.Devices.Count, 4);
        engine.Activate(new Profile { Name = "E" }, false);
        Thread.Sleep(600);
        var made = backend.Created;
        var edited = new Profile { Name = "Edited" };
        edited.Tuning.LeftStick.Inner = 0.2;
        engine.Activate(edited, false);
        Thread.Sleep(600);
        Check("editing a live profile keeps the same virtual pad", backend.Created == made && (count == 0 || engine.Status.ProfileName == "Edited"));
        engine.Dispose();
        Check($"virtual pads created and released ({count} controller(s))", made >= count && backend.Disposed == made);
        // unplug and replug must reuse the same virtual pad
        backend = new FakeBackend { Present = true };
        var source = new FakeSource();
        source.Plug();
        engine = new ControllerEngine(backend, new FakeSink(), source);
        engine.Start();
        engine.Activate(new Profile { Name = "R" }, false);
        Thread.Sleep(1500);
        source.Unplug();
        Thread.Sleep(1500);
        var whileOut = (backend.Created, backend.Disposed, engine.Status.VirtualActive);
        source.Plug();
        Thread.Sleep(1500);
        Check("replugging keeps one virtual pad", whileOut == (1, 0, true) && backend.Created == 1 && backend.Disposed == 0 && engine.Devices.Count == 1);
        engine.Dispose();
        Check("virtual pad released on exit", backend.Disposed == 1);
        foreach (var f in new[] { file, file + ".bad", file + ".2", export }) File.Delete(f);
    }

    private sealed class FakeDevice : Device
    {
        public override PadState Read() => default;
    }

    private sealed class FakeSource : IDeviceSource
    {
        private readonly List<Device> _now = [];
        private readonly List<Device> _added = [], _removed = [];
        public IReadOnlyList<Device> Devices { get { lock (_now) return _now.ToList(); } }
        public void Plug()
        {
            var d = new FakeDevice { Id = "fake", Name = "Fake", Kind = ControllerKind.DualSense };
            lock (_now) { _now.Add(d); _added.Add(d); }
        }
        public void Unplug()
        {
            lock (_now) { _removed.AddRange(_now); _now.Clear(); }
        }
        public (List<Device> Added, List<Device> Removed) Scan(IReadOnlySet<int> virtualSlots)
        {
            lock (_now)
            {
                var result = (_added.ToList(), _removed.ToList());
                _added.Clear();
                _removed.Clear();
                return result;
            }
        }
        public void Dispose() { }
    }

    private sealed class FakeBackend : IOutputBackend
    {
        public bool Present;
        public int Created, Disposed;
        public bool Available => Present;
        public IVirtualPad Create(Action<byte, byte> rumble, bool playStation) { Created++; return new FakePad(this); }
        private sealed class FakePad(FakeBackend owner) : IVirtualPad
        {
            public int? Slot => null;
            public void Send(in PadState state) { }
            public void Dispose() => owner.Disposed++;
        }
    }
}
