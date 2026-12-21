using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>The search box in the sidebar: finds any feature, setting or installed game and goes straight to it.</summary>
public partial class MainWindow
{
    /// <param name="Words">Other words people might type for it.</param>
    /// <param name="Tab">A tab on that page, such as Configure/Sticks.</param>
    /// <param name="Spot">The words on screen to scroll to and point out.</param>
    private sealed record Found(string Name, string Where, string Words, string Page, string? Tab = null, string? Spot = null);

    private static readonly Found[] Everything =
    [
        new("Library", "Library", "my games installed play", "Library"),
        new("Add a game", "Library", "custom program exe", "Library"),
        new("Store", "Store", "buy deals free prices top sellers new coming soon", "Store"),
        new("Big Screen", "Big Screen", "tv couch full screen", "BigScreen"),

        new("Deadzone", "Controller Studio · Sticks", "dead zone deadzones shape inner outer square circle hybrid hexagon stx cancel cross", "Studio", "Configure/Sticks", "Deadzone shape"),
        new("Stick sensitivity", "Controller Studio · Sticks", "aim speed curve anti-deadzone response", "Studio", "Configure/Sticks", "Sensitivity"),
        new("Swap sticks", "Controller Studio · Sticks", "southpaw left right", "Studio", "Configure/Sticks", "Swap left and right sticks"),
        new("Button remapping", "Controller Studio · Buttons", "buttons bind keyboard mouse turbo rapid fire", "Studio", "Configure/Buttons"),
        new("Triggers", "Controller Studio · Triggers", "l2 r2 trigger deadzone", "Studio", "Configure/Triggers"),
        new("Gyro", "Controller Studio · Gyro", "motion aim tilt", "Studio", "Configure/Gyro"),
        new("Light bar colour", "Controller Studio · Extras", "lightbar led color rgb lights", "Studio", "Configure/Extras", "Light bar colour"),
        new("Macros", "Tune · Macros", "macro combo record sequence script auto press", "Macros"),
        new("Vibration strength", "Controller Studio · Extras", "rumble haptics shake", "Studio", "Configure/Extras", "Vibration strength"),
        new("Stick drift test", "Controller Studio · Tester", "drifting check", "Studio", "Tester", "Stick drift test"),
        new("Controller tester", "Controller Studio · Tester", "test buttons input battery", "Studio", "Tester"),
        new("Controller profiles", "Controller Studio · Profiles", "import export rename duplicate per game", "Studio", "Profiles"),
        new("Controller shortcuts", "Controller Studio · Settings", "ps button combo hotkey clip button", "Studio", "Settings", "Controller shortcuts"),
        new("Back up my profiles", "Controller Studio · Settings", "cloud account sync restore save profiles", "Studio", "Settings", "Profiles in your account"),
        new("Controller settings", "Controller Studio · Settings", "virtual xbox playstation hide drivers auto switch notifications", "Studio", "Settings"),

        new("Friends", "Friends", "add friend request online", "Friends", null, "Add a friend"),
        new("Profile picture", "Friends", "avatar photo upload", "Friends"),
        new("Send a profile to a friend", "Friends", "share settings", "Friends"),
        new("What my friends see", "Friends", "privacy playing pop up notifications", "Friends", null, "Let my friends see what I'm playing"),

        new("Recording and clips", "Captures", "record video capture replay length resolution fps quality", "Captures", null, "Clip settings"),
        new("Microphone in clips", "Captures", "mic voice audio sound", "Captures", null, "Record my microphone too"),
        new("Clip shortcut", "Captures", "clip key screenshot key hotkey chime", "Captures", null, "Clip shortcut"),
        new("Voice command", "Captures", "core clip that speech say", "Captures", null, "Voice command"),
        new("Delete clips", "Captures", "recent captures remove videos screenshots", "Captures", null, "Recent captures"),
        new("Disk space and clip folder", "Captures", "storage low full where save", "Captures", null, "Save to"),
        new("Soundboard", "Soundboard", "sounds myinstants meme keybinds", "Soundboard"),

        new("Crosshair", "Overlays", "aim reticle dot colour", "Overlays", "Crosshair"),
        new("Deadzone overlay", "Overlays", "dead zone stick overlay in game on screen", "Overlays", "Deadzone", "Deadzone overlay"),
        new("FPS overlay", "Overlays", "frames counter fps temperature", "Overlays", "FPS", "FPS overlay"),
        new("Music overlay", "Overlays", "song spotify lyrics player", "Overlays", "Music", "Music overlay"),
        new("Music and volume keys", "Overlays", "volume up down pause next previous shortcut", "Overlays", "Music", "Volume keys"),
        new("Hide all overlays", "Overlays", "hotkey hide", "Overlays", "Hide key"),
        new("Display colours", "Display", "gamma brightness contrast saturation vibrance warmth preset movie night colors", "Display"),
        new("Performance", "Performance", "frame time gpu cpu history", "Performance"),
        new("Storage", "Storage", "drives game sizes space", "Storage"),

        new("Microphone and speakers", "Settings", "audio input output headset device call", "System", "Audio", "Devices for calls"),
        new("Link your phone", "Settings", "phone qr code mobile website notifications launch", "System", "Phone", "Link your phone"),
        new("Voice isolation and volume", "Settings", "noise cancellation sensitivity call voice loud", "System", "Audio", "Your voice"),
        new("Start with Windows", "Settings", "startup background tray boot", "System", null, "Startup and background"),
        new("Game summary", "Settings", "time played after a game", "System", null, "Settings backup"),
        new("Settings backup", "Settings", "restore export settings", "System", null, "Settings backup"),
        new("Updates", "Settings", "check for updates version", "System", null, "Updates"),
        new("Change password", "Settings", "account password", "System", null, "Account"),
        new("Report a problem", "Settings", "bug help broken send", "System", null, "Report a problem"),
        new("Tutorial", "Settings", "tour guide how to", "System", null, "Tutorial"),
        new("Admin", "Admin", "accounts installs reset password users", "Admin"),
        new("Supporter badge and Support button", "Admin", "ko-fi money tip donate", "Admin", null, "Support button"),
    ];

