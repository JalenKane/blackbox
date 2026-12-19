using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Blackbox.Core;

public sealed record StoreItem(string Title, string Price, int Discount, string Image, string Url, string Fallback = "");

/// <summary>What is for sale, read from Steam's and Epic's public store feeds. Buying happens on their own pages.</summary>
public static class Store
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Steam answers for a country, so it is told the one Windows is set to.</summary>
    private static string Country => System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName is { Length: 2 } code ? code : "US";

    public static string Price(long cents, string currency) =>
        cents == 0 ? "Free" : currency == "USD" ? $"${cents / 100m:0.00}" : $"{cents / 100m:0.00} {currency}";

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static long Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;

    private static StoreItem SteamItem(long id, string title, string price, int discount, string image) =>
        new(title, price, discount, image, $"https://store.steampowered.com/app/{id}/");

    /// <summary>One of the lists on Steam's front page: specials, top_sellers, new_releases or coming_soon.</summary>
    public static List<StoreItem> ParseFeatured(string json, string category)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<StoreItem>();
        if (!document.RootElement.TryGetProperty(category, out var list) || !list.TryGetProperty("items", out var found)) return items;
        var seen = new HashSet<long>();
        foreach (var item in found.EnumerateArray())
        {
            var (id, title) = (Number(item, "id"), Text(item, "name"));
            if (id == 0 || title.Length == 0 || title.StartsWith("Steam Deck") || !seen.Add(id)) continue;
            var cents = Number(item, "final_price");
            var price = category == "coming_soon" && cents == 0 ? "Coming soon" : Price(cents, Text(item, "currency"));
            var image = Text(item, "header_image");
            items.Add(SteamItem(id, title, price, (int)Number(item, "discount_percent"), image.Length > 0 ? image : Text(item, "large_capsule_image")));
        }
        return items;
    }

    public static List<StoreItem> ParseSearch(string json)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<StoreItem>();
        foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            var (id, title) = (Number(item, "id"), Text(item, "name"));
            if (id == 0 || title.Length == 0 || Text(item, "type") is not ("" or "app")) continue;
            var (price, discount) = ("See price", 0);
            if (item.TryGetProperty("price", out var p))
            {
                var (first, final) = (Number(p, "initial"), Number(p, "final"));
                price = Price(final, Text(p, "currency"));
                discount = first > final && first > 0 ? (int)Math.Round(100 - final * 100.0 / first) : 0;
            }
            items.Add(SteamItem(id, title, price, discount, $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/header.jpg"));
        }
        return items;
    }

    /// <summary>Games Epic is giving away right now.</summary>
    public static List<StoreItem> ParseEpicFree(string json)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<StoreItem>();
        foreach (var game in document.RootElement.GetProperty("data").GetProperty("Catalog").GetProperty("searchStore").GetProperty("elements").EnumerateArray())
        {
            if (!game.TryGetProperty("promotions", out var promotions) || promotions.ValueKind != JsonValueKind.Object
                || !promotions.TryGetProperty("promotionalOffers", out var groups)) continue;
            var free = groups.EnumerateArray().SelectMany(g => g.GetProperty("promotionalOffers").EnumerateArray())
                .Any(o => o.GetProperty("discountSetting").GetProperty("discountPercentage").GetInt32() == 0);
            if (!free) continue;
            var slug = "";
            foreach (var path in new[] { "offerMappings", "catalogNs" })
            {
                if (!game.TryGetProperty(path, out var maps)) continue;
                if (maps.ValueKind == JsonValueKind.Object && !maps.TryGetProperty("mappings", out maps)) continue;
                if (maps.ValueKind == JsonValueKind.Array && maps.GetArrayLength() > 0) { slug = Text(maps[0], "pageSlug"); break; }
            }
            var images = game.GetProperty("keyImages").EnumerateArray().ToList();
            var image = images.FirstOrDefault(i => Text(i, "type") == "OfferImageWide");
            if (image.ValueKind != JsonValueKind.Object) image = images.FirstOrDefault();
            items.Add(new StoreItem(Text(game, "title"), "Free now", 0, image.ValueKind == JsonValueKind.Object ? Text(image, "url") : "",
                slug.Length > 0 ? "https://store.epicgames.com/p/" + Uri.EscapeDataString(slug) : "https://store.epicgames.com/free-games"));
        }
        return items;
    }

    public const int PageSize = 48;

    /// <summary>Steam's search page as rows of markup: every game it sells, a page at a time.</summary>
    public static List<StoreItem> ParseSteamRows(string html)
    {
        var items = new List<StoreItem>();
        foreach (var row in html.Split("<a href=\"https://store.steampowered.com/app/").Skip(1))
        {
            var id = new string(row.TakeWhile(char.IsAsciiDigit).ToArray());
            var title = Regex.Match(row, "<span class=\"title\">([^<]*)</span>").Groups[1].Value;
            if (id.Length == 0 || title.Length == 0) continue;
            var price = Regex.Match(row, "class=\"discount_final_price[^\"]*\">([^<]*)<").Groups[1].Value.Trim();
            _ = int.TryParse(Regex.Match(row, "data-discount=\"(\\d+)\"").Groups[1].Value, out var discount);
            var small = Regex.Match(row, "<img src=\"(https://[^\"]+)\"").Groups[1].Value;
            items.Add(new StoreItem(WebUtility.HtmlDecode(title), price.Length > 0 ? WebUtility.HtmlDecode(price) : "See price", discount,
                $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/header.jpg", $"https://store.steampowered.com/app/{id}/", small));
        }
        return items;
    }

    public static List<StoreItem> ParseGog(string json)
    {
        using var document = JsonDocument.Parse(json);
        var items = new List<StoreItem>();
        foreach (var game in document.RootElement.GetProperty("products").EnumerateArray())
        {
            var (title, link) = (Text(game, "title"), Text(game, "storeLink"));
            if (title.Length == 0 || !link.StartsWith("https://www.gog.com/")) continue;
            var (price, discount) = ("See price", 0);
            if (game.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                price = Text(p, "final");
                _ = int.TryParse(Text(p, "discount").Trim('-', '%'), out discount);
            }
            items.Add(new StoreItem(title, price, discount, Text(game, "coverHorizontal"), link, Text(game, "coverVertical")));
        }
        return items;
    }

    public static async Task<List<StoreItem>> SteamPage(int page)
    {
        var json = await Http.GetStringAsync($"https://store.steampowered.com/search/results/?infinite=1&category1=998&l=english&cc={Country}&start={page * PageSize}&count={PageSize}");
        using var document = JsonDocument.Parse(json);
        return ParseSteamRows(document.RootElement.GetProperty("results_html").GetString() ?? "");
    }

    public static async Task<List<StoreItem>> GogPage(int page) =>
        ParseGog(await Http.GetStringAsync($"https://catalog.gog.com/v1/catalog?limit={PageSize}&page={page + 1}&order=desc:trending&productType=in:game&countryCode={Country}&currencyCode=USD&locale=en-US"));

    public static async Task<List<StoreItem>> Featured(string category) =>
        ParseFeatured(await Http.GetStringAsync("https://store.steampowered.com/api/featuredcategories?l=english&cc=" + Country), category);

    public static async Task<List<StoreItem>> Search(string term) =>
        ParseSearch(await Http.GetStringAsync("https://store.steampowered.com/api/storesearch/?l=english&cc=" + Country + "&term=" + Uri.EscapeDataString(term)));

    public static async Task<List<StoreItem>> EpicFree() =>
        ParseEpicFree(await Http.GetStringAsync("https://store-site-backend-static.ak.epicgames.com/freeGamesPromotions?locale=en-US"));
}
