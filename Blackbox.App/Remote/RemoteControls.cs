using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using Blackbox.Core;
using Blackbox.Core.Controllers;
using Screens = System.Windows.Forms.Screen;

namespace Blackbox.App;

/// <summary>Clipboard, open windows, sound, screens, screenshots, the on-screen keyboard and the phone's gamepad.</summary>
internal sealed partial class RemoteSession
{
    private static int _monitor = -1; // which screen the phone looks at; remembered while the app runs
    private static Screens Shown => _monitor >= 0 && _monitor < Screens.AllScreens.Length ? Screens.AllScreens[_monitor] : Screens.PrimaryScreen!;

    private IVirtualPad? _pad;
    private bool _padTried, _follow;
    private string _copied = "";
    private System.Windows.Threading.DispatcherTimer? _clipboard;

    private delegate bool EachWindow(IntPtr window, IntPtr extra);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EachWindow each, IntPtr extra);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int most);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string name, string? title);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr window, bool altTab);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int what, out int value, int size);

    private async Task More(string kind, JsonElement e)
    {
        switch (kind)
        {
            case "info": SendInfo(); break;
            case "clip-get": SendClipboard(ReadClipboard()); break;
            case "clip-set":
                var text = Text(e, "text");
                if (text.Length is 0 or > 20_000) break;
                _copied = text;
                Clipboard.SetDataObject(text, true);
                Send(new { t = "note", text = "Copied to your PC" });
                break;
            case "clip-follow":
                _follow = e.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True;
                _copied = ReadClipboard();
                if (_clipboard == null)
                {
                    _clipboard = new() { Interval = TimeSpan.FromSeconds(1.5) };
                    _clipboard.Tick += (_, _) =>
                    {
                        var now = ReadClipboard();
                        if (now != _copied && now.Length > 0) { _copied = now; SendClipboard(now); }
                    };
                }
                if (_follow) _clipboard.Start(); else _clipboard.Stop();
                break;
            case "windows": Send(new { t = "windows", items = OpenWindows() }); break;
            case "focus":
                if (long.TryParse(Text(e, "id"), out var id) && OpenWindows().Any(w => w.id == id.ToString()))
                {
                    if (IsIconic((IntPtr)id)) ShowWindow((IntPtr)id, 9);
                    SwitchToThisWindow((IntPtr)id, true);
                }
                break;
            case "volume":
                Volume.SetSystem(e.TryGetProperty("mic", out var mic) && mic.ValueKind == JsonValueKind.True,
                    e.TryGetProperty("level", out var level) && level.ValueKind == JsonValueKind.Number ? (float)level.GetDouble() : null,
                    e.TryGetProperty("mute", out var mute) && mute.ValueKind is JsonValueKind.True or JsonValueKind.False ? mute.GetBoolean() : null);
                SendInfo();
                break;
            case "monitor":
                var wanted = (int)Number(e, "n");
                if (wanted < 0 || wanted >= Screens.AllScreens.Length) break;
                _monitor = wanted;
                // the engine picks its screen when it starts, so the phone connects again
                Send(new { t = "reconnect" });
                break;
            case "resolution":
                var ok = Resolution.Set(Shown.DeviceName, (int)Number(e, "w"), (int)Number(e, "h"));
                Send(new { t = "note", text = ok ? "Resolution changed" : "That screen can't use that resolution." });
                SendInfo();
                break;
            case "shot": await Screenshot(); break;
            case "osk": OnScreenKeyboard(); break;
            case "pad": Gamepad(e); break;
        }
    }

    private void SendInfo()
    {
        var sound = Volume.System(false);
        var voice = Volume.System(true);
        Send(new
        {
            t = "info",
            volume = sound?.Level, muted = sound?.Muted, micVolume = voice?.Level, micMuted = voice?.Muted,
            screens = Screens.AllScreens.Select((s, i) => new { n = i, name = $"Screen {i + 1} ({s.Bounds.Width}x{s.Bounds.Height})", shown = s.DeviceName == Shown.DeviceName }),
            modes = Resolution.List(Shown.DeviceName).Select(m => new { w = m.Width, h = m.Height }),
            width = Shown.Bounds.Width, height = Shown.Bounds.Height,
        });
    }

    private static string ReadClipboard()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() is { Length: <= 20_000 } t ? t : "" : ""; }
        catch (ExternalException) { return ""; } // another program is holding it
    }

    private void SendClipboard(string text) => Send(new { t = "clip", text });

    private sealed record OpenWindow(string id, string title);

    private static List<OpenWindow> OpenWindows()
    {
        var found = new List<OpenWindow>();
        EnumWindows((window, _) =>
        {
            // what Alt+Tab would show: visible, unowned, not a tool window, not hidden by Windows
            if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero || (GetWindowLong(window, -20) & 0x80) != 0) return true;
            if (DwmGetWindowAttribute(window, 14, out var cloaked, 4) == 0 && cloaked != 0) return true;
            var title = new StringBuilder(120);
            if (GetWindowText(window, title, title.Capacity) > 0 && title.ToString() != "Program Manager") found.Add(new(((long)window).ToString(), title.ToString()));
            return true;
        }, IntPtr.Zero);
        return found.Take(40).ToList();
    }

    private async Task Screenshot()
    {
        var bounds = Shown.Bounds;
        using var picture = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
        using (var draw = System.Drawing.Graphics.FromImage(picture)) draw.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
        using var bytes = new MemoryStream();
        picture.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
        bytes.Position = 0;
        await SendStream($"PC screen {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png", bytes);
    }

    private static void OnScreenKeyboard()
    {
        var open = FindWindow("OSKMainClass", null);
        if (open != IntPtr.Zero) PostMessage(open, 0x0112, (IntPtr)0xF060, IntPtr.Zero); // close
        else Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "osk.exe")) { UseShellExecute = true });
    }

    // a gamepad is meant for games, so unlike the mouse and keyboard it stays on while one runs
    private void Gamepad(JsonElement e)
    {
        if (_pad == null)
        {
            if (_padTried) return;
            _padTried = true;
            _pad = _host.Pad();
            if (_pad == null) { Send(new { t = "error", text = "The gamepad needs the ViGEmBus driver. Run Finish setup in STXCORE on your PC." }); return; }
        }
        float Axis(string name) => (float)Math.Clamp(Number(e, name), -1, 1);
        _pad.Send(new PadState
        {
            Buttons = (Pad)((int)Number(e, "b") & 0x7FFFF),
            LX = Axis("lx"), LY = Axis("ly"), RX = Axis("rx"), RY = Axis("ry"),
            LT = Math.Max(0, Axis("lt")), RT = Math.Max(0, Axis("rt")),
        });
    }

    private void EndControls()
    {
        _clipboard?.Stop();
        _pad?.Dispose();
        _pad = null;
    }
}
