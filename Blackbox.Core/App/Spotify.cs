using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Blackbox.Core;

public sealed record Song(string Title, string Artist, string Uri);

/// <summary>A problem that can be shown to the person as it is.</summary>
public sealed class SpotifyProblem(string message) : Exception(message);

/// <summary>
/// Searches Spotify and starts songs in the person's own Spotify app, through Spotify's Web API with their own
/// developer Client ID. Sign-in happens on Spotify's page (PKCE, no password or client secret here), and the
/// only thing kept is the refresh token, encrypted for this Windows account.
/// </summary>
public sealed class Spotify
{
    public const string RedirectUri = "http://127.0.0.1:43817/callback";
    private const string Scopes = "user-modify-playback-state user-read-playback-state";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly Func<string> _clientId;
    private string _access = "";
    private DateTime _expires;

    public Spotify(Func<string> clientId) => _clientId = clientId;

    private static string TokenFile => Path.Combine(AppPaths.Data, "spotify.token");
    public bool Connected => File.Exists(TokenFile) && _clientId().Length > 0;

    public void Disconnect()
    {
        _access = "";
        try { File.Delete(TokenFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Spotify sign-out: " + e.Message); }
    }

    public static bool LooksLikeClientId(string text) => text.Length == 32 && text.All(Uri.IsHexDigit);

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string AuthorizeUrl(string clientId, string verifier, string state) =>
        "https://accounts.spotify.com/authorize?response_type=code&client_id=" + Uri.EscapeDataString(clientId)
        + "&scope=" + Uri.EscapeDataString(Scopes) + "&redirect_uri=" + Uri.EscapeDataString(RedirectUri)
        + "&state=" + state + "&code_challenge_method=S256&code_challenge=" + Challenge(verifier);

    /// <summary>Reads the query of the request line the browser sends back after sign-in.</summary>
    public static Dictionary<string, string> CallbackValues(string requestLine)
    {
        var values = new Dictionary<string, string>();
        var parts = requestLine.Split(' ');
        if (parts.Length < 2 || !parts[1].StartsWith("/callback?")) return values;
        foreach (var pair in parts[1]["/callback?".Length..].Split('&'))
        {
            var split = pair.Split('=', 2);
            if (split.Length == 2) values[split[0]] = Uri.UnescapeDataString(split[1]);
        }
        return values;
    }

    /// <summary>Opens Spotify's sign-in page in the browser and waits for the answer on this PC only.</summary>
    public async Task Connect(Action<string> openBrowser, CancellationToken cancel = default)
    {
        var clientId = _clientId();
        if (!LooksLikeClientId(clientId)) throw new SpotifyProblem("That Client ID does not look right. It is 32 letters and numbers.");
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));
        var listener = new TcpListener(IPAddress.Loopback, new Uri(RedirectUri).Port);
        try { listener.Start(); }
        catch (SocketException) { throw new SpotifyProblem("Another program is using the sign-in port. Close it and try again."); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            openBrowser(AuthorizeUrl(clientId, verifier, state));
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(limit.Token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                var values = CallbackValues(await reader.ReadLineAsync(limit.Token) ?? "");
                var ours = values.GetValueOrDefault("state") == state;
                var body = ours && values.ContainsKey("code") ? "Connected. You can close this tab and go back to STXCORE." : "STXCORE was not connected.";
                var reply = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
                await stream.WriteAsync(reply, limit.Token);
                if (!ours) continue; // not the page we opened
                if (!values.TryGetValue("code", out var code)) throw new SpotifyProblem("Sign-in was cancelled.");
                await Token(new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri, ["client_id"] = clientId, ["code_verifier"] = verifier });
                return;
            }
        }
        catch (OperationCanceledException) { throw new SpotifyProblem("Sign-in was not finished in time."); }
        finally { listener.Stop(); }
    }

    private async Task Token(Dictionary<string, string> form)
    {
        using var response = await Http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new SpotifyProblem("Spotify refused the sign-in. Check the Client ID and redirect address, then connect again.");
        using var json = JsonDocument.Parse(text);
        _access = json.RootElement.GetProperty("access_token").GetString()!;
        _expires = DateTime.UtcNow.AddSeconds(json.RootElement.GetProperty("expires_in").GetInt32() - 60);
        if (json.RootElement.TryGetProperty("refresh_token", out var refresh) && refresh.GetString() is { Length: > 0 } token)
            File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
    }

    private async Task<string> Access()
    {
        if (_access.Length > 0 && DateTime.UtcNow < _expires) return _access;
        if (!Connected) throw new SpotifyProblem("Connect Spotify on the Overlays page first.");
        string refresh;
        try { refresh = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or IOException) { throw new SpotifyProblem("Connect Spotify again on the Overlays page."); }
        await Token(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refresh, ["client_id"] = _clientId() });
        return _access;
    }

    private async Task<(HttpStatusCode Status, string Body)> Call(HttpMethod method, string path, string? json = null)
    {
        using var request = new HttpRequestMessage(method, "https://api.spotify.com/v1/" + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await Access());
        if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string Explain(HttpStatusCode status) => (int)status switch
    {
        401 => "Connect Spotify again on the Overlays page.",
        403 => "Spotify refused. This needs Premium on the account that made the Client ID.",
        429 => "Spotify is busy. Try again in a moment.",
        _ => $"Spotify did not answer properly ({(int)status})."
    };

    public static List<Song> ParseSongs(string json)
    {
        using var document = JsonDocument.Parse(json);
        var songs = new List<Song>();
        foreach (var item in document.RootElement.GetProperty("tracks").GetProperty("items").EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var artists = item.GetProperty("artists").EnumerateArray().Select(a => a.GetProperty("name").GetString());
            songs.Add(new Song(item.GetProperty("name").GetString() ?? "", string.Join(", ", artists), item.GetProperty("uri").GetString() ?? ""));
        }
        return songs;
    }

    public async Task<List<Song>> Search(string query)
    {
        var (status, body) = await Call(HttpMethod.Get, "search?type=track&limit=5&q=" + Uri.EscapeDataString(query.Trim()));
        return status == HttpStatusCode.OK ? ParseSongs(body) : throw new SpotifyProblem(Explain(status));
    }

    /// <summary>The device already playing, otherwise this kind of PC, otherwise whatever Spotify lists.</summary>
    public static string? PickDevice(string json)
    {
        using var document = JsonDocument.Parse(json);
        var devices = document.RootElement.GetProperty("devices").EnumerateArray()
            .Where(d => d.GetProperty("id").ValueKind == JsonValueKind.String).ToList();
        var best = devices.OrderByDescending(d => d.GetProperty("is_active").GetBoolean())
            .ThenByDescending(d => d.GetProperty("type").GetString() == "Computer").FirstOrDefault();
        return best.ValueKind == JsonValueKind.Object ? best.GetProperty("id").GetString() : null;
    }

    public async Task Play(Song song)
    {
        var (status, body) = await Call(HttpMethod.Get, "me/player/devices");
        if (status != HttpStatusCode.OK) throw new SpotifyProblem(Explain(status));
        var device = PickDevice(body) ?? throw new SpotifyProblem("Start Spotify once so it is running in the background, then try again.");
        (status, _) = await Call(HttpMethod.Put, "me/player/play?device_id=" + Uri.EscapeDataString(device),
            JsonSerializer.Serialize(new { uris = new[] { song.Uri } }));
        if ((int)status >= 300) throw new SpotifyProblem(Explain(status));
    }
}
