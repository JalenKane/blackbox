using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using Microsoft.Win32;

namespace Blackbox.App;

/// <summary>Collects readings once a second while something needs them.</summary>
public sealed class PerformanceService : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Sensors _hardware = new();
    private readonly StatsStore _stats;
    private Overlay? _overlay;
    private IReadOnlyList<(string Key, string Title)> _running = [];

    public FrameMonitor Frames { get; } = new();
    public HardwareSample? Sample { get; private set; }
    public FrameStats? Frame { get; private set; }
    public bool PageVisible { get; set; }
    public AppSettings Settings { get; }
    public event Action? Updated;

    public PerformanceService(StatsStore stats, AppSettings settings)
    {
        (_stats, Settings) = (stats, settings);
        _timer.Tick += (_, _) => Tick();
    }

    public void Start() => _timer.Start();

    public void SetRunning(IReadOnlyList<(string Key, string Title)> running, IReadOnlyList<int> processIds)
    {
        _running = running;
        // Listen for frames only while a game is running.
        if (running.Count > 0) { Frames.Start(); Frames.Watch(processIds); }
        else Frames.Stop();
    }

    private void Tick()
    {
        var needed = PageVisible || _running.Count > 0;
        if (!needed) { _overlay?.Close(); _overlay = null; return; }
        Sample = _hardware.Read();
        Frame = Frames.Read();
        foreach (var (key, _) in _running)
            _stats.Sample(key, Frame?.Fps, Frame?.LowFps, Sample.Cpu, Sample.Gpu, Sample.GpuTemp);

        if (Settings.Overlay && _running.Count > 0)
        {
            if (_overlay == null) { _overlay = new Overlay(); _overlay.Show(); }
            _overlay.Set($"FPS {Frame?.Fps.ToString("0") ?? "–"}  CPU {Sample.Cpu:0}%  GPU {Sample.Gpu?.ToString("0") ?? "–"}% {Sample.GpuTemp?.ToString("0") ?? "–"}°C  RAM {Sample.RamUsedGb:0.0} GB");
        }
        else { _overlay?.Close(); _overlay = null; }
        Updated?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        _overlay?.Close();
        Frames.Dispose();
    }
}

public sealed class FrameGraph : FrameworkElement
{
    private float[] _ms = [];
    public void Update(float[] ms) { _ms = ms; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        var (w, h) = (ActualWidth, ActualHeight);
        dc.DrawRoundedRectangle(Ui.Brush("#0B0D13"), null, new Rect(0, 0, w, h), 10, 10);
        var top = Math.Max(33.4, _ms.Length == 0 ? 0 : _ms.Max());
        foreach (var guide in new[] { 16.7, 33.3 })
            dc.DrawLine(new Pen(Ui.Line, 1), new Point(0, h - guide / top * (h - 8)), new Point(w, h - guide / top * (h - 8)));
        var pen = new Pen(Ui.Accent, 1.5);
        for (var i = 1; i < _ms.Length; i++)
            dc.DrawLine(pen, new Point((i - 1) * w / 239, h - _ms[i - 1] / top * (h - 8)), new Point(i * w / 239, h - _ms[i] / top * (h - 8)));
    }
}

