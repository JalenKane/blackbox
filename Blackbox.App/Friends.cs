using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Keeps the friends list fresh, also while STXCORE is in the tray, and pops up when a friend starts a game.</summary>
public sealed class FriendsService : IDisposable
{
    // once a minute keeps the free service within its daily limit
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly AppSettings _settings;
    private readonly FriendNews _news = new();
    private string _game = "";
    private bool _busy, _again;

    public FriendList List { get; private set; } = new([], [], []);
    public string Problem { get; private set; } = "";
    public event Action? Changed;

    public FriendsService(AppSettings settings) => _settings = settings;

    public void Start()
    {
        _timer.Tick += async (_, _) => await Refresh();
        _timer.Start();
        _ = Refresh();
    }

    /// <summary>Tells friends at once when a game starts or ends.</summary>
    public void Playing(string title)
    {
        title = title.Replace("®", "").Replace("™", "").Trim();
        if (title == _game) return;
        _game = title;
        if (_timer.IsEnabled) _ = Refresh();
    }

    public async Task Refresh()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        try { Take(await Account.Presence(_settings.ShareGame ? _game : "")); }
        catch (Exception e) { Fail(e); }
        _busy = false;
        if (_again) { _again = false; await Refresh(); }
    }

    public async Task<bool> Act(string action, string name)
    {
        try
        {
            Take(await Account.FriendAction(action, name));
            return true;
        }
        catch (Exception e) { Fail(e); return false; }
    }

    private void Take(FriendList list)
    {
        (List, Problem) = (list, "");
        var news = _news.Update(list);
        if (news.Count > 0 && _settings.FriendAlerts) Toast.Show("Friends", string.Join("\n", news.Take(4)));
        Changed?.Invoke();
    }

    private void Fail(Exception e)
    {
        Log.Warn("Friends: " + e.Message);
        Problem = e is AccountProblem ? e.Message : "Could not reach the friends service. Trying again shortly.";
        Changed?.Invoke();
    }

    public void Dispose() => _timer.Stop();
}

public sealed class FriendsPage : ScrollViewer
{
    private readonly FriendsService _service;
    private readonly StackPanel _requests = new(), _friends = new();
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Accent);

    public FriendsPage(FriendsService service, AppSettings settings)
    {
        _service = service;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);
        var name = new TextBox { Width = 260, Height = 36, MaxLength = 24, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) };
        async void Add()
        {
            var who = name.Text.Trim();
            if (who.Length < 3) { _note.Text = "Type their STXCORE username."; return; }
            if (await service.Act("request", who)) { name.Clear(); _note.Text = $"Sent. You're friends once {who} accepts."; }
            else _note.Text = service.Problem;
        }
        name.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Add(); };

        Content = Ui.Stack(Ui.Label("Friends", 22, bold: true),
            Ui.Label($"Your username is {Account.Name}. Give it to a friend, or type theirs.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 12)),
            Ui.Card(Ui.Stack(Ui.Heading("Add a friend"), Ui.Row(name, Ui.Button("Send request", Add, true, 36)), _note)),
            Ui.Card(Ui.Stack(Ui.Heading("Requests"), _requests)),
            Ui.Card(Ui.Stack(Ui.Heading("Your friends"), _friends)),
            Ui.Card(Ui.Stack(
                Ui.Check("Let my friends see what I'm playing", settings.ShareGame, v => { settings.ShareGame = v; settings.Save(); _ = service.Refresh(); }),
                Ui.Check("Pop up when a friend starts a game", settings.FriendAlerts, v => { settings.FriendAlerts = v; settings.Save(); }))));
        service.Changed += Render;
        IsVisibleChanged += (_, _) => { if (IsVisible) { Render(); _ = service.Refresh(); } };
        Render();
    }

    private static UIElement Line(string name, string status, System.Windows.Media.Brush colour, params UIElement[] buttons)
    {
        var right = Ui.Row(buttons);
        right.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(Ui.Stack(Ui.Label(name, 14, bold: true), Ui.Label(status, 12, colour)));
        return row;
    }

    private void Render()
    {
        var list = _service.List;
        _requests.Children.Clear();
        foreach (var who in list.Incoming)
            _requests.Children.Add(Line(who, "wants to be your friend", Ui.Accent,
                Ui.Button("Accept", () => _ = _service.Act("accept", who), true),
                Ui.Button("Decline", () => _ = _service.Act("remove", who))));
        foreach (var who in list.Outgoing)
            _requests.Children.Add(Line(who, "hasn't answered yet", Ui.Dim, Ui.Button("Cancel", () => _ = _service.Act("remove", who))));
        if (_requests.Children.Count == 0) _requests.Children.Add(Ui.Label("No requests.", 12, Ui.Dim));

        _friends.Children.Clear();
        foreach (var friend in list.Friends.OrderByDescending(f => f.Game.Length > 0).ThenByDescending(f => f.Online).ThenBy(f => f.Name))
        {
            var (status, colour) = friend.Game.Length > 0 ? ($"Playing {friend.Game}", Ui.Good) : friend.Online ? ("Online", Ui.Accent) : ("Offline", Ui.Dim);
            _friends.Children.Add(Line(friend.Name, status, colour, Ui.Button("Remove", () =>
            {
                if (Dialog.Ask($"Remove {friend.Name}?", "You'll stop seeing each other's games.", "Remove", "Cancel", careful: true)) _ = _service.Act("remove", friend.Name);
            })));
        }
        if (list.Friends.Count == 0) _friends.Children.Add(Ui.Label(_service.Problem.Length > 0 ? _service.Problem : "No friends added yet.", 12, Ui.Dim));
    }
}
