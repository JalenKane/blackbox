using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Blackbox.Core;

namespace Blackbox.App;

public partial class MainWindow : Window
{
    private readonly GameLibrary _library = new();
    private readonly LibraryMonitor _monitor;
    private readonly Dictionary<string, Card> _cards = [];
    private readonly ObservableCollection<Card> _visible = [];
    private readonly Dictionary<Platform, ImageSource?> _logos;
    private List<Game> _games = [];
    private HashSet<string> _runningKeys = [];
    private string _filter = "All games";

    private static void Arrive(System.Windows.FrameworkElement page)
    {
        var lift = new System.Windows.Media.TranslateTransform();
        page.RenderTransform = lift;
        var time = TimeSpan.FromMilliseconds(220);
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        page.BeginAnimation(System.Windows.UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time) { EasingFunction = ease });
        lift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(14, 0, time) { EasingFunction = ease });
    }

    public MainWindow(string? screenshot, string? studioTab = null)
    {
        InitializeComponent();
        Studio.Ui.DarkTitle(this);
        foreach (var page in new System.Windows.FrameworkElement[] { LibraryView, StoreHost, StudioHost, PerformanceHost, SystemHost, OverlaysHost, CapturesHost, SoundHost, DisplayHost, FriendsHost, StorageHost })
            page.IsVisibleChanged += (_, e) => { if (e.NewValue is true && screenshot == null) Arrive(page); };
        Cards.ItemsSource = _visible;
        _logos = _library.Providers.ToDictionary(p => p.Platform, p => Card.ExeIcon(p.Find().ExePath));
        BuildFilters();
        InitControllers(screenshot != null);
        AddSocialButtons();
        BuildSearch();

        _monitor = new LibraryMonitor(_library);
        _monitor.Refreshed += (games, running) => Dispatcher.BeginInvoke(() => Apply(games, running));
        Loaded += (_, _) =>
        {
            if (screenshot != null) _monitor.Start();
            Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)));
            if (screenshot != null)
            {
                _shotPage = studioTab;
                if (studioTab is "Performance" or "System" or "Overlays" or "Captures" or "Storage" or "Store" or "Soundboard" or "Display" or "Friends") ShowPage(studioTab);
                else if (studioTab?.StartsWith("filter:") == true)
                    foreach (var radio in Filters.Children.OfType<RadioButton>().Where(r => (string)r.Content == studioTab[7..])) radio.IsChecked = true;
                else if (studioTab?.Split('/') is [var tab, var section]) { ShowPage("Studio"); _studio.Open(tab, section); }
                CaptureAndExit(screenshot);
            }
        };
        Activated += (_, _) => _monitor.RefreshSoon(300);
    }

    private void BuildFilters()
    {
        var names = new[] { "All games", "Favorites", "Installed", "Updates", "Recently played" }
            .Concat(StatsStore.AllCategories)
            .Concat(_library.Providers.Select(p => Game.PlatformName(p.Platform)));
        var more = new StackPanel { Visibility = System.Windows.Visibility.Collapsed };
        var toggle = Studio.Ui.Button("More filters", () => { }, false, 28);
        toggle.Margin = new System.Windows.Thickness(0, 8, 0, 4);
        toggle.Click += (_, _) =>
        {
            var open = more.Visibility != System.Windows.Visibility.Visible;
            more.Visibility = open ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            toggle.Content = open ? "Fewer filters" : "More filters";
        };
        var shown = 0;
        foreach (var name in names)
        {
            var radio = new RadioButton
            {
                Content = name, GroupName = "filter", IsChecked = name == _filter,
                Foreground = Brushes.White, Margin = new Thickness(6, 5, 0, 5), Cursor = Cursors.Hand
            };
            radio.Checked += (_, _) => { _filter = name; Render(); };
            if (shown++ < 5) Filters.Children.Add(radio);
            else more.Children.Add(radio);
        }
        Filters.Children.Add(toggle);
        Filters.Children.Add(more);
    }

    private void Apply(List<Game> games, HashSet<Platform> running)
    {
        var finished = games.Where(g => g.Install == InstallState.Installed && _games.Any(o => o.Key == g.Key && o.Install != InstallState.Installed))
            .Select(g => g.Title).ToList();
        _games = games;
        _store.Scanned();
        _controllers.SetGames(games);
        Launchers.Children.Clear();
        foreach (var p in _library.Providers.Where(x => x.Platform != Platform.Custom))
        {
            var found = p.Find().Installed;
            var open = running.Contains(p.Platform);
            Launchers.Children.Add(new TextBlock
            {
                Text = $"{(open ? "●" : "○")}  {Game.PlatformName(p.Platform)}",
                Foreground = new SolidColorBrush(open ? Color.FromRgb(61, 220, 151) : found ? Color.FromRgb(201, 207, 221) : Color.FromRgb(89, 96, 118)),
                ToolTip = open ? "Running" : found ? "Installed, not running" : "Not found on this PC",
                FontSize = 12, Margin = new Thickness(6, 3, 0, 3)
            });
        }
        Render();
        if (finished.Count > 0) Status.Text = $"Installed: {string.Join(", ", finished)}.";
        else if (_library.Errors.Count > 0) Status.Text = "Some launchers could not be read. " + string.Join("  ", _library.Errors);
        else if (Status.Text.StartsWith("Scanning"))
            Status.Text = $"{games.Count(g => g.Install == InstallState.Installed)} installed games found. STXCORE opens official launchers; it never downloads games itself.";
    }

    private void Render()
    {
        var term = Game.Normalize(Search.Text);
        var wanted = _games.Where(g => g.Install != InstallState.NotInstalled)
            .Where(g => term.Length == 0 || Game.Normalize(g.Title).Contains(term))
            .Where(g => _filter switch
            {
                "All games" => true,
                "Installed" => g.Install != InstallState.NotInstalled,
                "Updates" => g.Update is UpdateState.UpdateAvailable or UpdateState.Updating,
                "Favorites" => _stats.IsFavorite(g.Key),
                "Recently played" => _stats.Games.GetValueOrDefault(g.Key)?.LastPlayed != null,
                _ when StatsStore.AllCategories.Contains(_filter) => g.Install != InstallState.NotInstalled && _stats.Categories(g.Key, g.Title).Contains(_filter),
                _ => Game.PlatformName(g.Platform) == _filter
            }).ToList();
        wanted = wanted.OrderByDescending(g => _stats.IsFavorite(g.Key)).ToList(); // favorites first, otherwise the same order
        if (_filter == "Recently played") wanted = wanted.OrderByDescending(g => _stats.Games[g.Key].LastPlayed).ToList();

        // Update cards in place so hover and animations survive background refreshes.
        var cards = wanted.Select(g =>
        {
            if (_cards.TryGetValue(g.Key, out var card)) card.Update(g);
            else _cards[g.Key] = card = new Card(g, g.Platform == Platform.Custom ? Card.ExeIcon(g.LaunchData) : _logos[g.Platform]);
            card.Favorite = _stats.IsFavorite(g.Key);
            card.Running = _runningKeys.Contains(g.Key);
            card.SetPlayed(_stats.Games.GetValueOrDefault(g.Key) is { LastPlayed: { } at } s ? $"{StatsStore.Format(s.TotalSeconds)} played · last {at:MMM d}" : " ");
            return card;
        }).ToList();
        for (var i = _visible.Count - 1; i >= 0; i--)
            if (!cards.Contains(_visible[i])) _visible.RemoveAt(i);
        for (var i = 0; i < cards.Count; i++)
        {
            var at = _visible.IndexOf(cards[i]);
            if (at < 0) _visible.Insert(i, cards[i]);
            else if (at != i) _visible.Move(at, i);
        }
        Empty.Visibility = cards.Count == 0 && _games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Card card) return;
        _stats.ToggleFavorite(card.Game.Key, card.Title);
        Render();
    }

    private CustomProvider Own => (CustomProvider)_library.For(Platform.Custom);

    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        var picker = new AddGameWindow(Own.Entries().Select(g => g.Exe)) { Owner = this };
        if (picker.ShowDialog() != true) return;
        var added = 0;
        try
        {
            foreach (var program in picker.Chosen) { Own.Add(program.Name, program.Exe); added++; }
        }
        catch (Exception ex) when (ex is IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            Dialog.Info(ex.Message, "Game not added");
        }
        Status.Text = added == 1 ? $"Added {picker.Chosen[0].Name}." : $"Added {added} games.";
        _monitor.RefreshSoon(0);
    }

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Card card) return;
        if (card.Running) Status.Text = $"{card.Title} is running.";
        else Act(card.Game, card.Primary);
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Card card) return;
        if (card.Game.Install != InstallState.NotInstalled) Act(card.Game, GameAction.Update);
        else if (card.Game.Platform == Platform.Steam && _library.For(Platform.Steam).Find().Installed)
            Status.Text = SteamProvider.OpenStorePage(card.Game.Id).Message;
        else Status.Text = "Steam was not found on this PC.";
    }

    private void Act(Game game, GameAction action)
    {
        // Apply the profile first so the game finds the virtual controller when it starts.
        if (action == GameAction.Play && game.Install == InstallState.Installed) _controllers.Launching(game);
        var result = _library.For(game.Platform).Run(game, action);
        Status.Text = result.Message;
        if (!result.Opened) return;
        // Remember searched games so their install is tracked after a restart. State still comes only from scans.
        if (game.Install == InstallState.NotInstalled)
        {
            try { _library.Save(new CatalogEntry(game.Platform, game.Id, game.Title, game.StoreData)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _monitor.Boost();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Render();
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SteamSearch_Click(sender, e);
    }

    private void SteamSearch_Click(object sender, RoutedEventArgs e)
    {
        ShowPage("Store");
        _store.Search(Search.Text.Trim());
    }

    /// <summary>A game picked in the Store: its Steam page, or the other launcher's own page for it.</summary>
    private void OpenFromStore(Game game)
    {
        if (game.Platform == Platform.Epic && game.StoreData == null)
        {
            // no exact store address for this one, so search Epic for it
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://store.epicgames.com/browse?q=" + Uri.EscapeDataString(game.Title)) { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Status.Text = "Could not open your browser."; }
        }
        else if (game.Platform != Platform.Steam) Act(game, new Card(game, null).Primary);
        else if (_library.For(Platform.Steam).Find().Installed) Status.Text = SteamProvider.OpenStorePage(game.Id).Message;
        else Status.Text = "Steam was not found on this PC.";
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        Status.Text = "Scanning your launchers…";
        _monitor.RefreshSoon(0);
    }

    private string? _shotPage;

    private static void Render(FrameworkElement root, Brush background, string path)
    {
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            dc.DrawRectangle(background, null, area);
            dc.DrawRectangle(new VisualBrush(root), null, area);
        }
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    private async void CaptureAndExit(string path)
    {
        await Task.Delay(5000);
        if (_shotPage == "BigScreen")
        {
            var big = new BigScreenWindow(BigScreenCards, () => [], _ => { });
            big.Show();
            await Task.Delay(4000);
            Render((FrameworkElement)big.Content, big.Background, path);
            big.Close();
            Close();
            return;
        }
        var bitmap = new RenderTargetBitmap((int)Root.ActualWidth, (int)Root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var backdrop = new DrawingVisual();
        using (var dc = backdrop.RenderOpen())
        {
            var area = new Rect(0, 0, Root.ActualWidth, Root.ActualHeight);
            dc.DrawRectangle(Background, null, area);
            dc.DrawRectangle(new VisualBrush(Root), null, area);
        }
        bitmap.Render(backdrop);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) png.Save(file);
        Close();
    }
}