public sealed class PerformancePage : ScrollViewer
{
    public PerformancePage(PerformanceService service, StatsStore stats)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);

        var tiles = new WrapPanel();
        (TextBlock Value, TextBlock Sub) Tile(string name)
        {
            var value = Ui.Label("–", 28, bold: true);
            var sub = Ui.Label(" ", 11, Ui.Dim);
            var card = Ui.Card(Ui.Stack(Ui.Heading(name), value, sub));
            card.Width = 176;
            card.Margin = new Thickness(0, 0, 12, 12);
            tiles.Children.Add(card);
            return (value, sub);
        }
        var fps = Tile("FPS");
        var cpu = Tile("CPU");
        var gpu = Tile("GPU");
        var temp = Tile("GPU temperature");
        var ram = Tile("Memory");
        var graph = new FrameGraph { Height = 130 };
        var frameText = Ui.Label("Frame times appear while a game is running.", 11, Ui.Dim);
        var permission = new ContentControl();

        void BuildPermission()
        {
            var probe = service.Frames.Running;
            if (!probe) { using var test = new FrameMonitor(); probe = test.Start(); }
            permission.Content = probe ? null : Ui.Card(Ui.Stack(
                Ui.Label("FPS counter needs a one-time permission", 14, bold: true),
                Ui.Label("Windows only lets members of the “Performance Log Users” group read frame timing. This adds your account to that group (admin prompt), "
                         + "after which you must sign out of Windows and back in. Nothing is injected into games.", 11, Ui.Dim),
                Ui.Row(Ui.Button("Allow FPS counter…", () =>
                {
                    if (MessageBox.Show("Add your Windows account to “Performance Log Users”?", "BLACKBOX", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                    MessageBox.Show(FrameMonitor.RequestPermission() ? "Done. Sign out of Windows and back in to finish." : "Permission was not changed.", "BLACKBOX");
                }, true))));
        }

        var overlay = Ui.Check("Show overlay while playing (windowed or borderless games)", service.Settings.Overlay, v => { service.Settings.Overlay = v; service.Settings.Save(); });
        var history = new StackPanel();
        void BuildHistory()
        {
            history.Children.Clear();
            var recent = stats.Games.Values.SelectMany(g => g.Sessions.Select(s => (g.Title, s))).OrderByDescending(x => x.s.Started).Take(15).ToList();
            if (recent.Count == 0) history.Children.Add(Ui.Label("No sessions recorded yet.", color: Ui.Dim));
            foreach (var (title, s) in recent) history.Children.Add(Ui.Label(Describe(title, s), 12));
        }

        Content = Ui.Stack(Ui.Label("Performance", 22, bold: true), permission, tiles,
            Ui.Card(Ui.Stack(Ui.Heading("Frame time (lines at 60 and 30 FPS)"), graph, frameText)),
            Ui.Card(overlay),
            Ui.Card(Ui.Stack(Ui.Heading("Recent sessions"), history)),
            Ui.Label("CPU temperature is not shown: Windows provides no safe way to read it without a low-level driver.", 11, Ui.Dim));

        service.Updated += () =>
        {
            if (!IsVisible || service.Sample is not { } s) return;
            var f = service.Frame;
            fps.Value.Text = f?.Fps.ToString("0") ?? "–";
            fps.Sub.Text = f == null ? "No game frames" : $"1% low {f.LowFps:0} · {f.FrameMs:0.0} ms";
            cpu.Value.Text = s.Cpu is { } c ? $"{c:0}%" : "–";
            gpu.Value.Text = s.Gpu is { } g ? $"{g:0}%" : "–";
            gpu.Sub.Text = s.GpuName?.Replace("NVIDIA GeForce ", "") + (s.VramUsedGb is { } v ? $" · {v:0.0} GB" : "");
            temp.Value.Text = s.GpuTemp is { } t ? $"{t:0}°C" : "–";
            ram.Value.Text = $"{s.RamUsedGb:0.0} GB";
            ram.Sub.Text = $"of {s.RamTotalGb:0} GB";
            graph.Update(f?.Recent ?? []);
            frameText.Text = f == null ? "Frame times appear while a DirectX game is running." : "Live";
        };
        IsVisibleChanged += (_, _) =>
        {
            service.PageVisible = IsVisible;
            if (IsVisible) { BuildPermission(); BuildHistory(); }
        };
    }

    public static string Describe(string title, PlaySession s) =>
        $"{s.Started:MMM d, h:mm tt}  ·  {title}  ·  {StatsStore.Format(s.Seconds)}"
        + (s.AvgFps is { } f ? $"  ·  {f:0} FPS (1% low {s.LowFps:0})" : "")
        + (s.AvgGpu is { } g ? $"  ·  GPU {g:0}%, max {s.MaxGpuTemp:0}°C" : "")
        + (s.AvgCpu is { } c ? $"  ·  CPU {c:0}%" : "");
}

