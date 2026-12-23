using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Blackbox.Core;

public sealed record Member(string Name, long Created, long Seen, int Linked);
public sealed record OwnerStats(int Installs, int ActiveToday, int ActiveWeek, int Accounts, List<Member> Users, List<string>? Supporters = null, string? Support = null, List<Badge>? Badges = null, List<BadgeHolder>? Holders = null);
public sealed record Badge(int Id, string Text, string Color);
public sealed record BadgeHolder(int Badge, string Name);
public sealed record BadgeTag(string Text, string Color);

/// <summary>A problem that can be shown to the person as it is.</summary>
public sealed class AccountProblem(string message) : Exception(message);

/// <summary>
/// Signing in to STXCORE. The password never leaves this PC: a slow hash of it is sent. After the first
/// sign-in only a session token is kept, encrypted for this Windows account.
/// </summary>
public static partial class Account
{
    /// <summary>The address of the accounts service. Empty switches sign-in off altogether.</summary>
    public const string Server = "https://stxcore-accounts.stxtic.workers.dev";

    public static bool Required => Server.Length > 0;

    private sealed record Saved(string Token, string Name, bool Admin);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static string SessionFile => Path.Combine(AppPaths.Data, "account.bin");
    private static string DeviceFile => Path.Combine(AppPaths.Data, "device.id");

    private static Saved? Load()
    {
        try
        {
            if (!File.Exists(SessionFile)) return null;
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(SessionFile), null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<Saved>(clear, Json);
        }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static bool SignedIn => Load() != null;
    public static bool IsAdmin => Load()?.Admin == true;
    public static string Name => Load()?.Name ?? "";

    /// <summary>A random number made for this installation; nothing about the hardware.</summary>
    private static string Device()
    {
        if (File.Exists(DeviceFile) && File.ReadAllText(DeviceFile).Trim() is { Length: 32 } saved) return saved;
        var made = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        File.WriteAllText(DeviceFile, made);
        return made;
    }

    /// <summary>The slow hash sent instead of the password.</summary>
    public static string Key(string name, string password) => Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2(
        password, Encoding.UTF8.GetBytes("stxcore:" + name.ToLowerInvariant()), 200_000, HashAlgorithmName.SHA256, 32)).ToLowerInvariant();

    private static async Task<(HttpStatusCode Status, string Body)> Call(HttpMethod method, string path, object? body, string? token)
    {
        using var request = new HttpRequestMessage(method, Server + path);
        if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string Problem(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            return json.RootElement.GetProperty("error").GetString() ?? "Something went wrong.";
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return "The sign-in service did not answer properly."; }
    }

    public static async Task SignIn(string name, string password, bool create)
    {
        var key = await Task.Run(() => Key(name, password));
        var (status, body) = await Call(HttpMethod.Post, create ? "/register" : "/login",
            new { name, key, device = Device(), version = Updater.Current.ToString() }, null);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(body));
        var session = JsonSerializer.Deserialize<Saved>(body, Json)!;
        File.WriteAllBytes(SessionFile, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(session), null, DataProtectionScope.CurrentUser));
    }

    public static void Forget()
    {
        try { File.Delete(SessionFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Sign-out: " + e.Message); }
    }

    /// <returns>False only when the service says this sign-in is over; being offline does not sign anyone out.</returns>
    public static async Task<bool> StillValid()
    {
        if (Load() is not { } saved) return false;
        try
        {
            var (status, _) = await Call(HttpMethod.Post, "/ping", new { device = Device(), version = Updater.Current.ToString() }, saved.Token);
            return status != HttpStatusCode.Unauthorized;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return true; }
    }

    public static async Task ChangePassword(string current, string next)
    {
        var name = Name;
        var (key, newKey) = await Task.Run(() => (Key(name, current), Key(name, next)));
        var (status, body) = await Call(HttpMethod.Post, "/password", new { key, newKey }, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(body));
    }

    /// <summary>For the owner: gives someone a new password to sign in with.</summary>
    /// <returns>The password, to pass on to them. It is not kept anywhere.</returns>
    public static async Task<string> ResetPassword(string name)
    {
        // no letters or numbers that look alike
        var password = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 12);
        var key = await Task.Run(() => Key(name, password));
        var (status, body) = await Call(HttpMethod.Post, "/admin/password", new { name, key }, Load()?.Token);
        return status == HttpStatusCode.OK ? password : throw new AccountProblem(Problem(body));
    }

    /// <summary>Sends what went wrong, with the app log, to the owner.</summary>
    public static async Task SendReport(string message, string log)
    {
        var (status, body) = await Call(HttpMethod.Post, "/report", new { message, log, version = Updater.Current.ToString() }, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(body));
    }

    /// <summary>For the owner: the tip page the Support button opens; empty hides the button.</summary>
    public static Task SetSupportLink(string url) => OwnerPost("support", new { url });
    public static Task SetSupporter(string name, bool on) => OwnerPost("supporter", new { name, on });
    public static Task CreateBadge(string text, string color) => OwnerPost("badge", new { text, color });
    public static Task GiveBadge(int id, string name, bool on) => OwnerPost("badge-give", new { id, name, on });
    public static Task DeleteBadge(int id) => OwnerPost("badge-delete", new { id });

    private static async Task OwnerPost(string what, object data)
    {
        var (status, body) = await Call(HttpMethod.Post, "/admin/" + what, data, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(body));
    }

    public static async Task<OwnerStats> Stats()
    {
        var (status, body) = await Call(HttpMethod.Get, "/admin/stats", null, Load()?.Token);
        return status == HttpStatusCode.OK ? JsonSerializer.Deserialize<OwnerStats>(body, Json)! : throw new AccountProblem(Problem(body));
    }

    /// <param name="action">"reset" frees the account for another PC; "delete" removes it.</param>
    public static async Task Manage(string action, string name)
    {
        var (status, body) = await Call(HttpMethod.Post, "/admin/" + action, new { name }, Load()?.Token);
        if (status != HttpStatusCode.OK) throw new AccountProblem(Problem(body));
    }
}
