using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Blackbox.App.Studio;

namespace Blackbox.App;

/// <param name="Target">The sidebar button to light up; null for a card in the middle of the window.</param>
public sealed record TourStep(string? Page, FrameworkElement? Target, string Icon, string Title, string Text);

/// <summary>The guided tour: dims the app, lights up one part at a time and says what it is for.</summary>
public sealed class Tour : Grid
{
    private readonly IReadOnlyList<TourStep> _steps;
    private readonly FrameworkElement _area;
    private readonly Action<string> _show;
    private readonly Action _done;
    private readonly RectangleGeometry _all = new(), _hole = new() { RadiusX = 12, RadiusY = 12 };
    private readonly System.Windows.Shapes.Path _ring;
    private readonly Border _card;
    private readonly TranslateTransform _place = new(), _slide = new();
    private readonly StackPanel _body = new();
    private int _at;

    public Tour(FrameworkElement area, IReadOnlyList<TourStep> steps, Action<string> show, Action done)
    {
        (_area, _steps, _show, _done) = (area, steps, show, done);
        Focusable = true;
        FocusVisualStyle = null;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        var shade = new GeometryGroup { FillRule = FillRule.EvenOdd };
        shade.Children.Add(_all);
        shade.Children.Add(_hole);
        Children.Add(new System.Windows.Shapes.Path { Data = shade, Fill = Ui.Brush("#E006070B") });
        _ring = new System.Windows.Shapes.Path
        {
            Data = _hole, Stroke = Ui.Accent, StrokeThickness = 2, IsHitTestVisible = false,
            Effect = new DropShadowEffect { Color = Color.FromRgb(139, 110, 255), BlurRadius = 28, ShadowDepth = 0, Opacity = 1 },
        };
        Children.Add(_ring);
        _ring.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(1.1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

        _body.RenderTransform = _slide;
        _card = new Border
        {
            Width = 420, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(20), Padding = new Thickness(28, 24, 28, 20), RenderTransform = _place,
            Background = new LinearGradientBrush(Color.FromRgb(30, 24, 62), Color.FromRgb(15, 17, 25), 70),
            BorderBrush = Ui.Brush("#4A3A99"), BorderThickness = new Thickness(1), Child = _body,
            Effect = new DropShadowEffect { BlurRadius = 50, ShadowDepth = 14, Direction = 270, Opacity = 0.55 },
        };
        Children.Add(_card);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) _done();
            else if (e.Key == Key.Right) Go(_at + 1);
            else if (e.Key == Key.Left) Go(_at - 1);
            else return;
            e.Handled = true;
        };
        SizeChanged += (_, _) => Position(false);
        Loaded += (_, _) =>
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(400)));
            Go(_at);
        };
    }

    public void Go(int step)
    {
        if (step >= _steps.Count) { _done(); return; }
        _at = Math.Max(0, step);
        var now = _steps[_at];
        if (now.Page != null) _show(now.Page);
        Fill(now);
        // the page and sidebar settle before the light moves to them
        Dispatcher.BeginInvoke(() => Position(IsVisible), DispatcherPriority.Loaded);
    }

    private void Fill(TourStep step)
    {
        var first = _at == 0;
        var last = _at == _steps.Count - 1;
        var middle = step.Target == null;

        var icon = new Border
        {
            Width = 58, Height = 58, CornerRadius = new CornerRadius(16), Background = Ui.Accent,
            HorizontalAlignment = middle ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = step.Icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26,
                Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var title = Ui.Label(step.Title, middle ? 28 : 22, Brushes.White, bold: true, margin: new Thickness(0, 16, 0, 8));
        var text = Ui.Label(step.Text, 14, Ui.Brush("#B9C0D4"));
        text.LineHeight = 21;
        if (middle) title.TextAlignment = text.TextAlignment = TextAlignment.Center;

        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 16) };
        for (var i = 0; i < _steps.Count; i++)
            dots.Children.Add(new Border
            {
                Width = i == _at ? 22 : 7, Height = 7, CornerRadius = new CornerRadius(4), Margin = new Thickness(3, 0, 3, 0),
                Background = i <= _at ? Ui.Accent : Ui.Brush("#2C3247"),
            });

        var next = Ui.Button(last ? "Start playing" : first ? "Show me around" : "Next", () => Go(_at + 1), true, 40);
        next.MinWidth = 130;
        next.Margin = new Thickness(0, 0, 0, 6);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (!first) right.Children.Add(Ui.Button("Back", () => Go(_at - 1), false, 40));
        right.Children.Add(next);
        var buttons = new DockPanel();
        if (!last)
        {
            var skip = Ui.Button("Skip", () => _done(), false, 40);
            DockPanel.SetDock(skip, Dock.Left);
            buttons.Children.Add(skip);
        }
        buttons.Children.Add(right);

        _body.Children.Clear();
        foreach (var part in new UIElement[] { icon, title, text, dots, buttons }) _body.Children.Add(part);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease });
        Dispatcher.BeginInvoke(() => Keyboard.Focus(next), DispatcherPriority.Input);
    }

    private void Position(bool animate)
    {
        if (ActualWidth <= 0) return;
        _all.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        var target = _steps[_at].Target;
        _card.UpdateLayout();
        _card.Measure(new Size(_card.Width, double.PositiveInfinity));
        double width = _card.Width, height = _card.DesiredSize.Height;

        Rect hole;
        Point card;
        if (target != null)
        {
            target.BringIntoView();
            _area.UpdateLayout();
            hole = target.TransformToAncestor(_area).TransformBounds(new Rect(target.RenderSize));
            hole.Inflate(5, 3);
            card = new Point(hole.Right + 24, Math.Clamp(hole.Top - 60, 16, Math.Max(16, ActualHeight - height - 16)));
        }
        else
        {
            hole = new Rect(ActualWidth / 2, ActualHeight / 2, 0, 0);
            card = new Point((ActualWidth - width) / 2, Math.Max(16, (ActualHeight - height) / 2));
        }
        _ring.Visibility = target != null ? Visibility.Visible : Visibility.Hidden;

        if (!animate)
        {
            // set outright, so it is right even before the first frame is drawn
            _hole.BeginAnimation(RectangleGeometry.RectProperty, null);
            _place.BeginAnimation(TranslateTransform.XProperty, null);
            _place.BeginAnimation(TranslateTransform.YProperty, null);
            (_hole.Rect, _place.X, _place.Y) = (hole, card.X, card.Y);
            return;
        }
        var time = TimeSpan.FromMilliseconds(450);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        _hole.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(hole, time) { EasingFunction = ease });
        _place.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(card.X, time) { EasingFunction = ease });
        _place.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(card.Y, time) { EasingFunction = ease });
    }
}

