using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace Blackbox.Core;

public sealed class RiotProvider : Provider
{
    public override Platform Platform => Platform.Riot;

    private static string Data => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games");

    private static readonly Dictionary<string, string> Titles = new()
    {
        ["valorant"] = "VALORANT", ["league_of_legends"] = "League of Legends",
        ["bacon"] = "Legends of Runeterra", ["lion"] = "2XKO"
    };

    public override Launcher Find()
    {
        string? exe = null;
        var json = Win.ReadShared(Path.Combine(Data, "RiotClientInstalls.json"));
        if (json != null && Regex.Match(json, "\"rc_default\"\\s*:\\s*\"([^\"]+)\"") is { Success: true } m)
            exe = Path.GetFullPath(m.Groups[1].Value);
        if (exe == null || !File.Exists(exe)) exe = Win.ProtocolExe("riotclient");
        return new(Platform, exe, exe != null, ["RiotClientServices", "Riot Client"]);
    }

    public override IEnumerable<(string, string, bool)> Watch() => [(Path.Combine(Data, "Metadata"), "*.yaml", true)];

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        foreach (var (id, title) in Titles)
        {
            var yaml = Win.ReadShared(Path.Combine(Data, "Metadata", $"{id}.live", $"{id}.live.product_settings.yaml"));
            if (yaml == null) continue;
            var dir = Regex.Match(yaml, "product_install_full_path:\\s*\"?([^\"\\r\\n]+)").Groups[1].Value.Trim();
            if (!Win.HasContent(dir)) continue;
            yield return new Game
            {
                Platform = Platform.Riot, Id = id, Title = title, InstallDir = Path.GetFullPath(dir),
                Install = InstallState.Installed, Update = UpdateState.CheckRequired,
                Note = "Riot does not publish update status locally. The Riot Client checks when opened."
            };
        }
    }

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        if (launcher.ExePath == null || !Titles.ContainsKey(game.Id)) return OpenLauncher(launcher, "Opened the Riot Client.");
        Win.Open(launcher.ExePath, $"--launch-product={game.Id}", "--launch-patchline=live");
        return Opened(action switch
        {
            GameAction.Play => $"Asked the Riot Client to start {game.Title}.",
            GameAction.Install => $"Opened the Riot Client for {game.Title}. Press Install there.",
            _ => $"Opened {game.Title} in the Riot Client. It will offer any update."
        });
    }
}

public sealed class UbisoftProvider : Provider
{
    public override Platform Platform => Platform.Ubisoft;
    private const string Installs = @"SOFTWARE\Ubisoft\Launcher\Installs";

    public override Launcher Find()
    {
        var exe = Win.ProtocolExe("uplay");
        var dir = Win.Reg(RegistryHive.LocalMachine, @"SOFTWARE\Ubisoft\Launcher", "InstallDir");
        if (exe == null && dir != null)
            exe = new[] { "UbisoftConnect.exe", "upc.exe" }.Select(f => Path.Combine(dir, f)).FirstOrDefault(File.Exists);
        return new(Platform, exe, exe != null, ["upc", "UbisoftConnect"]);
    }

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        foreach (var (id, get) in Win.SubKeys(RegistryHive.LocalMachine, Installs))
        {
            var dir = get("InstallDir")?.Replace('/', '\\').TrimEnd('\\');
            if (!Win.HasContent(dir) || !id.All(char.IsAsciiDigit)) continue;
            var entry = uninstall.FirstOrDefault(e => e.Key.Equals($"Uplay Install {id}", StringComparison.OrdinalIgnoreCase));
            yield return new Game
            {
                Platform = Platform.Ubisoft, Id = id, Title = entry?.Name ?? Path.GetFileName(dir!), InstallDir = dir,
                Version = entry?.Version, Install = InstallState.Installed, Update = UpdateState.CheckRequired,
                Note = "Ubisoft Connect does not publish update status locally."
            };
        }
    }

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        if (!game.Id.All(char.IsAsciiDigit) || Win.ProtocolExe("uplay") == null)
            return OpenLauncher(launcher, $"Opened Ubisoft Connect. Find {game.Title} there.");
        Win.Open(action == GameAction.Play ? $"uplay://launch/{game.Id}/0" : $"uplay://open/game/{game.Id}");
        return Opened(action == GameAction.Play ? $"Asked Ubisoft Connect to start {game.Title}." : $"Opened {game.Title} in Ubisoft Connect.");
    }
}

public sealed class EaProvider : Provider
{
    public override Platform Platform => Platform.EA;

