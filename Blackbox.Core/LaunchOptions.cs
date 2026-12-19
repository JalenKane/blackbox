namespace Blackbox.Core;

/// <summary>A way of starting a game that its developer or launcher actually offers.</summary>
/// <param name="Steps">What the person still has to click in the launcher, when it cannot be done for them.</param>
public sealed record LaunchOption(string Label, string Description, string Target, string? Steps = null)
{
    public ActionResult Run()
    {
        try
        {
            Win.Open(Target);
            return new(true, Steps == null ? $"Started: {Label}." : Steps);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new(false, "Windows could not start it: " + e.Message);
        }
    }
}

public static class LaunchOptions
{
    public static List<LaunchOption> For(Game game)
    {
        var list = new List<LaunchOption>();
        if (game.Install != InstallState.Installed) return list;

        if (game.Platform == Platform.Steam && game.Id.All(char.IsAsciiDigit))
            list.Add(new("Choose a launch option in Steam", "Steam lists the options this game's developer provides.", $"steam://launch/{game.Id}/dialog"));

        // Epic only honours "without Anti-Cheat" when it is picked in its own launcher: starting the game's
        // program directly hands it back to Epic, which restarts it with anti-cheat on.
        if (game.Platform == Platform.Epic && game.Id.Equals("Sugar", StringComparison.OrdinalIgnoreCase))
            list.Add(new("Play without Easy Anti-Cheat", "Opens your Epic library; you pick it there. Offline only, and just for that launch.",
                "com.epicgames.launcher://library",
                "In Epic, click the arrow next to Rocket League's play button and choose “Launch without Anti-Cheat”."));
        return list;
    }
}
