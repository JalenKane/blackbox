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

        if (OverlayState.Hidden) { _overlay?.Close(); _overlay = null; }
        else if (Settings.Overlay && _running.Count > 0) ShowOverlay();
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

        var history = new StackPanel();
        void BuildHistory()
        {
            history.Children.Clear();
            var recent = stats.Games.Values.SelectMany(g => g.Sessions.Select(s => (g.Title, s))).OrderByDescending(x => x.s.Started).Take(15).ToList();
            if (recent.Count == 0) history.Children.Add(Ui.Label("No sessions recorded yet.", color: Ui.Dim));
            foreach (var (title, s) in recent) history.Children.Add(Ui.Label(Describe(title, s), 12));
        }

        Content = Ui.Stack(Ui.Label("Performance", 22, bold: true, margin: new Thickness(0, 0, 0, 10)), permission, tiles,
            Ui.Card(Ui.Stack(Ui.Heading("Frame time (lines at 60 and 30 FPS)"), graph, frameText)),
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

/// <summary>Everything that draws over a game, in one place.</summary>
public sealed class OverlaysPage : ScrollViewer
{


    private Action<string> _open = _ => { };
    public void Open(string tab) => _open(tab);

    public OverlaysPage(PerformanceService service, MusicOverlay music, CrosshairOverlay crosshair, Func<uint, uint, bool> setHideKey, Func<bool, uint, uint, bool> setVolumeKey, MusicKeys musicKeys, DeadzoneOverlay deadzone)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);

        var settings = service.Settings;
        void Apply() { settings.Save(); service.PreviewOverlay(); }
        var overlay = Ui.Stack(Ui.Heading("FPS overlay"),
            Ui.Check("Show while playing (windowed or borderless games)", settings.Overlay, v => { settings.Overlay = v; if (v) Apply(); else settings.Save(); }),
            Ui.Setting("Show", Ui.Combo(new[] { ("FPS only", OverlayDetail.FpsOnly), ("Everything (FPS, CPU, GPU, RAM)", OverlayDetail.Everything) },
                settings.OverlayDetail, v => { settings.OverlayDetail = v; Apply(); })),
            Ui.Setting("Position", Ui.Combo(new[]
            {
                ("Top left", OverlayPosition.TopLeft), ("Top middle", OverlayPosition.TopCenter), ("Top right", OverlayPosition.TopRight),
                ("Center left", OverlayPosition.CenterLeft), ("Center right", OverlayPosition.CenterRight),
                ("Bottom left", OverlayPosition.BottomLeft), ("Bottom middle", OverlayPosition.BottomCenter), ("Bottom right", OverlayPosition.BottomRight)
            }, settings.OverlayPosition, v => { settings.OverlayPosition = v; Apply(); })));
        void MusicChanged() { settings.Save(); music.Apply(); }
        var player = Ui.Stack(Ui.Heading("Music overlay"),
            Ui.Check("Show what's playing, with skip and pause buttons", settings.MusicOverlay, v => { settings.MusicOverlay = v; MusicChanged(); }),
            Ui.Setting("Position", Ui.Combo(new[]
            {
                ("Top left", OverlayPosition.TopLeft), ("Top middle", OverlayPosition.TopCenter), ("Top right", OverlayPosition.TopRight),
                ("Center left", OverlayPosition.CenterLeft), ("Center right", OverlayPosition.CenterRight),
                ("Bottom left", OverlayPosition.BottomLeft), ("Bottom middle", OverlayPosition.BottomCenter), ("Bottom right", OverlayPosition.BottomRight)
            }, settings.MusicPosition, v => { settings.MusicPosition = v; MusicChanged(); })),
            Ui.Check("Show lyrics beside the song, when it has them", settings.MusicLyrics, v => { settings.MusicLyrics = v; MusicChanged(); }),
            Ui.Label("Lyrics come from lrclib.net; the song's title, artist and length are sent there while this is on.", 11, Ui.Dim),
            Ui.Label("Shows while something is playing in Spotify, Apple Music, a browser or another player. Its keys are set under Music keys on this tab.", 11, Ui.Dim));


        var idBox = new TextBox { Text = settings.SpotifyClientId, Width = 320, Height = 30, MaxLength = 32, VerticalContentAlignment = VerticalAlignment.Center };
        var status = Ui.Label(music.Spotify.Connected ? "Spotify is connected." : "Not connected.", 12, Ui.Accent);
        void Open(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { status.Text = "Could not open your browser."; }
        }
        var connecting = false;
        async void Connect()
        {
            if (connecting) { status.Text = "Finish signing in in your browser."; return; }
            connecting = true;
            settings.SpotifyClientId = idBox.Text.Trim();
            settings.Save();
            status.Text = "Waiting for you to sign in in your browser…";
            try { await music.Spotify.Connect(Open); status.Text = "Spotify is connected."; }
            catch (Exception e)
            {
                Log.Warn("Spotify sign-in: " + e.Message);
                status.Text = e is SpotifyProblem ? e.Message : "Could not reach Spotify.";
            }
            finally { connecting = false; }
        }
        var spotify = Ui.Stack(Ui.Heading("Spotify song search"),
            Ui.Label("Lets the magnifying glass on the music overlay show results and play them. Needs Spotify Premium, and Spotify running in the background.", 11, Ui.Dim),
            Ui.Label("1. Open Spotify's developer page, sign in and create an app. Choose Web API.", 12),
            Ui.Label($"2. As its redirect address, enter exactly: {Spotify.RedirectUri}", 12),
            Ui.Row(Ui.Button("Open developer page", () => Open("https://developer.spotify.com/dashboard")),
                Ui.Button("Copy redirect address", () =>
                {
                    try { Clipboard.SetText(Spotify.RedirectUri); status.Text = "Copied."; }
                    catch (System.Runtime.InteropServices.COMException) { status.Text = "The clipboard is busy. Try again."; }
                })),
            Ui.Label("3. Copy the app's Client ID, paste it here and press Connect.", 12),
            Ui.Row(idBox),
            Ui.Row(Ui.Button("Connect Spotify", Connect, true),
                Ui.Button("Disconnect", () => { music.Spotify.Disconnect(); status.Text = "Not connected."; })),
            status);

        UIElement VolumeKey(bool up)
        {
            (uint, uint) Mine() => up ? (settings.VolumeUpModifiers, settings.VolumeUpKey) : (settings.VolumeDownModifiers, settings.VolumeDownKey);
            return Hotkeys.Editor(up ? "Volume up" : "Volume down", "Hold it to keep going. Changes the music player's volume, or Windows' if nothing is playing.",
                Mine, (3, up ? 0x21u : 0x22u),
                (m, k) => Shortcut.Problem(m, k) ?? (UsedKeys.Taken(settings, m, k, up ? "louder" : "quieter") ? "Something else in STXCORE already uses that key." : null),
                (m, k) =>
                {
                    if (!setVolumeKey(up, m, k)) return false;
                    if (up) (settings.VolumeUpModifiers, settings.VolumeUpKey) = (m, k);
                    else (settings.VolumeDownModifiers, settings.VolumeDownKey) = (m, k);
                    settings.Save();
                    return true;
                });
        }

        var tabs = new Dictionary<string, UIElement>
        {
            ["Crosshair"] = Ui.Stack(Ui.Card(CrosshairEditor.Build(settings, crosshair))),
            ["Deadzone"] = Ui.Stack(Ui.Card(deadzone.Editor())),
            ["FPS"] = Ui.Stack(Ui.Card(overlay)),
            ["Music"] = Ui.Stack(Ui.Card(player), Ui.Card(musicKeys.Editor()), Ui.Card(Ui.Stack(VolumeKey(true), VolumeKey(false))), Account.IsAdmin ? Ui.Card(spotify) : new Grid()),
            ["Hide key"] = Ui.Stack(Ui.Card(Hotkeys.Editor("Hide all overlays", "Press this at any time, also in a game, to hide or show every overlay.",
                () => (service.Settings.HideModifiers, service.Settings.HideKey), (3, 'H'),
                (m, k) => Shortcut.Problem(m, k) ?? (UsedKeys.Taken(service.Settings, m, k, "hide") ? "Something else in STXCORE already uses that key." : null),
                (m, k) =>
                {
                    if (!setHideKey(m, k)) return false;
                    (service.Settings.HideModifiers, service.Settings.HideKey) = (m, k);
                    service.Settings.Save();
                    return true;
                })))
        };
        var picker = new ContentControl { Focusable = false };
        var page = new ContentControl { Focusable = false };
        void Show(string name)
        {
            picker.Content = Ui.Segments(tabs.Keys, name, Show);
            page.Content = tabs[name];
        }
        Show("Crosshair");
        _open = Show;
        Content = Ui.Stack(Ui.Label("Overlays", 22, bold: true),
            Ui.Label("Overlays appear over windowed and borderless games, not exclusive fullscreen.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 12)),
            picker, page);
    }
}
/// <summary>A button that shows a system-wide shortcut and listens for a new one when clicked.</summary>
public static class Hotkeys
{
    public static string Name(uint modifiers, uint key)
    {
        var k = System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)key);
        if (key is 0x21 or 0x22) return Shortcut.Describe(modifiers, key == 0x21 ? "Page Up" : "Page Down");
        var text = k is >= System.Windows.Input.Key.D0 and <= System.Windows.Input.Key.D9 ? k.ToString()[1..] : k.ToString();
        return Shortcut.Describe(modifiers, text);
    }

    public static UIElement Editor(string heading, string help, Func<(uint Modifiers, uint Key)> current, (uint Modifiers, uint Key) standard,
        Func<uint, uint, string?> problem, Func<uint, uint, bool> set, Action? changed = null)
    {
        var note = Ui.Label(help, 11, Ui.Dim);
        var listening = false;
        Button change = null!;
        void Done(string? message = null)
        {
            listening = false;
            change.Content = Name(current().Modifiers, current().Key);
            if (message != null) note.Text = message;
            changed?.Invoke();
        }
        void Apply(uint modifiers, uint key) => Done(set(modifiers, key)
            ? $"Saved: {Name(modifiers, key)}."
            : $"{Name(modifiers, key)} is used by another program. Kept the old one.");
        change = Ui.Button(Name(current().Modifiers, current().Key), () =>
        {
            listening = true;
            change.Content = "Press the new keys...  (Esc cancels)";
            change.Focus();
        }, true);
        change.MinWidth = 220;
        change.LostKeyboardFocus += (_, _) => { if (listening) Done(); };
        change.PreviewKeyDown += (_, e) =>
        {
            if (!listening) return;
            e.Handled = true;
            var pressed = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (pressed == System.Windows.Input.Key.Escape) { Done(); return; }
            var modifiers = (uint)System.Windows.Input.Keyboard.Modifiers; // same bit values as Windows uses
            var key = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(pressed);
            if (problem(modifiers, key) is { } why) { note.Text = why; return; } // keep listening
            Apply(modifiers, key);
        };
        var reset = Ui.Button($"Reset to {Name(standard.Modifiers, standard.Key)}", () => Apply(standard.Modifiers, standard.Key));
        return Ui.Stack(Ui.Heading(heading), Ui.Row(change, reset), note);
    }
}

