using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Blackbox.Core.Controllers;
using Microsoft.Win32;
using Binding = Blackbox.Core.Controllers.Binding;
using Transform = Blackbox.Core.Controllers.Transform;

namespace Blackbox.App.Studio;

public sealed partial class StudioPage : DockPanel
{
    private static readonly string[] Tabs = ["Configure", "Tester", "Profiles", "Settings"];
    private static readonly string[] Sections = ["Buttons", "Sticks", "Triggers", "Gyro", "Extras"];

    private readonly ControllerHub _hub;
    private readonly ControllerView _view = new();
    private readonly WrapPanel _tabs = new();
    private readonly ContentControl _body = new();
    private readonly TextBlock _header = Ui.Label("", 12, Ui.Dim);
    private readonly TextBlock _engine = Ui.Label("", 12, Ui.Dim);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Action<PadState> _live = _ => { };
    private string _tab = "Configure", _section = "Sticks";
    private string _profileId;
    private Pad? _button;
    private string? _deviceId;
    private ControllerKind? _preview;

    private ProfileStore Store => _hub.Store;
    private Profile Profile => Store.Find(_profileId) ?? Store.Default;
    private Device? Device => _hub.Engine.Devices.FirstOrDefault(d => d.Id == _deviceId) ?? _hub.Engine.Devices.FirstOrDefault();
    private ControllerKind Kind => _preview ?? Device?.Kind ?? ControllerKind.DualSense;

    private readonly bool _macrosOnly;
    private static int _showing; // both pages share the engine, so count who is looking

    /// <param name="macrosOnly">The Macros page in the sidebar: the same editor, without the Studio's tabs.</param>
    public StudioPage(ControllerHub hub, bool macrosOnly = false)
    {
        _macrosOnly = macrosOnly;
        _hub = hub;
        _profileId = hub.Store.Config.DefaultProfileId;
        Margin = new Thickness(26, 18, 18, 12);

        var head = Ui.Stack(Ui.Label(macrosOnly ? "Macros" : "Controller Studio", 22, bold: true), _header, _engine, _tabs);
        SetDock(head, Dock.Top);
        Children.Add(head);
        Children.Add(_body);

        _view.Clicked += pad =>
        {
            _button = pad;
            _section = "Buttons";
            Render();
        };
        _timer.Tick += (_, _) =>
        {
            var state = Device?.Read() ?? default;
            _view.Show(state);
            _live(state);
        };
        _save.Tick += (_, _) => Commit();
        IsVisibleChanged += (_, _) =>
        {
            _hub.Engine.Watching = (_showing += IsVisible ? 1 : -1) > 0;
            if (IsVisible) { _timer.Start(); Render(); }
            else { _timer.Stop(); Flush(); }
        };
        hub.Changed += () => { if (IsVisible) UpdateHeader(); };
        hub.DevicesChanged += () => { if (IsVisible) Render(); };
        hub.GamesChanged += () => { if (IsVisible && _tab == "Profiles") Render(); };
    }

    public void Edit(string profileId)
    {
        _profileId = profileId;
        _tab = "Configure";
        Render();
    }

    public void Open(string tab, string section)
    {
        (_tab, _section) = (tab, section);
        Render();
    }

    /// <summary>Slider drags arrive many times a second; save once they settle.</summary>
    private void Touch()
    {
        _save.Stop();
        _save.Start();
    }

    public void Flush()
    {
        if (_save.IsEnabled) Commit();
    }

    private void Commit()
    {
        _save.Stop();
        _hub.Save();
    }

    private void UpdateHeader()
    {
        var d = Device;
        _header.Text = d == null
            ? "No controller connected. Plug one in by USB or pair it by Bluetooth."
            : $"● {d.Name}  ·  Connected  ·  {d.Connection}  ·  Battery {(d.Battery is { } b ? $"{b}%{(d.Charging ? " (charging)" : "")}" : "not reported")}"
              + $"  ·  Active profile: {_hub.Session.Active?.Name ?? "none"}{(_hub.Session.GameTitle is { } game ? " for " + game : "")}" + (d.Limitation.Length > 0 ? $"\n{d.Limitation}" : "");
        _header.Foreground = d == null ? Ui.Dim : Ui.Good;
        var status = _hub.Engine.Status;
        _engine.Text = status.Message;
        _engine.Foreground = status.ProfileName != null && status.Message != "Profile is applied." ? Ui.Warn : Ui.Dim;
    }

