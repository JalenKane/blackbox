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

/// <summary>Builds rumble reports. Bluetooth ones must end in a checksum or the pad ignores them.</summary>
public static class SonyOutput
{
    public static byte[] Rumble(ControllerKind kind, bool bluetooth, byte large, byte small, int reportLength)
    {
        var sense = kind == ControllerKind.DualSense;
        var r = new byte[Math.Max(reportLength, bluetooth ? 78 : sense ? 48 : 32)];
        if (!bluetooth)
        {
            if (sense) { r[0] = 0x02; r[1] = 0x03; r[3] = small; r[4] = large; }
            else { r[0] = 0x05; r[1] = 0x01; r[4] = small; r[5] = large; }
            return r;
        }
        if (sense) { r[0] = 0x31; r[2] = 0x10; r[3] = 0x03; r[5] = small; r[6] = large; }
        else { r[0] = 0x11; r[1] = 0xC0; r[3] = 0x01; r[6] = small; r[7] = large; }
        return Signed(r);
    }

    /// <summary>A report that changes only the light bar.</summary>
    public static byte[] Light(ControllerKind kind, bool bluetooth, byte red, byte green, byte blue, int reportLength)
    {
        var sense = kind == ControllerKind.DualSense;
        var r = new byte[Math.Max(reportLength, bluetooth ? 78 : sense ? 48 : 32)];
        int at;
        if (sense)
        {
            // after the header both kinds of connection share one layout: the light flag, then the colour
            var start = bluetooth ? 3 : 1;
            (r[0], r[start + 1], at) = (bluetooth ? (byte)0x31 : (byte)0x02, 0x04, start + 44);
            if (bluetooth) r[2] = 0x10;
        }
        else if (bluetooth) (r[0], r[1], r[3], at) = (0x11, 0xC0, 0x02, 8);
        else (r[0], r[1], at) = (0x05, 0x02, 6);
        (r[at], r[at + 1], r[at + 2]) = (red, green, blue);
        return bluetooth ? Signed(r) : r;
    }

    /// <summary>DualSense over Bluetooth: ends the pad's own light animation so a colour can be set.</summary>
    public static byte[] ReleaseLight(int reportLength)
    {
        var r = new byte[Math.Max(reportLength, 78)];
        (r[0], r[2], r[3 + 38], r[3 + 41]) = (0x31, 0x10, 0x02, 0x02);
        return Signed(r);
    }

    // The checksum covers a 0xA2 header byte plus the first 74 bytes.
    private static byte[] Signed(byte[] r)
    {
        var crc = Crc32(Crc32(0xFFFFFFFF, [0xA2]), r.AsSpan(0, 74)) ^ 0xFFFFFFFF;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(74), crc);
        return r;
    }

    /// <summary>Running CRC-32 (reflected, polynomial 0xEDB88320); start with all ones and invert at the end.</summary>
    public static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320 & (0 - (crc & 1)));
        }
        return crc;
    }
}
