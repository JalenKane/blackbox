namespace Blackbox.Core.Controllers;

public enum ControllerKind { DualShock4, DualSense, Xbox, Generic }

[Flags]
public enum Pad
{
    None = 0,
    South = 1 << 0, East = 1 << 1, West = 1 << 2, North = 1 << 3,
    LB = 1 << 4, RB = 1 << 5, LT = 1 << 6, RT = 1 << 7,
    L3 = 1 << 8, R3 = 1 << 9,
    Up = 1 << 10, Down = 1 << 11, Left = 1 << 12, Right = 1 << 13,
    Back = 1 << 14, Start = 1 << 15, Guide = 1 << 16, Touchpad = 1 << 17, Mute = 1 << 18
}

/// <summary>One snapshot. Sticks are -1..1 with +Y up, triggers 0..1, gyro in degrees/second.</summary>
public struct PadState
{
    public Pad Buttons;
    public float LX, LY, RX, RY, LT, RT;
    public float GyroPitch, GyroYaw, GyroRoll;
    public bool HasGyro, TouchActive;
}

public static class PadNames
{
    public static readonly Pad[] All = Enum.GetValues<Pad>().Where(p => p != Pad.None).ToArray();

    public static IEnumerable<Pad> For(ControllerKind kind) => All.Where(p => p switch
    {
        Pad.Touchpad => kind is ControllerKind.DualSense or ControllerKind.DualShock4,
        Pad.Mute => kind == ControllerKind.DualSense,
        Pad.Guide => kind != ControllerKind.Generic,
        _ => true
    });

    public static string Name(Pad p, ControllerKind kind)
    {
        var ps = kind is ControllerKind.DualSense or ControllerKind.DualShock4;
        return p switch
        {
            Pad.South => ps ? "Cross ✕" : "A",
            Pad.East => ps ? "Circle ○" : "B",
            Pad.West => ps ? "Square □" : "X",
            Pad.North => ps ? "Triangle △" : "Y",
            Pad.LB => ps ? "L1" : "LB",
            Pad.RB => ps ? "R1" : "RB",
            Pad.LT => ps ? "L2" : "LT",
            Pad.RT => ps ? "R2" : "RT",
            Pad.L3 => ps ? "L3" : "Left stick click",
            Pad.R3 => ps ? "R3" : "Right stick click",
            Pad.Up => "D-pad up",
            Pad.Down => "D-pad down",
            Pad.Left => "D-pad left",
            Pad.Right => "D-pad right",
            Pad.Back => kind == ControllerKind.DualSense ? "Create" : ps ? "Share" : "View",
            Pad.Start => ps ? "Options" : "Menu",
            Pad.Guide => ps ? "PS" : "Xbox",
            _ => p.ToString()
        };
    }
}
