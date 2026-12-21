using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Blackbox.Core;
using Blackbox.Core.Controllers;

namespace Blackbox.App;

public partial class App : Application
{
    private const string ShowSignal = "BLACKBOX.Show";
    private Mutex? _single;
    private EventWaitHandle? _show;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A mouse click must not leave the button looking selected: the focus highlight is for the keyboard.
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
            new RoutedEventHandler((sender, _) =>
            {
                var button = (System.Windows.Controls.Primitives.ButtonBase)sender;
                // drop-downs need their focus to stay open
                if (button is System.Windows.Controls.Primitives.ToggleButton and not (System.Windows.Controls.CheckBox or System.Windows.Controls.RadioButton)) return;
                if (System.Windows.Input.InputManager.Current.MostRecentInputDevice is not System.Windows.Input.MouseDevice) return;
                button.Dispatcher.BeginInvoke(() => { if (button.IsKeyboardFocused) Window.GetWindow(button)?.Focus(); });
            }));

        // Diagnostics: "STXCORE.exe --scan out.json" writes what was detected, without opening a window.
        if (e.Args is ["--scan", var output])
        {
            var library = new GameLibrary();
            var report = new { launchers = library.Providers.Select(p => p.Find()), games = library.Scan(), errors = library.Errors };
            File.WriteAllText(output, JsonSerializer.Serialize(report,
                new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } }));
            Shutdown();
            return;
        }
        // The elevated frame-timing helper: no window, no controller handling.
        if (e.Args is ["--fps-helper", var pipe])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Task.Run(() => ElevatedFrames.RunHelper(pipe)).ContinueWith(_ => Dispatcher.BeginInvoke(() => Shutdown()));
            return;
        }
        if (e.Args is ["--media-check", var report2])
        {
            // Off the UI thread, so waiting on the Windows call cannot deadlock.
            string result;
            try { result = Task.Run(MusicOverlay.Probe).GetAwaiter().GetResult(); }
            catch (Exception ex) { result = "failed: " + ex.Message; }
            File.WriteAllText(report2, result);
            Shutdown();
            return;
        }
        // Design check: draw the music card with sample text.
        if (e.Args is ["--music-shot", var picture])
        {
            var card = new MusicCard();
            card.Show("Song title goes here", "Artist name", TimeSpan.FromSeconds(83), TimeSpan.FromSeconds(214), true);
            card.ShowVolume(0.6f, true);
            if (picture.Contains("open")) card.ExpandVolume();
            if (picture.Contains("lyrics"))
            {
                card.Lyrics.SetLyrics(Core.Lyrics.Parse("[00:70.00]An earlier line of the song\n[00:76.00]The line before this one\n[00:82.00]This is the line being sung right now\n[00:90.00]Then the next line follows it\n[00:96.00]And another one after that"));
                if (picture.Contains("long")) card.Show("A much longer song title than usual", "An artist with a long name", TimeSpan.FromSeconds(83), TimeSpan.FromSeconds(214), true);
                card.Lyrics.At(TimeSpan.FromSeconds(83), animate: false);
                card.Measure(new Size(800, 400));
                card.Arrange(new Rect(card.DesiredSize));
                card.UpdateLayout();
            }
            card.Measure(new Size(800, 400));
            card.Arrange(new Rect(card.DesiredSize));
            card.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)card.DesiredSize.Width, (int)card.DesiredSize.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(card);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var stream = File.Create(picture)) png.Save(stream);
            Shutdown();
            return;
        }
        // Design check: open the program picker, draw it and close.
        if (e.Args is ["--addgame-shot", var shotFile])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var picker = new AddGameWindow([]) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
            picker.Loaded += async (_, _) =>
            {
                await Task.Delay(4000);
                var root = (FrameworkElement)picker.Content;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth + 48, (int)root.ActualHeight + 38, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                var visual = new System.Windows.Media.DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    var area = new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
                    dc.DrawRectangle(picker.Background, null, area);
                    dc.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, new Rect(24, 18, root.ActualWidth, root.ActualHeight));
                }
                bitmap.Render(visual);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var stream = File.Create(shotFile)) png.Save(stream);
                Shutdown();
            };
            picker.Show();
            return;
        }
        // Used by the uninstaller so a controller is never left hidden.
        if (e.Args is ["--restore-devices"]) { HidHide.Restore(); Shutdown(); return; }

        var shot = e.Args is ["--screenshot", var path, ..] ? path : null;
        var tab = e.Args is ["--screenshot", _, var t] ? t : null;
        if (shot == null)
        {
            _single = new Mutex(true, "BLACKBOX.SingleInstance", out var first);
            if (!first)
            {
                // Ask the running copy (possibly in the tray) to show itself.
                if (EventWaitHandle.TryOpenExisting(ShowSignal, out var running)) running.Set();
                else Dialog.Info("An older STXCORE is already running. Close it first.");
                Shutdown();
                return;
            }
            InstallCrashHandling();
        }

        var told = new HashSet<string>();
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            Log.Error(args.Exception.ToString());
            // each kind of problem is shown once; repeats only go to the log
            if (told.Count >= 3 || !told.Add(args.Exception.GetType().Name + args.Exception.Message)) return;
            Dispatcher.BeginInvoke(() => Dialog.Info(args.Exception.Message + "\n\nYou can send a report from System → Report a problem.", "Something went wrong"));
        };

        // Sign in once. Does nothing while no accounts service is set.
        if (shot == null && Account.Required && !Account.SignedIn)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown; // closing the sign-in window must not close the app yet
            if (new SignInWindow().ShowDialog() != true) { Shutdown(); return; }
        }

        if (shot == null) UiSounds.Watch();
        var window = new MainWindow(shot, tab);
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        if (shot == null)
        {
            Log.Info($"Started {Updater.Current}" + (e.Args.Contains("--recovered") ? " after a crash" : ""));
            _show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignal);
            new Thread(() =>
            {
                while (_show.WaitOne()) Dispatcher.BeginInvoke(window.ShowFromTray);
            }) { IsBackground = true }.Start();
            SessionEnding += (_, _) => window.ExitRequested = true;
        }
        window.Start(background: e.Args.Contains("--background"));
        if (shot == null && Account.Required) _ = CheckAccount(window);
    }

    /// <summary>Counts this install as in use, and asks again if the account was deleted or moved.</summary>
    private async Task CheckAccount(MainWindow window)
    {
        if (await Account.StillValid()) return;
        Account.Forget();
        if (new SignInWindow().ShowDialog() == true) return;
        window.ExitRequested = true;
        window.Close();
    }

    /// <summary>Unhide the controller, record the fault and start again, at most three times in ten minutes.</summary>
    private void InstallCrashHandling()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Crash: " + args.ExceptionObject);
            HidHide.Restore();
            try
            {
                var file = Path.Combine(AppPaths.Data, "crashes.txt");
                var recent = (File.Exists(file) ? File.ReadAllLines(file) : [])
                    .Where(l => DateTime.TryParse(l, out var at) && DateTime.Now - at < TimeSpan.FromMinutes(10)).ToList();
                recent.Add(DateTime.Now.ToString("o"));
                File.WriteAllLines(file, recent);
                if (recent.Count > 3) { Log.Error("Repeated crashes; not restarting."); return; }
                _single?.Dispose();
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--recovered") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error("Recovery failed: " + ex.Message); }
            Environment.Exit(1);
        };
    }
}
