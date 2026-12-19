namespace Blackbox.Core.Controllers;

/// <summary>Decodes DualShock 4 and DualSense HID input reports.</summary>
public static class SonyReport
{
    public static bool Parse(ReadOnlySpan<byte> r, ControllerKind kind, bool bluetooth, out PadState s, out int? battery, out bool charging)
    {
        s = default;
        battery = null;
        charging = false;
        if (r.Length < 10) return false;

        var sense = kind == ControllerKind.DualSense;
        int b;            // offset of left stick X
        bool full = true; // full reports carry gyro and battery
        if (!bluetooth && r[0] == 0x01 && r.Length >= 64) b = 1;
        else if (bluetooth && sense && r[0] == 0x31 && r.Length >= 60) b = 2;
        else if (bluetooth && !sense && r[0] == 0x11 && r.Length >= 45) b = 3;
        else if (bluetooth && r[0] == 0x01) { b = 1; full = false; } // basic mode, same layout on both
        else return false;

        // DualSense full reports put triggers before the buttons; DualShock 4 (and basic mode) after.
        var senseLayout = sense && full;
        var buttons = senseLayout ? b + 7 : b + 4;
        var triggers = senseLayout ? b + 4 : b + 7;

        static float Axis(byte v) => Math.Clamp((v - 127.5f) / 127.5f, -1, 1);
        s.LX = Axis(r[b]); s.LY = -Axis(r[b + 1]);
        s.RX = Axis(r[b + 2]); s.RY = -Axis(r[b + 3]);
        s.LT = r[triggers] / 255f; s.RT = r[triggers + 1] / 255f;

        var p = Pad.None;
        p |= (r[buttons] & 0x0F) switch
        {
            0 => Pad.Up, 1 => Pad.Up | Pad.Right, 2 => Pad.Right, 3 => Pad.Right | Pad.Down,
            4 => Pad.Down, 5 => Pad.Down | Pad.Left, 6 => Pad.Left, 7 => Pad.Left | Pad.Up, _ => Pad.None
        };
        static void Set(ReadOnlySpan<byte> d, ref Pad p, int offset, int mask, Pad pad) { if ((d[offset] & mask) != 0) p |= pad; }
        Set(r, ref p, buttons, 0x10, Pad.West); Set(r, ref p, buttons, 0x20, Pad.South); Set(r, ref p, buttons, 0x40, Pad.East); Set(r, ref p, buttons, 0x80, Pad.North);
        Set(r, ref p, buttons + 1, 0x01, Pad.LB); Set(r, ref p, buttons + 1, 0x02, Pad.RB); Set(r, ref p, buttons + 1, 0x04, Pad.LT); Set(r, ref p, buttons + 1, 0x08, Pad.RT);
        Set(r, ref p, buttons + 1, 0x10, Pad.Back); Set(r, ref p, buttons + 1, 0x20, Pad.Start); Set(r, ref p, buttons + 1, 0x40, Pad.L3); Set(r, ref p, buttons + 1, 0x80, Pad.R3);
        Set(r, ref p, buttons + 2, 0x01, Pad.Guide); Set(r, ref p, buttons + 2, 0x02, Pad.Touchpad);
        if (senseLayout) Set(r, ref p, buttons + 2, 0x04, Pad.Mute);
        s.Buttons = p;

        if (!full) return true;

        var gyro = sense ? b + 15 : b + 12;
        static float Rate(ReadOnlySpan<byte> d, int i) => (short)(d[i] | d[i + 1] << 8) / 16.4f;
        s.GyroPitch = Rate(r, gyro); s.GyroYaw = Rate(r, gyro + 2); s.GyroRoll = Rate(r, gyro + 4);
        s.HasGyro = true;

        var touch = sense ? b + 32 : b + 34;
        s.TouchActive = (r[touch] & 0x80) == 0;

        if (sense)
        {
            var v = r[b + 52];
            var status = v >> 4;
            if (status <= 2) battery = status == 2 ? 100 : Math.Min((v & 0x0F) * 10 + 5, 100);
            charging = status == 1;
        }
        else
        {
            var v = r[b + 29];
            var cable = (v & 0x10) != 0;
            battery = Math.Min((v & 0x0F) * 10 + (cable ? 0 : 5), 100);
            charging = cable && (v & 0x0F) < 11;
        }
        return true;
    }
}
