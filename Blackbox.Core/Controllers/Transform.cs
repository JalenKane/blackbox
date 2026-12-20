namespace Blackbox.Core.Controllers;

/// <summary>Everything a profile wants sent out for one input snapshot.</summary>
public sealed class Output
{
    public PadState Pad;
    public readonly HashSet<int> Keys = [];
    public readonly HashSet<int> Mouse = [];
    public double MouseDX, MouseDY;
}

public static class Transform
{
    public static double Exponent(StickSettings s) => s.Curve switch
    {
        CurveType.Aggressive => 0.6,
        CurveType.Relaxed => 1.8,
        CurveType.Custom => s.CustomExponent,
        _ => 1
    };

    /// <summary>Radial response for a stick deflection of 0..1.</summary>
    public static double Magnitude(double m, StickSettings s) => Magnitude(m, s, s.Inner);

    private static double Magnitude(double m, StickSettings s, double inner)
    {
        if (m <= inner) return 0;
        var full = Math.Max(1 - s.Outer, inner + 0.01);
        var t = Math.Clamp((m - inner) / (full - inner), 0, 1);
        t = Math.Min(1, Math.Pow(t, Exponent(s)) * s.Sensitivity);
        return t <= 0 ? 0 : s.AntiDeadzone + (1 - s.AntiDeadzone) * t;
    }

    /// <summary>STX Cancel+ (saved as "Squircle", so existing profiles keep working): how tall the dead box is
    /// compared with its width, and how much of the half width the corner rounding takes.</summary>
    public const double CancelHeight = 1.15, CancelCorner = 0.2;

    /// <summary>Distance from the middle to the edge of the STX Cancel+ box along the unit direction (u, v), both positive.</summary>
    private static double CancelEdge(double u, double v, double width)
    {
        if (width <= 0) return 0;
        var height = width * CancelHeight;
        var corner = width * CancelCorner;
        var (cx, cy) = (width - corner, height - corner);
        if (u > 0 && width / u * v <= cy) return width / u; // the straight left and right sides
        if (v > 0 && height / v * u <= cx) return height / v; // the flat top and bottom
        var along = u * cx + v * cy; // the rounded corner
        return along + Math.Sqrt(Math.Max(0, along * along - cx * cx - cy * cy + corner * corner));
    }
    public static (float X, float Y) Stick(float x, float y, StickSettings s)
    {
        // STX Cancel+: a slightly tall box with small rounded corners is dead. Past it, output is measured by the
        // larger axis exactly as Square does, so up, down and the full-output point behave like Square.
        if (s.Shape == DeadzoneShape.Squircle)
        {
            var length = Math.Sqrt(x * x + y * y);
            if (length < 1e-6) return (0, 0);
            var major = Math.Max(Math.Abs(x), Math.Abs(y));
            var edge = CancelEdge(Math.Abs(x) / length, Math.Abs(y) / length, s.Inner);
            if (length <= edge) return (0, 0);
            var scale = Magnitude(Math.Min(major, 1), s, edge * major / length) / major;
            return ((float)Math.Clamp(x * scale, -1, 1), (float)Math.Clamp(y * scale, -1, 1));
        }
        // Cross: each axis has its own deadzone, so small off-axis drift snaps to straight lines.
        if (s.Shape == DeadzoneShape.Cross)
        {
            float Axis(float v) => (float)(Math.Sign(v) * Magnitude(Math.Min(Math.Abs(v), 1), s));
            return (Axis(x), Axis(y));
        }
        // The "Cross" option: a plus-shaped dead area that snaps an axis to zero, then the true angle is kept.
        if (s.Shape == DeadzoneShape.SnapCross)
        {
            if (Math.Abs(x) <= s.Inner) x = 0;
            if (Math.Abs(y) <= s.Inner) y = 0;
        }
        // Hybrid: a square dead area in the middle, a perfect circle at the edge. The response starts at the
        // square's side in whatever direction the stick points and is full on the same circle all the way round.
        // Hexagon works the same way, with a six-sided dead area that has a flat top and bottom.
        if (s.Shape is DeadzoneShape.Hybrid or DeadzoneShape.Hexagon)
        {
            var side = s.Shape == DeadzoneShape.Hybrid ? Math.Max(Math.Abs(x), Math.Abs(y))
                : Math.Max(Math.Abs(y), Math.Abs(x) * 0.8660254 + Math.Abs(y) * 0.5);
            var length = Math.Sqrt(x * x + y * y);
            if (length < 1e-6 || side <= s.Inner) return (0, 0);
            var scale = Magnitude(Math.Min(length, 1), s, s.Inner * length / side) / length;
            return ((float)Math.Clamp(x * scale, -1, 1), (float)Math.Clamp(y * scale, -1, 1));
        }
        // Square: distance is the larger axis; circle: true distance. Both keep the stick direction.
        var m = s.Shape == DeadzoneShape.Square ? Math.Max(Math.Abs(x), Math.Abs(y)) : Math.Sqrt(x * x + y * y);
        if (m < 1e-6) return (0, 0);
        var k = Magnitude(Math.Min(m, 1), s) / m;
        return ((float)Math.Clamp(x * k, -1, 1), (float)Math.Clamp(y * k, -1, 1));
    }

