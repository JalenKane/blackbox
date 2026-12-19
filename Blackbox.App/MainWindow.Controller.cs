using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Navigation, background mode, Controller Studio and the per-game page.</summary>
public partial class MainWindow
{
    private ControllerHub _controllers = null!;
    private StudioPage _studio = null!;
    private readonly StatsStore _stats = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private PerformanceService _performance = null!;
    private MusicOverlay _music = null!;
    private Tray? _tray;
    private bool _preview, _toldAboutTray, _restarting;
    private readonly ContentControl _quick = new();
    public bool ExitRequested { get; set; }

    /// <param name="preview">Screenshot mode: never touch real controllers or drivers.</param>
    private void InitControllers(bool preview)
    {
        _preview = preview;
        _controllers = new ControllerHub(Dispatcher);
        _studio = new StudioPage(_controllers);
        _performance = new PerformanceService(_stats, _settings);
        StudioHost.Content = _studio;
        _music = new MusicOverlay(_settings);
        PerformanceHost.Content = new PerformancePage(_performance, _stats);
        OverlaysHost.Content = new OverlaysPage(_performance, _music);
        SystemHost.Content = new SystemPage(_settings, () => _controllers.Engine.Devices, Restart, Exit);

        // Quick profile switcher in the sidebar.
        ((StackPanel)LibraryNav.Parent).Children.Add(_quick);
        _controllers.Changed += BuildQuickSwitch;
        _controllers.GamesRunning += (running, processes) =>
        {
            _stats.Tick(running, DateTime.Now);
            var keys = running.Select(r => r.Key).ToHashSet();
            if (!keys.SetEquals(_runningKeys)) { _runningKeys = keys; Render(); }
            _performance.SetRunning(running, processes);
        };
        BuildQuickSwitch();
    }

