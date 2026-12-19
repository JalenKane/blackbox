using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>
/// Presses two buttons in the Epic Games Launcher on the person's behalf: a game's options button and
/// then one entry in its menu. Controls are found by their names through Windows accessibility; nothing
/// is typed, and the one click is checked to be on that entry first. Epic stays in charge of sign-in and launch.
/// </summary>
public static class EpicLibrary
{
    public const string NoAntiCheat = "Launch without Anti-Cheat";

    /// <returns>Whether the menu entry was pressed, and what to tell the person.</returns>
    public static Task<ActionResult> Launch(string gameName, string menuEntry) => Task.Run(() =>
    {
        GetCursorPos(out var pointer);
        try
        {
            if (Process.GetProcessesByName("RocketLeague").Length > 0)
                return new ActionResult(false, $"{gameName} is already running. Close it first.");
            Win.Open("com.epicgames.launcher://library");

            var window = Wait(45, () => AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ClassNameProperty, "Tauri Window"),
                new PropertyCondition(AutomationElement.NameProperty, "Epic Games Launcher"))));
            if (window == null) return Failed("Epic's window did not open.", menuEntry);
            var handle = (IntPtr)window.Current.NativeWindowHandle;
            Log.Info("Epic automation: window found");
            // A hidden page exposes no buttons, and a window hanging off the screen leaves the menu unclickable,
            // so restore it and move it to the top-left of the main screen (its size is kept).
            ShowWindow(handle, 9);
            SetWindowPos(handle, IntPtr.Zero, 40, 20, 0, 0, 0x0001 | 0x0004);
            SetForegroundWindow(handle);
            Thread.Sleep(1500);

            // The menu is redrawn as it animates open, so a found entry can go stale. Re-read it each try.
            for (var attempt = 1; attempt <= 5; attempt++)
            {
                var entry = Wait(2, () => Find(window, ControlType.MenuItem, n => n == menuEntry));
                if (entry == null)
                {
                    // Epic only creates a game's options button while the pointer is over its tile.
                    var tile = Wait(attempt == 1 ? 30 : 8, () => Find(window, ControlType.Button,
                        n => n.IndexOf(" - ", StringComparison.Ordinal) is var dash && dash > 0 && Game.Normalize(n[..dash]) == Game.Normalize(gameName)));
                    if (tile != null) Hover(handle, tile);
                    // The button is named "<title> options", with marks such as ® that we do not rely on.
                    var options = Wait(attempt == 1 ? 30 : 8, () => Find(window, ControlType.Button,
                        n => n.EndsWith(" options", StringComparison.Ordinal) && Game.Normalize(n[..^8]) == Game.Normalize(gameName)));
                    if (options == null)
                    {
                        var seen = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Count;
                        Log.Info($"Epic automation: no options button for {gameName} among {seen} buttons");
                        return Failed($"{gameName} was not found in Epic's library view.", menuEntry);
                    }
                    Log.Info($"Epic automation: opening the options menu (try {attempt})");
                    try { Press(options); }
                    catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException) { continue; }
                    if (Wait(8, () => Find(window, ControlType.MenuItem, n => n == menuEntry)) == null) continue;
                }
                Thread.Sleep(1200); // let the menu finish opening
                // Epic rejects the accessibility "invoke" on this entry, so it is clicked instead.
                if (!Click(window, handle, menuEntry)) continue;
                Log.Info($"Epic automation: menu entry clicked (try {attempt})");
                if (Wait(25, () => Started() ? "yes" : null) != null)
                    return new ActionResult(true, $"Epic is starting {gameName} without anti-cheat.");
                // Only try again if the menu is still sitting there, so the game is never started twice.
                if (Find(window, ControlType.MenuItem, n => n == menuEntry) == null)
                    return new ActionResult(true, $"Asked Epic to start {gameName} without anti-cheat.");
            }
            return Failed($"Epic's “{menuEntry}” entry could not be pressed.", menuEntry);
        }
        catch (Exception e)
        {
            Log.Warn("Epic automation: " + e);
            return Failed("Epic did not respond as expected.", menuEntry);
        }
        finally { SetCursorPos(pointer.X, pointer.Y); }
    });

    private static void Hover(IntPtr handle, AutomationElement tile)
    {
        var box = tile.Current.BoundingRectangle;
        if (box.IsEmpty) return;
        SetForegroundWindow(handle);
        // Two moves, so the page sees the pointer arrive rather than already being there.
        SetCursorPos((int)(box.X + box.Width / 2) - 6, (int)(box.Y + box.Height / 3) - 6);
        Thread.Sleep(100);
        SetCursorPos((int)(box.X + box.Width / 2), (int)(box.Y + box.Height / 3));
        Thread.Sleep(700);
    }

    /// <summary>
    /// Clicks a menu entry, but only when Epic is in front and the thing under that point is that entry.
    /// The pointer is put back afterwards.
    /// </summary>
    private static bool Click(AutomationElement window, IntPtr handle, string name)
    {
        try
        {
            if (Find(window, ControlType.MenuItem, n => n == name) is not { } item) return false;
            var box = item.Current.BoundingRectangle;
            if (box.IsEmpty || box.Width < 4) return false;
            var at = new System.Windows.Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            // Windows only lets the active program hand over the front; a tap of Alt lifts that restriction.
            keybd_event(0x12, 0, 0, IntPtr.Zero);
            keybd_event(0x12, 0, 2, IntPtr.Zero);
            SetForegroundWindow(handle);
            Thread.Sleep(300);
            if (GetForegroundWindow() != handle)
            {
                Log.Info("Epic automation: Epic is not in front, not clicking");
                return false;
            }
            // The spot must be part of Epic's own window, so nothing lying on top of it gets the click.
            var under = WindowFromPoint(new CursorPoint { X = (int)at.X, Y = (int)at.Y });
            if (GetAncestor(under, 2) != handle)
            {
                Log.Info($"Epic automation: another window covers {at.X:0},{at.Y:0}, not clicking");
                return false;
            }
            GetCursorPos(out var before);
            SetCursorPos((int)at.X, (int)at.Y);
            Thread.Sleep(120);
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero); // left button down, then up
            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
            Thread.Sleep(120);
            SetCursorPos(before.X, before.Y);
            return true;
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            Log.Info("Epic automation: could not click yet: " + e.GetType().Name);
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, IntPtr extra);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(CursorPoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);

    private static bool Started() => Process.GetProcessesByName("RocketLeague").Length > 0 || Process.GetProcessesByName("Launcher").Length > 0;

    private static ActionResult Failed(string why, string menuEntry) =>
        new(false, $"{why} In Epic, open the game's options (⋯) and choose “{menuEntry}”.");

    private static T? Wait<T>(int seconds, Func<T?> find) where T : class
    {
        var clock = Stopwatch.StartNew();
        do
        {
            // While Epic is still drawing its page, looking can throw; that only means "not yet".
            try { if (find() is { } found) return found; }
            catch (Exception e) { Log.Info("Epic not ready: " + e.GetType().Name); }
            Thread.Sleep(700);
        } while (clock.Elapsed.TotalSeconds < seconds);
        return null;
    }

    private static AutomationElement? Find(AutomationElement window, ControlType type, Func<string, bool> name) =>
        window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type))
            .Cast<AutomationElement>().FirstOrDefault(e => name(e.Current.Name));

    private static void Press(AutomationElement element) => ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}
