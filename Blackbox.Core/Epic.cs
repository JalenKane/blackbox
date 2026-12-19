using System.Text.Json;
using System.Text.RegularExpressions;

namespace Blackbox.Core;

public sealed class EpicProvider : Provider
{
    public override Platform Platform => Platform.Epic;
    private const string Scheme = "com.epicgames.launcher";

    private static string Data => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic");
    private static string Manifests => Path.Combine(Data, "EpicGamesLauncher", "Data", "Manifests");

    public override Launcher Find()
    {
        var exe = Win.ProtocolExe(Scheme);
        return new(Platform, exe, exe != null, ["EpicGamesLauncher"]);
    }

    public override IEnumerable<(string, string, bool)> Watch() =>
        [(Manifests, "*.item", false), (Path.Combine(Data, "UnrealEngineLauncher"), "*.dat", false)];

    private const string Limit = "Epic does not publish update status locally. Open the Epic Games Launcher to check.";

    public override IEnumerable<Game> Scan(List<UninstallEntry> uninstall)
    {
        var found = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
        Game Add(string app, string title, string dir, string? ns, string? item, string? version)
        {
            if (!found.TryGetValue(app, out var g))
                found[app] = g = new Game
                {
                    Platform = Platform.Epic, Id = app, Title = title, InstallDir = dir, Version = version,
                    Install = InstallState.Installed, Update = UpdateState.CheckRequired, Note = Limit,
                    LaunchData = ns != null && item != null ? $"{ns}%3A{item}%3A{app}" : app
                };
            return g;
        }

        // 1. Launcher manifests (the richest source).
        if (Directory.Exists(Manifests))
            foreach (var file in Directory.EnumerateFiles(Manifests, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(Win.ReadShared(file) ?? "{}");
                    var j = doc.RootElement;
                    string? S(string n) => j.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    var app = S("AppName");
                    var dir = S("InstallLocation");
                    if (app == null || dir == null || !Directory.Exists(dir)) continue;
                    if (S("MainGameAppName") is { Length: > 0 } main && main != app) continue; // add-on content
                    var g = Add(app, S("DisplayName") ?? app, dir, S("CatalogNamespace"), S("CatalogItemId"), S("AppVersionString"));
                    if (j.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True)
                    {
                        g.Install = InstallState.Installing;
                        g.Update = UpdateState.None;
                        g.Note = "Epic marks this installation as incomplete. Open the launcher to see progress.";
                    }
                }
                catch (JsonException) { /* being written; next refresh picks it up */ }
            }

        // 2. Windows uninstall entries created by Epic.
        foreach (var e in uninstall)
        {
            var parts = e.EpicAppId?.Split(':');
            if (parts is { Length: 3 } && Win.HasContent(e.Location))
                Add(parts[2], e.Name, e.Location!, parts[0], parts[1], e.Version);
        }

        // 3. Desktop shortcuts Epic created, only when the game executable still exists.
        foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            var desktop = Environment.GetFolderPath(folder);
            if (!Directory.Exists(desktop)) continue;
            foreach (var url in Directory.EnumerateFiles(desktop, "*.url"))
                if (ParseShortcut(Win.ReadShared(url) ?? "") is { } s && File.Exists(s.Exe))
                    Add(s.App, Path.GetFileNameWithoutExtension(url), Path.GetDirectoryName(s.Exe)!, s.Namespace, s.Item, null);
        }
        return found.Values;
    }

    public static (string Namespace, string Item, string App, string Exe)? ParseShortcut(string text)
    {
        var url = Regex.Match(text, @"^URL=com\.epicgames\.launcher://apps/([\w-]+)%3A([\w-]+)%3A([\w-]+)\?", RegexOptions.Multiline);
        var icon = Regex.Match(text, @"^IconFile=(.+?)\r?$", RegexOptions.Multiline);
        if (!url.Success || !icon.Success) return null;
        return (url.Groups[1].Value, url.Groups[2].Value, url.Groups[3].Value, icon.Groups[1].Value.Trim());
    }

    protected override ActionResult Open(Game game, GameAction action, Launcher launcher)
    {
        switch (action)
        {
            case GameAction.Play:
                Win.Open($"{Scheme}://apps/{game.LaunchData ?? game.Id}?action=launch&silent=true");
                return Opened($"Asked the Epic Games Launcher to start {game.Title}.");
            case GameAction.Install:
                if (game.StoreData != null)
                {
                    Win.Open($"{Scheme}://store/p/{Uri.EscapeDataString(game.StoreData)}");
                    return Opened($"Opened the Epic store page for {game.Title}. Press Get or Install there.");
                }
                return OpenLauncher(launcher, $"Opened the Epic Games Launcher. Install {game.Title} from your Library.");
            default:
                Win.Open($"{Scheme}://library");
                return Opened($"Opened the Epic Games Launcher. Check {game.Title} in your Library for updates.");
        }
    }
}
