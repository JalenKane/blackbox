using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Games you don't have, from Steam and Epic. A click opens the game's own store page.</summary>
public sealed class StorePage : DockPanel
{
    private static readonly string[] Tabs = ["Steam", "GOG", "By launcher", "Deals", "Top sellers", "New", "Coming soon", "Free on Epic"];
    private readonly Func<IEnumerable<Game>> _library;
    private readonly ContentControl _tabs = new() { Focusable = false };
    private readonly WrapPanel _cards = new();
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Dim);
    private readonly TextBox _search = new() { Height = 36, Width = 360, Padding = new Thickness(12, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private string _tab = "Steam", _launcher = "Epic Games";
    private readonly Action<Game> _open;
    private int _asked;

    public StorePage(Func<IEnumerable<Game>> library, Action<Game> open)
    {
        _library = library;
        _open = open;
        Margin = new Thickness(26, 18, 8, 12);
        _search.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = Load(_search.Text.Trim()); };
        var top = Ui.Stack(Ui.Label("Store", 22, bold: true),
            Ui.Label("Games you don't have installed. Clicking one opens its page on Steam or Epic, where you buy it.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 10)),
            Ui.Row(_search, Ui.Button("Search Steam", () => _ = Load(_search.Text.Trim()), true, 36)),
            _tabs, _note);
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _cards });
        IsVisibleChanged += (_, _) => { if (IsVisible && (_cards.Children.Count == 0 || _tab == "By launcher" && _search.Text.Length == 0)) _ = Load(""); };
    }

    /// <summary>The first scan can finish after the page is already open.</summary>
    public void Scanned()
    {
        if (IsVisible && _cards.Children.Count == 0 && _tab == "By launcher" && _search.Text.Length == 0) _ = Load("");
    }

    public void Search(string term)
    {
        _search.Text = term;
        _ = Load(term);
    }

    /// <summary>A listed game that is not installed, with the same cover art the library used.</summary>
    private UIElement Listed(Game game)
    {
        var art = new Card(game, null);
        var picture = new Border { Height = 200, CornerRadius = new CornerRadius(12), Background = art.Tint };
        void Paint() { if (art.Art != null) picture.Background = new ImageBrush(art.Art) { Stretch = art.ArtStretch }; }
        art.PropertyChanged += (_, _) => Paint();
        Paint();
        return Tile(picture, game.Title, Ui.Label(Game.PlatformName(game.Platform), 11, Ui.Dim, margin: new Thickness(0, 6, 0, 0)), () => _open(game));
    }

    private async Task Load(string term)
    {
        var number = ++_asked;
        var tab = _tab;
        _tabs.Content = Ui.Segments(Tabs, term.Length > 0 ? "" : tab, name => { _tab = name; _search.Clear(); _ = Load(""); });
        _cards.Children.Clear();
        _note.Text = "Loading…";
        if (term.Length == 0 && tab == "By launcher")
        {
            ShowListed(0);
            return;
        }
        if (term.Length == 0 && tab is "Steam" or "GOG")
        {
            await More(number, tab, 0);
            return;
        }
        try
        {
            var items = term.Length > 0 ? await Store.Search(term) : tab switch
            {
                "Top sellers" => await Store.Featured("top_sellers"),
                "New" => await Store.Featured("new_releases"),
                "Coming soon" => await Store.Featured("coming_soon"),
                "Free on Epic" => await Store.EpicFree(),
                _ => await Store.Featured("specials")
            };
            if (number != _asked) return; // something newer was asked for
            var have = _library().Where(g => g.Install != InstallState.NotInstalled).Select(g => Game.Normalize(g.Title)).ToHashSet();
            var shown = items.Where(i => !have.Contains(Game.Normalize(i.Title))).ToList();
            foreach (var item in shown) _cards.Children.Add(Card(item));
            _note.Text = shown.Count == 0 ? "Nothing found." : "";
        }
        catch (Exception e)
        {
            Log.Warn("Store: " + e.Message);
            if (number == _asked) _note.Text = "Could not reach the store. Check your internet and pick a tab to try again.";
        }
    }

    /// <summary>One page of a whole catalogue, with a button for the next.</summary>
    private async Task More(int number, string tab, int page)
    {
        _note.Text = "Loading…";
        try
        {
            var items = tab == "GOG" ? await Store.GogPage(page) : await Store.SteamPage(page);
            if (number != _asked) return;
            var have = _library().Where(g => g.Install != InstallState.NotInstalled).Select(g => Game.Normalize(g.Title)).ToHashSet();
            foreach (var item in items.Where(i => !have.Contains(Game.Normalize(i.Title)))) _cards.Children.Add(Card(item));
            _note.Text = "";
            if (items.Count > 0) Next(() => _ = More(number, tab, page + 1));
        }
        catch (Exception e)
        {
            Log.Warn("Store: " + e.Message);
            if (number != _asked) return;
            _note.Text = "Could not reach the store. Check your internet and try again.";
            Next(() => _ = More(number, tab, page));
        }
    }

    private void Next(Action load)
    {
        Button button = null!;
        button = Ui.Button("Show more", () => { _cards.Children.Remove(button); load(); }, true, 44);
        button.Width = 262;
        button.VerticalAlignment = VerticalAlignment.Center;
        _cards.Children.Add(button);
    }

    /// <summary>The titles kept in the app, for the launcher picked, a screenful at a time.</summary>
    private void ShowListed(int page)
    {
        var all = _library().Where(g => g.Install == InstallState.NotInstalled).ToList();
        if (page == 0)
        {
            _cards.Children.Clear();
            var names = all.Select(g => Game.PlatformName(g.Platform)).Distinct().ToList();
            if (names.Count > 0 && !names.Contains(_launcher)) _launcher = names[0];
            var picker = Ui.Segments(names, _launcher, name => { _launcher = name; ShowListed(0); });
            picker.Width = double.NaN;
            var row = new Border { Child = picker, Width = 1100, HorizontalAlignment = HorizontalAlignment.Left };
            _cards.Children.Add(row);
        }
        var mine = all.Where(g => Game.PlatformName(g.Platform) == _launcher).OrderBy(g => g.Title).ToList();
        foreach (var game in mine.Skip(page * Store.PageSize).Take(Store.PageSize)) _cards.Children.Add(Listed(game));
        _note.Text = all.Count == 0 ? "Still scanning your games. Open this tab again in a moment." : $"{mine.Count} games for {_launcher}";
        if (mine.Count > (page + 1) * Store.PageSize) Next(() => ShowListed(page + 1));
    }

    private static UIElement Card(StoreItem item)
    {
        var picture = new Border { Height = 122, CornerRadius = new CornerRadius(12), Background = Ui.Brush("#1C2234") };
        if (Uri.TryCreate(item.Image, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = address;
            image.DecodePixelWidth = 520;
            image.EndInit();
            var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            picture.Background = brush;
            if (Uri.TryCreate(item.Fallback, UriKind.Absolute, out var other) && other.Scheme == Uri.UriSchemeHttps)
                image.DownloadFailed += (_, _) => brush.ImageSource = new BitmapImage(other);
        }
        var price = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        if (item.Discount > 0)
            price.Children.Add(new Border
            {
                Child = Ui.Label($"-{item.Discount}%", 11, Ui.Good, true, new Thickness(0)), Background = Ui.Brush("#14352A"),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 8, 0)
            });
        price.Children.Add(Ui.Label(item.Price, 13, Ui.Accent, true, new Thickness(0)));
        return Tile(picture, item.Title, price, () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Url) { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Warn("Store page: " + e.Message); }
        });
    }

    private static UIElement Tile(Border picture, string name, UIElement below, Action clicked)
    {
        var title = Ui.Label(name, 13, bold: true, margin: new Thickness(0, 8, 0, 0));
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;

        var card = new Border
        {
            Child = Ui.Stack(picture, title, below), Width = 262, Padding = new Thickness(8, 8, 8, 12), Margin = new Thickness(0, 0, 16, 16),
            CornerRadius = new CornerRadius(16), Background = Ui.Brush("#121622"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, ToolTip = name, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform()
        };
        void Grow(double to)
        {
            var move = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(140));
            card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, move);
            card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, move);
        }
        card.MouseEnter += (_, _) => { Grow(1.03); card.BorderBrush = Ui.Accent; };
        card.MouseLeave += (_, _) => { Grow(1); card.BorderBrush = Ui.Line; };
        card.MouseLeftButtonUp += (_, _) => clicked();
        return card;
    }
}
