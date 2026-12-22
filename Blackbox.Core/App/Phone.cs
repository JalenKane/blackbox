using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Blackbox.Core;

public sealed record PhoneCode(string Code, int Seconds);
public sealed record LinkedPhone(string Label, long Created);
public sealed record PhoneGame(string Key, string Title);

/// <summary>The PC's side of the phone website: linking, unlinking and what it may start.</summary>
public static partial class Account
{
    private sealed record PhoneList(List<LinkedPhone> Phones);
    private sealed record Wanted(string Game);
    private sealed record ReviewPass([property: System.Text.Json.Serialization.JsonPropertyName("ticket")] string Value);
    private sealed record Sent(Dictionary<string, string> Art);

    /// <summary>The address the QR code opens. The code sits after the #, so it is not sent with the page request.</summary>
    public static string PhoneLink(string code) => Server + "/m#pair=" + code;

    private static async Task<T> Phone<T>(HttpMethod method, string path, object? body)
    {
        var (status, text) = await Call(method, "/phone/" + path, body, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<T>(text, Json)! : throw new AccountProblem(Problem(text));
    }

    public static Task<PhoneCode> NewPhoneCode() => Phone<PhoneCode>(HttpMethod.Post, "code", new { });
    public static async Task<List<LinkedPhone>> Phones() => (await Phone<PhoneList>(HttpMethod.Get, "list", null)).Phones;
    public static Task UnlinkPhones() => Phone<object>(HttpMethod.Post, "unlink", new { });
    /// <returns>The covers the service already has, as game key to version.</returns>
    public static async Task<Dictionary<string, string>> PublishGames(IEnumerable<PhoneGame> games) =>
        (await Phone<Sent>(HttpMethod.Post, "games", new { games = games.Select(g => new { key = g.Key, title = g.Title }) })).Art;
    public static Task SendCover(string key, string version, byte[] jpeg) =>
        Phone<object>(HttpMethod.Post, "art", new { key, v = version, data = Convert.ToBase64String(jpeg) });

    /// <returns>The reviews page, signed in for an hour. The ticket sits after the #, so it is not sent with the page request.</returns>
    public static async Task<string> ReviewsLink()
    {
        var (status, text) = await Call(HttpMethod.Post, "/reviews/ticket", new { }, Load()?.Token);
        return status == HttpStatusCode.OK ? Server + "/reviews#t=" + JsonSerializer.Deserialize<ReviewPass>(text, Json)!.Value : Server + "/reviews";
    }

    /// <returns>The key of a game the phone just asked for, or empty. Asking takes it off the list.</returns>
    public static async Task<string> PendingLaunch() => (await Phone<Wanted>(HttpMethod.Get, "launch", null)).Game;
}