public sealed class SystemPage : ScrollViewer
{
    public SystemPage(AppSettings settings, Func<IReadOnlyList<Blackbox.Core.Controllers.Device>> devices, Action restart, Action exit)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);
        var startup = Ui.Check("Launch STXCORE when Windows starts (in the background)", SafeStartup(), v =>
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
                else if (Dialog.Ask($"Version {found.Version} is ready", "STXCORE will close, update and reopen. Your profiles and settings are kept.", "Update now", "Later"))
                {
                    updateButton.Content = $"Downloading {found.Version}…";
                    await Updater.Install(found);
                    exit(); // the installer needs STXCORE closed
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

        var summary = Ui.Check("Show time played and saved clips after a game", settings.GameSummary, v => { settings.GameSummary = v; settings.Save(); });
        var backup = Ui.Row(
            Ui.Button("Back up settings…", () =>
            {
                var d = new SaveFileDialog { Filter = "STXCORE backup|*.zip", FileName = $"STXCORE-backup-{DateTime.Now:yyyy-MM-dd}.zip" };
                if (d.ShowDialog() != true) return;
                try { Backup.Create(d.FileName); Dialog.Info("Your settings were saved.", "Backup complete"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Backup failed"); }
            }, true),
            Ui.Button("Restore…", () =>
            {
                var d = new OpenFileDialog { Filter = "STXCORE backup|*.zip" };
                if (d.ShowDialog() != true) return;
                if (!Dialog.Ask("Restore backup?", "This replaces your current settings, then STXCORE restarts.", "Restore", "Cancel", careful: true)) return;
                try { Backup.Restore(d.FileName); restart(); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Restore failed"); }
            }));

        Content = Ui.Stack(Ui.Label("Settings", 22, bold: true),
            Ui.Card(Ui.Stack(Ui.Heading("Startup and background"), startup, background)),
            Ui.Card(Ui.Stack(Ui.Heading("Settings backup"), summary, backup)),
            Ui.Card(Ui.Stack(Ui.Heading("Updates"), Ui.Row(updateButton))),
            Account.SignedIn ? Ui.Card(Ui.Stack(Ui.Heading("Account"), Ui.Row(Ui.Button("Change password…", () => new PasswordWindow().ShowDialog())))) : new Border(),
            ReportCard(devices));
    }

    public void OfferTour(Action start) => ((StackPanel)Content).Children.Add(
        Ui.Card(Ui.Stack(Ui.Heading("Tutorial"), Ui.Row(Ui.Button("Show the tutorial again", start)))));

    private static UIElement ReportCard(Func<IReadOnlyList<Blackbox.Core.Controllers.Device>> devices)
    {
        var message = new TextBox { Height = 70, MaxLength = 1000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 8) };
        var note = Ui.Label("", 12, Ui.Accent);
        var busy = false;
        string Report() => ProblemReport.Make(SystemChecks.Report(SystemChecks.Run(devices())));

        async void Send()
        {
            if (busy) return;
            if (message.Text.Trim().Length == 0) { note.Text = "Say in a sentence what went wrong."; return; }
            busy = true;
            note.Text = "Sending…";
            try
            {
                var words = message.Text.Trim();
                var log = await Task.Run(Report);
                await Account.SendReport(words, log);
                message.Clear();
                note.Text = "Sent. Thank you.";
            }
            catch (Exception e)
            {
                Log.Warn("Report: " + e.Message);
                note.Text = e is AccountProblem ? e.Message : "Could not send it. Check your internet, or save it to a file instead.";
            }
            busy = false;
        }

        var save = Ui.Button("Save to a file…", () =>
        {
            var d = new SaveFileDialog { Filter = "Text|*.txt", FileName = $"STXCORE-report-{DateTime.Now:yyyy-MM-dd}.txt", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) };
            if (d.ShowDialog() != true) return;
            try { File.WriteAllText(d.FileName, Report()); note.Text = "Saved."; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Dialog.Info(e.Message, "Report not saved"); }
        });
        return Ui.Card(Ui.Stack(Ui.Heading("Report a problem"),
            Ui.Label("What went wrong? Sending gives the owner of STXCORE your message, your username, the app version, a check of your PC and the app log, with your Windows and PC names taken out.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 8)),
            message,
            Account.SignedIn ? Ui.Row(Ui.Button("Send report", Send, true), save) : Ui.Row(save),
            note));
    }

    private static bool SafeStartup()
    {
        try { return Startup.Enabled; }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}
