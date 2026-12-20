using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>A small window of messages with one friend. It checks for new ones every few seconds while open.</summary>
public sealed class ChatWindow : Window
{
    private static readonly Dictionary<string, ChatWindow> Open = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, Task> _send;
    private readonly Func<long, Task<List<Message>>> _fetch;
    private readonly StackPanel _lines = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Warn);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) }; // only a fallback: new messages are pushed
    private long _last;
    private bool _busy;

    public static bool IsOpen(string friend) => Open.ContainsKey(friend);

    /// <summary>Fetches new messages at once, when the service says one has arrived.</summary>
    public static void Nudge()
    {
        foreach (var window in Open.Values.ToList()) _ = window.Refresh();
    }

    public static void Show(string friend, Action read)
        => Show(friend, friend, text => Account.SendMessage(friend, text), after => Account.Messages(friend, after), read);

    /// <summary>A group's chat. Its key cannot be a username, so it never meets a friend's window.</summary>
    public static void Show(Group group, Action read)
        => Show(KeyOf(group.Id), group.Name, text => Account.SendGroupMessage(group.Id, text), after => Account.GroupMessages(group.Id, after), read);

    public static string KeyOf(long group) => "#" + group;

    private static void Show(string friend, string title, Func<string, Task> send, Func<long, Task<List<Message>>> fetch, Action read)
    {
        if (!Open.TryGetValue(friend, out var window))
        {
            window = new ChatWindow(title, send, fetch);
            Open[friend] = window;
            window.Closed += (_, _) => { window._timer.Stop(); Open.Remove(friend); read(); };
        }
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private ChatWindow(string title, Func<string, Task> deliver, Func<long, Task<List<Message>>> fetch)
    {
        (_send, _fetch) = (deliver, fetch);
        Title = title + " - STXCORE";
        Width = 380;
        Height = 520;
        MinWidth = 300;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush("#08090C");
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        Ui.DarkTitle(this);

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _lines, Padding = new Thickness(0, 0, 6, 0) };
        var box = new TextBox { Height = 38, MaxLength = 500, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center };
        async void Send()
        {
            var text = box.Text.Trim();
            if (text.Length == 0) return;
            box.Clear();
            try
            {
                await _send(text);
                _note.Text = "";
                await Refresh();
            }
            catch (Exception e)
            {
                Log.Warn("Message: " + e.Message);
                box.Text = text;
                _note.Text = e is AccountProblem ? e.Message : "Not sent. Check your internet.";
            }
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Send(); };

        var send = Ui.Button("Send", Send, true, 38);
        send.Margin = new Thickness(8, 0, 0, 0);
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(send, Dock.Right);
        bottom.Children.Add(send);
        bottom.Children.Add(box);

        var all = new DockPanel { Margin = new Thickness(14) };
        var foot = Ui.Stack(_note, bottom);
        DockPanel.SetDock(foot, Dock.Bottom);
        all.Children.Add(foot);
        all.Children.Add(_scroll);
        Content = all;

        _timer.Tick += async (_, _) => await Refresh();
        Loaded += async (_, _) => { box.Focus(); _timer.Start(); await Refresh(); };
    }

    private async Task Refresh()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var fresh = await _fetch(_last);
            foreach (var message in fresh.Where(m => m.Id > _last))
            {
                _lines.Children.Add(Bubble(message));
                _last = message.Id;
            }
            if (fresh.Count > 0) _scroll.ScrollToEnd();
            if (_lines.Children.Count == 0 && _note.Text.Length == 0) _note.Text = "No messages yet. Say hello.";
            else if (_lines.Children.Count > 0 && _note.Text.StartsWith("No messages", StringComparison.Ordinal)) _note.Text = "";
        }
        catch (Exception e)
        {
            Log.Warn("Messages: " + e.Message);
            _note.Text = e is AccountProblem ? e.Message : "Could not reach the service. Trying again.";
        }
        _busy = false;
    }

    public static UIElement Bubble(Message message)
    {
        var text = new TextBlock { Text = message.Text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Brushes.White };
        var when = Ui.Label(DateTimeOffset.FromUnixTimeSeconds(message.At).LocalDateTime.ToString("h:mm tt"), 9, Ui.Brush("#B9C0D4"));
        when.HorizontalAlignment = message.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var words = message.Mine || message.From.Length == 0 ? Ui.Stack(text, when)
            : Ui.Stack(Ui.Label(message.From, 11, Ui.Brush("#A995FF"), bold: true), text, when);
        return new Border
        {
            Child = words, CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 7, 11, 5), MaxWidth = 260,
            Margin = new Thickness(0, 0, 0, 6), Background = message.Mine ? Ui.Brush("#4A3A99") : Ui.Brush("#1B1F2A"),
            HorizontalAlignment = message.Mine ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
    }
}
