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
    public ElevatedFrames? Helper { get; set; }
    private IReadOnlyList<int> _processIds = [];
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
        _processIds = processIds;
        Helper?.Watch(processIds);
        // Listen for frames only while a game is running.
        if (running.Count > 0) { Frames.Start(); Frames.Watch(processIds); }
        else Frames.Stop();
    }

    private void Tick()
    {
        var needed = PageVisible || _running.Count > 0;
        if (!needed)
        {
            if (DateTime.UtcNow >= _previewUntil) { _overlay?.Close(); _overlay = null; }
            return;
        }
        Sample = _hardware.Read();
        Helper?.Watch(_processIds);
        Frame = Helper is { Connected: true } ? Helper.Latest : Frames.Read();
        foreach (var (key, _) in _running)
            _stats.Sample(key, Frame?.Fps, Frame?.LowFps, Sample.Cpu, Sample.Gpu, Sample.GpuTemp);

        if (Settings.Overlay && _running.Count > 0) ShowOverlay();
        else if (DateTime.UtcNow >= _previewUntil) { _overlay?.Close(); _overlay = null; }
        Updated?.Invoke();
    }

    private DateTime _previewUntil;

    private void ShowOverlay()
    {
        if (_overlay == null) { _overlay = new Overlay(); _overlay.Show(); }
        var fps = $"FPS {Frame?.Fps.ToString("0") ?? "–"}";
        _overlay.Set(Settings.OverlayDetail == OverlayDetail.FpsOnly ? fps
            : $"{fps}  CPU {Sample?.Cpu?.ToString("0") ?? "–"}%  GPU {Sample?.Gpu?.ToString("0") ?? "–"}% {Sample?.GpuTemp?.ToString("0") ?? "–"}°C  RAM {Sample?.RamUsedGb.ToString("0.0") ?? "–"} GB",
            Settings.OverlayPosition);
    }

    /// <summary>Shows the readout for a few seconds so a choice can be seen without starting a game.</summary>
    public void PreviewOverlay()
    {
        _previewUntil = DateTime.UtcNow.AddSeconds(4);
        Sample ??= _hardware.Read();
        ShowOverlay();
    }

    public void Dispose()
    {
        _timer.Stop();
        _overlay?.Close();
        Helper?.Dispose();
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
    public PerformancePage(PerformanceService service, StatsStore stats, InputOverlays inputs)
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
            var ready = service.Frames.Running || service.Helper is { Connected: true };
            if (!ready) { using var test = new FrameMonitor(); ready = test.Start(); }
            if (ready) { permission.Content = null; return; }
            Button start = null!;
            start = Ui.Button("Turn on FPS counter", async () =>
            {
                start.IsEnabled = false;
                start.Content = "Starting…";
                service.Helper?.Dispose();
                service.Helper = await ElevatedFrames.Start();
                if (service.Helper != null) { permission.Content = null; return; }
                start.Content = "Turn on FPS counter";
                start.IsEnabled = true;
            }, true);
            permission.Content = Ui.Card(Ui.Stack(Ui.Label("FPS counter", 14, bold: true),
                Ui.Label("Starts straight away, no restart. Windows shows its administrator prompt; nothing is injected into games.", 11, Ui.Dim),
                Ui.Row(start)));
        }

        var settings = service.Settings;
        void Apply() { settings.Save(); service.PreviewOverlay(); }
        var overlay = Ui.Stack(Ui.Heading("FPS overlay"),
            Ui.Check("Show while playing (windowed or borderless games)", settings.Overlay, v => { settings.Overlay = v; if (v) Apply(); else settings.Save(); }),
            Ui.Label("Show"),
            Ui.Row(Ui.Combo(new[] { ("FPS only", OverlayDetail.FpsOnly), ("Everything (FPS, CPU, GPU, RAM)", OverlayDetail.Everything) },
                settings.OverlayDetail, v => { settings.OverlayDetail = v; Apply(); })),
            Ui.Label("Position"),
            Ui.Row(Ui.Combo(new[]
            {
                ("Top left", OverlayPosition.TopLeft), ("Top middle", OverlayPosition.TopCenter), ("Top right", OverlayPosition.TopRight),
                ("Center left", OverlayPosition.CenterLeft), ("Center right", OverlayPosition.CenterRight),
                ("Bottom left", OverlayPosition.BottomLeft), ("Bottom middle", OverlayPosition.BottomCenter), ("Bottom right", OverlayPosition.BottomRight)
            }, settings.OverlayPosition, v => { settings.OverlayPosition = v; Apply(); })));
        void Changed() { settings.Save(); inputs.Preview(); }
        (string, OverlayPosition)[] positions =
        [
            ("Top left", OverlayPosition.TopLeft), ("Top middle", OverlayPosition.TopCenter), ("Top right", OverlayPosition.TopRight),
            ("Center left", OverlayPosition.CenterLeft), ("Center right", OverlayPosition.CenterRight),
            ("Bottom left", OverlayPosition.BottomLeft), ("Bottom middle", OverlayPosition.BottomCenter), ("Bottom right", OverlayPosition.BottomRight)
        ];
        var input = Ui.Stack(Ui.Heading("Input overlays"),
            Ui.Check("Show my controller while playing", settings.ControllerOverlay, v => { settings.ControllerOverlay = v; Changed(); }),
            Ui.Label("Controller"),
            Ui.Row(Ui.Combo(new[]
            {
                ("Match my controller", OverlayModel.Auto), ("DualSense", OverlayModel.DualSense), ("DualShock 4", OverlayModel.DualShock4),
                ("Xbox One / Series", OverlayModel.XboxOne), ("Xbox 360", OverlayModel.Xbox360)
            }, settings.OverlayModel, v => { settings.OverlayModel = v; Changed(); })),
            Ui.Label("Controller position"),
            Ui.Row(Ui.Combo(positions, settings.ControllerOverlayPosition, v => { settings.ControllerOverlayPosition = v; Changed(); })),
            Ui.Check("Show my keyboard while playing", settings.KeyboardOverlay, v => { settings.KeyboardOverlay = v; Changed(); }),
            Ui.Label("Keyboard position"),
            Ui.Row(Ui.Combo(positions, settings.KeyboardOverlayPosition, v => { settings.KeyboardOverlayPosition = v; Changed(); })),
            Ui.Label("Size"),
            Ui.Row(Ui.Combo(new[] { ("Small", OverlaySize.Small), ("Medium", OverlaySize.Medium), ("Large", OverlaySize.Large) },
                settings.InputOverlaySize, v => { settings.InputOverlaySize = v; Changed(); })),
            Ui.Label("Photos: Evan-Amos, Wikimedia contributor 32bitmaschine (public domain); DualSense by Alex Cochrane (CC BY-SA 4.0, background removed).", 10, Ui.Dim));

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
            Ui.Card(input),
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
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { Dialog.Info(e.Message); }
        });
        var background = Ui.Check("Keep running in the background when the window is closed", settings.BackgroundOnClose,
            v => { settings.BackgroundOnClose = v; settings.Save(); });

        // One button; it reports on itself.
        Button updateButton = null!;
        updateButton = Ui.Button("Check for updates", async () =>
        {
            updateButton.IsEnabled = false;
            updateButton.Content = "Checking…";
            var result = "Check for updates";
            try
            {
                var found = await Updater.Check(settings.UpdateRepo);
                if (found == null) result = $"✓ Up to date ({Updater.Current.ToString(3)})";
                else if (Dialog.Ask($"Version {found.Version} is ready", "BLACKBOX will close, update and reopen. Your profiles and settings are kept.", "Update now", "Later"))
                {
                    updateButton.Content = $"Downloading {found.Version}…";
                    await Updater.Install(found);
                    exit(); // the installer needs BLACKBOX closed
                    return;
                }
                else result = $"Update to {found.Version}";
            }
            catch (Exception e)
            {
                Log.Warn("Update failed: " + e.Message);
                result = "Couldn't check. Try again";
            }
            updateButton.Content = result;
            updateButton.IsEnabled = true;
        }, true);
        updateButton.MinWidth = 220;

        var backup = Ui.Row(
            Ui.Button("Back up settings…", () =>
            {
                var d = new SaveFileDialog { Filter = "BLACKBOX backup|*.zip", FileName = $"BLACKBOX-backup-{DateTime.Now:yyyy-MM-dd}.zip" };
                if (d.ShowDialog() != true) return;
                try { Backup.Create(d.FileName); Dialog.Info("Your settings were saved.", "Backup complete"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Backup failed"); }
            }, true),
            Ui.Button("Restore…", () =>
            {
                var d = new OpenFileDialog { Filter = "BLACKBOX backup|*.zip" };
                if (d.ShowDialog() != true) return;
                if (!Dialog.Ask("Restore backup?", "This replaces your current settings, then BLACKBOX restarts.", "Restore", "Cancel", careful: true)) return;
                try { Backup.Restore(d.FileName); restart(); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Restore failed"); }
            }));

        Content = Ui.Stack(Ui.Label("System", 22, bold: true),
            Ui.Card(Ui.Stack(Ui.Heading("Startup and background"), startup, background)),
            Ui.Card(Ui.Stack(Ui.Heading("Settings backup"), backup)),
            Ui.Card(Ui.Stack(Ui.Heading("Updates"), Ui.Row(updateButton))),
            Ui.Card(Ui.Stack(Ui.Heading("Compatibility and diagnostics"), checks,
                Ui.Row(Ui.Button("Run checks again", RunChecks), Ui.Button("Save report…", () =>
                {
                    var d = new SaveFileDialog { Filter = "Text|*.txt", FileName = "BLACKBOX-diagnostics.txt" };
                    if (d.ShowDialog() != true) return;
                    try { File.WriteAllText(d.FileName, SystemChecks.Report(last)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Report not saved"); }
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
