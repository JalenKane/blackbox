using System.IO;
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
    private StudioPage _studio = null!, _macros = null!;
    private readonly StatsStore _stats = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private PerformanceService _performance = null!;
    private MusicOverlay _music = null!;
    private CaptureService _captures = null!;
    private CrosshairOverlay _crosshair = null!;
    private StorePage _store = null!;
    private FriendsService? _friends;
    private DeadzoneOverlay _deadzone = null!;
    private SoundService _soundboard = null!;
    private MusicKeys _musicKeys = null!;
    private DisplayPage _display = null!;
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
        MacrosHost.Content = _macros = new StudioPage(_controllers, macrosOnly: true);
        _music = new MusicOverlay(_settings);
        PerformanceHost.Content = new PerformancePage(_performance, _stats);
        _crosshair = new CrosshairOverlay(_settings);
        _musicKeys = new MusicKeys(_settings, _music);
        _deadzone = new DeadzoneOverlay(_settings, () => (
            _controllers.Engine.Devices.Count > 0 ? _controllers.Engine.Devices[0].Read() : default,
            (_controllers.Session.Active ?? _controllers.Store.Config.Profiles.FirstOrDefault())?.Tuning ?? new Blackbox.Core.Controllers.Tuning()));
        OverlaysHost.Content = new OverlaysPage(_performance, _music, _crosshair, SetHideKey, SetVolumeKey, _musicKeys, _deadzone);
        _captures = new CaptureService(_settings);
        CapturesHost.Content = new CapturesPage(_captures, _settings, SetClipKey, SetShotKey);
        var storage = new StoragePage(() => _games);
        StorageHost.Content = storage;
        _friends = new FriendsService(_settings);
        FriendsHost.Content = new FriendsPage(_friends, _settings);
        if (Account.IsAdmin)
        {
            AdminHost.Content = new AdminPage();
            AdminNav.Visibility = Visibility.Visible;
        }
        DisplayHost.Content = _display = new DisplayPage(_settings);
        _soundboard = new SoundService(_settings);
        SoundHost.Content = new SoundboardPage(_settings, _soundboard);
        StoreHost.Content = _store = new StorePage(() => _games, OpenFromStore);
        _controllers.GamesChanged += () => { if (storage.IsVisible) _ = storage.Refresh(); };
        var system = new SystemPage(_settings, () => _controllers.Engine.Devices, Restart, Exit);
        system.OfferTour(() => ShowTour(again: true));
        _studio.ExtraSettings = ControllerExtraSettings;
        _settingsPage = new SettingsPage(_settings, system, () => _studio.ControllerSettings(), () => _studio.Render());
        SystemHost.Content = _settingsPage;

        // Quick profile switcher in the sidebar.
        _controllers.Changed += BuildQuickSwitch;
        // games found in the first minute were already open before STXCORE was
        var looking = DateTime.UtcNow;
        var alreadyOpen = new HashSet<string>();
        _controllers.GamesRunning += (running, processes) =>
        {
            _stats.Tick(running, DateTime.Now);
            alreadyOpen.IntersectWith(running.Select(r => r.Key));
            if (DateTime.UtcNow - looking < TimeSpan.FromSeconds(60)) alreadyOpen.UnionWith(running.Select(r => r.Key));
            var keys = running.Select(r => r.Key).ToHashSet();
            foreach (var started in keys.Where(k => !_runningKeys.Contains(k) && !alreadyOpen.Contains(k))) OpenCompanions(started);
            if (!keys.SetEquals(_runningKeys)) { _runningKeys = keys; Render(); }
            _performance.SetRunning(running, processes);
            _captures.SetGame(running.Count > 0 ? running[0].Title : null);
            _crosshair.SetRunning(running.Count > 0);
            _deadzone.SetRunning(running.Count > 0);
            GameChanged(running.Select(r => (r.Key, r.Title)).ToList());
            var playing = running.Count > 0 ? _games.FirstOrDefault(g => g.Key == running[0].Key) : null;
            _friends?.Playing(running.Count > 0 ? running[0].Title : "",
                playing != null && playing.Platform != Platform.Custom ? Game.PlatformName(playing.Platform) : "",
                running.Count > 0 && !alreadyOpen.Contains(running[0].Key));
        };
        BuildQuickSwitch();
    }

    public void Start(bool background)
    {
        UiSounds.Enabled = () => _settings.ButtonSounds;
        if (!_preview)
        {
            _tray = new Tray(ShowFromTray, Exit, () => _controllers.Store.Config.Profiles.Select(p =>
                (p.Name, p.Id == _controllers.Session.Active?.Id, (Action)(() => Pick(p.Id)))));
            _controllers.Start();
            _performance.Start();
            OverlayState.Hidden = _settings.OverlaysHidden; // before any overlay opens
            _music.Apply();
            _crosshair.Apply();
            _deadzone.Apply();
            Recorder.StopOrphans();
            RegisterHideKey();
            _soundboard.Attach(this);
            Display.Restore();
            _display.Apply();
            _musicKeys.Attach(this);
            if (Account.Required)
            {
                _friends!.Pushed += what => { if (what == "launch") _ = StartFromPhone(); };
                _friends.Start();
            }
            StartControllerExtras();
            _ = WatchForUpdates();
            _ = GetExtras();
            OfferSetup();
            _monitor.Start();
        }
        if (!background)
        {
            if (!_preview) Splash.Play(Root);
            Show();
        }
        ShowTour();
        _ = ShowWhatsNew();
    }

    private void ToggleOverlays()
    {
        OverlayState.Hidden = _settings.OverlaysHidden = !OverlayState.Hidden;
        _settings.Save();
        _music.ApplyHidden();
        _crosshair.Apply();
        _deadzone.Apply();
    }

    private void RegisterHideKey()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle(); // works while only in the tray
        System.Windows.Interop.HwndSource.FromHwnd(handle)!.AddHook((IntPtr _, int message, IntPtr id, IntPtr _, ref bool handled) =>
        {
            if (message != 0x0312) return IntPtr.Zero;
            switch (id.ToInt32())
            {
                case HideKeyId:
                    ToggleOverlays();
                    break;
                case ClipKeyId: _ = _captures.SaveClip(); break;
                case ShotKeyId: _captures.Screenshot(); break;
                case LouderKeyId: _ = _music.Nudge(0.02f); break;
                case QuieterKeyId: _ = _music.Nudge(-0.02f); break;
                default: return IntPtr.Zero;
            }
            handled = true;
            return IntPtr.Zero;
        });
        if (!SetHideKey(_settings.HideModifiers, _settings.HideKey)) Log.Warn("The hide-overlays shortcut is already used by another program.");
        if (!SetClipKey(_settings.ClipModifiers, _settings.ClipKey)) Log.Warn("The clip shortcut is already used by another program.");
        if (!SetShotKey(_settings.ShotModifiers, _settings.ShotKey)) Log.Warn("The screenshot shortcut is already used by another program.");
        // no "no repeat" flag on these two, so holding the keys keeps changing the volume
        if (!SetVolumeKey(true, _settings.VolumeUpModifiers, _settings.VolumeUpKey)) Log.Warn("The volume up shortcut is already used by another program.");
        if (!SetVolumeKey(false, _settings.VolumeDownModifiers, _settings.VolumeDownKey)) Log.Warn("The volume down shortcut is already used by another program.");
    }

    /// <summary>Takes the new shortcut; if another program owns it, the previous one stays.</summary>
    private bool SetHideKey(uint modifiers, uint key) => SetKey(HideKeyId, modifiers, key, _settings.HideModifiers, _settings.HideKey);
    private bool SetClipKey(uint modifiers, uint key) => SetKey(ClipKeyId, modifiers, key, _settings.ClipModifiers, _settings.ClipKey);

    private bool SetShotKey(uint modifiers, uint key) => SetKey(ShotKeyId, modifiers, key, _settings.ShotModifiers, _settings.ShotKey);

    private bool SetVolumeKey(bool up, uint modifiers, uint key) => up
        ? SetKey(LouderKeyId, modifiers, key, _settings.VolumeUpModifiers, _settings.VolumeUpKey, 0)
        : SetKey(QuieterKeyId, modifiers, key, _settings.VolumeDownModifiers, _settings.VolumeDownKey, 0);

    private bool SetKey(int id, uint modifiers, uint key, uint oldModifiers, uint oldKey, uint noRepeat = 0x4000)
    {
        if (_preview) return true;
        var handle = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        UnregisterHotKey(handle, id);
        if (RegisterHotKey(handle, id, modifiers | noRepeat, key)) return true;
        RegisterHotKey(handle, id, oldModifiers | noRepeat, oldKey);
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);

    private const int HideKeyId = 40, ClipKeyId = 41, ShotKeyId = 42, LouderKeyId = 43, QuieterKeyId = 44;
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    /// <summary>Fetches what the app would otherwise ask for later (the clip recorder), quietly and in the background.</summary>
    private static async Task GetExtras()
    {
        if (Ffmpeg.Installed) return;
        try { await Task.Run(() => Ffmpeg.Install()); }
        catch (Exception e) { Log.Warn("Recorder download: " + e.Message); } // tried again next time the app opens
    }

    /// <summary>Looks at start and every five minutes. A version still waiting after 30 minutes gets a pop-up. A newer version found while opening installs right away; one found later only adds the button, so the app never closes on someone using it.</summary>
    private async Task WatchForUpdates()
    {
        var opening = true;
        DateTime? waiting = null; // when the newer version was first seen
        Version? asked = null;
        while (true)
        {
            try
            {
                if (await Updater.Check(_settings.UpdateRepo) is { } found)
                {
                    if (_updateButton == null) OfferUpdate(found);
                    _pendingUpdate = found;
                    if (opening) RequireUpdate();
                    waiting ??= DateTime.UtcNow;
                    // never over a game or out of nowhere while the window is away: it waits until both are clear
                    if (asked != found.Version && DateTime.UtcNow - waiting >= TimeSpan.FromMinutes(30)
                        && _updateScreen == null && _runningKeys.Count == 0 && IsVisible && WindowState != WindowState.Minimized)
                    {
                        asked = found.Version;
                        _ = Dispatcher.BeginInvoke(() => _ = UpdateNow(found));
                    }
                }
            }
            catch (Exception e) { Log.Warn("Update check: " + e.Message); }
            opening = false;
            await Task.Delay(TimeSpan.FromMinutes(5));
        }
    }

    private Button? _updateButton;
    private UpdateInfo? _pendingUpdate;
    private UpdateScreen? _updateScreen;

    /// <summary>Covers the app and downloads the update. Waits while a game is running, because installing closes STXCORE.</summary>
    private void RequireUpdate()
    {
        if (_preview || _pendingUpdate is not { } update || _runningKeys.Count > 0) return;
        BeginUpdate(update);
    }

    /// <summary>Shows the update screen with its progress bar, then installs. The app reopens by itself.</summary>
    public void BeginUpdate(UpdateInfo update)
    {
        if (_updateScreen != null) return;
        _updateScreen = new UpdateScreen(update, progress => Updater.Install(update, progress), Exit, () =>
        {
            Root.Children.Remove(_updateScreen);
            _updateScreen = null;
            _pendingUpdate = null; // until the next check
        });
        Grid.SetColumnSpan(_updateScreen, 2);
        Panel.SetZIndex(_updateScreen, 100);
        Root.Children.Add(_updateScreen);
        ShowFromTray();
        _ = _updateScreen.Run();
    }

    /// <summary>Asks, then updates. Behind both the sidebar button and the 30-minute pop-up.</summary>
    private Task UpdateNow(UpdateInfo found)
    {
        if (Dialog.Ask($"Version {found.Version} is ready", "STXCORE will update and reopen. Your profiles and settings are kept.", "Update now", "Later")) BeginUpdate(found);
        return Task.CompletedTask;
    }

    private void OfferUpdate(UpdateInfo found)
    {
        _updateButton = Studio.Ui.Button($"⬆  Update to {found.Version}", () => _ = UpdateNow(_pendingUpdate ?? found), true, 38);
        _updateButton.Margin = new Thickness(0, 0, 0, 12);
        ((StackPanel)LibraryNav.Parent).Children.Insert(0, _updateButton);
        _tray?.Tip($"STXCORE {found.Version} is available.");
    }

    public void ShowFromTray()
    {
        Show();
        ShowTour();
        _ = ShowWhatsNew();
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
            _macros.Flush();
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
            _macros.Flush();
            _stats.EndAll();
        }
        _monitor.Dispose();
        _performance.Dispose();
        _captures.Dispose();
        _music.Dispose();
        _crosshair.Dispose();
        _soundboard.Dispose();
        _friends?.Dispose();
        _deadzone.Dispose();
        _calls?.Dispose();
        if (!_preview) Display.Restore();
        _musicKeys.Dispose();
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
        _quick.Content = Studio.Ui.Stack(Studio.Ui.Label(_controllers.Session.GameTitle is { } game ? "Playing " + game : "Controller profile", 11, Studio.Ui.Dim, true, new System.Windows.Thickness(4, 8, 0, 6)), combo);
    }

    private void LibraryNav_Click(object sender, RoutedEventArgs e) => ShowPage("Library");
    private void StudioNav_Click(object sender, RoutedEventArgs e) => ShowPage("Studio");
    private void MacrosNav_Click(object sender, RoutedEventArgs e) => ShowPage("Macros");
    private void PerformanceNav_Click(object sender, RoutedEventArgs e) => ShowPage("Performance");
    private void SystemNav_Click(object sender, RoutedEventArgs e) => ShowPage("System");
    private void CapturesNav_Click(object sender, RoutedEventArgs e) => ShowPage("Captures");
    private void SoundNav_Click(object sender, RoutedEventArgs e) => ShowPage("Soundboard");
    private void DisplayNav_Click(object sender, RoutedEventArgs e) => ShowPage("Display");
    private void AdminNav_Click(object sender, RoutedEventArgs e) => ShowPage("Admin");
    private void FriendsNav_Click(object sender, RoutedEventArgs e) => ShowPage("Friends");

    private void CallNav_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("Call");
        _calls?.View?.Front(); // popped out: bring that window forward too
    }
    private void StorageNav_Click(object sender, RoutedEventArgs e) => ShowPage("Storage");
    private void StoreNav_Click(object sender, RoutedEventArgs e) => ShowPage("Store");
    private void BigScreen_Click(object sender, RoutedEventArgs e) =>
        new BigScreenWindow(BigScreenCards, () => _controllers.Engine.Devices, game => Act(game, GameAction.Play)) { Owner = this, Everything = BigMode }.Show();

    private ControllerNav? _nav;
    private (WindowStyle Style, WindowState State) _before;

    /// <summary>The whole app, full screen, run from the controller.</summary>
    private void BigMode()
    {
        _nav ??= new ControllerNav(this, () => _controllers.Engine.Devices, StepPage,
            () => BigScreen_Click(this, new RoutedEventArgs()), LeaveBigMode);
        if (!_nav.Running)
        {
            _before = (WindowStyle, WindowState);
            WindowState = WindowState.Normal; // or going borderless keeps the taskbar showing
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            _nav.Start();
        }
        Activate();
        Toast.Show("Big Screen", "D-pad to move, A to press, LB/RB to change page, Options for games, B to leave.");
    }

    private void LeaveBigMode()
    {
        _nav?.Stop();
        (WindowStyle, WindowState) = _before;
    }

    private void StepPage(int by)
    {
        var pages = new[] { LibraryNav, StoreNav, FriendsNav, StudioNav, MacrosNav, OverlaysNav, DisplayNav, PerformanceNav, CapturesNav, SoundNav, StorageNav, SystemNav, AdminNav }
            .Where(b => b.Visibility == Visibility.Visible).ToList();
        var at = pages.FindIndex(b => b.Style == (Style)Application.Current.Resources["NavActive"]);
        pages[(at + by + pages.Count) % pages.Count].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    private List<Card> BigScreenCards(string tab)
    {
        var games = _games.Where(g => g.Install == InstallState.Installed);
        if (tab == "Favorites") games = games.Where(g => _stats.IsFavorite(g.Key));
        else if (tab == "Recently played")
            games = games.Where(g => _stats.Games.GetValueOrDefault(g.Key)?.LastPlayed != null).OrderByDescending(g => _stats.Games[g.Key].LastPlayed);
        else games = games.OrderByDescending(g => _stats.IsFavorite(g.Key));
        return games.Select(g => _cards.TryGetValue(g.Key, out var card) ? card : _cards[g.Key] = new Card(g, _logos[g.Platform])).ToList();
    }
    private void OverlaysNav_Click(object sender, RoutedEventArgs e) => ShowPage("Overlays");

    private SettingsPage? _settingsPage;

    private void ShowPage(string page)
    {
        // borrowed pages go home first; Settings always opens on General
        if (page == "System") _settingsPage?.Show("General");
        else _settingsPage?.Release();
        foreach (var (name, view, nav) in new (string, FrameworkElement, Button)[]
                 { ("Library", LibraryView, LibraryNav), ("Store", StoreHost, StoreNav), ("Studio", StudioHost, StudioNav), ("Macros", MacrosHost, MacrosNav), ("Performance", PerformanceHost, PerformanceNav), ("Overlays", OverlaysHost, OverlaysNav), ("Captures", CapturesHost, CapturesNav), ("Storage", StorageHost, StorageNav), ("Friends", FriendsHost, FriendsNav), ("Admin", AdminHost, AdminNav), ("Display", DisplayHost, DisplayNav), ("Soundboard", SoundHost, SoundNav), ("System", SystemHost, SystemNav), ("Call", CallHost, CallNav) })
        {
            view.Visibility = name == page ? Visibility.Visible : Visibility.Collapsed;
            nav.Style = (Style)Application.Current.Resources[name == page ? "NavActive" : "Nav"];
            if (name == page) Studio.Ui.FadeIn(view);
        }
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
        if (option.Steps != null && !Dialog.Ask(option.Label, option.Steps + "\n\nOnline play is off in that mode. Your next normal launch has anti-cheat on as usual.", "Open Epic", "Cancel")) return;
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

        var mine = GameSettingsCard(game);
        var companions = CompanionCard(game);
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
            mine, companions, LaunchCard(game, window),
            Studio.Ui.Card(Studio.Ui.Stack(Studio.Ui.Heading("Categories"), categories)),
            Studio.Ui.Card(Studio.Ui.Stack(new UIElement[] { Studio.Ui.Heading("Performance history") }
                .Concat(sessions.Length > 0 ? sessions : [Studio.Ui.Label("No sessions recorded yet.", color: Studio.Ui.Dim)]).ToArray())));
        if (game.Platform == Platform.Custom)
            panel.Children.Add(Studio.Ui.Row(
                Studio.Ui.Button("Choose cover picture", () =>
                {
                    var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures|*.jpg;*.jpeg;*.png" };
                    if (picker.ShowDialog(window) != true) return;
                    try { Own.SetCover(game.Id, picker.FileName); _monitor.RefreshSoon(0); window.Close(); }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { Dialog.Info(ex.Message, "Cover not set"); }
                }),
                Studio.Ui.Button("Remove from STXCORE", () =>
                {
                    if (!Dialog.Ask("Remove game?", $"“{game.Title}” leaves your library. Nothing is deleted from your PC.", "Remove", "Keep", careful: true)) return;
                    Own.Remove(game.Id);
                    _monitor.RefreshSoon(0);
                    window.Close();
                })));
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
