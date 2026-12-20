using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Blackbox.Core.Controllers;

namespace Blackbox.App.Studio;

/// <summary>The Macros section of the editor: record on the controller, or build step by step.</summary>
public sealed partial class StudioPage
{
    private int _macro, _step = -1;

    /// <summary>The Macros tab: which profile, then its macros.</summary>
    private UIElement MacrosTab()
    {
        var label = Ui.Label("Profile", margin: new Thickness(0, 0, 8, 0));
        label.VerticalAlignment = VerticalAlignment.Center;
        var picker = Ui.Row(label,
            Ui.Combo(Store.Config.Profiles.Select(p => (p.Name, p.Id)), Profile.Id, id => { Flush(); (_profileId, _macro, _step) = (id, 0, -1); Render(); }),
            Ui.Button(Store.Find(_hub.Session.ManualId)?.Id == Profile.Id ? "Deactivate" : "Activate now",
                () => { Flush(); _hub.Session.SetManual(_hub.Session.ManualId == Profile.Id ? null : Profile.Id); Render(); }));
        var page = Ui.Stack(picker, Macros());
        (page.MaxWidth, page.HorizontalAlignment, page.Width) = (640, HorizontalAlignment.Left, 640);
        return page;
    }

    private UIElement Macros()
    {
        var profile = Profile;
        var list = profile.Macros;
        _macro = Math.Clamp(_macro, 0, Math.Max(0, list.Count - 1));

        var panel = Ui.Stack(Ui.Label("A macro plays a set of presses when you press its start button, key or mouse button. " +
            "Some online games ban accounts for macros (Rocket League and Fortnite among them), so use them there at your own risk.",
            12, Ui.Brush("#FF5A5F"), bold: true, margin: new Thickness(0, 0, 0, 8)));
        var names = Ui.Row();
        for (var i = 0; i < list.Count; i++)
        {
            var at = i;
            names.Children.Add(Ui.Button(list[i].Name, () => { _macro = at; _step = -1; Render(); }, i == _macro, 28));
        }
        if (list.Count < Macro.MaxMacros)
            names.Children.Add(Ui.Button("+ New macro", () =>
            {
                var n = 1;
                while (list.Any(m => m.Name == $"Macro {n}")) n++;
                list.Add(new Macro { Name = $"Macro {n}" });
                (_macro, _step) = (list.Count - 1, -1);
                Commit();
                Render();
            }, list.Count == 0, 28));
        panel.Children.Add(names);
        if (list.Count > 0) panel.Children.Add(MacroCard(list[_macro]));
        return panel;
    }

