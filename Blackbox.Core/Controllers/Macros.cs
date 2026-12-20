namespace Blackbox.Core.Controllers;

/// <summary>Once: plays through after a press. WhileHeld: repeats until let go. Toggle: a press starts it, the next stops it.</summary>
public enum MacroMode { Once, WhileHeld, Toggle }

/// <summary>Where a macro pushes a stick, -1..1 with +Y up.</summary>
public sealed record StickAim(float X, float Y);

/// <summary>Everything in one step is held together for HoldMs, then nothing for WaitMs.</summary>
public sealed class MacroStep
{
    public Pad Buttons { get; set; }
    public List<int> Keys { get; set; } = [];
    public List<int> Mouse { get; set; } = [];
    /// <summary>Null leaves the stick to the player.</summary>
    public StickAim? Left { get; set; }
    public StickAim? Right { get; set; }
    public int HoldMs { get; set; } = 80;
    public int WaitMs { get; set; } = 30;
}

public sealed class Macro
{
    public const int MaxMacros = 30, MaxSteps = 200, MinHoldMs = 10, MaxMs = 10000;

    public string Name { get; set; } = "New macro";
    public bool Enabled { get; set; } = true;
    /// <summary>All of these held together start it. None means it isn't set yet.</summary>
    public Pad Trigger { get; set; }
    /// <summary>A keyboard key or mouse button (virtual key code) starts it instead. 0: the controller does; -1: not chosen yet.</summary>
    public int Key { get; set; }
    public MacroMode Mode { get; set; } = MacroMode.Once;
    /// <summary>Keep the start buttons from the game, so they only run the macro.</summary>
    public bool Block { get; set; } = true;
    public List<MacroStep> Steps { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public bool Ready => Enabled && (Key > 0 || (Key == 0 && Trigger != Pad.None)) && Steps.Count > 0;
    [System.Text.Json.Serialization.JsonIgnore] public bool TypesKeys => Steps.Any(s => s.Keys.Count > 0);

    public static void Sanitize(Profile p)
    {
        var all = PadNames.All.Aggregate(Pad.None, (a, b) => a | b);
        p.Macros = (p.Macros ?? []).Where(m => m != null).Take(MaxMacros).ToList();
        foreach (var m in p.Macros)
        {
            var name = string.IsNullOrWhiteSpace(m.Name) ? "Macro" : m.Name.Trim();
            m.Name = name[..Math.Min(name.Length, 40)];
            m.Trigger &= all;
            m.Key = Math.Clamp(m.Key, -1, 254);
            if (!Enum.IsDefined(m.Mode)) m.Mode = MacroMode.Once;
            m.Steps = (m.Steps ?? []).Where(s => s != null).Take(MaxSteps).ToList();
            foreach (var s in m.Steps)
            {
                s.Buttons &= all;
                s.Keys = (s.Keys ?? []).Where(k => k is > 0 and <= 254).Take(6).ToList();
                s.Mouse = (s.Mouse ?? []).Where(b => b is >= 0 and <= 2).Distinct().ToList();
                s.Left = Clean(s.Left);
                s.Right = Clean(s.Right);
                s.HoldMs = Math.Clamp(s.HoldMs, MinHoldMs, MaxMs);
                s.WaitMs = Math.Clamp(s.WaitMs, 0, MaxMs);
            }
        }
    }

    private static StickAim? Clean(StickAim? a) => a == null ? null
        : new(float.IsFinite(a.X) ? Math.Clamp(a.X, -1, 1) : 0, float.IsFinite(a.Y) ? Math.Clamp(a.Y, -1, 1) : 0);

    /// <summary>The buttons down right now, counting a pulled trigger as one.</summary>
    public static Pad Held(in PadState s) =>
        s.Buttons | (s.LT > 0.25f ? Pad.LT : Pad.None) | (s.RT > 0.25f ? Pad.RT : Pad.None);
}

/// <summary>Plays one controller's macros. <see cref="Begin"/> runs before the profile is applied, <see cref="Finish"/> after,
/// so what a macro presses reaches the game exactly as written, whatever the profile remaps.</summary>
public sealed class MacroRunner
{
    private readonly Dictionary<Macro, double> _running = [];
    private readonly HashSet<Macro> _down = [];
    private readonly List<MacroStep> _now = [];

