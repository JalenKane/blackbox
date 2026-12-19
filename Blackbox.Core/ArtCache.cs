using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Blackbox.Core;

/// <summary>
/// Cover art, downloaded once and kept on disk. Sources: Steam's public store images, and the cover on a
/// game's Wikipedia page for titles Steam does not carry. Only game titles or app ids are sent.
/// </summary>
public static class ArtCache
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim Limit = new(3);
    public static string Folder => Path.Combine(AppPaths.Data, "art");

    /// <summary>Steam store ids for games shown under another platform.</summary>
    private static readonly Dictionary<string, string> SteamArt = new()
    {
        ["rocketleague"] = "252950", ["fallguys"] = "1097150", ["cyberpunk2077"] = "1091500", ["thewitcher3wildhunt"] = "292030",
        ["apexlegends"] = "1172470", ["diabloiv"] = "2344520", ["overwatch2"] = "2357570", ["halfinfinite"] = "1240440",
        ["haloinfinite"] = "1240440", ["forzahorizon5"] = "1551360", ["gears5"] = "1097840", ["grounded"] = "962130",
        ["avowed"] = "2457220", ["indianajonesandthegreatcircle"] = "2677660", ["doomthedarkages"] = "3017860",
        ["ageofempiresiv"] = "1466860", ["microsoftflightsimulator"] = "1250410", ["stateofdecay2"] = "495420",
        ["fableanniversary"] = "288470", ["tomclancysrainbowsixsiege"] = "359550", ["farcry5"] = "552520", ["farcry6"] = "2369390",
        ["assassinscreedshadows"] = "3159330", ["assassinscreedvalhalla"] = "2208920", ["assassinscreedmirage"] = "3035570",
        ["assassinscreedodyssey"] = "812140", ["watchdogslegion"] = "2239550", ["thecrewmotorfest"] = "2698940",
        ["tomclancysthedivision2"] = "2221490", ["forhonor"] = "304390", ["anno1800"] = "916440", ["starwarsoutlaws"] = "2842040",
        ["easportsfc25"] = "2669320", ["battlefield6"] = "2807960", ["battlefield2042"] = "1517290", ["maddennfl25"] = "2582560",
        ["thesims4"] = "1222670", ["needforspeedunbound"] = "1846380", ["ittakestwo"] = "1426210", ["splitfiction"] = "2001120",
        ["dragonagetheveilguard"] = "1845910", ["starwarsjedisurvivor"] = "1774580", ["masseffectlegendaryedition"] = "1328670",
        ["skate"] = "3354750", ["kingdomcomedeliverance"] = "379430", ["divinityoriginalsin2"] = "435150",
        ["control"] = "870780", ["falloutnewvegas"] = "22380", ["alanwake2"] = ""
    };

    /// <summary>Wikipedia page names for games without Steam art.</summary>
    private static readonly Dictionary<string, string> WikiPage = new()
    {
        ["fortnite"] = "Fortnite: Save the World", ["valorant"] = "Valorant", ["leagueoflegends"] = "League of Legends",
        ["legendsofruneterra"] = "Legends of Runeterra", ["2xko"] = "2XKO", ["diabloiii"] = "Diablo III",
        ["diabloiiresurrected"] = "Diablo II: Resurrected", ["worldofwarcraft"] = "World of Warcraft", ["hearthstone"] = "Hearthstone",
        ["starcraftii"] = "StarCraft II: Wings of Liberty", ["heroesofthestorm"] = "Heroes of the Storm", ["alanwake2"] = "Alan Wake 2",
        ["genshinimpact"] = "Genshin Impact", ["honkaistarrail"] = "Honkai: Star Rail", ["zenlesszonezero"] = "Zenless Zone Zero",
        ["wutheringwaves"] = "Wuthering Waves", ["callofdutyblackops6"] = "Call of Duty: Black Ops 6",
        ["heroesofmightandmagiciii"] = "Heroes of Might and Magic III", ["minecraftforwindows"] = "Minecraft",
        ["minecraftjavaedition"] = "Minecraft", ["minecraftlauncher"] = "Minecraft", ["roblox"] = "Roblox"
    };

    public static string FileFor(Game g) =>
        Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(g.Key)))[..20] + ".img");

    /// <summary>Art that needs no network: an earlier download, or what the launcher already has on disk.</summary>
    public static string? Local(Game g)
    {
        var cached = FileFor(g);
        if (File.Exists(cached)) return cached;
        // Added games use only the cover the user picks; their names are not looked up online.
        if (g.Platform == Platform.Custom) return g.Artwork != null && File.Exists(g.Artwork) ? g.Artwork : null;
        var title = Game.Normalize(g.Title);
        // Curated covers beat the generic splash screens some store packages ship.
        if (SteamArt.ContainsKey(title) || WikiPage.ContainsKey(title)) return null;
        return g.Artwork != null && File.Exists(g.Artwork) ? g.Artwork : null;
    }

    public static async Task<string?> Fetch(Game g)
    {
        if (Local(g) is { } ready) return ready;
        if (g.Platform == Platform.Custom) return null;
        await Limit.WaitAsync();
        try
        {
            var title = Game.Normalize(g.Title);
            var steamId = g.Platform == Platform.Steam && g.Id.All(char.IsAsciiDigit) ? g.Id : SteamArt.GetValueOrDefault(title);
            if (!string.IsNullOrEmpty(steamId))
            {
                if (await Save(SteamProvider.RemoteArt(steamId), g)) return FileFor(g);
                // Newer games use hashed image paths, which the store's details service reports.
                if (await StoreHeader(steamId) is { } header && await Save(header, g)) return FileFor(g);
            }
            if (g.Platform != Platform.Steam && !SteamArt.ContainsKey(title) && !WikiPage.ContainsKey(title)
                && (await Catalog.SearchSteam(g.Title)).FirstOrDefault(c => Game.Normalize(c.Title) == title) is { } twin)
            {
                if (await Save(SteamProvider.RemoteArt(twin.Id), g)) return FileFor(g);
                if (await StoreHeader(twin.Id) is { } found && await Save(found, g)) return FileFor(g);
            }
            var page = WikiPage.GetValueOrDefault(title) ?? g.Title;
            if (await WikiImage(page) is { } wiki && await SavePolitely(wiki, g)) return FileFor(g);
            return g.Artwork != null && File.Exists(g.Artwork) ? g.Artwork : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
        finally { Limit.Release(); }
    }

    private static async Task<bool> Save(string url, Game g)
    {
        using var response = await Http.GetAsync(url);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png")) return false;
        var bytes = await response.Content.ReadAsByteArrayAsync();
        if (bytes.Length is 0 or > 8_000_000) return false;
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(FileFor(g) + ".tmp", bytes);
        File.Move(FileFor(g) + ".tmp", FileFor(g), true);
        return true;
    }

    private static async Task<string?> StoreHeader(string id)
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?filters=basic&appids={id}"));
        return doc.RootElement.TryGetProperty(id, out var app) && app.GetProperty("success").GetBoolean()
            && app.GetProperty("data").TryGetProperty("header_image", out var image) ? image.GetString() : null;
    }

    // Wikimedia limits anonymous clients, so ask for all known pages in one request and download one at a time.
    private static readonly SemaphoreSlim Wiki = new(1);
    private static Dictionary<string, string>? _known;
    private static DateTime _retryAt;

    private static async Task<string?> WikiImage(string page)
    {
        await Wiki.WaitAsync();
        try
        {
            if (DateTime.UtcNow < _retryAt) return null;
            _known ??= await Query(WikiPage.Values.Distinct().ToList());
            if (_known.TryGetValue(page, out var url)) return url;
            return WikiPage.ContainsValue(page) ? null : (await Query([page])).GetValueOrDefault(page);
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            _retryAt = DateTime.UtcNow.AddMinutes(5);
            return null;
        }
        finally { Wiki.Release(); }
    }

    private static async Task<bool> SavePolitely(string url, Game g)
    {
        await Wiki.WaitAsync();
        try
        {
            await Task.Delay(800);
            return await Save(url, g);
        }
        finally { Wiki.Release(); }
    }

    private static async Task<Dictionary<string, string>> Query(List<string> pages)
    {
        var url = "https://en.wikipedia.org/w/api.php?action=query&format=json&redirects=1&prop=pageimages&piprop=thumbnail&pithumbsize=500"
                  + "&pilimit=max&pilicense=any&titles=" + Uri.EscapeDataString(string.Join('|', pages.Take(50)));
        return ParseWiki(await Http.GetStringAsync(url), pages);
    }

    public static bool IsWikimedia(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host.EndsWith(".wikimedia.org", StringComparison.Ordinal);

    /// <summary>Maps each requested title to its image, following Wikipedia's renames and redirects.</summary>
    public static Dictionary<string, string> ParseWiki(string json, IEnumerable<string> requested)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new Dictionary<string, string>();
        if (!doc.RootElement.TryGetProperty("query", out var query)) return result;
        var renames = new Dictionary<string, string>();
        foreach (var list in new[] { "normalized", "redirects" })
            if (query.TryGetProperty(list, out var items))
                foreach (var i in items.EnumerateArray())
                    renames[i.GetProperty("from").GetString()!] = i.GetProperty("to").GetString()!;
        var images = new Dictionary<string, string>();
        foreach (var p in query.GetProperty("pages").EnumerateObject())
            if (p.Value.TryGetProperty("thumbnail", out var t) && t.GetProperty("source").GetString() is { } source
                && IsWikimedia(source))
                images[p.Value.GetProperty("title").GetString()!] = source;
        foreach (var name in requested)
        {
            var title = name;
            for (var hop = 0; hop < 3 && renames.TryGetValue(title, out var next); hop++) title = next;
            if (images.TryGetValue(title, out var image)) result[name] = image;
        }
        return result;
    }
    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("STXCORE-App/2.2");
        return http;
    }
}
