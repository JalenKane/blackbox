using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blackbox.Core;

public sealed record CatalogEntry(Platform Platform, string Id, string Title, string? Store = null);

/// <summary>Games that can be found before they are installed.</summary>
public static class Catalog
{
    public static readonly CatalogEntry[] BuiltIn = MoreGames.All().Concat(ExtraGames.All())
        .DistinctBy(c => Game.Normalize(c.Title)).ToArray(); // each game is listed once

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>Steam is the only supported platform with a public, keyless store search.</summary>
    public static async Task<List<CatalogEntry>> SearchSteam(string term)
    {
        var json = await Http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?l=english&cc=US&term={Uri.EscapeDataString(term)}");
        return ParseSearch(json);
    }

    public static List<CatalogEntry> ParseSearch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<CatalogEntry>();
        if (doc.RootElement.TryGetProperty("items", out var items))
            foreach (var i in items.EnumerateArray())
                if (i.TryGetProperty("type", out var t) && t.GetString() == "app")
                    list.Add(new(Platform.Steam, i.GetProperty("id").GetInt64().ToString(), i.GetProperty("name").GetString() ?? "?"));
        return list;
    }
}

/// <summary>Scans every platform and merges results with games the user saved from search.</summary>
public sealed class GameLibrary
{
    public IReadOnlyList<Provider> Providers { get; } =
    [
        new SteamProvider(), new EpicProvider(), new UbisoftProvider(), new EaProvider(),
        new RiotProvider(), new XboxProvider(), new BattleNetProvider(), new GogProvider(), new CustomProvider()
    ];

    private readonly string _saveFile;
    private readonly object _gate = new();
    private readonly List<CatalogEntry> _saved = [];
    private readonly Dictionary<Platform, List<Game>> _lastGood = [];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public List<string> Errors { get; private set; } = [];

    public GameLibrary(string? saveFile = null)
    {
        _saveFile = saveFile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BLACKBOX", "saved-games.json");
        try
        {
            if (File.Exists(_saveFile))
                _saved.AddRange(JsonSerializer.Deserialize<List<CatalogEntry>>(File.ReadAllText(_saveFile), Json) ?? []);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    public Provider For(Platform p) => Providers.First(x => x.Platform == p);

    public void Save(CatalogEntry entry)
    {
        lock (_gate)
        {
            if (_saved.Any(s => s.Platform == entry.Platform && s.Id == entry.Id)) return;
            _saved.Add(entry);
            Directory.CreateDirectory(Path.GetDirectoryName(_saveFile)!);
            var temp = _saveFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_saved, Json));
            File.Move(temp, _saveFile, true);
        }
    }

    public List<Game> Scan()
    {
        lock (_gate)
        {
            var errors = new List<string>();
            var uninstall = Win.Uninstall();
            var games = new List<Game>();
            foreach (var p in Providers)
            {
                try
                {
                    var found = p.Scan(uninstall).ToList();
                    foreach (var g in found) g.LastChecked = DateTime.Now;
                    _lastGood[p.Platform] = found;
                }
                catch (Exception e)
                {
                    // One broken launcher must not hide the others. Keep older data, but stop vouching for it.
                    errors.Add($"{Game.PlatformName(p.Platform)}: {e.Message}");
                    foreach (var g in _lastGood.GetValueOrDefault(p.Platform, []))
                        if (g.Install == InstallState.Installed) g.Update = UpdateState.CheckRequired;
                }
                games.AddRange(_lastGood.GetValueOrDefault(p.Platform, []));
            }
            Errors = errors;
            return Merge(games, _saved.Concat(Catalog.BuiltIn));
        }
    }

    /// <summary>Adds not-installed entries for anything the scan did not find.</summary>
    public static List<Game> Merge(List<Game> installed, IEnumerable<CatalogEntry> catalog)
    {
        var result = installed.GroupBy(g => g.Key).Select(g => g.First()).ToList();
        foreach (var c in catalog)
        {
            var match = result.FirstOrDefault(g => g.Platform == c.Platform &&
                (g.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase) || Game.Normalize(g.Title) == Game.Normalize(c.Title)));
            if (match != null) { match.StoreData ??= c.Store; continue; }
            // Already installed from another store: do not also offer to install it.
            if (result.Any(g => g.Install != InstallState.NotInstalled && Game.Normalize(g.Title) == Game.Normalize(c.Title))) continue;
            result.Add(FromCatalog(c));
        }
        return result.OrderByDescending(g => g.Install != InstallState.NotInstalled)
            .ThenByDescending(g => g.Update == UpdateState.UpdateAvailable)
            .ThenBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static Game FromCatalog(CatalogEntry c) => new()
    {
        Platform = c.Platform, Id = c.Id, Title = c.Title, StoreData = c.Store, LastChecked = DateTime.Now,
        Artwork = c.Platform == Platform.Steam ? SteamProvider.RemoteArt(c.Id) : null,
        Note = c.Platform is Platform.EA or Platform.Ubisoft or Platform.Gog
            ? "Not found on this PC. This launcher has no reliable store link, so Install opens the launcher."
            : "Not found on this PC."
    };
}
