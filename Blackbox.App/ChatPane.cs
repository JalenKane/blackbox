using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>
/// A conversation shown inside the Friends page: each message with its sender's picture, name and time, and a box to write in.
/// New messages are pushed; the timer is only a fallback while it is on screen.
/// </summary>
public sealed class ChatPane : DockPanel
{
    private static readonly List<ChatPane> Live = [];

    /// <summary>The conversation on screen right now, so a toast is not shown for what is already being read.</summary>
    public static string? Viewing { get; set; }

    public static void Nudge()
    {
        foreach (var pane in Live.ToList()) if (pane.IsVisible) _ = pane.Refresh();
    }

    private const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    private readonly Func<string, Task> _send;
    private readonly Func<long, Task<List<Message>>> _fetch;
    private readonly Func<string, ImageSource?> _picture;
    private readonly Action _read;
    private readonly string _other;
    private readonly StackPanel _lines = new() { Margin = new Thickness(6, 4, 6, 4) };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Warn);
    private readonly TextBox _box;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private long _last, _lastAt;
    private bool _busy;
    private string _lastWho = "";

    /// <param name="other">The friend's name; empty in a group, where every message says who sent it.</param>
    public ChatPane(string other, Func<string, Task> send, Func<long, Task<List<Message>>> fetch, Func<string, ImageSource?> picture, Action read)
    {
        (_other, _send, _fetch, _picture, _read) = (other, send, fetch, picture, read);
        LastChildFill = true;

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _lines };
        _box = new TextBox { Height = 46, MaxLength = 500, Padding = new Thickness(14, 0, 14, 0), VerticalContentAlignment = VerticalAlignment.Center };
        var hint = Ui.Label("Type a message...", 13, Ui.Dim, margin: new Thickness(17, 0, 0, 0));
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        _box.TextChanged += (_, _) => hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Send(); };

        var go = Ui.Button("", Send, true, 46);
        go.Content = new TextBlock { Text = "\uE724", FontFamily = new FontFamily(Icons), FontSize = 17, Foreground = Brushes.White, Margin = new Thickness(-14, 0, -14, 0) };
        go.Width = 50;
        go.Padding = new Thickness(0);
        go.Margin = new Thickness(10, 0, 0, 0);
        go.ToolTip = "Send";
        System.Windows.Automation.AutomationProperties.SetName(go, "Send");
        var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(go, Dock.Right);
        bottom.Children.Add(go);
        bottom.Children.Add(new Grid { Children = { _box, hint } });

        var foot = Ui.Stack(_note, bottom);
        SetDock(foot, Dock.Bottom);
        Children.Add(foot);
        Children.Add(_scroll);

        _timer.Tick += async (_, _) => await Refresh();
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is true) { _timer.Start(); await Refresh(); }
            else _timer.Stop();
        };
        Live.Add(this);
    }

    public void FocusBox() => _box.Focus();

    private async void Send()
    {
        var text = _box.Text.Trim();
        if (text.Length == 0) return;
        _box.Clear();
        try
        {
            await _send(text);
            _note.Text = "";
            await Refresh();
        }
        catch (Exception e)
        {
            Log.Warn("Message: " + e.Message);
            _box.Text = text;
            _note.Text = e is AccountProblem ? e.Message : "Not sent. Check your internet.";
        }
    }

    public async Task Refresh()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var fresh = (await _fetch(_last)).Where(m => m.Id > _last).ToList();
            foreach (var message in fresh)
            {
                _lines.Children.Add(Line(message));
                _last = message.Id;
            }
            if (fresh.Count > 0)
            {
                _scroll.ScrollToEnd();
                _read(); // reading them told the service, so the counts can go
            }
            if (_lines.Children.Count == 0) _note.Text = "No messages yet. Say hello.";
            else if (_note.Text.StartsWith("No messages", StringComparison.Ordinal)) _note.Text = "";
        }
        catch (Exception e)
        {
            Log.Warn("Messages: " + e.Message);
            _note.Text = e is AccountProblem ? e.Message : "Could not reach the service. Trying again.";
        }
        _busy = false;
    }

    // a message with the sender's picture, name and time; a quick follow-up from the same person goes under theirs
    private UIElement Line(Message message)
    {
        var who = message.Mine ? Account.Name : message.From.Length > 0 ? message.From : _other;
        var joined = who.Equals(_lastWho, StringComparison.OrdinalIgnoreCase) && message.At - _lastAt < 300;
        _lastWho = who;
        _lastAt = message.At;

        var text = new TextBlock { Text = message.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Brushes.White, Margin = new Thickness(0, 2, 0, 0) };
        var when = DateTimeOffset.FromUnixTimeSeconds(message.At).LocalDateTime.ToString("h:mm tt");
        var body = new StackPanel();
        if (!joined)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Ui.Label(who, 14, Brushes.White, bold: true, margin: new Thickness(0)));
            head.Children.Add(Ui.Label(when, 11, Ui.Brush("#8F8BA8"), margin: new Thickness(10, 2, 0, 0)));
            body.Children.Add(head);
        }
        body.Children.Add(text);

        var row = new DockPanel { Margin = new Thickness(0, joined ? 0 : 12, 0, 0) };
        FrameworkElement side = joined ? new Border { Width = 38 } : Avatar.Circle(who, _picture(who), 38, Brushes.Transparent);
        side.VerticalAlignment = VerticalAlignment.Top;
        side.Margin = new Thickness(0, 0, 12, 0);
        SetDock(side, Dock.Left);
        row.Children.Add(side);
        row.Children.Add(body);
        return row;
    }
}
