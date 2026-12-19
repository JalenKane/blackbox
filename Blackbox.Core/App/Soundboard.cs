using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Blackbox.Core;

/// <summary>A sound on the person's board: a file on this PC and, if they set one, its key.</summary>
public sealed class SoundEntry
{
    public string Name { get; set; } = "";
    public string File { get; set; } = "";
    public uint Modifiers { get; set; }
    public uint Key { get; set; }
}

public sealed record OnlineSound(string Name, string Url);

/// <summary>
/// Searches myinstants.com and saves only the sounds the person picks. Nothing is bundled or copied in bulk.
/// </summary>
public static class Soundboard
{
    public const string Site = "https://www.myinstants.com";
    private const int LargestBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Http = Client();

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("STXCORE-App");
        return http;
    }

    public static string Folder => Path.Combine(AppPaths.Data, "sounds");

    // Each sound on a page is a button: onclick="play('/media/sounds/x.mp3', ...)" title="Play NAME sound"
    private static readonly Regex Button = new(@"onclick=""play\('(/media/sounds/[^']+)',[^""]*""\s+title=""Play ([^""]*?) sound""");

    public static List<OnlineSound> Parse(string html) =>
        Button.Matches(html).Select(m => new OnlineSound(WebUtility.HtmlDecode(m.Groups[2].Value), Site + m.Groups[1].Value))
            .Where(s => IsSoundUrl(s.Url)).DistinctBy(s => s.Url).ToList();

    /// <summary>Only the site's own audio folder, and only audio file names.</summary>
    public static bool IsSoundUrl(string url) =>
        url.StartsWith(Site + "/media/sounds/", StringComparison.Ordinal) && !url.Contains("..")
        && Path.GetExtension(url).ToLowerInvariant() is ".mp3" or ".wav" or ".ogg";

    /// <summary>An empty term gives what is popular right now.</summary>
    public static async Task<List<OnlineSound>> Search(string term) =>
        Parse(await Http.GetStringAsync(term.Trim().Length == 0 ? Site + "/en/index/de/" : Site + "/en/search/?name=" + Uri.EscapeDataString(term.Trim())));

    /// <returns>The saved file.</returns>
    public static async Task<string> Download(OnlineSound sound)
    {
        if (!IsSoundUrl(sound.Url)) throw new InvalidOperationException("That is not a sound from MyInstants.");
        Directory.CreateDirectory(Folder);
        var file = Path.Combine(Folder, Path.GetFileName(new Uri(sound.Url).LocalPath));
        if (System.IO.File.Exists(file)) return file;
        using var response = await Http.GetAsync(sound.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > LargestBytes) throw new InvalidOperationException("That sound is too large.");
        var bytes = await response.Content.ReadAsByteArrayAsync();
        if (bytes.Length > LargestBytes) throw new InvalidOperationException("That sound is too large.");
        await System.IO.File.WriteAllBytesAsync(file, bytes);
        return file;
    }
}
