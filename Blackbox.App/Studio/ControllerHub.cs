using System.Windows.Threading;
using Blackbox.Core;
using Blackbox.Core.Controllers;

namespace Blackbox.App.Studio;

/// <summary>Connects the engine, profile store and game library on the UI thread.</summary>
public sealed class ControllerHub : IDisposable
{
    public ProfileStore Store { get; } = new();
    public ControllerEngine Engine { get; } = new();
    public ProfileSession Session { get; }

    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    private IReadOnlyList<Game> _games = [];
    private bool _scanning;

    public event Action? Changed;
    /// <summary>Running library games and their process ids, every couple of seconds.</summary>
    public event Action<IReadOnlyList<(string Key, string Title)>, IReadOnlyList<int>>? GamesRunning;
    public event Action? DevicesChanged;

    public ControllerHub(Dispatcher ui)
    {
        _ui = ui;
        Session = new ProfileSession(Store, p =>
        {
            Engine.OutputType = Store.Config.VirtualType;
            Engine.DefaultLight = Store.Default.LightBar;
            Engine.Activate(p, Store.Config.HidePhysical);
        });
        Session.GameActivated += (title, profile) => Notify("Controller profile activated", $"{profile.Name} for {title}");
        Engine.DeviceChanged += (d, connected) => _ui.BeginInvoke(() =>
        {
            Notify(connected ? "Controller connected" : "Controller disconnected", d.Name);
            DevicesChanged?.Invoke();
        });
        Engine.StatusChanged += s => _ui.BeginInvoke(() =>
        {
            if (s.ProfileName != null && !s.VirtualActive && s.Message.Contains("NOT applied")) Notify("Profile not fully applied", s.Message);
            Changed?.Invoke();
        });
        _watch.Tick += async (_, _) => await CheckGames();
    }

    public void Start()
    {
        Engine.Start();
        Session.Reapply();
        _watch.Start();
    }

    public event Action? GamesChanged;

    public void SetGames(IReadOnlyList<Game> games)
    {
        var before = string.Join('|', InstalledGames().Select(g => g.Key));
        _games = games;
        if (before != string.Join('|', InstalledGames().Select(g => g.Key))) GamesChanged?.Invoke();
    }

    public IEnumerable<(string Key, string Title)> InstalledGames() =>
        _games.Where(g => g.Install == InstallState.Installed).OrderBy(g => g.Title).Select(g => (g.Key, g.Title));

    public string Title(string key) => _games.FirstOrDefault(g => g.Key == key)?.Title ?? key;

    public void Save()
    {
        try { Store.Save(); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { Notify("Settings not saved", e.Message); }
        // Edits take effect immediately on whatever is live.
        Session.Reapply();
        Changed?.Invoke();
    }

    public void Launching(Game game) => Session.Launching(game.Key, game.Title, DateTime.UtcNow);

    private async Task CheckGames()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var games = _games;
            var (running, ids) = await Task.Run(() =>
            {
                var processes = RunningGames.Processes();
                var found = RunningGames.Find(games, processes.Select(p => p.Path).ToList());
                return (found, RunningGames.IdsFor(games, found, processes));
            });
            GamesRunning?.Invoke(running, ids);
            var before = Session.GameKey;
            Session.Tick(running, DateTime.UtcNow);
            if (before != Session.GameKey) Changed?.Invoke();
        }
        finally { _scanning = false; }
    }

    private void Notify(string title, string message)
    {
        if (Store.Config.Notifications) Toast.Show(title, message);
    }

    public void Dispose()
    {
        _watch.Stop();
        Toast.Close();
        Engine.Dispose();
        HidHide.Restore();
    }
}
