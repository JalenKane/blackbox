namespace Blackbox.Core;

/// <summary>A way of starting a game that its developer or launcher actually offers.</summary>
public sealed record LaunchOption(string Label, string Description, string Target, string? Argument = null)
{
    public ActionResult Run()
    {
        try
        {
            if (Argument == null) Win.Open(Target);
            else Win.Open(Target, Argument);
            return new(true, $"Started: {Label}.");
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

        // Epic build of Rocket League: its own bootstrapper has a switch that skips Easy Anti-Cheat.
        if (game.Platform == Platform.Epic && game.Id.Equals("Sugar", StringComparison.OrdinalIgnoreCase) && game.InstallDir != null)
        {
            var launcher = Path.Combine(game.InstallDir, "Binaries", "Win64", "Launcher.exe");
            if (Supports(launcher, "-noeac"))
                list.Add(new("Play without Easy Anti-Cheat", "Offline only: training, offline matches and replays. Online play is disabled.", launcher, "-noeac"));
        }
        return list;
    }

    /// <summary>Only offer a switch the installed program actually contains.</summary>
    public static bool Supports(string exe, string argument)
    {
        try
        {
            if (!File.Exists(exe) || new FileInfo(exe).Length > 5_000_000) return false;
            var bytes = File.ReadAllBytes(exe);
            return new[] { System.Text.Encoding.ASCII, System.Text.Encoding.Unicode }
                .Any(enc => bytes.AsSpan().IndexOf(enc.GetBytes(argument)) >= 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
