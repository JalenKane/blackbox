using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Blackbox.Core;

public sealed record LyricLine(TimeSpan At, string Text);

/// <summary>
/// Time-synced lyrics from LRCLIB (lrclib.net), a free community database. Only the song's title,
/// artist and length are sent, and only while the lyrics option is on. Nothing is saved to disk.
/// </summary>
public static class Lyrics
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly Dictionary<string, IReadOnlyList<LyricLine>> Cache = [];

    public static List<LyricLine> Parse(string lrc)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var stamps = Regex.Matches(raw, @"\[(\d{1,3}):(\d{2}(?:\.\d{1,3})?)\]");
            if (stamps.Count == 0) continue;
            var text = raw[(stamps[^1].Index + stamps[^1].Length)..].Trim();
            foreach (Match m in stamps)
                lines.Add(new(TimeSpan.FromMinutes(int.Parse(m.Groups[1].Value)) +
                    TimeSpan.FromSeconds(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)), text));
        }
        return lines.OrderBy(l => l.At).ToList();
    }

    /// <summary>Index of the line being sung, or -1 before the first one.</summary>
    public static int IndexAt(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        var index = -1;
        while (index + 1 < lines.Count && lines[index + 1].At <= position) index++;
        return index;
    }

    /// <summary>Video titles carry extras that lyric databases do not.</summary>
    public static (string Title, string Artist) Clean(string title, string artist)
    {
        title = Regex.Replace(title, @"\s*[\(\[][^\)\]]*(official|video|audio|lyric|visuali[sz]er|remaster|4k|hd)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase).Trim();
        artist = Regex.Replace(artist, @"\s*-\s*Topic$|VEVO$", "", RegexOptions.IgnoreCase).Trim();
        var dash = title.IndexOf(" - ", StringComparison.Ordinal);
        // "Artist - Song" uploads: trust the title over the channel name.
        if (dash > 0 && (artist.Length == 0 || Game.Normalize(title[..dash]).Contains(Game.Normalize(artist)) || Game.Normalize(artist).Contains(Game.Normalize(title[..dash]))))
            (artist, title) = (title[..dash].Trim(), title[(dash + 3)..].Trim());
        return (title, artist);
    }

    /// <returns>Empty when the song has no synced lyrics; null if the service could not be reached.</returns>
    public static async Task<IReadOnlyList<LyricLine>?> Fetch(string title, string artist, TimeSpan length)
    {
        (title, artist) = Clean(title, artist);
        var key = $"{title}|{artist}|{(int)length.TotalSeconds}";
        if (Cache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var url = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var result = Pick(doc.RootElement, length);
            if (Cache.Count > 200) Cache.Clear();
            return Cache[key] = result;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The synced version whose length is closest; a different edit would drift out of time.</summary>
    public static IReadOnlyList<LyricLine> Pick(JsonElement results, TimeSpan length)
    {
        var best = results.EnumerateArray()
            .Select(r => (
                Text: r.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null,
                Off: r.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number && length > TimeSpan.Zero
                    ? Math.Abs(d.GetDouble() - length.TotalSeconds) : 0))
            .Where(r => !string.IsNullOrWhiteSpace(r.Text) && r.Off <= 5)
            .OrderBy(r => r.Off).FirstOrDefault();
        return best.Text == null ? [] : Parse(best.Text);
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BLACKBOX-App/2.8");
        return http;
    }
}