    private UIElement MacroCard(Macro macro)
    {
        void Save() { Commit(); Render(); }
        var buttons = PadNames.For(Kind).Select(p => (PadNames.Name(p, Kind), p)).ToList();
        var first = PadNames.All.FirstOrDefault(p => (macro.Trigger & p) != 0);
        var second = PadNames.All.FirstOrDefault(p => p != first && (macro.Trigger & p) != 0);

        var card = Ui.Stack(Ui.Label(macro.Name, 14, bold: true),
            Ui.Label(macro.Key < 0 || (macro.Key == 0 && macro.Trigger == Pad.None) ? "Choose what starts it below." : macro.Steps.Count == 0 ? "Record or add steps below."
                : macro.Enabled ? "Ready. It works while this profile is active." : "Switched off.",
                12, macro.Ready ? Ui.Good : Ui.Warn),
            Ui.Check("On", macro.Enabled, v => { macro.Enabled = v; Save(); }),
            Ui.Label("Start it with"),
            Ui.Combo(new[] { ("Controller", false), ("Keyboard or mouse", true) }, macro.Key != 0, desk => { macro.Key = desk ? -1 : 0; Save(); }),
            Starter(macro, buttons, first, second),
            Ui.Label("How it plays"),
            Ui.Combo(new[] { ("Once per press", MacroMode.Once), ("Repeats while held", MacroMode.WhileHeld), ("Press to start, press again to stop", MacroMode.Toggle) },
                macro.Mode, m => { macro.Mode = m; Save(); }),
            macro.Key == 0
                ? Ui.Check("The game doesn't see the start button", macro.Block, v => { macro.Block = v; Save(); })
                : Ui.Label("The game also sees the key or button you start it with.", 11, Ui.Dim),
            Ui.Row(
                Ui.Button("Rename", () =>
                {
                    if (Ui.Prompt(Window.GetWindow(this)!, "Macro name", macro.Name) is not { } name) return;
                    macro.Name = name;
                    Save();
                }),
                Ui.Button("Duplicate", () =>
                {
                    if (Profile.Macros.Count >= Macro.MaxMacros) return;
                    var copy = ProfileStore.Clone(macro);
                    copy.Name += " copy";
                    (copy.Trigger, copy.Key) = (Pad.None, copy.Key == 0 ? 0 : -1); // two on one button would fight
                    Profile.Macros.Add(copy);
                    (_macro, _step) = (Profile.Macros.Count - 1, -1);
                    Save();
                }),
                Ui.Button("Delete", () =>
                {
                    if (!Dialog.Ask("Delete macro?", $"“{macro.Name}” will be removed. This can't be undone.", "Delete", "Keep", careful: true)) return;
                    Profile.Macros.Remove(macro);
                    _step = -1;
                    Save();
                })));

        // recording: whatever is pressed on the controller becomes steps
        MacroRecorder? recorder = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var status = Ui.Label("Press Record, do the moves on your controller, keyboard or mouse, then press Stop.", 12, Ui.Dim);
        Button? record = null;
        record = Ui.Button("● Record", () =>
        {
            if (recorder == null)
            {
                recorder = new MacroRecorder();
                clock.Restart();
                record!.Content = "■ Stop";
                status.Text = "Recording. Play it now.";
                return;
            }
            var taken = recorder.Finish(clock.Elapsed.TotalSeconds, clickedStop: true);
            recorder = null;
            if (taken.Count == 0) { record!.Content = "● Record"; status.Text = "Nothing was pressed."; return; }
            if (macro.Steps.Count > 0 && Dialog.Ask("Replace the steps?", "Use the recording instead of the steps already there, or add it after them?", "Replace", "Add after"))
                macro.Steps.Clear();
            macro.Steps.AddRange(taken.Take(Macro.MaxSteps - macro.Steps.Count));
            _step = -1;
            Save();
        }, macro.Steps.Count == 0);
        record.Focusable = false; // or a recorded Space or Enter would press it
        var shown = _live;
        _live = s =>
        {
            shown(s);
            if (recorder == null) return;
            recorder.Add(s, clock.Elapsed.TotalSeconds,
                // 160-165 are left/right copies of Shift, Ctrl and Alt
                Enumerable.Range(8, 247).Where(vk => vk is < 160 or > 165 && _hub.Engine.KeyDown(vk)),
                new[] { 1, 2, 4 }.Select((vk, button) => (vk, button)).Where(x => _hub.Engine.KeyDown(x.vk)).Select(x => x.button));
            status.Text = $"Recording: {recorder.Count} step{(recorder.Count == 1 ? "" : "s")}. Press Stop when you're done.";
        };
        card.Children.Add(Ui.Heading("Steps"));
        card.Children.Add(status);
        card.Children.Add(Ui.Row(record, Ui.Button("+ Add step", () =>
        {
            if (macro.Steps.Count >= Macro.MaxSteps) return;
            macro.Steps.Add(new MacroStep());
            _step = macro.Steps.Count - 1;
            Save();
        })));

        for (var i = 0; i < macro.Steps.Count; i++)
        {
            var at = i;
            var step = macro.Steps[i];
            var row = Ui.Button($"{i + 1}.  {Summary(step)}   ({step.HoldMs} ms" + (step.WaitMs > 0 ? $", then wait {step.WaitMs}" : "") + ")",
                () => { _step = _step == at ? -1 : at; Render(); }, i == _step, 28);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.Children.Add(row);
            if (i == _step) card.Children.Add(StepEditor(macro, i));
        }
        return Ui.Card(card);
    }

    private static string KeyName(int vk) => vk switch
    {
        1 => "Left click", 2 => "Right click", 4 => "Middle click", 5 => "Mouse back button", 6 => "Mouse forward button",
        16 => "Shift", 17 => "Ctrl", 18 => "Alt",
        _ => "Key " + KeyInterop.KeyFromVirtualKey(vk)
    };