    public static float Trigger(float v, TriggerSettings t) =>
        v <= t.Deadzone ? 0 : (float)Math.Clamp((v - t.Deadzone) / (1 - t.Deadzone) * t.Sensitivity, 0, 1);

    private const float TriggerPress = 0.25f;

    public static void Apply(in PadState input, Profile p, Output o)
    {
        o.Keys.Clear();
        o.Mouse.Clear();
        o.MouseDX = o.MouseDY = 0;
        var result = new PadState();

        var (lx, ly) = Stick(input.LX, input.LY, p.Tuning.LeftStick);
        var (rx, ry) = Stick(input.RX, input.RY, p.Tuning.RightStick);
        if (p.SwapSticks) (lx, ly, rx, ry) = (rx, ry, lx, ly);
        (result.LX, result.LY, result.RX, result.RY) = (lx, ly, rx, ry);

        var lt = Trigger(input.LT, p.Tuning.LeftTrigger);
        var rt = Trigger(input.RT, p.Tuning.RightTrigger);

        foreach (var button in PadNames.All)
        {
            var isTrigger = button is Controllers.Pad.LT or Controllers.Pad.RT;
            var analog = button == Controllers.Pad.LT ? lt : button == Controllers.Pad.RT ? rt : 0;
            var pressed = isTrigger ? analog >= TriggerPress : (input.Buttons & button) != 0;
            if (!p.Map.TryGetValue(button, out var binds))
            {
                if (isTrigger)
                {
                    if (button == Controllers.Pad.LT) result.LT = Math.Max(result.LT, analog);
                    else result.RT = Math.Max(result.RT, analog);
                }
                else if (pressed) Press(button, 1, ref result);
                continue;
            }
            foreach (var b in binds)
            {
                if (b.Kind == BindKind.Pad)
                {
                    var target = (Pad)b.Code;
                    var toTrigger = target is Controllers.Pad.LT or Controllers.Pad.RT;
                    // trigger to trigger keeps the analog travel
                    if (isTrigger && toTrigger) { if (analog > 0) Press(target, analog, ref result); }
                    else if (pressed) Press(target, 1, ref result);
                }
                else if (pressed) (b.Kind == BindKind.Key ? o.Keys : o.Mouse).Add(b.Code);
            }
        }
        o.Pad = result;
    }

    private static void Press(Pad target, float value, ref PadState state)
    {
        if (target == Controllers.Pad.LT) state.LT = Math.Max(state.LT, value);
        else if (target == Controllers.Pad.RT) state.RT = Math.Max(state.RT, value);
        else state.Buttons |= target;
    }
}

/// <summary>Turns gyro rates into mouse movement. Stateful for toggle mode.</summary>
public sealed class GyroAim
{
    private const double CountsPerDegree = 12;
    private const double NoiseFloor = 1.5; // degrees per second
    private bool _toggled, _wasHeld;

    public (double DX, double DY) Step(in PadState s, GyroSettings g, double seconds)
    {
        var held = g.Activator switch
        {
            Pad.LT => s.LT > 0.25f,
            Pad.RT => s.RT > 0.25f,
            _ => (s.Buttons & g.Activator) != 0
        };
        if (held && !_wasHeld) _toggled = !_toggled;
        _wasHeld = held;
        var on = g.Mode switch { GyroMode.Always => true, GyroMode.WhileHeld => held, GyroMode.Toggle => _toggled, _ => false };
        if (!on || !s.HasGyro) return (0, 0);
        double Clean(float v) => Math.Abs(v) < NoiseFloor ? 0 : v;
        var k = CountsPerDegree * g.Sensitivity * Math.Clamp(seconds, 0, 0.05);
        return (-Clean(s.GyroYaw) * k * (g.InvertX ? -1 : 1), -Clean(s.GyroPitch) * k * (g.InvertY ? -1 : 1));
    }
}

/// <summary>Turns a held button into repeated presses. The first press is immediate.</summary>
public sealed class TurboGate
{
    public const int MinMs = 30, MaxMs = 500, DefaultMs = 80;
    private readonly Dictionary<Controllers.Pad, double> _since = [];

    public PadState Step(in PadState input, Profile profile, double seconds)
    {
        var state = input;
        foreach (var (button, ms) in profile.Turbo)
        {
            var held = button switch
            {
                Controllers.Pad.LT => input.LT > 0.25f,
                Controllers.Pad.RT => input.RT > 0.25f,
                _ => (input.Buttons & button) != 0
            };
            if (!held) { _since.Remove(button); continue; }
            if (!_since.TryGetValue(button, out var start)) _since[button] = start = seconds;
            var period = ms / 1000.0;
            if ((seconds - start) % period < period / 2) continue; // pressed half of each interval
            state.Buttons &= ~button;
            if (button == Controllers.Pad.LT) state.LT = 0;
            if (button == Controllers.Pad.RT) state.RT = 0;
        }
        return state;
    }
}
