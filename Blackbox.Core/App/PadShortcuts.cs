using Blackbox.Core.Controllers;

namespace Blackbox.Core;

/// <summary>Button combinations on the controller: hold one button, press another.</summary>
public static class PadShortcuts
{
    public static readonly (string Id, string Name, Pad Standard)[] Actions =
    [
        ("clip", "Save a clip", Pad.North),
        ("shot", "Take a screenshot", Pad.West),
        ("profile", "Switch controller profile", Pad.East),
        ("deadzone", "Show or hide the deadzone overlay", Pad.Up),
        ("overlays", "Show or hide all overlays", Pad.Down),
        ("record", "Start or stop recording", Pad.None),
    ];

    public static Pad Button(IReadOnlyDictionary<string, Pad> chosen, string id) =>
        chosen.TryGetValue(id, out var pad) ? pad : Actions.First(a => a.Id == id).Standard;

    /// <summary>Every button that has a shortcut; the game doesn't get these while the hold button is down.</summary>
    public static Pad Used(IReadOnlyDictionary<string, Pad> chosen) => Actions.Aggregate(Pad.None, (all, a) => all | Button(chosen, a.Id));
}

/// <summary>Says which shortcuts were just pressed: once for each press, only while the hold button is down.</summary>
public sealed class ShortcutWatcher
{
    private Pad _before;

    public List<string> Update(Pad down, Pad hold, IReadOnlyDictionary<string, Pad> chosen)
    {
        var fresh = down & ~_before;
        _before = down;
        if (hold == Pad.None || (down & hold) == 0) return [];
        return PadShortcuts.Actions.Where(a => PadShortcuts.Button(chosen, a.Id) is var b && b != Pad.None && b != hold && (fresh & b) != 0)
            .Select(a => a.Id).ToList();
    }
}

public static class DiskSpace
{
    public const long Low = 10L * 1024 * 1024 * 1024;

    /// <returns>Free bytes on the drive holding this folder, or null when it can't be told.</returns>
    public static long? Free(string folder)
    {
        try { return Path.GetPathRoot(Path.GetFullPath(folder)) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    public static string Describe(long used, long? free) =>
        $"Your clips and screenshots use {used / 1073741824.0:0.0} GB."
        + (free is not { } f ? "" : f < Low ? $" Only {f / 1073741824.0:0.0} GB is left on this drive. Delete some clips or choose another folder." : $" {f / 1073741824.0:0} GB is free.");
}
