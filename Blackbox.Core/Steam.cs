using Microsoft.Win32;

namespace Blackbox.Core;

public sealed class SteamProvider : Provider
{
    public override Platform Platform => Platform.Steam;

    private static string? Root()
    {
        var path = Win.Reg(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                   ?? Win.Reg(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        return path != null && Directory.Exists(path) ? Path.GetFullPath(path) : null;
    }

    public override Launcher Find()
    {
        var root = Root();
        var exe = root == null ? null : Path.Combine(root, "steam.exe");
        return new(Platform, exe, exe != null && File.Exists(exe), ["steam"]);
    }

    private static IEnumerable<string> Libraries()
    {
        var root = Root();
        if (root == null) return [];
        var dirs = new List<string> { Path.Combine(root, "steamapps") };
        var text = Win.ReadShared(Path.Combine(root, "steamapps", "libraryfolders.vdf"));
        var folders = text == null ? null : Vdf.Parse(text).Child("libraryfolders");
        foreach (var entry in folders?.Values.Values.OfType<Vdf>() ?? [])
            if (entry.Str("path") is { } p) dirs.Add(Path.Combine(p, "steamapps"));
        return dirs.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists);
    }

    public override IEnumerable<(string, string, bool)> Watch() => Libraries().Select(l => (l, "*.*f", false));

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        var running = Win.IsRunning("steam");
        var root = Root();
        foreach (var lib in Libraries())
            foreach (var file in Directory.EnumerateFiles(lib, "appmanifest_*.acf"))
            {
                var text = Win.ReadShared(file);
                var state = text == null ? null : Vdf.Parse(text).Child("AppState");
                var id = state?.Str("appid");
                if (state == null || id == null || id == "228980" || !id.All(char.IsAsciiDigit)) continue;
                var game = FromManifest(state, Path.Combine(lib, "common", state.Str("installdir") ?? ""), running);
                game.Artwork = Art(root!, id);
                yield return game;
            }
    }

    // StateFlags bits written by the Steam client.
    private const long UpdateRequired = 2, FullyInstalled = 4, FilesMissing = 32, FilesCorrupt = 128, Paused = 512;
    private const long Busy = 256 | 1024 | 65536 | 131072 | 262144 | 524288 | 1048576 | 2097152 | 4194304;

    public static Game FromManifest(Vdf state, string dir, bool steamRunning)
    {
        var flags = state.Long("StateFlags");
        var build = state.Str("buildid");
        var target = state.Str("TargetBuildID");
        var installed = (flags & FullyInstalled) != 0;
        var active = steamRunning && (flags & Busy) != 0 && (flags & Paused) == 0;
        var pending = (flags & (UpdateRequired | FilesMissing | FilesCorrupt)) != 0
                      || (!string.IsNullOrEmpty(target) && target != "0" && target != build);

        var game = new Game
        {
            Platform = Platform.Steam,
            Id = state.Str("appid")!,
            Title = state.Str("name") ?? $"Steam app {state.Str("appid")}",
            InstallDir = dir,
            Version = build is null or "0" ? null : $"Build {build}"
        };

        var total = state.Long("BytesToDownload");
        if (total > 0 && (active || !installed || pending))
            game.Progress = Math.Clamp(state.Long("BytesDownloaded") / (double)total, 0, 1);

        if (!installed)
        {
            game.Install = InstallState.Installing;
            game.Note = active ? "Steam is downloading this game."
                : "Steam has an unfinished installation. Open Steam's Downloads page to resume it.";
            return game;
        }

        game.Install = InstallState.Installed;
        if (active) { game.Update = UpdateState.Updating; game.Note = "Steam reports an update in progress."; }
        else if (pending) { game.Update = UpdateState.UpdateAvailable; game.Note = "Steam has flagged this game as needing an update."; }
        else if (steamRunning) { game.Update = UpdateState.UpToDate; game.Note = "No update pending according to the running Steam client."; }
        else { game.Update = UpdateState.CheckRequired; game.Note = "Steam is closed, so its local records may be out of date."; }
        if (!game.Progress.HasValue || game.Update == UpdateState.UpToDate) game.Progress = null;
        return game;
    }

    private static string Art(string root, string id)
    {
        var cache = Path.Combine(root, "appcache", "librarycache");
        var folder = Path.Combine(cache, id);
        if (Directory.Exists(folder))
            foreach (var name in new[] { "library_600x900.jpg", "library_capsule.jpg" })
                if (Directory.EnumerateFiles(folder, name, SearchOption.AllDirectories).FirstOrDefault() is { } local)
                    return local; // newer games keep art in hashed subfolders
        var flat = Path.Combine(cache, $"{id}_library_600x900.jpg");
        if (File.Exists(flat)) return flat;
        var header = Path.Combine(cache, id, "header.jpg");
        return File.Exists(header) ? header : RemoteArt(id);
    }

    public static string RemoteArt(string id) => $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900.jpg";

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        if (!game.Id.All(char.IsAsciiDigit)) return new(false, "Invalid Steam app id.");
        switch (action)
        {
            case GameAction.Play:
                Win.Open($"steam://rungameid/{game.Id}");
                return Opened($"Asked Steam to start {game.Title}.");
            case GameAction.Install when game.Install == InstallState.Installing:
                Win.Open("steam://open/downloads");
                return Opened("Opened Steam's Downloads page.");
            case GameAction.Install:
                Win.Open($"steam://install/{game.Id}");
                return Opened($"Opened Steam's install dialog for {game.Title}. Confirm it there. Games you don't own must be bought in the Steam store first.");
            default:
                Win.Open($"steam://nav/games/details/{game.Id}");
                return Opened($"Opened {game.Title} in your Steam library. The update starts only when Steam starts it.");
        }
    }

    public static ActionResult OpenStorePage(string id)
    {
        if (!id.All(char.IsAsciiDigit)) return new(false, "Invalid Steam app id.");
        Win.Open($"steam://store/{id}");
        return new(true, "Opened the Steam store page.");
    }
}
