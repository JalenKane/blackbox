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
    public static void Move(double x, double y, System.Drawing.Rectangle screen)
    {
        SetCursorPos(screen.X + (int)(Math.Clamp(x, 0, 1) * (screen.Width - 1)), screen.Y + (int)(Math.Clamp(y, 0, 1) * (screen.Height - 1)));
    }

    public static void Click(bool right) => Send(Button(right ? 0x0008u : 0x0002u), Button(right ? 0x0010u : 0x0004u));
    public static void Hold(bool down) => Send(Button(down ? 0x0002u : 0x0004u));
    public static void Middle() => Send(Button(0x0020), Button(0x0040));
    public static void ScrollBy(int amount) => Send(Button(0x0800, amount));
    public static void MoveBy(double x, double y) =>
        Send(new Input { Type = 0, Data = new() { Mouse = new() { X = (int)Math.Clamp(x, -400, 400), Y = (int)Math.Clamp(y, -400, 400), Flags = 0x0001 } } });

    private static ushort Code(string name) => name switch
    {
        "ctrl" => 0x11, "alt" => 0x12, "shift" => 0x10, "win" => 0x5B, "space" => 0x20, "enter" => 0x0D, "back" => 0x08, "esc" => 0x1B,
        "tab" => 0x09, "del" => 0x2E, "ins" => 0x2D, "home" => 0x24, "end" => 0x23, "pgup" => 0x21, "pgdn" => 0x22, "caps" => 0x14,
        "prtsc" => 0x2C, "left" => 0x25, "up" => 0x26, "right" => 0x27, "down" => 0x28, "playpause" => 0xB3, "next" => 0xB0, "prev" => 0xB1,
        _ when name.Length is 2 or 3 && name[0] == 'f' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12 => (ushort)(0x6F + f),
        _ when name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]) => char.ToUpperInvariant(name[0]),
        _ => 0,
    };

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScan(char c);

    /// <summary>Holds the modifiers, taps the key, lets go in reverse. An empty key taps the modifiers alone (the Windows key).</summary>
    public static void Combo(IReadOnlyList<string> modifiers, string name)
    {
        var key = Code(name);
        if (key == 0 && name.Length == 1) key = (ushort)(VkKeyScan(name[0]) & 0xFF);
        var held = modifiers.Where(m => m is "ctrl" or "alt" or "shift" or "win").Distinct().Select(Code).ToList();
        uint Extended(ushort k) => k is >= 0x21 and <= 0x2E or 0x5B ? 1u : 0u;
        var all = key == 0 || key == 0xFF ? held : [.. held, key];
        foreach (var k in all) Send(Key(k, 0, Extended(k)));
        foreach (var k in Enumerable.Reverse(all)) Send(Key(k, 0, Extended(k) | 0x0002));
    }

    public static void Type(string text)
    {
        foreach (var c in text.Take(500))
            if (c is '\n') Combo([], "enter");
            else if (!char.IsControl(c)) Send(Key(0, c, 0x0004), Key(0, c, 0x0004 | 0x0002));
    }
}