    private TextBox _find = null!;
    private readonly StackPanel _results = new();

    private void BuildSearch()
    {
        var sidebar = (StackPanel)LibraryNav.Parent;
        var scroller = (ScrollViewer)sidebar.Parent;
        var column = (DockPanel)scroller.Parent;

        _find = new TextBox { Height = 34, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Search everything (Ctrl+K)" };
        var hint = Ui.Label("Search everything…", 12, Ui.Dim, margin: new Thickness(13, 0, 0, 0));
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        var box = new Grid { Margin = new Thickness(0, -10, 0, 10) };
        box.Children.Add(_find);
        box.Children.Add(hint);
        DockPanel.SetDock(box, Dock.Top);
        column.Children.Insert(1, box); // under the logo

        // the controller profile has its own place at the bottom, so it is never cut off
        DockPanel.SetDock(_quick, Dock.Bottom);
        column.Children.Insert(2, _quick);

        var results = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _results, Visibility = Visibility.Collapsed };
        var rest = new Grid();
        column.Children.Remove(scroller);
        rest.Children.Add(scroller);
        rest.Children.Add(results);
        column.Children.Add(rest);

        _find.TextChanged += (_, _) =>
        {
            var term = _find.Text.Trim();
            hint.Visibility = _find.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            scroller.Visibility = term.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            results.Visibility = term.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowResults(term);
        };
        _find.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _find.Clear();
            else if (e.Key == Key.Enter && _results.Children.OfType<Button>().FirstOrDefault()?.Tag is Action first) first();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.K || (Keyboard.Modifiers & ModifierKeys.Control) == 0 || _tour != null) return;
            _find.Focus();
            _find.SelectAll();
            e.Handled = true;
        };
    }

    // spaces and punctuation don't count, so "dead zone" finds "Deadzone" and the other way round
    private static string Plain(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Best first: the name starts with it, the name has it, then the other words.</summary>
    private static int Rank(Found f, string term) =>
        Plain(f.Name).StartsWith(term, StringComparison.Ordinal) ? 0 : Plain(f.Name).Contains(term, StringComparison.Ordinal) ? 1
        : Plain(f.Words).Contains(term, StringComparison.Ordinal) ? 2 : -1;

    private void ShowResults(string typed)
    {
        _results.Children.Clear();
        var term = Plain(typed);
        if (term.Length == 0) return;

        var features = Everything.Where(f => f.Page != "Admin" || AdminNav.Visibility == Visibility.Visible)
            .Select(f => (f, rank: Rank(f, term))).Where(x => x.rank >= 0).OrderBy(x => x.rank)
            .Select(x => (x.f.Name, x.f.Where, Open: (Action)(() => Open(x.f))));
        var games = _games.Where(g => g.Install == InstallState.Installed && Plain(g.Title).Contains(term, StringComparison.Ordinal))
            .Select(g => (Name: g.Title, Where: "Game", Open: (Action)(() => { _find.Clear(); ShowPage("Library"); ShowGamePage(g); })));

        foreach (var (name, where, open) in features.Concat(games).Take(12))
        {
            var words = Ui.Stack(Ui.Label(name, 13, Brushes.White, bold: true), Ui.Label(where, 10, Ui.Dim));
            var button = new Button { Content = words, Height = 46, Margin = new Thickness(0, 0, 0, 2), Tag = open, Style = (Style)Application.Current.Resources["Nav"] };
            button.Click += (_, _) => open();
            _results.Children.Add(button);
        }
        if (_results.Children.Count == 0) _results.Children.Add(Ui.Label("Nothing by that name.", 12, Ui.Dim, margin: new Thickness(6, 4, 0, 0)));
    }

    private void Open(Found f)
    {
        _find.Clear();
        if (f.Page == "BigScreen") { BigScreen_Click(this, new RoutedEventArgs()); return; }
        ShowPage(f.Page);
        if (f.Page == "System" && f.Tab != null) _settingsPage?.Show(f.Tab);
        if (f.Page == "Studio" && f.Tab != null) { var parts = f.Tab.Split('/'); _studio.Open(parts[0], parts.Length > 1 ? parts[1] : null); }
        if (f.Page == "Overlays" && f.Tab != null) (OverlaysHost.Content as OverlaysPage)?.Open(f.Tab);
        if (f.Spot != null) Dispatcher.BeginInvoke(() => Reveal(Root, f.Spot), DispatcherPriority.ContextIdle);
    }

    /// <summary>Scrolls to the first thing on screen with these words and blinks it.</summary>
    private static bool Reveal(DependencyObject part, string words)
    {
        if (part is UIElement { Visibility: not Visibility.Visible }) return false;
        if (part is TextBlock text && text.Text == words || part is CheckBox { Content: string label } && label == words)
        {
            var spot = (FrameworkElement)part;
            spot.BringIntoView(new Rect(0, 0, 10, 300)); // asking for room below puts it near the top
            spot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.15, TimeSpan.FromMilliseconds(260)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop });
            return true;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++)
            if (Reveal(VisualTreeHelper.GetChild(part, i), words)) return true;
        return false;
    }
}
