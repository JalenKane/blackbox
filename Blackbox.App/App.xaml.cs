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

        // Diagnostics: "BLACKBOX.exe --scan out.json" writes what was detected, without opening a window.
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
        // Design check: draw one input view with everything lit.
        if (e.Args is ["--overlay-shot", var file, var which])
        {
            RenderOverlay(file, which);
            Shutdown();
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
                else Dialog.Info("An older BLACKBOX is already running. Close it first.");
                Shutdown();
                return;
            }
            InstallCrashHandling();
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception.ToString());
            Dialog.Info(args.Exception.Message + "\n\nDetails are in System → Diagnostics.", "Something went wrong");
            args.Handled = true;
        };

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
    }

    private static void RenderOverlay(string file, string which)
    {
        System.Windows.Controls.Viewbox view;
        if (which == "Keyboard")
        {
            var keyboard = new KeyboardPhoto();
            keyboard.LightAll();
            view = keyboard;
        }
        else
        {
            var photo = new ControllerPhoto(Enum.Parse<OverlayModel>(which));
            photo.Show(new PadState { Buttons = PadNames.All.Aggregate(Pad.None, (a, b) => a | b), LT = 0.6f, RT = 1, LX = 0.9f, RY = 0.9f });
            view = photo;
        }
        view.Width = 900;
        view.Measure(new Size(900, double.PositiveInfinity));
        view.Arrange(new Rect(view.DesiredSize));
        view.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.DesiredSize.Width, (int)view.DesiredSize.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var area = new Rect(view.DesiredSize);
            dc.DrawRectangle(System.Windows.Media.Brushes.DarkSlateGray, null, area);
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(view), null, area);
        }
        bitmap.Render(visual);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        png.Save(stream);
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
