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
    private static readonly string[] Tabs = ["Deals", "Top sellers", "New", "Coming soon", "Free on Epic"];
    private readonly Func<IEnumerable<Game>> _library;
    private readonly ContentControl _tabs = new() { Focusable = false };
    private readonly WrapPanel _cards = new();
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Dim);
    private readonly TextBox _search = new() { Height = 36, Width = 360, Padding = new Thickness(12, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private string _tab = "Deals";
    private int _asked;

    public StorePage(Func<IEnumerable<Game>> library)
    {
        _library = library;
        Margin = new Thickness(26, 18, 8, 12);
        _search.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = Load(_search.Text.Trim()); };
        var top = Ui.Stack(Ui.Label("Store", 22, bold: true),
            Ui.Label("Games you don't have installed. Clicking one opens its page on Steam or Epic, where you buy it.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 10)),
            Ui.Row(_search, Ui.Button("Search Steam", () => _ = Load(_search.Text.Trim()), true, 36)),
            _tabs, _note);
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _cards });
        IsVisibleChanged += (_, _) => { if (IsVisible && _cards.Children.Count == 0) _ = Load(""); };
    }

    private async Task Load(string term)
    {
        var number = ++_asked;
        var tab = _tab;
        _tabs.Content = Ui.Segments(Tabs, term.Length > 0 ? "" : tab, name => { _tab = name; _search.Clear(); _ = Load(""); });
        _cards.Children.Clear();
        _note.Text = "Loading…";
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
            picture.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        var price = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        if (item.Discount > 0)
            price.Children.Add(new Border
            {
                Child = Ui.Label($"-{item.Discount}%", 11, Ui.Good, true, new Thickness(0)), Background = Ui.Brush("#14352A"),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 8, 0)
            });
        price.Children.Add(Ui.Label(item.Price, 13, Ui.Accent, true, new Thickness(0)));
        var title = Ui.Label(item.Title, 13, bold: true, margin: new Thickness(0, 8, 0, 0));
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;

        var card = new Border
        {
            Child = Ui.Stack(picture, title, price), Width = 262, Padding = new Thickness(8, 8, 8, 12), Margin = new Thickness(0, 0, 16, 16),
            CornerRadius = new CornerRadius(16), Background = Ui.Brush("#121622"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, ToolTip = item.Title, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform()
        };
        void Grow(double to)
        {
            var move = new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(140));
            card.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, move);
            card.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, move);
        }
        card.MouseEnter += (_, _) => { Grow(1.03); card.BorderBrush = Ui.Accent; };
        card.MouseLeave += (_, _) => { Grow(1); card.BorderBrush = Ui.Line; };
        card.MouseLeftButtonUp += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Url) { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Warn("Store page: " + e.Message); }
        };
        return card;
    }
}
