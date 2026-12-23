using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace Blackbox.Core;

public static class AppPaths
{
    public static string Data => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BLACKBOX");
    public static string Logs => Path.Combine(Data, "logs");
    public static string LogFile => Path.Combine(Logs, "blackbox.log");
}

public static class Log
{
    private static readonly object Gate = new();
    public static void Info(string m) => Write("INFO ", m);
    public static void Warn(string m) => Write("WARN ", m);
    public static void Error(string m) => Write("ERROR", m);

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Logs);
                var file = AppPaths.LogFile;
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Move(file, file + ".1", true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public static string Tail(int lines)
    {
        var text = Win.ReadShared(AppPaths.LogFile) ?? "";
        return string.Join(Environment.NewLine, text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(lines));
    }
}

/// <summary>The file a person sends when something is wrong.</summary>
public static class ProblemReport
{
    /// <summary>Takes this PC's account and computer names out of the text.</summary>
    public static string Scrub(string text, string profileFolder, string userName, string machineName)
    {
        if (profileFolder.Length > 3) text = text.Replace(profileFolder, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
            .Replace(profileFolder.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        foreach (var (word, instead) in new[] { (machineName, "<pc>"), (userName, "<user>") })
            if (word.Length >= 3) text = System.Text.RegularExpressions.Regex.Replace(text, $@"(?<![A-Za-z0-9]){System.Text.RegularExpressions.Regex.Escape(word)}(?![A-Za-z0-9])", instead, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return text;
    }

    public static string Make(string checks) => Scrub(
        $"STXCORE {Updater.Current} on Windows {Environment.OSVersion.Version}, {DateTime.Now:yyyy-MM-dd HH:mm}\r\n\r\n{checks}\r\n\r\nLog:\r\n{Log.Tail(500)}\r\n",
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);
}

public enum OverlayPosition { TopLeft, TopCenter, TopRight, CenterLeft, CenterRight, BottomLeft, BottomCenter, BottomRight }
public enum OverlayDetail { FpsOnly, Everything }

public static class OverlayLayout
{
    /// <summary>Top-left corner for a readout of the given size, kept just inside the screen edges.</summary>
    public static (double X, double Y) Place(OverlayPosition p, double screenW, double screenH, double w, double h, double margin = 12)
    {
        var x = p is OverlayPosition.TopLeft or OverlayPosition.CenterLeft or OverlayPosition.BottomLeft ? margin
            : p is OverlayPosition.TopCenter or OverlayPosition.BottomCenter ? (screenW - w) / 2 : screenW - w - margin;
        var y = p is OverlayPosition.TopLeft or OverlayPosition.TopCenter or OverlayPosition.TopRight ? margin
            : p is OverlayPosition.CenterLeft or OverlayPosition.CenterRight ? (screenH - h) / 2 : screenH - h - margin;
        return (x, y);
    }
}

/// <summary>Set by the hide-overlays shortcut. Saved in AppSettings.OverlaysHidden, so it lasts through a restart.</summary>
public static class OverlayState
{
    public static bool Hidden { get; set; }
}

/// <summary>Rules for a system-wide shortcut. Modifier bits are Windows': 1 Alt, 2 Ctrl, 4 Shift, 8 Windows.</summary>
public static class Shortcut
{
    /// <returns>Why the combination cannot be used, or null if it can.</returns>
    /// <summary>Any key or combination is allowed, apart from the ones Windows needs.</summary>
    public static string? Problem(uint modifiers, uint key)
    {
        if (key is 0 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5) return "Press a key as well.";
        var (alt, ctrl, win) = ((modifiers & 1) != 0, (modifiers & 2) != 0, (modifiers & 8) != 0);
        if (key == 0x1B && modifiers == 0) return "Esc is used to cancel.";
        if (alt && key is 0x73 or 0x09 or 0x1B || ctrl && key == 0x1B || ctrl && alt && key == 0x2E || win && key == 'L')
            return "Windows needs that one.";
        return null;
    }

    public static string Describe(uint modifiers, string keyName)
    {
        var parts = new List<string>();
        if ((modifiers & 2) != 0) parts.Add("Ctrl");
        if ((modifiers & 1) != 0) parts.Add("Alt");
        if ((modifiers & 4) != 0) parts.Add("Shift");
        if ((modifiers & 8) != 0) parts.Add("Win");
        parts.Add(keyName);
        return string.Join("+", parts);
    }
}

public static class MusicTime
{
    public static string Format(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}

public sealed class AppSettings
{
    public bool BackgroundOnClose { get; set; } = true;
    public bool Overlay { get; set; }
    public bool MusicOverlay { get; set; }
    public string SpotifyClientId { get; set; } = "";
    public bool ShareGame { get; set; } = true;
    public bool FriendAlerts { get; set; } = true;
    /// <summary>The popup and bell for a new message.</summary>
    public bool MessageAlerts { get; set; } = true;
    /// <summary>What friends see after your name while you type: "boink is ...".</summary>
    public string TypingWord { get; set; } = "typing";
    /// <summary>"" (online), "dnd", "sleep" or "invisible".</summary>
    public string StatusMode { get; set; } = "";
    public bool TourSeen { get; set; }
    public bool SetupSeen { get; set; }
    public bool ButtonSounds { get; set; } = true;
    public bool PhoneLaunch { get; set; } = true;
    public bool ClipMic { get; set; }
    /// <summary>Windows' name for the screen that is recorded; empty for the main one.</summary>
    public string ClipScreen { get; set; } = "";
    /// <summary>Calls: the devices by name ("" is the Windows default) and levels in percent.</summary>
    public string CallMic { get; set; } = "";
    public string CallSpeaker { get; set; } = "";
    public int CallIsolation { get; set; } = 70;
    public int CallSensitivity { get; set; } = 65;
    public int CallVolume { get; set; } = 100;
    public bool CallShareSound { get; set; }
    public bool CallOverlay { get; set; } = true;
    public bool PadShortcutsOn { get; set; }
    public Controllers.Pad PadShortcutHold { get; set; } = Controllers.Pad.Guide;
    /// <summary>Only the shortcuts changed from their usual buttons.</summary>
    public Dictionary<string, Controllers.Pad> PadShortcutButtons { get; set; } = [];
    public bool ProfileBackup { get; set; } = true;
    /// <summary>True once this PC has looked at what the account holds; nothing is uploaded before that.</summary>
    public bool ProfilesSynced { get; set; }
    public bool DeadzoneOn { get; set; }
    public bool DeadzoneOnlyInGame { get; set; }
    public OverlayPosition DeadzonePosition { get; set; } = OverlayPosition.TopRight;
    /// <summary>True once it has been dragged somewhere of its own.</summary>
    public bool DeadzoneCustom { get; set; }
    public double DeadzoneX { get; set; }
    public double DeadzoneY { get; set; }
    public double DeadzoneScale { get; set; } = 1;
    /// <summary>0 both sticks, 1 the left one, 2 the right one.</summary>
    public int DeadzoneSticks { get; set; }
    public Dictionary<string, GameSetting> GameSettings { get; set; } = [];
    public bool GameSummary { get; set; } = true;
    /// <summary>Apps opened when a game starts: per game key, and for all of them.</summary>
    public Dictionary<string, List<string>> GameApps { get; set; } = [];
    public List<string> EveryGameApps { get; set; } = [];
    public string SeenVersion { get; set; } = "";
    public List<SoundEntry> Sounds { get; set; } = [];
    public bool DisplayOn { get; set; }
    public string DisplayPreset { get; set; } = "Normal";
    public DisplayColors Display { get; set; } = new();
    public uint PlayModifiers { get; set; } = 3;
    public uint PlayKey { get; set; } = 'P';
    public uint NextModifiers { get; set; } = 3;
    public uint NextKey { get; set; } = 'N';
    public uint PreviousModifiers { get; set; } = 3;
    public uint PreviousKey { get; set; } = 'B';
    public List<VolumePreset> VolumePresets { get; set; } = [];
    public double VolumeRampSeconds { get; set; } = 2;
    public double SoundVolume { get; set; } = 0.7;
    // Ctrl+Alt+Page Up / Page Down (not the arrows: some graphics drivers rotate the screen with those)
    public uint VolumeUpModifiers { get; set; } = 3;
    public uint VolumeUpKey { get; set; } = 0x21;
    public uint VolumeDownModifiers { get; set; } = 3;
    public uint VolumeDownKey { get; set; } = 0x22;
    public bool CrosshairOn { get; set; }
    public bool CrosshairOnlyInGame { get; set; }
    public List<CrosshairStyle> Crosshairs { get; set; } = [];
    public int CrosshairSelected { get; set; }
    public uint HideModifiers { get; set; } = 3;
    public uint HideKey { get; set; } = 'H';
    public bool OverlaysHidden { get; set; }
    public uint ShotModifiers { get; set; } = 3;
    public uint ShotKey { get; set; } = 'S';
    public uint StopModifiers { get; set; } = 3;
    public uint StopKey { get; set; } = 0x23;
    public uint ClipModifiers { get; set; } = 3;
    public uint ClipKey { get; set; } = 'C';
    public bool VoiceClip { get; set; }
    public bool ClipChime { get; set; } = true;
    public bool MusicLyrics { get; set; }
    public int ClipSeconds { get; set; } = 30;
    public int ClipFps { get; set; } = 60;
    public ClipResolution ClipResolution { get; set; } = ClipResolution.Screen;
    public ClipQuality ClipQuality { get; set; } = ClipQuality.High;
    public bool ClipAudio { get; set; } = true;
    public bool ClipAutoRecord { get; set; }
    public string CaptureFolder { get; set; } = "";
    public OverlayPosition MusicPosition { get; set; } = OverlayPosition.TopRight;
    public OverlayPosition OverlayPosition { get; set; } = OverlayPosition.TopLeft;
    public OverlayDetail OverlayDetail { get; set; } = OverlayDetail.Everything;
    public const string OfficialRepo = "JalenKane/blackbox";
    /// <summary>GitHub "owner/name" that publishes STXCORE releases. Checked only when the button is pressed.</summary>
    public string UpdateRepo { get; set; } = OfficialRepo;

    private static string FilePath => Path.Combine(AppPaths.Data, "app.json");

    public static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return Parse(File.ReadAllText(FilePath)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log.Warn("Settings unreadable: " + e.Message); }
        return new();
    }

    public static AppSettings Parse(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new();
        if (string.IsNullOrWhiteSpace(settings.UpdateRepo)) settings.UpdateRepo = OfficialRepo; // earlier versions saved it empty
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Settings not saved: " + e.Message); }
    }
}

public static class Startup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Run); return k?.GetValue("BLACKBOX") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Run);
            if (value) k.SetValue("BLACKBOX", $"\"{Environment.ProcessPath}\" --background");
            else k.DeleteValue("BLACKBOX", false);
        }
    }
}

