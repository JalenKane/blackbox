using System.Text.Json;

namespace Blackbox.Core;

public sealed class PlaySession
{
    public DateTime Started { get; set; }
    public int Seconds { get; set; }
    public double? AvgFps { get; set; }
    public double? LowFps { get; set; }
    public double? AvgCpu { get; set; }
    public double? AvgGpu { get; set; }
    public double? MaxGpuTemp { get; set; }
}

public sealed class GameStats
{
    public string Title { get; set; } = "";
    public long TotalSeconds { get; set; }
    public DateTime? LastPlayed { get; set; }
    public bool Favorite { get; set; }
    public List<PlaySession> Sessions { get; set; } = [];
    /// <summary>Null until the user edits them; suggestions are used meanwhile.</summary>
    public List<string>? Categories { get; set; }
}

/// <summary>Playtime, history and categories. Time is only counted while BLACKBOX is running.</summary>
public sealed class StatsStore
{
    public static readonly string[] AllCategories = ["Competitive", "Story Games", "Multiplayer"];
    private const int KeptSessions = 50;
    private readonly string _file;
    private readonly Dictionary<string, PlaySession> _open = [];
    private readonly Dictionary<string, List<(double? Fps, double? Low, double? Cpu, double? Gpu, double? Temp)>> _samples = [];
    private readonly Dictionary<string, double> _carry = [];
    private DateTime _last, _saved;

    public Dictionary<string, GameStats> Games { get; private set; } = [];

    public StatsStore(string? file = null)
    {
        _file = file ?? Path.Combine(AppPaths.Data, "stats.json");
        try
        {
            if (File.Exists(_file)) Games = JsonSerializer.Deserialize<Dictionary<string, GameStats>>(File.ReadAllText(_file)) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn("Play history could not be read: " + e.Message);
            try { File.Copy(_file, _file + ".bad", true); } catch (IOException) { }
        }
    }

    public GameStats For(string key, string title = "")
    {
        if (!Games.TryGetValue(key, out var s)) Games[key] = s = new GameStats();
        if (title.Length > 0) s.Title = title;
        return s;
    }

    public bool IsFavorite(string key) => Games.TryGetValue(key, out var s) && s.Favorite;

    public void ToggleFavorite(string key, string title)
    {
        var s = For(key, title);
        s.Favorite = !s.Favorite;
        Save();
    }

    public IReadOnlyList<string> Categories(string key, string title)
    {
        if (Games.TryGetValue(key, out var s) && s.Categories != null) return s.Categories;
        var t = Game.Normalize(title);
        if (new[] { "rocketleague", "fortnite", "valorant", "leagueoflegends", "counterstrike", "overwatch", "apexlegends", "rainbowsix", "dota" }.Any(t.Contains))
            return ["Competitive", "Multiplayer"];
        if (new[] { "roblox", "minecraft" }.Any(t.Contains)) return ["Multiplayer"];
        return new[] { "cyberpunk", "witcher", "farcry", "halo" }.Any(t.Contains) ? ["Story Games"] : [];
    }

    public void SetCategory(string key, string title, string category, bool on)
    {
        var list = Categories(key, title).ToList();
        list.Remove(category);
        if (on) list.Add(category);
        For(key, title).Categories = list;
        Save();
    }

    /// <summary>Call every couple of seconds with the games that are running now.</summary>
    public void Tick(IReadOnlyList<(string Key, string Title)> running, DateTime now)
    {
        // A long gap means the PC slept; that is not play time.
        var elapsed = _last == default ? 0 : (now - _last).TotalSeconds;
        if (elapsed is < 0 or > 30) elapsed = 0;
        _last = now;

        foreach (var key in _open.Keys.Where(k => running.All(r => r.Key != k)).ToList()) End(key);
        foreach (var (key, title) in running)
        {
            var game = For(key, title);
            if (!_open.TryGetValue(key, out var session))
            {
                _open[key] = session = new PlaySession { Started = now };
                game.Sessions.Add(session);
                if (game.Sessions.Count > KeptSessions) game.Sessions.RemoveAt(0);
            }
            else
            {
                var total = _carry.GetValueOrDefault(key) + elapsed;
                var whole = (int)total;
                _carry[key] = total - whole;
                session.Seconds += whole;
                game.TotalSeconds += whole;
            }
            game.LastPlayed = now;
        }
        if (running.Count > 0 && (now - _saved).TotalSeconds >= 60) { _saved = now; Save(); }
    }

    public void Sample(string key, double? fps, double? low, double? cpu, double? gpu, double? temp)
    {
        if (!_open.ContainsKey(key)) return;
        if (!_samples.TryGetValue(key, out var list)) _samples[key] = list = [];
        if (list.Count < 20000) list.Add((fps, low, cpu, gpu, temp));
        var s = _open[key];
        static double? Mean(IEnumerable<double?> v) { var a = v.OfType<double>().ToList(); return a.Count == 0 ? null : Math.Round(a.Average(), 1); }
        s.AvgFps = Mean(list.Select(x => x.Fps));
        s.LowFps = Mean(list.Select(x => x.Low));
        s.AvgCpu = Mean(list.Select(x => x.Cpu));
        s.AvgGpu = Mean(list.Select(x => x.Gpu));
        s.MaxGpuTemp = list.Max(x => x.Temp);
    }

    public void EndAll()
    {
        foreach (var key in _open.Keys.ToList()) End(key);
    }

    private void End(string key)
    {
        _open.Remove(key);
        _samples.Remove(key);
        _carry.Remove(key);
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(Games));
            File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Play history not saved: " + e.Message); }
    }

    public static string Format(long seconds) => seconds < 60 ? "under a minute"
        : seconds < 3600 ? $"{seconds / 60} min" : $"{seconds / 3600.0:0.0} h";
}
