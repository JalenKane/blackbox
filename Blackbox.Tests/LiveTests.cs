using System.Diagnostics;
using Blackbox.Core.Controllers;

/// <summary>Needs ViGEmBus, HidHide and a PlayStation controller. Run with --live while no game is open.</summary>
static class LiveTests
{
    public static int Run()
    {
        var failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
            if (!ok) failures++;
        }

        // 1. Known inputs -> profile -> real ViGEm pad -> read back through XInput, as a game would.
        using (var backend = new VigemBackend())
        {
            var before = Slots();
            using var pad = backend.Create((_, _) => { }, false);
            Check("virtual controller created", pad != null);
            if (pad == null) return 1;
            Thread.Sleep(800);
            var slot = Slots().Except(before).Cast<int?>().FirstOrDefault();
            Check("Windows sees a new XInput controller", slot != null, $"slot {slot}");
            if (slot == null) return 1;
            var reader = new XInputDevice { Slot = slot.Value, Id = "v", Name = "v", Kind = ControllerKind.Xbox };

            var profile = new Profile();
            profile.Tuning.LeftStick = new() { Inner = 0.2, Outer = 0 };
            profile.Tuning.LeftTrigger = new() { Deadzone = 0.2 };
            profile.Map[Pad.South] = [new(BindKind.Pad, (int)Pad.East)];
            var output = new Output();
            PadState Send(PadState input)
            {
                Transform.Apply(input, profile, output);
                pad.Send(output.Pad);
                Thread.Sleep(100);
                return reader.Read();
            }

            foreach (var i in Enumerable.Range(0, 3))
            {
                var idle = Send(default);
                Console.WriteLine($"  idle read {i}: {idle.LX:P1}, {idle.LY:P1}, {idle.RX:P1}, {idle.LT:P1}, {idle.Buttons}");
            }
            var inside = Send(new PadState { LX = 0.15f, LT = 0.15f });
            Check("15% stick and trigger are swallowed by a 20% deadzone", inside.LX == 0 && inside.LT == 0, $"got {inside.LX:P1}, {inside.LT:P1}");
            var half = Send(new PadState { LX = 0.6f, LT = 0.6f });
            Check("60% arrives rescaled to 50%", Math.Abs(half.LX - 0.5) < 0.01 && Math.Abs(half.LT - 0.5) < 0.01, $"got {half.LX:P1}, {half.LT:P1}");
            var button = Send(new PadState { Buttons = Pad.South });
            Check("remapped button arrives as the new one", button.Buttons == Pad.East, $"got {button.Buttons}");
            pad.Send(default);
        }
        Thread.Sleep(800);

        // Virtual DualShock 4, read back over HID the way a game reads it.
        using (var backend = new VigemBackend())
        {
            using var pad = backend.Create((_, _) => { }, true);
            Thread.Sleep(1000);
            var info = Hid.Enumerate().FirstOrDefault(h => h.Virtual && h.Vendor == 0x054C);
            Check("virtual DualShock 4 appears and is recognised as virtual", pad != null && info != null);
            using var stream = info == null ? null : Hid.Open(info.Path);
            if (pad != null && stream != null)
            {
                pad.Send(new PadState { LX = 0.5f, LY = 1, RT = 1, Buttons = Pad.South | Pad.LB });
                var buffer = new byte[64];
                PadState got = default;
                for (var i = 0; i < 40; i++)
                {
                    if (stream.Read(buffer, 0, buffer.Length) > 0) SonyReport.Parse(buffer, ControllerKind.DualShock4, false, out got, out _, out _);
                    pad.Send(new PadState { LX = 0.5f, LY = 1, RT = 1, Buttons = Pad.South | Pad.LB });
                }
                Check("DualShock 4 values arrive", Math.Abs(got.LX - 0.5) < 0.02 && got.LY > 0.98 && got.RT > 0.98 && (got.Buttons & (Pad.South | Pad.LB)) == (Pad.South | Pad.LB),
                    $"got {got.LX:P0},{got.LY:P0} RT {got.RT:P0} {got.Buttons}");
                pad.Send(default);
            }
        }
        Thread.Sleep(800);

