namespace Blackbox.Core;

/// <summary>
/// Background refresh. File watchers do the work; a slow timer covers registry-only launchers.
/// The fast timer runs only while something is downloading or the user just asked for an install.
/// </summary>
public sealed class LibraryMonitor : IDisposable
{
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(60), Active = TimeSpan.FromSeconds(5);
    private readonly GameLibrary _library;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Timer _timer;
    private readonly SemaphoreSlim _scanning = new(1, 1);
    private DateTime _boostUntil;
    private HashSet<Platform> _running = [];
    private volatile bool _disposed;

    public event Action<List<Game>, HashSet<Platform>>? Refreshed;

    public LibraryMonitor(GameLibrary library)
    {
        _library = library;
        _timer = new Timer(_ => Scan(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        foreach (var (dir, filter, recursive) in _library.Providers.SelectMany(p => p.Watch()))
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var w = new FileSystemWatcher(dir, filter) { IncludeSubdirectories = recursive };
                w.Created += OnChange; w.Changed += OnChange; w.Deleted += OnChange; w.Renamed += OnChange;
                w.Error += (_, _) => RefreshSoon();
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        RefreshSoon(0);
    }

    private void OnChange(object sender, FileSystemEventArgs e) => RefreshSoon();

    public void RefreshSoon(int delayMs = 1500)
    {
        if (!_disposed) _timer.Change(delayMs, Timeout.Infinite);
    }

    /// <summary>Poll quickly for a while after handing the user over to a launcher.</summary>
    public void Boost()
    {
        _boostUntil = DateTime.UtcNow.AddMinutes(10);
        RefreshSoon(3000);
    }

    private void Scan()
    {
        if (_disposed || !_scanning.Wait(0)) { RefreshSoon(); return; }
        var next = Idle;
        try
        {
            _running = _library.Providers.Where(p => Win.IsRunning(p.Find().ProcessNames)).Select(p => p.Platform).ToHashSet();
            var games = _library.Scan();
            if (DateTime.UtcNow < _boostUntil || games.Any(g => g.Install == InstallState.Installing || g.Update == UpdateState.Updating))
                next = Active;
            if (!_disposed) Refreshed?.Invoke(games, _running);
        }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
        finally
        {
            _scanning.Release();
            RefreshSoon((int)next.TotalMilliseconds);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var w in _watchers) w.Dispose();
        _timer.Dispose();
    }
}