    private UIElement Starter(Macro macro, List<(string Name, Pad Value)> buttons, Pad first, Pad second)
    {
        void Save() { Commit(); Render(); }
        if (macro.Key == 0)
            return Ui.Stack(
                Ui.Combo(buttons.Prepend(("Choose…", Pad.None)), first, p => { macro.Trigger = p | (second == p ? Pad.None : second); Save(); }),
                Ui.Label("Held together with (optional)", 11, Ui.Dim),
                Ui.Combo(buttons.Prepend(("Nothing", Pad.None)), second, p => { macro.Trigger = first | p; Save(); }));

        var capture = new TextBox
        {
            Text = macro.Key > 2 && macro.Key is not (4 or 5 or 6) ? KeyName(macro.Key) + " (click to change)" : "Click here, then press a key",
            IsReadOnly = true, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 6)
        };
        capture.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
            if (vk is >= 160 and <= 165) vk = 16 + (vk - 160) / 2;
            if (vk <= 0) return;
            macro.Key = vk;
            Save();
        };
        return Ui.Stack(capture,
            Ui.Label("or a mouse button", 11, Ui.Dim),
            Ui.Combo(new[] { 5, 6, 4, 2, 1 }.Select(b => (KeyName(b), b)).Prepend(("Choose…", -1)),
                macro.Key is 1 or 2 or 4 or 5 or 6 ? macro.Key : -1, b => { macro.Key = b; Save(); }));
    }
    private string Summary(MacroStep s)
    {
        var parts = PadNames.All.Where(p => (s.Buttons & p) != 0).Select(p => PadNames.Name(p, Kind)).ToList();
        if (s.Left is { } l) parts.Add("L stick " + Arrow(l));
        if (s.Right is { } r) parts.Add("R stick " + Arrow(r));
        parts.AddRange(s.Keys.Select(k => KeyName(k)));
        parts.AddRange(s.Mouse.Select(b => new[] { "Left click", "Right click", "Middle click" }[b]));
        return parts.Count == 0 ? "Nothing (pause)" : string.Join(" + ", parts);
    }

    private static readonly (string Name, StickAim? Aim)[] Aims =
    [
        ("Leave to me", null), ("Centre", new(0, 0)), ("↑ Up", new(0, 1)), ("↗ Up right", new(0.707f, 0.707f)), ("→ Right", new(1, 0)),
        ("↘ Down right", new(0.707f, -0.707f)), ("↓ Down", new(0, -1)), ("↙ Down left", new(-0.707f, -0.707f)), ("← Left", new(-1, 0)),
        ("↖ Up left", new(-0.707f, 0.707f))
    ];

    private static string Arrow(StickAim a)
    {
        if (a is { X: 0, Y: 0 }) return "centred";
        var degrees = (Math.Atan2(a.Y, a.X) * 180 / Math.PI + 360) % 360;
        var push = Math.Sqrt(a.X * a.X + a.Y * a.Y);
        return "→↗↑↖←↙↓↘"[(int)Math.Round(degrees / 45) % 8] + (push < 0.75 ? " half" : "");
    }

    private UIElement StepEditor(Macro macro, int at)
    {
        var step = macro.Steps[at];
        void Save() { Commit(); Render(); }

        var held = new WrapPanel();
        foreach (var pad in PadNames.All.Where(p => (step.Buttons & p) != 0))
            held.Children.Add(Ui.Button(PadNames.Name(pad, Kind) + "  ✕", () => { step.Buttons &= ~pad; Save(); }, false, 26));
        foreach (var key in step.Keys.ToList())
            held.Children.Add(Ui.Button(KeyName(key) + "  ✕", () => { step.Keys.Remove(key); Save(); }, false, 26));
        foreach (var mouse in step.Mouse.ToList())
            held.Children.Add(Ui.Button(new[] { "Left click", "Right click", "Middle click" }[mouse] + "  ✕", () => { step.Mouse.Remove(mouse); Save(); }, false, 26));

        var add = PadNames.For(Kind).Select(p => (Name: PadNames.Name(p, Kind), Value: (Action?)(() => step.Buttons |= p)))
            .Concat(new[] { "Left click", "Right click", "Middle click" }.Select((name, b) =>
                (Name: name, Value: (Action?)(() => { if (!step.Mouse.Contains(b)) step.Mouse.Add(b); }))))
            .Prepend(("Add a button or click…", (Action)null!));

        var capture = new TextBox { Text = "Click here, then press a keyboard key", IsReadOnly = true, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 6) };
        capture.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
            if (vk <= 0 || step.Keys.Contains(vk) || step.Keys.Count >= 6) return;
            step.Keys.Add(vk);
            Save();
        };

        UIElement Stick(string title, StickAim? value, Action<StickAim?> set)
        {
            var choices = Aims.ToList();
            // a recorded angle that isn't one of the eight stays selectable
            if (value != null && choices.All(c => c.Aim != value)) choices.Add(("Recorded " + Arrow(value), value));
            return Ui.Stack(Ui.Label(title, 11, Ui.Dim), Ui.Combo(choices.Select(c => (c.Name, c.Aim)), value, v => { set(v); Save(); }));
        }

        void Move(int by)
        {
            var to = at + by;
            if (to < 0 || to >= macro.Steps.Count) return;
            (macro.Steps[at], macro.Steps[to]) = (macro.Steps[to], macro.Steps[at]);
            _step = to;
            Save();
        }

        return new Border
        {
            BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 2, 0, 8),
            Child = Ui.Stack(
                Ui.Label("Held in this step", 11, Ui.Dim), held,
                Ui.Combo(add, null, a => { if (a == null) return; a(); Save(); }),
                capture,
                Stick("Left stick", step.Left, v => step.Left = v),
                Stick("Right stick", step.Right, v => step.Right = v),
                Ui.Slider("Hold for", step.HoldMs, Macro.MinHoldMs, 2000, v => { step.HoldMs = (int)v; Touch(); }, "0' ms'", 10),
                Ui.Slider("Then wait", step.WaitMs, 0, 2000, v => { step.WaitMs = (int)v; Touch(); }, "0' ms'", 10),
                Ui.Row(Ui.Button("Move up", () => Move(-1)), Ui.Button("Move down", () => Move(1)),
                    Ui.Button("Copy step", () =>
                    {
                        if (macro.Steps.Count >= Macro.MaxSteps) return;
                        macro.Steps.Insert(at + 1, ProfileStore.Clone(step));
                        _step = at + 1;
                        Save();
                    }),
                    Ui.Button("Delete step", () => { macro.Steps.RemoveAt(at); _step = -1; Save(); })))
        };
    }
}