    /// <summary>Without <paramref name="key"/> this plays the controller's macros; with it, the keyboard and mouse ones.
    /// A key it answers null for keeps whatever it was, so a macro's own presses don't count as yours.</summary>
    public PadState Begin(in PadState input, Profile profile, double seconds, Func<int, bool?>? key = null)
    {
        var held = Macro.Held(input);
        var state = input;
        _now.Clear();
        foreach (var m in profile.Macros)
        {
            if (!m.Ready || (m.Key > 0) != (key != null)) continue;
            var down = key != null ? key(m.Key) ?? _down.Contains(m) : (held & m.Trigger) == m.Trigger;
            var pressed = down && _down.Add(m);
            if (!down) _down.Remove(m);
            if (pressed)
            {
                if (m.Mode == MacroMode.Toggle && _running.Remove(m)) { }
                else _running.TryAdd(m, seconds);
            }
            if (m.Mode == MacroMode.WhileHeld && !down) _running.Remove(m);
            if (down && m.Block && key == null)
            {
                state.Buttons &= ~m.Trigger;
                if ((m.Trigger & Pad.LT) != 0) state.LT = 0;
                if ((m.Trigger & Pad.RT) != 0) state.RT = 0;
            }
            if (!_running.TryGetValue(m, out var start)) continue;
            var total = m.Steps.Sum(s => s.HoldMs + s.WaitMs);
            var at = (seconds - start) * 1000;
            if (m.Mode == MacroMode.Once && at >= total) { _running.Remove(m); continue; }
            at %= total;
            foreach (var step in m.Steps)
            {
                if (at < step.HoldMs) { _now.Add(step); break; }
                at -= step.HoldMs + step.WaitMs;
                if (at < 0) break; // in the pause after this step
            }
        }
        return state;
    }

    public void Finish(Output output)
    {
        foreach (var step in _now)
        {
            output.Pad.Buttons |= step.Buttons & ~(Pad.LT | Pad.RT);
            if ((step.Buttons & Pad.LT) != 0) output.Pad.LT = 1;
            if ((step.Buttons & Pad.RT) != 0) output.Pad.RT = 1;
            if (step.Left is { } l) (output.Pad.LX, output.Pad.LY) = (l.X, l.Y);
            if (step.Right is { } r) (output.Pad.RX, output.Pad.RY) = (r.X, r.Y);
            output.Keys.UnionWith(step.Keys);
            output.Mouse.UnionWith(step.Mouse);
        }
    }
}

/// <summary>Turns what is played on the controller into steps. Starts counting at the first thing touched.</summary>
public sealed class MacroRecorder
{
    private readonly List<MacroStep> _steps = [];
    private (Pad Buttons, StickAim? Left, StickAim? Right, string? Keys, int Mouse) _current;
    private double _since;

    public int Count => _steps.Count + (Empty(_current) ? 0 : 1);

    private static bool Empty((Pad Buttons, StickAim? Left, StickAim? Right, string? Keys, int Mouse) s) => s is (Pad.None, null, null, null, 0);

    /// <summary>Sticks are rounded to sixteen directions and half or full push, so a thumb's wobble isn't a new step.</summary>
    private static StickAim? Aim(float x, float y)
    {
        var length = Math.Sqrt(x * x + y * y);
        if (length < 0.35) return null;
        var angle = Math.Round(Math.Atan2(y, x) / (Math.PI / 8)) * (Math.PI / 8);
        var push = length > 0.75 ? 1 : 0.5;
        return new((float)Math.Round(Math.Cos(angle) * push, 3), (float)Math.Round(Math.Sin(angle) * push, 3));
    }

    public void Add(in PadState s, double seconds, IEnumerable<int>? keys = null, IEnumerable<int>? mouse = null)
    {
        var typed = string.Join(',', (keys ?? []).Order().Take(6));
        var next = (Macro.Held(s), Aim(s.LX, s.LY), Aim(s.RX, s.RY), typed.Length == 0 ? null : typed, (mouse ?? []).Aggregate(0, (mask, b) => mask | 1 << b));
        if (next.Equals(_current)) return;
        Close(seconds);
        _current = next;
        _since = seconds;
    }

    private void Close(double seconds)
    {
        var ms = (int)Math.Round((seconds - _since) * 1000);
        if (Empty(_current))
        {
            if (_steps.Count > 0) _steps[^1].WaitMs = Math.Clamp(ms, 0, Macro.MaxMs);
        }
        else if (_steps.Count < Macro.MaxSteps)
            _steps.Add(new MacroStep
            {
                Buttons = _current.Buttons, Left = _current.Left, Right = _current.Right,
                Keys = _current.Keys?.Split(',').Select(int.Parse).ToList() ?? [],
                Mouse = Enumerable.Range(0, 3).Where(b => (_current.Mouse & 1 << b) != 0).ToList(),
                HoldMs = Math.Clamp(ms, Macro.MinHoldMs, Macro.MaxMs), WaitMs = 0
            });
    }

    /// <param name="clickedStop">Stopped with the mouse: that last click isn't part of the macro.</param>
    public List<MacroStep> Finish(double seconds, bool clickedStop = false)
    {
        Close(seconds);
        _current = default;
        if (clickedStop && _steps.Count > 0 && _steps[^1] is { Buttons: Pad.None, Left: null, Right: null, Keys.Count: 0, Mouse: [0] })
            _steps.RemoveAt(_steps.Count - 1);
        if (_steps.Count > 0 && _steps[^1].WaitMs > 200) _steps[^1].WaitMs = 30; // the reach for Stop isn't part of it
        return _steps;
    }
}
