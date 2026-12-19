namespace Blackbox.Core;

public abstract class Provider
{
    public abstract Platform Platform { get; }
    public abstract Launcher Find();
    public abstract IEnumerable<Game> Scan(List<UninstallEntry> uninstall);
    /// <summary>Folders whose changes mean a rescan is worthwhile.</summary>
    public virtual IEnumerable<(string Dir, string Filter, bool Recursive)> Watch() => [];

    /// <summary>Opens the official launcher. Never downloads anything itself.</summary>
    public ActionResult Run(Game game, GameAction action)
    {
        var name = Game.PlatformName(Platform);
        var launcher = Find();
        if (!launcher.Installed)
            return new(false, $"{name} was not found on this PC. Install the official launcher first, then try again.");
        try { return Open(game, action, launcher); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new(false, $"Windows could not open {name}: {e.Message}");
        }
    }

    protected abstract ActionResult Open(Game game, GameAction action, Launcher launcher);

    protected static ActionResult Opened(string message) => new(true, message);

    protected static ActionResult OpenLauncher(Launcher l, string message)
    {
        if (l.ExePath == null) return new(false, "The launcher's program file could not be located.");
        Win.Open(l.ExePath);
        return Opened(message);
    }
}