public static class Backup
{
    private static readonly string[] Files = ["app.json", "controller.json", "stats.json", "saved-games.json", "custom-games.json"];

    public static void Create(string zip, string? data = null)
    {
        data ??= AppPaths.Data;
        File.Delete(zip);
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var name in Files)
            if (File.Exists(Path.Combine(data, name))) archive.CreateEntryFromFile(Path.Combine(data, name), name);
    }

    /// <summary>Validates everything before changing anything, and keeps what it replaces.</summary>
    public static int Restore(string zip, string? data = null)
    {
        data ??= AppPaths.Data;
        var pending = new List<(string Name, byte[] Bytes)>();
        using (var archive = ZipFile.OpenRead(zip))
            foreach (var entry in archive.Entries)
            {
                if (!Files.Contains(entry.FullName)) continue; // never write anything else
                if (entry.Length > 5_000_000) throw new InvalidDataException("The backup contains an unexpectedly large file.");
                using var memory = new MemoryStream();
                using (var s = entry.Open()) s.CopyTo(memory);
                var bytes = memory.ToArray();
                try { using var _ = JsonDocument.Parse(bytes); }
                catch (JsonException) { throw new InvalidDataException($"{entry.FullName} in the backup is damaged."); }
                pending.Add((entry.FullName, bytes));
            }
        if (pending.Count == 0) throw new InvalidDataException("That file is not a STXCORE backup.");
        Directory.CreateDirectory(data);
        foreach (var (name, bytes) in pending)
        {
            var target = Path.Combine(data, name);
            if (File.Exists(target)) File.Copy(target, target + ".before-restore", true);
            File.WriteAllBytes(target, bytes);
        }
        return pending.Count;
    }
}

