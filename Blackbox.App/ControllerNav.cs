using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core.Controllers;

namespace Blackbox.App;

/// <summary>
/// Big Screen for the whole app: a controller moves a highlight between everything that can be clicked.
/// It only listens while one of STXCORE's windows is in front, never while a game is.
/// </summary>
public sealed class ControllerNav
{
    private readonly Func<IReadOnlyList<Device>> _devices;
    private readonly Window _main;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly Action<int> _page;
    private readonly Action _games, _leave;
    private FrameworkElement? _current;
    private Adorner? _ring;
    private Point _last;
    private Pad _held;
    private DateTime _repeatAt;
    private bool _armed;
    private static ContextMenu? _menu;

    static ControllerNav() => EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
        new RoutedEventHandler((sender, _) => _menu = (ContextMenu)sender));

    public ControllerNav(Window main, Func<IReadOnlyList<Device>> devices, Action<int> page, Action games, Action leave)
    {
        (_main, _devices, _page, _games, _leave) = (main, devices, page, games, leave);
        _timer.Tick += (_, _) => Poll();
    }

    public bool Running => _timer.IsEnabled;

    public void Start()
    {
        (_armed, _current, _last) = (false, null, new Point(400, 200));
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        Highlight(null);
    }

    private Window? Front => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);

    private void Poll()
    {
        // while a game or the games screen has the controller, forget what was held: its B must not close us too
        if (Front is not { } window || window is BigScreenWindow) { _armed = false; return; }
        var now = Pad.None;
        var scroll = 0f;
        foreach (var d in _devices())
        {
            var s = d.Read();
            now |= s.Buttons & (Pad.South | Pad.East | Pad.LB | Pad.RB | Pad.Start | Pad.Up | Pad.Down | Pad.Left | Pad.Right);
            if (s.LX < -0.6f) now |= Pad.Left;
            if (s.LX > 0.6f) now |= Pad.Right;
            if (s.LY > 0.6f) now |= Pad.Up;
            if (s.LY < -0.6f) now |= Pad.Down;
            if (Math.Abs(s.RY) > 0.3f) scroll = s.RY;
        }
        if (scroll != 0) Scroll(window, -scroll * 28);
        // wait until everything is let go once, so the press that got here isn't acted on twice
        if (!_armed) { _armed = now == Pad.None; _held = now; return; }
        var fresh = now & ~_held;
        var moving = now & (Pad.Up | Pad.Down | Pad.Left | Pad.Right);
        if (fresh != Pad.None) _repeatAt = DateTime.UtcNow.AddMilliseconds(420);
        else if (moving != Pad.None && DateTime.UtcNow >= _repeatAt) { fresh = moving; _repeatAt = DateTime.UtcNow.AddMilliseconds(120); }
        _held = now;
        foreach (var button in PadNames.All.Where(b => (fresh & b) != 0)) Press(button);
    }

    internal void Press(Pad button)
    {
        var window = Front ?? _main;
        var menu = _menu is { IsOpen: true } ? _menu : null;
        if (button == Pad.East)
        {
            if (menu != null) menu.IsOpen = false;
            else if (window != _main) window.Close();
            else _leave();
            return;
        }
        if (menu == null && window == _main)
        {
            if (button == Pad.Start) { _games(); return; }
            if (button is Pad.LB or Pad.RB)
            {
                Highlight(null);
                _page(button == Pad.LB ? -1 : 1);
                return;
            }
        }
        var items = Targets(menu as FrameworkElement ?? window.Content as FrameworkElement);
        if (items.Count == 0) return;
        var from = menu as FrameworkElement ?? window.Content as FrameworkElement;
        // a page that redrew itself threw the old control away: take whatever is now where it was
        if (_current == null || items.All(i => i.Element != _current))
        {
            Highlight(items.MinBy(i => (Middle(i.Area) - _last).Length).Element);
            if (button != Pad.South) return;
        }
        var here = items.First(i => i.Element == _current);
        _last = Middle(here.Area);

        if (button == Pad.South) Click(here.Element);
        else if (button is Pad.Left or Pad.Right && here.Element is Slider slider)
            slider.Value += (button == Pad.Right ? 1 : -1) * (slider.Maximum - slider.Minimum) / 25;
        else if (button is Pad.Left or Pad.Right && here.Element is ComboBox combo && combo.Items.Count > 0)
            combo.SelectedIndex = Math.Clamp(combo.SelectedIndex + (button == Pad.Right ? 1 : -1), 0, combo.Items.Count - 1);
        else
        {
            var (dx, dy) = button switch { Pad.Left => (-1, 0), Pad.Right => (1, 0), Pad.Up => (0, -1), Pad.Down => (0, 1), _ => (0, 0) };
            if (dx == 0 && dy == 0) return;
            var best = items.Where(i => i.Element != _current)
                .Select(i =>
                {
                    var to = Middle(i.Area) - _last;
                    var along = to.X * dx + to.Y * dy;
                    var aside = Math.Abs(to.X * dy) + Math.Abs(to.Y * dx);
                    return (i.Element, i.Area, along, cost: along + aside * 2.5);
                })
                .Where(i => i.along > 4).OrderBy(i => i.cost).FirstOrDefault();
            if (best.Element == null) return;
            Highlight(best.Element);
            best.Element.BringIntoView();
            _last = Middle(best.Area);
        }
    }

    private static Point Middle(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private static List<(FrameworkElement Element, Rect Area)> Targets(FrameworkElement? root)
    {
        var found = new List<(FrameworkElement, Rect)>();
        void Walk(DependencyObject part)
        {
            if (part is UIElement { Visibility: not Visibility.Visible }) return;
            if (part is FrameworkElement { IsEnabled: true, ActualWidth: > 4, ActualHeight: > 4 } e
                && e is ButtonBase or ComboBox or Slider or TextBox or PasswordBox or MenuItem or ListBoxItem)
            {
                found.Add((e, e.TransformToAncestor(root!).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight))));
                return; // what is inside it belongs to it
            }
            if (part is ScrollBar) return;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++) Walk(VisualTreeHelper.GetChild(part, i));
        }
        if (root != null) Walk(root);
        return found;
    }

    private static void Click(FrameworkElement e)
    {
        // later, so a dialog the click opens doesn't hold up the controller
        e.Dispatcher.BeginInvoke(() =>
        {
            switch (e)
            {
                case ButtonBase button:
                    typeof(ButtonBase).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(button, null);
                    break;
                case ComboBox combo when combo.Items.Count > 0:
                    combo.SelectedIndex = (combo.SelectedIndex + 1) % combo.Items.Count;
                    break;
                case MenuItem item:
                    (new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke) as IInvokeProvider)?.Invoke();
                    if (item.Parent is ContextMenu menu) menu.IsOpen = false;
                    break;
                case ListBoxItem row:
                    row.IsSelected = true;
                    break;
                default:
                    e.Focus();
                    break;
            }
        });
    }

    private void Scroll(Window window, double by)
    {
        DependencyObject? part = _current;
        while (part != null && part is not ScrollViewer { ScrollableHeight: > 0 }) part = VisualTreeHelper.GetParent(part);
        if (part is ScrollViewer view) view.ScrollToVerticalOffset(view.VerticalOffset + by);
    }

    private void Highlight(FrameworkElement? e)
    {
        if (_ring != null) (VisualTreeHelper.GetParent(_ring) as AdornerLayer)?.Remove(_ring);
        (_ring, _current) = (null, e);
        if (e == null || AdornerLayer.GetAdornerLayer(e) is not { } layer) return;
        layer.Add(_ring = new Ring(e));
    }

    private sealed class Ring(UIElement element) : Adorner(element)
    {
        protected override void OnRender(DrawingContext dc)
        {
            IsHitTestVisible = false;
            var size = AdornedElement.RenderSize;
            dc.DrawRoundedRectangle(null, new Pen(Ui.Brush("#FFFFFF"), 3), new Rect(-3, -3, size.Width + 6, size.Height + 6), 10, 10);
        }
    }
}