    public void Start(bool background)
    {
        if (!_preview)
        {
            _tray = new Tray(ShowFromTray, Exit, () => _controllers.Store.Config.Profiles.Select(p =>
                (p.Name, p.Id == _controllers.Session.Active?.Id, (Action)(() => Pick(p.Id)))));
            _controllers.Start();
            _performance.Start();
            _music.Apply();
            _monitor.Start();
        }
        if (!background) Show();
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void Exit()
    {
        ExitRequested = true;
        Close();
    }

    private void Restart()
    {
        // The new copy waits briefly so this one can release the single-instance lock.
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & start \"\" \"{Environment.ProcessPath}\"") { CreateNoWindow = true, UseShellExecute = false });
        _restarting = true;
        Exit();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_preview && !ExitRequested && _settings.BackgroundOnClose)
        {
            e.Cancel = true;
            _studio.Flush();
            Hide();
            if (!_toldAboutTray) _tray?.Tip("Still running in the background. Right-click the tray icon to exit.");
            _toldAboutTray = true;
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        // After a restore, saving in-memory state would overwrite the restored files.
        if (!_restarting && !_preview)
        {
            _studio.Flush();
            _stats.EndAll();
        }
        _monitor.Dispose();
        _performance.Dispose();
        _music.Dispose();
        if (!_preview) _controllers.Dispose();
        _tray?.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }

    private void Pick(string profileId)
    {
        _controllers.Session.SetManual(profileId);
        BuildQuickSwitch();
    }

    private void BuildQuickSwitch()
    {
        var store = _controllers.Store;
        var current = _controllers.Session.Active?.Id ?? store.Config.DefaultProfileId;
        var combo = Studio.Ui.Combo(store.Config.Profiles.Select(p => (p.Name, p.Id)), current, Pick);
        combo.Margin = new Thickness(0);
        combo.MinWidth = 0;
        combo.IsEnabled = _controllers.Session.GameKey == null; // a running game's own profile wins
        _quick.Content = Studio.Ui.Stack(Studio.Ui.Heading(_controllers.Session.GameTitle is { } game ? "Playing " + game : "Controller profile"), combo);
    }

    private void LibraryNav_Click(object sender, RoutedEventArgs e) => ShowPage("Library");
    private void StudioNav_Click(object sender, RoutedEventArgs e) => ShowPage("Studio");
    private void PerformanceNav_Click(object sender, RoutedEventArgs e) => ShowPage("Performance");
    private void SystemNav_Click(object sender, RoutedEventArgs e) => ShowPage("System");
    private void OverlaysNav_Click(object sender, RoutedEventArgs e) => ShowPage("Overlays");

    private void ShowPage(string page)
    {
        foreach (var (name, view, nav) in new (string, FrameworkElement, Button)[]
                 { ("Library", LibraryView, LibraryNav), ("Studio", StudioHost, StudioNav), ("Performance", PerformanceHost, PerformanceNav), ("Overlays", OverlaysHost, OverlaysNav), ("System", SystemHost, SystemNav) })
        {
            view.Visibility = name == page ? Visibility.Visible : Visibility.Collapsed;
            nav.Style = (Style)Application.Current.Resources[name == page ? "NavActive" : "Nav"];
            if (name == page) Studio.Ui.FadeIn(view);
        }
        Filters.Visibility = page == "Library" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Card card } button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var option in card.Options)
        {
            var item = new MenuItem
            {
                Header = Studio.Ui.Stack(Studio.Ui.Label(option.Label, 13, bold: true), Studio.Ui.Label(option.Description, 11, Studio.Ui.Dim))
            };
            item.Click += (_, _) => Launch(card.Game, option);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void Launch(Game game, LaunchOption option)
    {
        _controllers.Launching(game);
        Status.Text = option.Run().Message;
    }

    private void Controller_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Card card) ShowGamePage(card.Game);
    }

    private UIElement LaunchCard(Game game, Window window)
    {
        var options = LaunchOptions.For(game);
        if (options.Count == 0) return new Grid();
        var stack = Studio.Ui.Stack(Studio.Ui.Heading("Launch options"));
        foreach (var option in options)
        {
            stack.Children.Add(Studio.Ui.Row(Studio.Ui.Button(option.Label, () => { window.Close(); Launch(game, option); })));
            stack.Children.Add(Studio.Ui.Label(option.Description, 11, Studio.Ui.Dim));
        }
        return Studio.Ui.Card(stack);
    }

    private void ShowGamePage(Game game)
    {
        var store = _controllers.Store;
        var devices = _controllers.Engine.Devices;
        var window = new Window
        {
            Title = game.Title, Owner = this, Width = 500, Height = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Studio.Ui.Brush("#0B0E16"), Foreground = Brushes.White,
            FontFamily = FontFamily
        };
        Studio.Ui.DarkTitle(window);
        var stats = _stats.For(game.Key, game.Title);

        var categories = Studio.Ui.Stack(StatsStore.AllCategories.Select(c => (UIElement)Studio.Ui.Check(c,
            _stats.Categories(game.Key, game.Title).Contains(c), on => { _stats.SetCategory(game.Key, game.Title, c, on); Render(); })).ToArray());

        var sessions = stats.Sessions.AsEnumerable().Reverse().Take(8)
            .Select(s => (UIElement)Studio.Ui.Label(PerformancePage.Describe(game.Title, s), 11, Studio.Ui.Dim)).ToArray();

        var panel = Studio.Ui.Stack(
            Studio.Ui.Label(game.Title, 22, bold: true),
            Studio.Ui.Label($"{Game.PlatformName(game.Platform)}  ·  {StatsStore.Format(stats.TotalSeconds)} played"
                            + (stats.LastPlayed is { } at ? $"  ·  last {at:MMM d}" : ""), color: Studio.Ui.Dim),
            Studio.Ui.Label(devices.Count == 0 ? "○ No controller connected" : "● " + string.Join(", ", devices.Select(d => d.Name)),
                color: devices.Count == 0 ? Studio.Ui.Dim : Studio.Ui.Good),
            Studio.Ui.Card(Studio.Ui.Stack(
                Studio.Ui.Heading("Controller profile"),
                Studio.Ui.Combo(store.Config.Profiles.Select(p => (p.Name, (string?)p.Id)).Prepend(("Global default", null)),
                    store.Config.Assignments.GetValueOrDefault(game.Key),
                    id => { store.Assign(game.Key, id); _controllers.Save(); }),
                Studio.Ui.Row(
                    Studio.Ui.Button("Edit profile", () =>
                    {
                        window.Close();
                        ShowPage("Studio");
                        _studio.Edit(store.ForGame(game.Key).Id);
                    }),
                    Studio.Ui.Button("New profile for this game", () =>
                    {
                        var profile = store.Duplicate(store.ForGame(game.Key));
                        profile.Name = game.Title;
                        store.Assign(game.Key, profile.Id);
                        _controllers.Save();
                        window.Close();
                        ShowPage("Studio");
                        _studio.Edit(profile.Id);
                    }),
                    Studio.Ui.Button(_runningKeys.Contains(game.Key) ? "● Running" : "Play", () =>
                    {
                        window.Close();
                        if (!_runningKeys.Contains(game.Key)) Act(game, GameAction.Play);
                    }, true)))),
            LaunchCard(game, window),
            Studio.Ui.Card(Studio.Ui.Stack(Studio.Ui.Heading("Categories"), categories)),
            Studio.Ui.Card(Studio.Ui.Stack(new UIElement[] { Studio.Ui.Heading("Performance history") }
                .Concat(sessions.Length > 0 ? sessions : [Studio.Ui.Label("No sessions recorded yet.", color: Studio.Ui.Dim)]).ToArray())));
        foreach (var warning in Core.Controllers.Compatibility.Warnings(game.Key))
            panel.Children.Add(Studio.Ui.Label(warning, 11, Studio.Ui.Warn));
        window.Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border { Padding = new Thickness(20), Child = panel }
        };
        window.ShowDialog();
    }
}