    public void Render()
    {
        Flush();
        _live = _ => { };
        _tabs.Children.Clear();
        _tabs.Margin = new Thickness(0, 10, 0, 6);
        if (!_macrosOnly) _tabs.Children.Add(Ui.Segments(Tabs, _tab, name => { _tab = name; Render(); }));
        UpdateHeader();
        if (_view.Kind != Kind) _view.Build(Kind);
        _view.Select(_tab == "Configure" && _section == "Buttons" ? _button : null);
        Detach(_view);
        _body.Content = _macrosOnly ? Scroll(MacrosTab()) : _tab switch
        {
            "Tester" => Tester(),
            "Profiles" => Scroll(Profiles()),
            "Settings" => Scroll(Settings()),
            _ => Configure()
        };
    }

    private static void Detach(FrameworkElement e)
    {
        if (e.Parent is Panel p) p.Children.Remove(e);
        else if (e.Parent is Border b) b.Child = null;
    }

    private static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0)
    };

    private UIElement DevicePickers()
    {
        var row = Ui.Row();
        var devices = _hub.Engine.Devices;
        if (devices.Count > 1)
            row.Children.Add(Ui.Combo(devices.Select(d => (d.Name, (string?)d.Id)), Device?.Id, id => { _deviceId = id; Render(); }));
        row.Children.Add(Ui.Combo<ControllerKind?>(
            [("Diagram: auto", null), ("DualSense", ControllerKind.DualSense), ("DualShock 4", ControllerKind.DualShock4), ("Xbox", ControllerKind.Xbox)],
            _preview, k => { _preview = k; Render(); }));
        return row;
    }

    // ------------------------------------------------------------ configure

    private UIElement Configure()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(390) });

        var active = Store.Find(_hub.Session.ManualId)?.Id == Profile.Id;
        var left = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        var top = Ui.Row(
            Ui.Combo(Store.Config.Profiles.Select(p => (p.Name, p.Id)), Profile.Id, id => { Flush(); _profileId = id; Render(); }),
            Ui.Button(active ? "Deactivate" : "Activate now", () => { Flush(); _hub.Session.SetManual(active ? null : Profile.Id); Render(); }, !active));
        SetDock(top, Dock.Top);
        left.Children.Add(top);
        var pickers = DevicePickers();
        SetDock(pickers, Dock.Bottom);
        left.Children.Add(pickers);
        left.Children.Add(_view);
        grid.Children.Add(left);

        var sections = Ui.Row(Ui.Segments(Sections, _section, s => { _section = s; Render(); }));
        var panel = _section switch { "Buttons" => Buttons(), "Triggers" => TriggerPanel(), "Gyro" => Gyro(), "Extras" => Light(), _ => Sticks() };
        var right = new DockPanel();
        SetDock(sections, Dock.Top);
        right.Children.Add(sections);
        right.Children.Add(Scroll(panel));
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private UIElement Light()
    {
        var profile = Profile;
        var swatch = new Border { Width = 150, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 10, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
        var state = Ui.Label("", 12, Ui.Dim);
        void Show()
        {
            var own = profile.LightBar.Length > 0;
            swatch.Background = own ? Ui.Brush(profile.LightBar) : Ui.Line;
            state.Text = own ? $"{profile.Name} uses {profile.LightBar}."
                : profile.Id == Store.Default.Id ? "No colour chosen." : $"{profile.Name} uses the default profile's colour.";
            // the colour of a profile that isn't running doesn't show, so say which one is
            if (_hub.Session.Active is { } running && running.Id != profile.Id)
                state.Text += $"\nYour controller is using {running.Name} right now. Choose that profile at the top to change what you see.";
        }
        // the controller is only told once the colour has stopped changing, not for every pixel of a drag
        var save = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        save.Tick += (_, _) => { save.Stop(); Commit(); };
        var wheel = new ColorWheel();
        wheel.Set(profile.LightBar.Length > 0 ? profile.LightBar : "#FFFFFF");
        wheel.Picked += colour => { profile.LightBar = colour; Show(); save.Stop(); save.Start(); };
        var card = Ui.Card(Ui.Stack(Ui.Heading("Light bar colour"),
            Ui.Label("Each profile can have its own colour, so you can tell which one is on. It shows while the profile is active.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 10)),
            wheel, swatch, state,
            Ui.Slider("Brightness", profile.LightBar.Length > 0 ? wheel.Brightness : 1, 0.05, 1, v => wheel.Brightness = v),
            Ui.Row(Ui.Button("Don't change the light", () => { profile.LightBar = ""; save.Stop(); Commit(); Show(); }))));
        Show();
        var motors = Ui.Stack(Ui.Heading("Vibration strength"),
            Ui.Label("How strongly the controller shakes when a game asks for it, while this profile is active.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 8)),
            Ui.Slider("Strength", profile.Vibration, 0, 1, v => { profile.Vibration = v; save.Stop(); save.Start(); }),
            Ui.Row(Ui.Button("Test it", () =>
            {
                if (Device is not { } pad) return;
                pad.Rumble((byte)(200 * profile.Vibration), (byte)(200 * profile.Vibration));
                var stop = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                stop.Tick += (_, _) => { stop.Stop(); pad.Rumble(0, 0); };
                stop.Start();
            })));
        return Ui.Stack(Ui.Card(motors), card);
    }

    private UIElement Sticks()
    {
        var panel = Ui.Stack(PresetRow());
        foreach (var (title, pick, isLeft) in new (string, Func<Tuning, StickSettings>, bool)[]
                 { ("Left stick", t => t.LeftStick, true), ("Right stick", t => t.RightStick, false) })
        {
            var s = pick(Profile.Tuning);
            var plot = new StickPlot { Margin = new Thickness(0, 0, 8, 8), Width = 155, Height = 155 };
            var curve = new CurvePlot { Width = 155, Height = 155 };
            curve.Update(s);
            var value = Ui.Label("", 11, Ui.Dim);
            var previous = _live;
            _live = state =>
            {
                previous(state);
                var (x, y) = isLeft ? (state.LX, state.LY) : (state.RX, state.RY);
                plot.Update(x, y, s);
                var raw = Math.Min(1, Math.Sqrt(x * x + y * y));
                var (ox, oy) = Transform.Stick(x, y, s);
                value.Text = $"Stick {raw:P0}  →  game receives {Math.Min(1, Math.Sqrt(ox * ox + oy * oy)):P0}";
            };
            void Changed() { curve.Update(s); Touch(); }
            var body = Ui.Stack(Ui.Label(title, 14, bold: true), Ui.Row(plot, curve), value,
                Ui.Label("Deadzone shape"),
                Ui.Combo(new[] { ("Circle", DeadzoneShape.Circle), ("Square", DeadzoneShape.Square), ("STX Cancel+", DeadzoneShape.Squircle), ("Hybrid", DeadzoneShape.Hybrid), ("Hexagon", DeadzoneShape.Hexagon), ("Cross", DeadzoneShape.SnapCross) }, s.Shape, v => { s.Shape = v; Commit(); Render(); }),
                Ui.Slider("Inner deadzone", s.Inner, 0, 0.6, v => { s.Inner = v; Changed(); }),
                Ui.Slider("Outer deadzone", s.Outer, 0, 0.9, v => { s.Outer = v; Changed(); }),
                Ui.Slider("Sensitivity", s.Sensitivity, 0.25, 2, v => { s.Sensitivity = v; Changed(); }),
                Ui.Slider("Anti-deadzone", s.AntiDeadzone, 0, 0.5, v => { s.AntiDeadzone = v; Changed(); }),
                Ui.Label("Response curve"),
                Ui.Combo(Enum.GetValues<CurveType>().Select(c => (c.ToString(), c)), s.Curve, c => { s.Curve = c; Commit(); Render(); }));
            if (s.Curve == CurveType.Custom)
                body.Children.Add(Ui.Slider("Curve exponent (below 1 = faster)", s.CustomExponent, 0.3, 3, v => { s.CustomExponent = v; Changed(); }, "0.00"));
            body.Children.Add(Ui.Button("Reset stick", () =>
            {
                if (isLeft) Profile.Tuning.LeftStick = new(); else Profile.Tuning.RightStick = new();
                Commit();
                Render();
            }));
            panel.Children.Add(Ui.Card(body));
        }
        panel.Children.Add(Ui.Check("Swap left and right sticks", Profile.SwapSticks, v => { Profile.SwapSticks = v; Commit(); }));
        return panel;
    }

    private UIElement PresetRow()
    {
        var all = Preset.BuiltIn.Concat(Store.Config.UserPresets).ToList();
        var row = Ui.Row(Ui.Combo<Preset?>(all.Select(p => (p.Name, (Preset?)p)).Prepend(("Apply preset…", null)), null, preset =>
        {
            if (preset == null) return;
            Profile.Tuning = ProfileStore.Clone(preset.Tuning);
            Commit();
            Render();
        }));
        row.Children.Add(Ui.Button("Save as preset", () =>
        {
            if (Ui.Prompt(Window.GetWindow(this)!, "Preset name", "My preset") is not { } name) return;
            if (Preset.BuiltIn.Any(p => p.Name == name)) name += " (mine)";
            Store.Config.UserPresets.RemoveAll(p => p.Name == name);
            Store.Config.UserPresets.Add(new Preset { Name = name, Tuning = ProfileStore.Clone(Profile.Tuning) });
            Commit();
            Render();
        }));
        return row;
    }

    private UIElement TriggerPanel()
    {
        var panel = Ui.Stack(PresetRow());
        foreach (var (title, t, isLeft) in new[]
                 { ("Left trigger", Profile.Tuning.LeftTrigger, true), ("Right trigger", Profile.Tuning.RightTrigger, false) })
        {
            var (raw, output) = (Bar(), Bar());
            var value = Ui.Label("", 11, Ui.Dim);
            var previous = _live;
            _live = state =>
            {
                previous(state);
                var v = isLeft ? state.LT : state.RT;
                raw.Value = v;
                output.Value = Transform.Trigger(v, t);
                value.Text = $"Trigger {v:P0}  →  game receives {output.Value:P0}";
            };
            panel.Children.Add(Ui.Card(Ui.Stack(Ui.Label(title, 14, bold: true), raw, output, value,
                Ui.Slider("Deadzone", t.Deadzone, 0, 0.6, v => { t.Deadzone = v; Touch(); }),
                Ui.Slider("Sensitivity", t.Sensitivity, 0.5, 3, v => { t.Sensitivity = v; Touch(); }),
                Ui.Button("Reset trigger", () =>
                {
                    if (isLeft) Profile.Tuning.LeftTrigger = new(); else Profile.Tuning.RightTrigger = new();
                    Commit();
                    Render();
                }))));
        }
        return panel;
    }

    private static ProgressBar Bar() => new()
    {
        Maximum = 1, Height = 8, Margin = new Thickness(0, 3, 0, 3), Foreground = Ui.Accent, Background = Ui.Line,
        BorderThickness = new Thickness(0)
    };

    private static string Describe(Binding b, ControllerKind kind) => b.Kind switch
    {
        BindKind.Pad => PadNames.Name((Pad)b.Code, kind),
        BindKind.Key => "Key " + KeyInterop.KeyFromVirtualKey(b.Code),
        _ => new[] { "Left click", "Right click", "Middle click" }[b.Code]
    };

    private UIElement Buttons()
    {
        var list = Ui.Stack();
        foreach (var pad in PadNames.For(Kind))
        {
            var mapped = Profile.Map.TryGetValue(pad, out var binds);
            var text = !mapped ? "" : binds!.Count == 0 ? "  →  Disabled" : "  →  " + string.Join(" + ", binds.Select(b => Describe(b, Kind)));
            if (Profile.Turbo.TryGetValue(pad, out var rate)) text += $"   ⚡ {rate} ms";
            var button = Ui.Button(PadNames.Name(pad, Kind) + text, () => { _button = pad; Render(); }, pad == _button, 28);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            list.Children.Add(button);
        }

        var panel = Ui.Stack();
        if (_button is { } selected && PadNames.For(Kind).Contains(selected)) panel.Children.Add(Editor(selected));
        else panel.Children.Add(Ui.Label("Select a button on the controller or in the list.", color: Ui.Dim));
        panel.Children.Add(list);
        panel.Children.Add(Ui.Button("Reset all buttons", () => { Profile.Map.Clear(); Profile.Turbo.Clear(); Commit(); Render(); }));
        return panel;
    }

    private UIElement Editor(Pad pad)
    {
        var current = Profile.Map.TryGetValue(pad, out var existing) ? existing : null;

        void Set(Binding binding, bool add)
        {
            var next = add ? (current ?? DefaultFor(pad)).ToList() : [];
            if (!next.Contains(binding)) next.Add(binding);
            Profile.Map[pad] = next.Take(4).ToList();
            Commit();
            Render();
        }

        var add = false;
        var choices = PadNames.For(ControllerKind.Xbox)
            .Select(p => ($"Controller: {PadNames.Name(p, ControllerKind.Xbox)}", (Binding?)new Binding(BindKind.Pad, (int)p)))
            .Concat([("Mouse: left click", new Binding(BindKind.Mouse, 0)), ("Mouse: right click", new Binding(BindKind.Mouse, 1)),
                ("Mouse: middle click", new Binding(BindKind.Mouse, 2))])
            .Prepend(("Choose action…", null));

        var capture = new TextBox { Text = "Click here, then press a keyboard key", IsReadOnly = true, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 6) };
        capture.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            e.Handled = true;
            var vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk > 0) Set(new Binding(BindKind.Key, vk), add);
        };

        return Ui.Card(Ui.Stack(
            Ui.Label(PadNames.Name(pad, Kind), 14, bold: true),
            Ui.Label(current == null ? "Unchanged" : current.Count == 0 ? "Disabled" : string.Join(" + ", current.Select(b => Describe(b, Kind))), color: Ui.Dim),
            Ui.Check("Add to existing actions instead of replacing", false, v => add = v),
            Ui.Combo(choices, null, b => { if (b != null) Set(b, add); }),
            capture,
            TurboControls(pad),
            Ui.Row(
                Ui.Button("Disable", () => { Profile.Map[pad] = []; Commit(); Render(); }),
                Ui.Button("Reset button", () => { Profile.Map.Remove(pad); Profile.Turbo.Remove(pad); Commit(); Render(); }))));
    }

    private UIElement TurboControls(Pad pad)
    {
        var on = Profile.Turbo.TryGetValue(pad, out var rate);
        var panel = Ui.Stack(Ui.Check("Hold to repeat (turbo)", on, v =>
        {
            if (v) Profile.Turbo[pad] = TurboGate.DefaultMs; else Profile.Turbo.Remove(pad);
            Commit();
            Render();
        }));
        if (on)
            panel.Children.Add(Ui.Slider("Repeat rate", rate, TurboGate.MinMs, TurboGate.MaxMs,
                v => { Profile.Turbo[pad] = (int)v; Touch(); }, "0' ms'", 10));
        return panel;
    }

    /// <summary>What a button does before remapping, so "add" keeps the original action.</summary>
    private static List<Binding> DefaultFor(Pad pad) =>
        pad is Pad.Touchpad or Pad.Mute ? [] : [new Binding(BindKind.Pad, (int)pad)];

    private UIElement Gyro()
    {
        var g = Profile.Gyro;
        var value = Ui.Label("", 12);
        var (pitch, yaw, roll) = (Bar(), Bar(), Bar());
        var previous = _live;
        _live = state =>
        {
            previous(state);
            value.Text = state.HasGyro
                ? $"Pitch {state.GyroPitch,7:0.0}°/s   Yaw {state.GyroYaw,7:0.0}°/s   Roll {state.GyroRoll,7:0.0}°/s"
                : "This controller is not providing gyro data.";
            pitch.Value = Math.Abs(state.GyroPitch) / 500;
            yaw.Value = Math.Abs(state.GyroYaw) / 500;
            roll.Value = Math.Abs(state.GyroRoll) / 500;
        };
        return Ui.Card(Ui.Stack(Ui.Label("Gyro to mouse", 14, bold: true), value, pitch, yaw, roll,
            Ui.Label("Activation"),
            Ui.Combo(new[] { ("Off", GyroMode.Off), ("Always on", GyroMode.Always), ("While button held", GyroMode.WhileHeld), ("Button toggles", GyroMode.Toggle) },
                g.Mode, m => { g.Mode = m; Commit(); }),
            Ui.Label("Activation button"),
            Ui.Combo(PadNames.For(Kind).Select(p => (PadNames.Name(p, Kind), p)), g.Activator, p => { g.Activator = p; Commit(); }),
            Ui.Slider("Gyro sensitivity", g.Sensitivity, 0.1, 5, v => { g.Sensitivity = v; Touch(); }, "0.00x"),
            Ui.Check("Invert horizontal", g.InvertX, v => { g.InvertX = v; Commit(); }),
            Ui.Check("Invert vertical", g.InvertY, v => { g.InvertY = v; Commit(); }),
            Ui.Label("Gyro needs a DualShock 4 or DualSense. Output is mouse movement, so the game must accept mouse aiming.", 11, Ui.Dim)));
    }

    // ------------------------------------------------------------ tester

    private UIElement Tester()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(390) });
        var left = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        var pickers = DevicePickers();
        SetDock(pickers, Dock.Bottom);
        left.Children.Add(pickers);
        left.Children.Add(_view);
        grid.Children.Add(left);

        var (lp, rp) = (new StickPlot { Margin = new Thickness(0, 0, 10, 0) }, new StickPlot());
        var (lt, rt) = (Bar(), Bar());
        var text = Ui.Label("", 12);
        text.FontFamily = new System.Windows.Media.FontFamily("Consolas");
        _live = s =>
        {
            var t = Profile.Tuning;
            lp.Update(s.LX, s.LY, t.LeftStick);
            rp.Update(s.RX, s.RY, t.RightStick);
            lt.Value = s.LT;
            rt.Value = s.RT;
            var down = PadNames.For(Kind).Where(p => (s.Buttons & p) != 0).Select(p => PadNames.Name(p, Kind));
            var dpad = PadNames.For(Kind).Where(p => p is Pad.Up or Pad.Down or Pad.Left or Pad.Right && (s.Buttons & p) != 0).Select(p => p.ToString());
            text.Text =
                $"Connection   {(Device == null ? "disconnected" : "connected, " + Device.Connection)}\n" +
                $"Left stick   X {s.LX,6:P0}  Y {s.LY,6:P0}\nRight stick  X {s.RX,6:P0}  Y {s.RY,6:P0}\n" +
                $"Triggers     L {s.LT,6:P0}  R {s.RT,6:P0}\nD-pad        {(dpad.Any() ? string.Join("+", dpad) : "centered")}\n" +
                (s.HasGyro ? $"Gyro         {s.GyroPitch,6:0} {s.GyroYaw,6:0} {s.GyroRoll,6:0} °/s\n" : "Gyro         no data\n") +
                $"Touchpad     {(s.TouchActive ? "touched" : "—")}\nPressed      {string.Join(", ", down)}";
        };
        // Drift test: leave the controller alone for five seconds and see where the sticks rest.
        DriftTest? test = null;
        var testing = System.Diagnostics.Stopwatch.StartNew();
        var result = Ui.Label("Put the controller down, don't touch the sticks, and press Start.", 12, Ui.Dim);
        var apply = new ContentControl { Focusable = false };
        var shown = _live;
        _live = s =>
        {
            shown(s);
            if (test == null) return;
            if (Device == null) { test = null; result.Text = "The controller disconnected. Plug it in and try again."; return; }
            test.Add(s.LX, s.LY, s.RX, s.RY);
            if (test.Moved) { test = null; result.Text = "A stick was moved. Leave them alone and press Start again."; return; }
            var left = 5 - testing.Elapsed.TotalSeconds;
            if (left > 0) { result.Text = $"Testing… don't touch the sticks. {Math.Ceiling(left):0}"; return; }
            var (l, r, samples) = (test.Left, test.Right, test.Samples);
            test = null;
            if (samples < 30) { result.Text = "Not enough readings. Press Start to try again."; return; }
            result.Text = $"Left stick: {l.Verdict}, rests up to {l.Worst:P1} from the middle. Suggested deadzone {l.Deadzone:P0}.\n" +
                          $"Right stick: {r.Verdict}, rests up to {r.Worst:P1} from the middle. Suggested deadzone {r.Deadzone:P0}.";
            var name = Profile.Name;
            apply.Content = Ui.Button($"Use these deadzones in “{name}”", () =>
            {
                Profile.Tuning.LeftStick.Inner = l.Deadzone;
                Profile.Tuning.RightStick.Inner = r.Deadzone;
                Commit();
                apply.Content = Ui.Label($"Saved to “{name}”.", 12, Ui.Good);
            }, true);
        };
        var drift = Ui.Card(Ui.Stack(Ui.Heading("Stick drift test"), result,
            Ui.Row(Ui.Button("Start", () =>
            {
                apply.Content = null;
                if (Device == null) { result.Text = "Connect a controller first."; return; }
                test = new DriftTest();
                testing.Restart();
            }, true), apply)));

        var right = Ui.Stack(drift,
            Ui.Label($"Deadzone preview for “{Profile.Name}”: grey is your stick, blue is what the game gets.", 11, Ui.Dim),
            Ui.Row(lp, rp), Ui.Heading("Triggers"), lt, rt, Ui.Heading("Values"), text);
        var scroll = Scroll(right);
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        return grid;
    }

    // ------------------------------------------------------------ profiles

    private UIElement Profiles()
    {
        var window = Window.GetWindow(this);
        var panel = Ui.Stack(Ui.Row(
            Ui.Button("New profile", () =>
            {
                if (Ui.Prompt(window!, "Profile name", "New profile") is not { } name) return;
                _profileId = Store.Add(new Profile { Name = name }).Id;
                _hub.Save();
                Render();
            }, true),
            Ui.Button("Import…", () =>
            {
                var dialog = new OpenFileDialog { Filter = "Controller profile|*.json" };
                if (dialog.ShowDialog() != true) return;
                try { _profileId = Store.Import(dialog.FileName).Id; _hub.Save(); Render(); }
                catch (Exception e) when (e is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Import failed"); }
            })));

        foreach (var p in Store.Config.Profiles)
        {
            var profile = p;
            var isDefault = Store.Config.DefaultProfileId == p.Id;
            var games = Store.Config.Assignments.Where(a => a.Value == p.Id).Select(a => _hub.Title(a.Key)).ToList();
            panel.Children.Add(Ui.Card(Ui.Stack(
                Ui.Label(p.Name + (isDefault ? "   · global default" : ""), 14, bold: true),
                Ui.Label(games.Count == 0 ? "No games assigned" : string.Join(", ", games), 11, Ui.Dim),
                Ui.Row(
                    Ui.Button("Edit", () => Edit(profile.Id), true),
                    Ui.Button("Rename", () =>
                    {
                        if (Ui.Prompt(window!, "Rename profile", profile.Name) is not { } name) return;
                        profile.Name = name;
                        _hub.Save();
                        Render();
                    }),
                    Ui.Button("Duplicate", () => { Store.Duplicate(profile); _hub.Save(); Render(); }),
                    Ui.Button("Export…", () =>
                    {
                        var safe = string.Concat(profile.Name.Split(System.IO.Path.GetInvalidFileNameChars()));
                        var dialog = new SaveFileDialog { Filter = "Controller profile|*.json", FileName = safe + ".json" };
                        if (dialog.ShowDialog() != true) return;
                        try { Store.Export(profile, dialog.FileName); }
                        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Export failed"); }
                    }),
                    Ui.Button("Set default", () => { Store.Config.DefaultProfileId = profile.Id; _hub.Save(); Render(); }),
                    Ui.Button("Delete", () =>
                    {
                        if (!Dialog.Ask("Delete profile?", $"“{profile.Name}” will be removed. This can't be undone.", "Delete", "Keep", careful: true)) return;
                        if (_hub.Session.ManualId == profile.Id) _hub.Session.SetManual(null);
                        if (!Store.Delete(profile)) Dialog.Info("At least one profile is needed.");
                        _hub.Save();
                        Render();
                    })))));
        }

        panel.Children.Add(Ui.Heading("Game assignments"));
        foreach (var (key, title) in _hub.InstalledGames())
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var combo = Ui.Combo(Store.Config.Profiles.Select(p => (p.Name, (string?)p.Id)).Prepend(("Global default", null)),
                Store.Config.Assignments.GetValueOrDefault(key), id => { Store.Assign(key, id); _hub.Save(); });
            SetDock(combo, Dock.Right);
            row.Children.Add(combo);
            row.Children.Add(Ui.Label(title));
            panel.Children.Add(row);
        }
        if (Store.Config.UserPresets.Count > 0)
        {
            panel.Children.Add(Ui.Heading("Your presets"));
            foreach (var preset in Store.Config.UserPresets)
                panel.Children.Add(Ui.Row(Ui.Button($"Delete preset “{preset.Name}”", () => { Store.Config.UserPresets.Remove(preset); _hub.Save(); Render(); })));
        }
        return panel;
    }

    // ------------------------------------------------------------ settings

    /// <summary>More cards for the Settings tab.</summary>
    public Func<UIElement>? ExtraSettings { get; set; }

    private UIElement Settings()
    {
        var all = new StackPanel();
        all.Children.Add(OwnSettings());
        if (ExtraSettings?.Invoke() is { } more) all.Children.Insert(0, more);
        return all;
    }

    /// <summary>The same cards as the Settings tab here, for the app's Settings page.</summary>
    public UIElement ControllerSettings()
    {
        var view = Scroll(OwnSettings());
        view.Margin = new Thickness(26, 18, 8, 12);
        return view;
    }

    private UIElement OwnSettings()
    {
        var c = Store.Config;
        var panel = Ui.Stack(Ui.Card(Ui.Stack(
            Ui.Check("Switch profiles automatically when a game starts and stops", c.AutoSwitch, v => { c.AutoSwitch = v; _hub.Save(); }),
            Ui.Check("Keep the virtual controller connected while STXCORE is open (recommended)", c.KeepConnected, v => { c.KeepConnected = v; _hub.Save(); }),
            Ui.Label("Controller that games see"),
            Ui.Combo(new[] { ("Match my controller", VirtualType.Auto), ("Xbox", VirtualType.Xbox), ("PlayStation (DualShock 4)", VirtualType.PlayStation) },
                c.VirtualType, v => { c.VirtualType = v; _hub.Save(); }),
            Ui.Check("Show controller notifications", c.Notifications, v => { c.Notifications = v; _hub.Save(); }),
            Ui.Check("Hide the physical controller from games while translating (needs HidHide)", c.HidePhysical, v => { c.HidePhysical = v; _hub.Save(); }),
            Ui.Label("Translation runs while STXCORE is open (minimized is fine).", 11, Ui.Dim))));

        panel.Children.Add(Driver("Virtual controller driver (ViGEmBus)", _hub.Engine.ViGEmAvailable, DriverSetup.ViGEmRepo,
            "Required to change what games receive from sticks, triggers and buttons. Windows only lets a driver create a controller. "
            + "ViGEmBus is no longer updated by its author but remains widely used."));
        panel.Children.Add(Driver("Device hiding driver (HidHide)", HidHide.Cli() != null, DriverSetup.HidHideRepo,
            "Stops games from also reading the physical controller, which would cause double input and bypass your deadzones."));

        var warnings = Compatibility.Warnings();
        panel.Children.Add(Ui.Card(Ui.Stack(
            warnings.Count == 0
                ? [Ui.Label("No conflicting input software detected.", color: Ui.Good)]
                : warnings.Select(w => (UIElement)Ui.Label(w, color: Ui.Warn)).ToArray())));
        return panel;
    }

    private UIElement Driver(string title, bool installed, string repo, string why)
    {
        var status = Ui.Label(installed ? "● Installed" : "● Not installed", color: installed ? Ui.Good : Ui.Warn);
        var body = Ui.Stack(Ui.Label(title, 14, bold: true), status, Ui.Label(why, 11, Ui.Dim));
        if (!installed)
        {
            Button? button = null;
            button = Ui.Button("Set up…", async () =>
            {
                if (!Dialog.Ask("Install driver?",
                        $"STXCORE will download the latest installer from github.com/{repo}, check its signature and run it.\n\nIt installs a system driver, so Windows asks for administrator approval and may need a restart.",
                        "Install", "Cancel", careful: true)) return;
                button!.IsEnabled = false;
                status.Text = "Downloading and verifying…";
                try
                {
                    var message = await DriverSetup.Install(repo);
                    Dialog.Info(message, "Driver setup");
                    _hub.Session.Reapply();
                }
                catch (Exception e) { Dialog.Info(e.Message, "Setup did not complete"); }
                Render();
            }, true);
            body.Children.Add(button);
        }
        return Ui.Card(body);
    }
}