public sealed record UpdateInfo(Version Version, string Url, string? Sha256);

public static class Updater
{
    public static Version Current => System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0);

    public static bool ValidRepo(string repo) => System.Text.RegularExpressions.Regex.IsMatch(repo, @"^[\w.-]+/[\w.-]+$") && !repo.Contains("..");

    public static async Task<UpdateInfo?> Check(string repo)
    {
        if (!ValidRepo(repo)) return null;
        using var http = Client();
        // A small file with each release says which is newest. Unlike GitHub's API it has no hourly limit,
        // which a few restarts and other programs on the same connection could use up.
        using (var latest = await http.GetAsync($"https://github.com/{repo}/releases/latest/download/latest.txt"))
        {
            if (latest.IsSuccessStatusCode) return ParseLatest(await latest.Content.ReadAsStringAsync(), repo, Current);
            if (latest.StatusCode != System.Net.HttpStatusCode.NotFound) latest.EnsureSuccessStatusCode();
        }
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest"));
        return Parse(doc.RootElement, repo, Current);
    }

    /// <param name="text">The version and the installer's SHA-256, separated by a space.</param>
    public static UpdateInfo? ParseLatest(string text, string repo, Version current)
    {
        if (text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is not [var number, var hash]
            || !System.Text.RegularExpressions.Regex.IsMatch(number, @"^\d+\.\d+\.\d+$") || !System.Text.RegularExpressions.Regex.IsMatch(hash, "^[0-9a-f]{64}$")) return null;
        var version = Version.Parse(number);
        return version <= current ? null : new(version, $"https://github.com/{repo}/releases/download/v{number}/BLACKBOX-Setup.exe", hash);
    }

    public static UpdateInfo? Parse(JsonElement release, string repo, Version current)
    {
        if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version) || version <= current) return null;
        foreach (var a in release.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != "BLACKBOX-Setup.exe") continue;
            var url = a.GetProperty("browser_download_url").GetString()!;
            var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (!url.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase)) return null;
            return new(version, url, digest?.StartsWith("sha256:") == true ? digest[7..] : null);
        }
        return null;
    }

    /// <summary>Only runs a download whose checksum matches the one GitHub published.</summary>
    public static async Task Install(UpdateInfo update, IProgress<double>? progress = null)
    {
        if (update.Sha256 == null) throw new InvalidDataException("The release has no checksum, so it was not installed.");
        using var http = Client();
        using var response = await http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        using var memory = new MemoryStream();
        await using (var from = await response.Content.ReadAsStreamAsync())
            await Copy(from, memory, response.Content.Headers.ContentLength, progress);
        var bytes = memory.ToArray();
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download did not match its checksum.");
        var file = Path.Combine(Directory.CreateTempSubdirectory("blackbox-update-").FullName, "BLACKBOX-Setup.exe");
        await File.WriteAllBytesAsync(file, bytes);
        var setup = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        // The installer reopens STXCORE itself. If it could not (it was cancelled, or hit a problem), this brings the app back
        // once the installer is done, so an update never leaves people with a closed app.
        try
        {
            if (setup != null && Environment.ProcessPath is { } app && Path.GetFileName(app).Equals("BLACKBOX.exe", StringComparison.OrdinalIgnoreCase))
            {
                var script = $"Wait-Process -Id {setup.Id} -ErrorAction SilentlyContinue; Start-Sleep -Seconds 3; if (-not (Get-Process BLACKBOX -ErrorAction SilentlyContinue)) {{ Start-Process -FilePath '{app.Replace("'", "''")}' }}";
                Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -WindowStyle Hidden -Command \"{script}\"") { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
            }
        }
        catch (Exception e) { Log.Warn("Relaunch helper: " + e.Message); }
        setup?.Dispose();
    }

    /// <summary>Copies a download, reporting how much of it has arrived, from 0 to 1.</summary>
    public static async Task Copy(Stream from, Stream to, long? total, IProgress<double>? progress)
    {
        var buffer = new byte[128 * 1024];
        long done = 0;
        var reported = -1;
        int read;
        while (true)
        {
            // a connection that goes quiet counts as failed, rather than sitting at one number for ever
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            if ((read = await from.ReadAsync(buffer, limit.Token)) == 0) break;
            await to.WriteAsync(buffer.AsMemory(0, read));
            done += read;
            if (total is not > 0) continue;
            var percent = (int)(done * 100 / total.Value);
            if (percent == reported) continue;
            reported = percent;
            progress?.Report(Math.Min(1.0, (double)done / total.Value));
        }
        if (total is > 0 && done < total) throw new IOException("The download stopped early.");
    }

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("STXCORE-App");
        return http;
    }
}