    public override Launcher Find()
    {
        var exe = Win.Reg(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "LauncherAppPath")
                  ?? Win.Reg(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "DesktopAppPath");
        if (exe == null || !File.Exists(exe)) exe = Win.ProtocolExe("origin2") ?? Win.ProtocolExe("link2ea");
        return new(Platform, exe, exe != null, ["EADesktop", "EALauncher"]);
    }

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        // EA titles ship an __Installer folder; that separates them from other software EA may publish.
        foreach (var e in uninstall)
        {
            if (e.Location == null || !Directory.Exists(Path.Combine(e.Location, "__Installer"))) continue;
            if (e.Publisher?.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase) != true) continue;
            var icon = e.Icon?.Split(',')[0].Trim('"');
            yield return new Game
            {
                Platform = Platform.EA, Id = e.Key, Title = e.Name, InstallDir = e.Location, Version = e.Version,
                Install = InstallState.Installed, Update = UpdateState.CheckRequired,
                LaunchData = icon != null && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(icon) ? icon : null,
                Note = "The EA app does not publish update status or deep links to other apps."
            };
        }
    }

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        if (action == GameAction.Play && game.LaunchData != null)
        {
            Win.Open(game.LaunchData);
            return Opened($"Started {game.Title}; the EA app will handle sign-in.");
        }
        return OpenLauncher(launcher, $"Opened the EA app. EA offers no direct link, so find {game.Title} there.");
    }
}

public sealed class BattleNetProvider : Provider
{
    public override Platform Platform => Platform.BattleNet;

    // Product codes understood by the Battle.net client.
    public static readonly Dictionary<string, string> Codes = new()
    {
        ["overwatch"] = "Pro", ["overwatch2"] = "Pro", ["diabloiv"] = "Fen", ["diabloiii"] = "D3", ["worldofwarcraft"] = "WoW",
        ["hearthstone"] = "WTCG", ["starcraftii"] = "S2", ["heroesofthestorm"] = "Hero", ["diabloiiresurrected"] = "OSI"
    };

    public override Launcher Find()
    {
        var entry = Win.Uninstall().FirstOrDefault(e => e.Name == "Battle.net");
        var exe = entry?.Location == null ? null : Path.Combine(entry.Location, "Battle.net.exe");
        if (exe == null || !File.Exists(exe)) exe = Win.ProtocolExe("battlenet");
        return new(Platform, exe, exe != null, ["Battle.net"]);
    }

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        foreach (var e in uninstall)
        {
            if (e.Name == "Battle.net" || e.UninstallString?.Contains("Battle.net", StringComparison.OrdinalIgnoreCase) != true) continue;
            if (!Win.HasContent(e.Location)) continue;
            var norm = Game.Normalize(e.Name);
            yield return new Game
            {
                Platform = Platform.BattleNet, Id = Codes.GetValueOrDefault(norm, norm), Title = e.Name, InstallDir = e.Location,
                Version = e.Version, Install = InstallState.Installed, Update = UpdateState.CheckRequired,
                Note = "Battle.net does not publish update status to other apps."
            };
        }
    }

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        if (launcher.ExePath == null || !Codes.ContainsValue(game.Id))
            return OpenLauncher(launcher, $"Opened Battle.net. Find {game.Title} there.");
        // --game selects the game's page; launching still needs the Play button in Battle.net.
        Win.Open(launcher.ExePath, $"--game={game.Id}");
        return Opened($"Opened {game.Title} in Battle.net. " + action switch
        {
            GameAction.Play => "Press Play there.",
            GameAction.Install => "Press Install there.",
            _ => "Any update is shown there."
        });
    }
}

public sealed class GogProvider : Provider
{
    public override Platform Platform => Platform.Gog;
    private const string Games = @"SOFTWARE\GOG.com\Games";

    public override Launcher Find()
    {
        var dir = Win.Reg(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client");
        var exe = dir == null ? null : Path.Combine(dir, "GalaxyClient.exe");
        if (exe == null || !File.Exists(exe)) exe = Win.ProtocolExe("goggalaxy");
        return new(Platform, exe, exe != null, ["GalaxyClient"]);
    }

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        foreach (var (id, get) in Win.SubKeys(RegistryHive.LocalMachine, Games))
        {
            var dir = get("path");
            if (!Win.HasContent(dir) || !string.IsNullOrEmpty(get("dependsOn"))) continue; // skip DLC
            yield return new Game
            {
                Platform = Platform.Gog, Id = id, Title = get("gameName") ?? Path.GetFileName(dir!), InstallDir = dir,
                Version = get("ver"), LaunchData = get("exe"), Install = InstallState.Installed, Update = UpdateState.CheckRequired,
                Note = "GOG Galaxy does not publish update status to other apps."
            };
        }
    }

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        if (action == GameAction.Play && game.LaunchData != null && File.Exists(game.LaunchData))
        {
            Win.Open(game.LaunchData);
            return Opened($"Started {game.Title}.");
        }
        if (game.Id.All(char.IsAsciiDigit) && Win.ProtocolExe("goggalaxy") != null)
        {
            Win.Open($"goggalaxy://openGameView/{game.Id}");
            return Opened($"Opened {game.Title} in GOG Galaxy.");
        }
        return OpenLauncher(launcher, $"Opened GOG Galaxy. Find {game.Title} there.");
    }
}