public partial class MainWindow
{
    private Tour? _tour;

    /// <summary>Shows the tour the first time STXCORE is opened, or again when asked from the System page.</summary>
    private void ShowTour(bool again = false)
    {
        if (_tour != null || _updateScreen != null || !IsVisible || (!again && (_preview || _settings.TourSeen))) return;
        TourStep[] steps =
        [
            new(null, null, "\uE734", "Welcome to STXCORE", "Your games, controller, overlays, clips and friends in one place. Here is a one-minute look around."),
            new("Library", LibraryNav, "\uE8F1", "Library", "The games installed on this PC show up here by themselves. Use the list next to the search bar to show favourites, updates or one launcher."),
            new("Store", StoreNav, "\uE719", "Store", "Browse games you don't have, with prices and deals. Picking one opens its store, where you buy and install it."),
            new("Friends", FriendsNav, "\uE716", "Friends", "Add people by their username and upload a picture. You get a pop-up when a friend starts a game."),
            new("Studio", StudioNav, "\uE7FC", "Controller Studio", "Plug in or pair your controller, set deadzones and triggers, then press Activate now. The Tester tab shows your sticks live."),
            new("Overlays", OverlaysNav, "\uE81E", "Overlays", "Put a crosshair, an FPS readout or your music on top of a game."),
            new("Macros", MacrosNav, "\uE945", "Macros", "Record a set of button presses once, then play it back with one button."),
            new("Display", DisplayNav, "\uE7F4", "Display", "Change how colours look for games or movies with presets and sliders."),
            new("Performance", PerformanceNav, "\uE9D9", "Performance", "See your FPS and how hard your PC is working, and look back at past sessions."),
            new("Captures", CapturesNav, "\uE714", "Captures", "Record clips and screenshots with a key, or turn on the voice command and say \u201ccore clip that\u201d."),
            new("Soundboard", SoundNav, "\uE767", "Soundboard", "Find sounds, give them keys and play them while you game."),
            new("Storage", StorageNav, "\uEDA2", "Storage", "See how much room each game takes on your drives."),
            new("System", SystemNav, "\uE713", "Settings", "Startup, backups, updates, sounds and problem reports live here. You can replay this tour from this page too."),
            new("Library", _find, "\uE721", "Search everything", "Type here, or press Ctrl+K, to jump to any page or setting."),
            new("Library", null, "\uE73E", "You're all set", "That's the tour. Have fun."),
        ];
        _tour = new Tour(Root, steps, ShowPage, () =>
        {
            Root.Children.Remove(_tour);
            _tour = null;
            _settings.TourSeen = true;
            _settings.SeenVersion = Blackbox.Core.Updater.Current.ToString(3); // the tour covers what's new
            _settings.Save();
        });
        Grid.SetColumnSpan(_tour, 2);
        Panel.SetZIndex(_tour, 90); // under the update screen
        Root.Children.Add(_tour);
    }
}