        // 2. The whole engine with the physical controller and hiding.
        using var signal = new AutoResetEvent(false);
        string path, instance;
        using (var manager = new DeviceManager(signal))
        {
            manager.Scan(new HashSet<int>());
            var sony = manager.Devices.OfType<SonyDevice>().FirstOrDefault();
            if (sony == null) { Console.WriteLine("No PlayStation controller connected; hiding test skipped."); return failures; }
            (path, instance) = (sony.Id, sony.InstanceIds[0]);
        }
        Console.WriteLine($"HidHide filter attached to controller: {HidHide.IsAttached(instance)}");
        Check("another program can open the controller beforehand", CanOpen(path));

        var engine = new ControllerEngine();
        try
        {
            engine.Start();
            Thread.Sleep(1200);
            engine.Activate(new Profile { Name = "Live" }, true);
            Thread.Sleep(5000);
            var status = engine.Status;
            Check("engine applies the profile", status is { VirtualActive: true, PhysicalHidden: true, Message: "Profile is applied." }, status.Message);
            Check("engine ignores its own virtual controller", engine.Devices.Count == 1, $"{engine.Devices.Count} device(s)");
            Check("other programs can no longer open the physical controller", !CanOpen(path), instance);
            var live = (SonyDevice)engine.Devices[0];
            var count = live.Reports;
            Thread.Sleep(500);
            Check("BLACKBOX still reads it while hidden", live.Reports > count, $"{live.Reports - count} reports in 0.5 s");
        }
        finally
        {
            engine.Dispose();
            HidHide.Restore();
        }
        Thread.Sleep(800);
        Check("controller is visible again afterwards", CanOpen(path));
        Console.WriteLine(failures == 0 ? "All live tests passed." : $"{failures} FAILED");
        return failures;
    }

    private static HashSet<int> Slots() =>
        Enumerable.Range(0, 4).Where(i => new XInputDevice { Slot = i, Id = "p", Name = "p", Kind = ControllerKind.Xbox }.Read() is var _ && Connected(i)).ToHashSet();

    private static bool Connected(int slot)
    {
        var d = new XInputDevice { Slot = slot, Id = "p", Name = "p", Kind = ControllerKind.Xbox };
        d.Read();
        return d.Connected;
    }

    /// <summary>Tries the device from PowerShell, which is not on HidHide's allow list.</summary>
    private static bool CanOpen(string path)
    {
        var script = "$t=Add-Type -PassThru -Name P -Namespace B -MemberDefinition '[DllImport(\"kernel32.dll\",CharSet=CharSet.Unicode)]public static extern IntPtr CreateFile(string n,uint a,int s,IntPtr p,int d,int f,IntPtr t);';"
                     + $"$h=$t::CreateFile('{path.Replace("'", "''")}',2147483648,3,0,3,0,0); if($h -eq -1){{'no'}}else{{'yes'}}";
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        psi.RedirectStandardError = true;
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        using var p = Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return text.EndsWith("yes");
    }
}

/// <summary>Read-only: records what the physical and virtual controllers report over 30 seconds.</summary>
static class Watch
{
    public static int Run()
    {
        using var signal = new AutoResetEvent(false);
        using var manager = new Blackbox.Core.Controllers.DeviceManager(signal);
        manager.Scan(new HashSet<int>());
        var stats = manager.Devices.ToDictionary(d => d, _ => (Stick: 0.0, Buttons: Blackbox.Core.Controllers.Pad.None, Samples: 0));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 30)
        {
            foreach (var d in manager.Devices)
            {
                var s = d.Read();
                var v = stats[d];
                stats[d] = (Math.Max(v.Stick, Math.Sqrt(s.LX * s.LX + s.LY * s.LY)), v.Buttons | s.Buttons, v.Samples + 1);
            }
            Thread.Sleep(8);
        }
        foreach (var (d, v) in stats) Console.WriteLine($"{d.Name}: max left stick {v.Stick:P0}, buttons seen: {v.Buttons}");
        return 0;
    }
}