public enum CheckState { Good, Warning, Problem }
public sealed record Check(string Name, CheckState State, string Detail);

public static class SystemChecks
{
    public static List<Check> Run(IReadOnlyList<Controllers.Device> devices)
    {
        var list = new List<Check>();
        void Add(string n, CheckState s, string d) => list.Add(new(n, s, d));

        Add("Windows", Environment.OSVersion.Version.Build >= 19041 ? CheckState.Good : CheckState.Warning, $"Build {Environment.OSVersion.Version.Build}");
        Add(".NET runtime", CheckState.Good, Environment.Version.ToString());
        using (var vigem = new Controllers.VigemBackend())
            Add("Virtual controller driver (ViGEmBus)", vigem.Available ? CheckState.Good : CheckState.Problem,
                vigem.Available ? "Installed" : "Missing. Set it up in Controller Studio → Settings.");
        Add("Device hiding driver (HidHide)", Controllers.HidHide.Cli() != null ? CheckState.Good : CheckState.Warning,
            Controllers.HidHide.Cli() != null ? "Installed" : "Missing. Games may receive double input.");
        if (devices.Count == 0) Add("Controller", CheckState.Warning, "None connected");
        foreach (var d in devices)
        {
            var attached = Controllers.HidHide.Cli() == null || d.InstanceIds.All(Controllers.HidHide.IsAttached);
            Add(d.Name, attached ? CheckState.Good : CheckState.Warning,
                attached ? $"{d.Connection}" : "Unplug and reconnect it once so HidHide can hide it.");
        }
        var gpu = new Sensors().Read();
        Add("GPU sensors", gpu.GpuName != null ? CheckState.Good : CheckState.Warning, gpu.GpuName ?? "Only NVIDIA cards are supported.");
        using (var frames = new FrameMonitor())
        {
            var ok = frames.Start();
            Add("Frame timing (FPS)", ok ? CheckState.Good : CheckState.Warning, ok ? "Available" : frames.Problem);
        }
        Add("CPU temperature", CheckState.Warning, "Not available: it needs a low-level driver that anti-cheat software can block.");
        foreach (var warning in Controllers.Compatibility.Warnings()) Add("Possible conflict", CheckState.Warning, warning);
        foreach (var p in new GameLibrary().Providers.Where(x => x.Platform != Platform.Custom))
        {
            var l = p.Find();
            Add(Game.PlatformName(p.Platform), l.Installed ? CheckState.Good : CheckState.Warning, l.Installed ? "Found" : "Not installed");
        }
        return list;
    }

    /// <summary>Plain-text report. User folder names are removed so it is safe to share.</summary>
    public static string Report(IEnumerable<Check> checks)
    {
        var text = "STXCORE diagnostics " + DateTime.Now.ToString("g") + "\n\n"
                   + string.Join("\n", checks.Select(c => $"[{c.State}] {c.Name}: {c.Detail}")) + "\n\nRecent log:\n" + Log.Tail(100);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }
}
