using System.Net.Http;
using System.Text.Json;

namespace Blackbox.Core;

/// <summary>What one game changes while it runs. Empty and -2 mean "leave it as I have it".</summary>
public sealed class GameSetting
{
    public const int KeepCrosshair = -2, NoCrosshair = -1;
    public string Display { get; set; } = "";
    public int Crosshair { get; set; } = KeepCrosshair;
}

public sealed record EndedSession(string Key, string Title, DateTime Started, TimeSpan Played);

/// <summary>Notices when a game has really closed, not just blinked out while a launcher restarted it.</summary>
public sealed class SessionWatch
{
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, (string Title, DateTime Started, DateTime LastSeen)> _open = [];

    public bool Waiting => _open.Count > 0;

    public List<EndedSession> Update(IEnumerable<(string Key, string Title)> running, DateTime now)
    {
        var seen = new HashSet<string>();
        foreach (var (key, title) in running)
        {
            seen.Add(key);
            _open[key] = _open.TryGetValue(key, out var s) ? (title, s.Started, now) : (title, now, now);
        }
        var ended = new List<EndedSession>();
        foreach (var (key, s) in _open.ToList())
        {
            if (seen.Contains(key) || now - s.LastSeen < Grace) continue;
            _open.Remove(key);
            ended.Add(new EndedSession(key, s.Title, s.Started, s.LastSeen - s.Started));
        }
        return ended;
    }
}

public static class ReleaseNotes
{
    /// <summary>The notes people care about: without the line about which file to download.</summary>
    public static string Tidy(string body) => string.Join("\n", body.Replace("\r", "").Split('\n')
        .Where(l => !l.StartsWith("Download STXCORE-Setup") && !l.Contains("BLACKBOX-Setup.exe is the same"))).Trim();

    /// <summary>Releases newer than the one last seen, up to the running one, newest first.</summary>
    public static List<(Version Version, string Notes)> Since(string json, string seen, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var running = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        var after = Version.TryParse(seen, out var v) ? v : null;
        var list = new List<(Version, string)>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)) continue;
            var wanted = after == null ? version == running : version > after && version <= running;
            var notes = Tidy(release.GetProperty("body").GetString() ?? "");
            if (wanted && notes.Length > 0 && !notes.StartsWith("No changes")) list.Add((version, notes));
        }
        return list.OrderByDescending(r => r.Item1).Take(5).ToList();
    }

    public static async Task<List<(Version Version, string Notes)>> Fetch(string repo, string seen)
    {
        if (!Updater.ValidRepo(repo)) return [];
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("STXCORE-App");
        return Since(await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases?per_page=30"), seen, Updater.Current);
    }
}
