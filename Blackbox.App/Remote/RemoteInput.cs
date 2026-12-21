using System.Runtime.InteropServices;

namespace Blackbox.App;

/// <summary>Mouse and keyboard for the linked phone. Windows ignores all of it on the lock screen and admin prompts.</summary>
internal static class RemoteInput
{
    [StructLayout(LayoutKind.Sequential)] private struct Mouse { public int X, Y; public int Data; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct Either { [FieldOffset(0)] public Mouse Mouse; [FieldOffset(0)] public Keyboard Keyboard; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public Either Data; }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);

    private static void Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    private static Input Button(uint flags, int data = 0) => new() { Type = 0, Data = new() { Mouse = new() { Flags = flags, Data = data } } };
    private static Input Key(ushort key, ushort scan, uint flags) => new() { Type = 1, Data = new() { Keyboard = new() { Key = key, Scan = scan, Flags = flags } } };

    /// <summary>x and y run from 0 to 1 across the main screen, which is the one the phone sees.</summary>
    public static void Move(double x, double y)
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        SetCursorPos(screen.X + (int)(Math.Clamp(x, 0, 1) * (screen.Width - 1)), screen.Y + (int)(Math.Clamp(y, 0, 1) * (screen.Height - 1)));
    }

    public static void Click(bool right) => Send(Button(right ? 0x0008u : 0x0002u), Button(right ? 0x0010u : 0x0004u));
    public static void Hold(bool down) => Send(Button(down ? 0x0002u : 0x0004u));
    public static void Scroll(bool up) => Send(Button(0x0800, up ? 240 : -240));

    public static void Type(string text)
    {
        foreach (var c in text.Take(500))
            if (c is '\n') Press("enter");
            else if (!char.IsControl(c)) Send(Key(0, c, 0x0004), Key(0, c, 0x0004 | 0x0002));
    }

    public static void Press(string name)
    {
        ushort key = name switch
        {
            "enter" => 0x0D, "back" => 0x08, "esc" => 0x1B, "tab" => 0x09, "win" => 0x5B,
            "left" => 0x25, "up" => 0x26, "right" => 0x27, "down" => 0x28, _ => 0,
        };
        if (key != 0) Send(Key(key, 0, 0), Key(key, 0, 0x0002));
    }
}