public sealed class XboxProvider : Provider
{
    public override Platform Platform => Platform.Xbox;
    private const string Repo = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static IEnumerable<string> Roots() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
        .Select(d => Path.Combine(d.Name, "XboxGames")).Where(Directory.Exists);

    public override Launcher Find()
    {
        // The Microsoft Store ships with Windows; the Xbox app is optional.
        return new(Platform, null, true, ["XboxPcApp", "WinStore.App"]);
    }

    public override IEnumerable<(string, string, bool)> Watch() => Roots().Select(r => (r, "*", false));

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        List<string> packages;
        using (var key = Registry.ClassesRoot.OpenSubKey(Repo))
            packages = key?.GetSubKeyNames().ToList() ?? [];

        foreach (var root in Roots())
            foreach (var folder in Directory.EnumerateDirectories(root))
            {
                var content = Path.Combine(folder, "Content");
                var config = Path.Combine(content, "MicrosoftGame.config");
                var xml = File.Exists(config) ? Win.ReadShared(config) : null;
                if (xml == null) continue;
                var game = FromConfig(xml, Path.GetFileName(folder), content, packages);
                if (game != null) yield return game;
            }
    }

    public static Game? FromConfig(string xml, string folderName, string content, IEnumerable<string> packages)
    {
        XElement doc;
        try { doc = XElement.Parse(xml.TrimStart('\uFEFF')); }
        catch (System.Xml.XmlException) { return null; }

        var identity = doc.Element("Identity")?.Attribute("Name")?.Value;
        if (identity == null) return null;
        var visuals = doc.Element("ShellVisuals");
        var title = visuals?.Attribute("DefaultDisplayName")?.Value;
        if (title == null || title.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) title = folderName;
        var appId = doc.Element("ExecutableList")?.Element("Executable")?.Attribute("Id")?.Value ?? "Game";

        // Full name: Name_Version_Arch_Resource_PublisherId
        var full = packages.FirstOrDefault(p => p.StartsWith(identity + "_", StringComparison.OrdinalIgnoreCase));
        var parts = full?.Split('_');
        var art = new[] { "SplashScreenImage", "Square480x480Logo", "Square150x150Logo" }
            .Select(a => visuals?.Attribute(a)?.Value).Where(v => v != null)
            .Select(v => Path.Combine(content, v!)).FirstOrDefault(File.Exists);

        return new Game
        {
            Platform = Platform.Xbox, Id = identity, Title = title, InstallDir = content, Artwork = art,
            Version = parts is { Length: >= 5 } ? parts[1] : doc.Element("Identity")?.Attribute("Version")?.Value,
            LaunchData = parts is { Length: >= 5 } ? $"{parts[0]}_{parts[^1]}!{appId}" : null,
            StoreData = doc.Element("StoreId")?.Value,
            Install = InstallState.Installed, Update = UpdateState.CheckRequired,
            Note = "Windows does not tell other apps whether a Store update is waiting."
        };
    }

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        var store = game.StoreData is { Length: > 0 } s && s.All(char.IsAsciiLetterOrDigit) ? s : null;
        switch (action)
        {
            case GameAction.Play when game.LaunchData != null:
                Win.Open("explorer.exe", $@"shell:AppsFolder\{game.LaunchData}");
                return Opened($"Asked Windows to start {game.Title}.");
            case GameAction.Play:
                return new(false, $"Windows has no registered package for {game.Title}. Start it from the Xbox app.");
            case GameAction.Install:
                Win.Open(store != null ? $"ms-windows-store://pdp/?ProductId={store}"
                    : $"ms-windows-store://search/?query={Uri.EscapeDataString(game.Title)}");
                return Opened($"Opened the Microsoft Store for {game.Title}. Press Install there.");
            default:
                Win.Open("ms-windows-store://downloadsandupdates");
                return Opened("Opened Microsoft Store Downloads. Press 'Check for updates' there.");
        }
    }
}
