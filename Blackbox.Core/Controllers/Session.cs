using System.Runtime.InteropServices;

namespace Blackbox.Core.Controllers;

/// <summary>
/// Decides which profile is live. A running game wins over a manual activation;
/// when the game closes, whatever was active before comes back.
/// </summary>
public sealed class ProfileSession
{
    public static readonly TimeSpan LaunchGrace = TimeSpan.FromMinutes(3);

    private readonly ProfileStore _store;
    private readonly Action<Profile?> _apply;
    private (string Key, string Title)? _game;
    private bool _seen;
    private DateTime _launched;
    private string? _manualId;

    public ProfileSession(ProfileStore store, Action<Profile?> apply) => (_store, _apply) = (store, apply);

    public string? GameKey => _game?.Key;
    public string? GameTitle => _game?.Title;
    public string? ManualId => _manualId;
    public Profile? Active => _game is { } g ? _store.ForGame(g.Key)
        : _store.Find(_manualId) ?? (_store.Config.KeepConnected ? _store.Default : null);

    /// <summary>(game title, profile) when a game takes over.</summary>
    public event Action<string, Profile>? GameActivated;

    public void SetManual(string? profileId)
    {
        _manualId = profileId;
        Reapply();
    }

    /// <summary>Call after profiles or assignments change.</summary>
    public void Reapply() => _apply(Active);

    /// <summary>Apply before the game starts so it finds the virtual controller.</summary>
    public void Launching(string key, string title, DateTime now)
    {
        if (!_store.Config.AutoSwitch) return;
        _game = (key, title);
        _seen = false;
        _launched = now;
        _apply(Active);
        GameActivated?.Invoke(title, _store.ForGame(key));
    }

    /// <param name="running">Games whose processes exist right now.</param>
    public void Tick(IReadOnlyList<(string Key, string Title)> running, DateTime now)
    {
        if (!_store.Config.AutoSwitch) { if (_game != null) End(); return; }
        if (_game is { } g)
        {
            if (running.Any(r => r.Key == g.Key)) { _seen = true; return; }
            // gone after being seen, or never appeared in time
            if (_seen || now - _launched > LaunchGrace) End();
            else return;
        }
        if (running.Count > 0)
        {
            _game = running[0];
            _seen = true;
            _apply(Active);
            GameActivated?.Invoke(running[0].Title, _store.ForGame(running[0].Key));
        }
    }

    private void End()
    {
        _game = null;
        _apply(Active);
    }
}

/// <summary>Finds which installed library games are running, by executable folder.</summary>
public static class RunningGames
{
    public static List<(string Key, string Title)> Find(IReadOnlyList<Game> games, IReadOnlyList<string> processPaths)
    {
        var result = new List<(string, string)>();
        foreach (var g in games)
        {
            if (g.Install != InstallState.Installed || string.IsNullOrEmpty(g.InstallDir)) continue;
            var dir = g.InstallDir.TrimEnd('\\', '/') + "\\";
            if (dir.Length < 8) continue; // never treat a drive root as a game
            if (processPaths.Any(p => Belongs(g, dir, p))) result.Add((g.Key, g.Title));
        }
        return result;
    }

    // An added game may sit in a shared folder such as Downloads, so only its own program counts.
    private static bool Belongs(Game g, string dir, string path) => g.Platform == Platform.Custom
        ? path.Equals(g.LaunchData, StringComparison.OrdinalIgnoreCase)
        : path.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && !IsHelper(path);

    private static bool IsHelper(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return new[] { "crash", "report", "updater", "unins", "redist", "setup", "helper" }.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase));
    }

    public static List<int> IdsFor(IReadOnlyList<Game> games, IReadOnlyList<(string Key, string Title)> running, IReadOnlyList<(int Id, string Path)> processes)
    {
        var live = games.Where(g => running.Any(r => r.Key == g.Key)).ToList();
        return processes.Where(p => live.Any(g => Belongs(g, g.InstallDir!.TrimEnd('\\', '/') + "\\", p.Path))).Select(p => p.Id).ToList();
    }

    public static List<(int Id, string Path)> Processes()
    {
        var list = new List<(int, string)>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                // Limited query works for anti-cheat protected games where MainModule is refused.
                var h = OpenProcess(0x1000, false, p.Id);
                if (h == IntPtr.Zero) continue;
                var buffer = new char[1024];
                var size = buffer.Length;
                if (QueryFullProcessImageName(h, 0, buffer, ref size)) list.Add((p.Id, new string(buffer, 0, size)));
                CloseHandle(h);
            }
        }
        return list;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr h, int flags, [Out] char[] name, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}

public static class Compatibility
{
    public static List<string> Warnings(string? gameKey = null)
    {
        var list = new List<string>();
        if (Win.IsRunning("steam"))
            list.Add("Steam is running. If Steam Input is enabled for a controller or game it will translate input too; turn it off for that game to avoid doubled settings.");
        if (Win.IsRunning("DS4Windows")) list.Add("DS4Windows is running and will conflict. Close it while using BLACKBOX profiles.");
        if (Win.IsRunning("reWASDEngine", "reWASD")) list.Add("reWASD is running and may conflict.");
        if (Win.IsRunning("DSX")) list.Add("DSX is running and may conflict.");
        if (gameKey != null && (gameKey.Contains("sugar") || gameKey.Contains("fortnite")))
            list.Add("This online game uses anti-cheat. Virtual controllers are commonly used, but keyboard/mouse bindings from a controller may break its rules; check them first.");
        return list;
    }
}