public sealed class SystemPage : ScrollViewer
{
    public SystemPage(AppSettings settings, Func<IReadOnlyList<Blackbox.Core.Controllers.Device>> devices, Action restart, Action exit)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);
        var checks = new StackPanel();
        var log = new TextBox
        {
            IsReadOnly = true, Height = 180, Padding = new Thickness(10), BorderThickness = new Thickness(1),
            FontFamily = new FontFamily("Consolas"), FontSize = 11, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        List<Check> last = [];

        async void RunChecks()
        {
            checks.Children.Clear();
            checks.Children.Add(Ui.Label("Checking…", color: Ui.Dim));
            var connected = devices();
            try { last = await Task.Run(() => SystemChecks.Run(connected)); }
            catch (Exception e) { Log.Error(e.ToString()); last = [new("Diagnostics", CheckState.Problem, e.Message)]; }
            checks.Children.Clear();
            foreach (var c in last)
                checks.Children.Add(Ui.Label($"●  {c.Name} — {c.Detail}", 12,
                    c.State == CheckState.Good ? Ui.Good : c.State == CheckState.Warning ? Ui.Warn : Ui.Brush("#FF6B6B")));
            log.Text = Log.Tail(200);
            log.ScrollToEnd();
        }

        var startup = Ui.Check("Launch BLACKBOX when Windows starts (in the background)", SafeStartup(), v =>
        {
            try { Startup.Enabled = v; }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { MessageBox.Show(e.Message, "BLACKBOX"); }
        });
        var background = Ui.Check("Keep running in the background when the window is closed", settings.BackgroundOnClose,
            v => { settings.BackgroundOnClose = v; settings.Save(); });

        var repo = new TextBox { Text = settings.UpdateRepo, Width = 260, Height = 36, Padding = new Thickness(10, 0, 10, 0), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 6) };
        var update = Ui.Label($"Version {Updater.Current.ToString(3)}. Updates come from the GitHub releases of the repository above.", 11, Ui.Dim);
        var updateButton = Ui.Button("Check for updates", async () =>
        {
            var value = repo.Text.Trim();
            if (value.Length > 0 && !Updater.ValidRepo(value)) { update.Text = "Enter it as owner/name."; return; }
            settings.UpdateRepo = value;
            settings.Save();
            if (value.Length == 0) { update.Text = "No update source set."; return; }
            try
            {
                var found = await Updater.Check(value);
                if (found == null) { update.Text = "No newer version found."; return; }
                if (MessageBox.Show($"Download and run BLACKBOX {found.Version} from github.com/{value}?\nOnly continue if you trust that repository.",
                        "BLACKBOX", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                update.Text = $"Downloading {found.Version}…";
                await Updater.Install(found);
                exit(); // the installer needs BLACKBOX closed
            }
            catch (Exception e) { Log.Warn("Update failed: " + e.Message); update.Text = "Update check failed: " + e.Message; }
        });

        var backup = Ui.Row(
            Ui.Button("Back up settings…", () =>
            {
                var d = new SaveFileDialog { Filter = "BLACKBOX backup|*.zip", FileName = $"BLACKBOX-backup-{DateTime.Now:yyyy-MM-dd}.zip" };
                if (d.ShowDialog() != true) return;
                try { Backup.Create(d.FileName); MessageBox.Show("Backup saved.", "BLACKBOX"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(e.Message, "BLACKBOX"); }
            }, true),
            Ui.Button("Restore…", () =>
            {
                var d = new OpenFileDialog { Filter = "BLACKBOX backup|*.zip" };
                if (d.ShowDialog() != true) return;
                if (MessageBox.Show("Replace current settings with this backup? BLACKBOX will restart.", "BLACKBOX", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                try { Backup.Restore(d.FileName); restart(); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { MessageBox.Show(e.Message, "BLACKBOX"); }
            }));

        Content = Ui.Stack(Ui.Label("System", 22, bold: true),
            Ui.Card(Ui.Stack(Ui.Heading("Startup and background"), startup, background)),
            Ui.Card(Ui.Stack(Ui.Heading("Settings backup"), backup)),
            Ui.Card(Ui.Stack(Ui.Heading("Updates"), Ui.Row(repo, updateButton), update)),
            Ui.Card(Ui.Stack(Ui.Heading("Compatibility and diagnostics"), checks,
                Ui.Row(Ui.Button("Run checks again", RunChecks), Ui.Button("Save report…", () =>
                {
                    var d = new SaveFileDialog { Filter = "Text|*.txt", FileName = "BLACKBOX-diagnostics.txt" };
                    if (d.ShowDialog() != true) return;
                    try { File.WriteAllText(d.FileName, SystemChecks.Report(last)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(e.Message, "BLACKBOX"); }
                })))),
            Ui.Card(Ui.Stack(Ui.Heading("Log"), log)));
        IsVisibleChanged += (_, _) => { if (IsVisible) RunChecks(); };
    }

    private static bool SafeStartup()
    {
        try { return Startup.Enabled; }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}
