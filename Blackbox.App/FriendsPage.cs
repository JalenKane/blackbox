using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

public sealed class FriendsPage : Grid
{
    // usernames are one of a kind, so only the owner of STXCORE can have this one
    private const string Owner = "stxtic";
    private const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    private readonly FriendsService _service;
    private readonly AppSettings _settings;
    private readonly ContentControl _me = new() { Focusable = false }, _top = new() { Focusable = false }, _body = new() { Focusable = false };
    private readonly StackPanel _list = new() { Margin = new Thickness(0, 0, 6, 0) };
    private readonly Dictionary<string, ChatPane> _panes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Border _addPanel;
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Accent), _pictureNote = Ui.Label("", 12, Ui.Accent);
    private readonly TextBox _search, _name;
    private bool _byName;
    private readonly ContentControl _tabs = new() { Focusable = false };
    private string _tab = "Friends";
    private string? _selected;
    private ChatPane? _shown;

    public FriendsPage(FriendsService service, AppSettings settings)
    {
        _service = service;
        _settings = settings;
        Margin = new Thickness(18, 14, 14, 14);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(390), MinWidth = 300 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _search = Field(24);
        _search.Height = 44;
        _search.TextChanged += (_, _) => Render();
        _name = Field(24);
        async void Add()
        {
            var who = _name.Text.Trim();
            if (who.Length < 3) { _note.Text = "Type their STXCORE username."; return; }
            if (await service.Act("request", who)) { _name.Clear(); _note.Text = $"Sent. You're friends once {who} accepts."; }
            else _note.Text = service.Problem;
        }
        _name.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Add(); };
        var send = Ui.Button("Send request", Add, true, 40);
        send.Margin = new Thickness(10, 0, 0, 0);
        var entry = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(send, Dock.Right);
        entry.Children.Add(send);
        entry.Children.Add(Hinted(_name, "Their username"));
        _addPanel = Panel(Ui.Stack(Ui.Label("Add a friend", 14, Brushes.White, bold: true), entry, _note, _pictureNote));
        _addPanel.Visibility = Visibility.Collapsed;
        _addPanel.Margin = new Thickness(0, 0, 0, 12);

        var heading = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(Glyph("\uE716", 24, Ui.Brush("#A995FF")));
        heading.Children.Add(Ui.Label("Friends", 22, Brushes.White, bold: true, margin: new Thickness(12, 0, 0, 0)));
        var add = Action("\uE710", "Add Friend", () => _addPanel.Visibility = _addPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible, true);
        add.MinWidth = 0;
        add.Margin = new Thickness(8, 0, 0, 0);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Children = { _me, add } };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(tools, Dock.Right);
        top.Children.Add(tools);
        top.Children.Add(heading);

        var searchBox = Hinted(_search, "Search friends...");
        searchBox.Margin = new Thickness(0, 0, 0, 12);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list };
        var left = new DockPanel();
        foreach (var part in new UIElement[] { top, _addPanel, _tabs, searchBox }) { DockPanel.SetDock(part, Dock.Top); left.Children.Add(part); }
        left.Children.Add(scroll);
        var leftCard = Card(left);
        SetColumn(leftCard, 0);
        Children.Add(leftCard);

        // the Support, Discord and TikTok buttons sit above the top right corner, so this side starts below them
        var right = new DockPanel();
        DockPanel.SetDock(_top, Dock.Top);
        right.Children.Add(_top);
        right.Children.Add(_body);
        var rightCard = Card(right);
        rightCard.Margin = new Thickness(14, 62, 0, 0);
        SetColumn(rightCard, 1);
        Children.Add(rightCard);

        service.Changed += Render;
        service.ShowChat += key =>
        {
            _tab = key.StartsWith('#') ? "Groups" : "Friends";
            _search.Clear();
            Choose(key);
            _shown?.FocusBox();
        };
        IsVisibleChanged += (_, _) =>
        {
            service.FriendsVisible = IsVisible;
            if (IsVisible) service.SeenAnswers();
            ChatPane.Viewing = IsVisible ? _selected : null;
            if (IsVisible) { Render(); _ = service.Refresh(); }
        };
        Render();
    }

    private static Border Card(UIElement child) => new()
    {
        Background = Ui.Brush("#120F1E"), BorderBrush = Ui.Brush("#2A2447"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(18), Padding = new Thickness(16), Child = child,
    };

    private static Border Panel(UIElement child) => new()
    {
        Background = Ui.Brush("#15141D"), BorderBrush = Ui.Brush("#262433"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 16), Child = child,
    };

    private static TextBox Field(int most) => new() { Height = 40, MaxLength = most, Padding = new Thickness(12, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };

    private static Grid Hinted(TextBox box, string hint)
    {
        var words = Ui.Label(hint, 13, Ui.Dim, margin: new Thickness(16, 0, 0, 0));
        words.VerticalAlignment = VerticalAlignment.Center;
        words.IsHitTestVisible = false;
        box.TextChanged += (_, _) => words.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        return new Grid { VerticalAlignment = VerticalAlignment.Center, Children = { box, words } };
    }

    private static TextBlock Glyph(string code, double size, Brush? colour = null) => new()
    {
        Text = code, FontFamily = new FontFamily(Icons), FontSize = size, Foreground = colour ?? Brushes.White, VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button Round(string code, string tip, Action click, bool primary = false)
    {
        var b = Ui.Button("", click, primary, 40);
        var icon = Glyph(code, 16);
        // the button style pads its content for words; an icon needs that room back
        icon.Margin = new Thickness(-16, 0, -16, 0);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        b.Content = icon;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.Width = 44;
        b.Padding = new Thickness(0);
        b.Margin = new Thickness(10, 0, 0, 0);
        b.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }

    private static Button Action(string code, string text, Action click, bool primary = false)
    {
        var b = Ui.Button("", click, primary, 38);
        var label = Ui.Label(text, 13, Brushes.White, bold: true, margin: new Thickness(8, 0, 0, 0));
        b.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Glyph(code, 14), label } };
        b.MinWidth = 100;
        b.Margin = new Thickness(10, 0, 0, 0);
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    private static void Menu(Button button, params (string Name, Action Do)[] items)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (name, act) in items)
        {
            var item = new MenuItem { Header = name, Foreground = Brushes.White };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private Grid Face(string name, double size, Brush? ring, bool? online)
    {
        var face = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        face.Children.Add(Avatar.Circle(name, _service.Picture(name), size, ring ?? Brushes.Transparent));
        var mode = ModeOf(name);
        if (mode.Length > 0)
        {
            var badge = Badge(mode, size * 0.34);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Bottom;
            face.Children.Add(badge);
        }
        else if (online is { } on)
            face.Children.Add(new Ellipse
            {
                Width = size * 0.22, Height = size * 0.22, Fill = on ? Ui.Good : Ui.Brush("#5B5F73"), Stroke = Ui.Brush("#15141D"), StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            });
        return face;
    }

    // what someone has switched on: "dnd", "sleep" or (only for yourself) "invisible"
    private string ModeOf(string name) => name.Equals(Account.Name, StringComparison.OrdinalIgnoreCase) ? _settings.StatusMode
        : _service.List.Friends.FirstOrDefault(f => Is(f.Name, name))?.Status ?? "";

    private static string ModeName(string mode) => mode switch { "dnd" => "Do not disturb", "sleep" => "Sleeping", "invisible" => "Appearing offline", _ => "Online" };

    /// <summary>A small round icon: a red bar for do not disturb, a moon for sleep, a crossed eye for appearing offline.</summary>
    private static FrameworkElement Badge(string mode, double size)
    {
        var fill = mode switch { "dnd" => "#E5484D", "sleep" => "#6D4CFF", _ => "#5B5F73" };
        var inner = new Grid();
        if (mode == "dnd") inner.Children.Add(new Border { Width = size * 0.5, Height = Math.Max(2, size * 0.14), Background = Brushes.White, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        else inner.Children.Add(new TextBlock { Text = mode == "sleep" ? "\uE708" : "\uED1A", FontFamily = new FontFamily(Icons), FontSize = size * 0.62, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Ui.Brush(fill), BorderBrush = Ui.Brush("#15141D"), BorderThickness = new Thickness(2),
            ToolTip = ModeName(mode), Child = inner,
        };
    }

    /// <summary>A name, with an Owner tag after it for the person who made STXCORE.</summary>
    private StackPanel Named(string name, double size, Brush? colour = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Label(name, size, colour ?? Brushes.White, bold: true));
        if (ModeOf(name) is { Length: > 0 } on)
        {
            var icon = Badge(on, Math.Max(16, size * 0.9));
            icon.Margin = new Thickness(8, 0, 0, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
        }
        void Tag(string text, string fill, string line, string ink) => row.Children.Add(new Border
        {
            Background = Ui.Brush(fill), BorderBrush = Ui.Brush(line), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, Child = Ui.Label(text, 10, Ui.Brush(ink), bold: true),
        });
        if (name.Equals(Owner, StringComparison.OrdinalIgnoreCase)) Tag("OWNER", "#3A2B12", "#C9962E", "#F2C55C");
        if (_service.List.Supporters?.Contains(name, StringComparer.OrdinalIgnoreCase) == true) Tag("\u2665 SUPPORTER", "#3A1226", "#D65C93", "#FF9CC6");
        foreach (var worn in _service.List.Badges?.FirstOrDefault(b => b.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value ?? [])
            Tag(worn.Text, "#33" + worn.Color[1..], worn.Color, worn.Color);
        return row;
    }

    private static string Status(Friend f)
    {
        if (f.Game.Length > 0) return "Online  \u2022  Playing " + f.Game + (f.Via.Length > 0 ? " on " + f.Via : "");
        if (f.Online) return f.Status == "dnd" ? "Do not disturb" : f.Status == "sleep" ? "Sleeping" : "Online";
        if (f.Last <= 0) return "Offline";
        var away = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(f.Last);
        return "Offline  \u2022  " + (away.TotalMinutes < 60 ? $"{Math.Max(1, (int)away.TotalMinutes)}m ago"
            : away.TotalHours < 24 ? $"{(int)away.TotalHours}h ago" : $"{(int)away.TotalDays}d ago");
    }

    private void Remove(Friend friend)
    {
        if (Dialog.Ask($"Remove {friend.Name}?", "You'll stop seeing each other's games.", "Remove", "Cancel", careful: true)) _ = _service.Act("remove", friend.Name);
    }

    private void CallThem(Friend friend) => _service.Call?.Invoke(friend.Name);

    private Button More(Friend friend, bool small)
    {
        Button more = null!;
        more = Round("\uE712", "More for " + friend.Name, () =>
        {
            var items = new List<(string, Action)> { ("View profile", () => Profile(friend)) };
            if (friend.Game.Length > 0) items.Add(("Join game", () => _service.Join?.Invoke(friend.Game)));
            items.Add(("Send a controller profile", () => _ = _service.Send(friend.Name)));
            items.Add(("Remove friend", () => Remove(friend)));
            items.Add(("Block or report", () => BlockOrReport(friend.Name)));
            Menu(more, [.. items]);
        });
        if (small) { more.Width = more.Height = 36; more.Margin = new Thickness(6, 0, 0, 0); }
        return more;
    }

    private static bool Is(string? a, string b) => a != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static string Ago(long last)
    {
        var away = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(last);
        return away.TotalMinutes < 60 ? $"{Math.Max(1, (int)away.TotalMinutes)}m ago" : away.TotalHours < 24 ? $"{(int)away.TotalHours}h ago" : $"{(int)away.TotalDays}d ago";
    }

    private static string Line(Friend f) => f.Game.Length > 0 ? "In a game  \u2022  " + f.Game : f.Online ? (f.Status == "dnd" ? "Do not disturb" : f.Status == "sleep" ? "Sleeping" : "Online") : f.Last <= 0 ? "Offline" : "Last seen " + Ago(f.Last);

    private static Button Mini(string code, string tip, Action click, bool primary = false)
    {
        var b = Round(code, tip, click, primary);
        b.Width = b.Height = 36;
        b.Margin = new Thickness(6, 0, 0, 0);
        return b;
    }

    private static UIElement Badge(int count) => new Border
    {
        Background = Ui.Brush("#7C5CFF"), CornerRadius = new CornerRadius(10), MinWidth = 20, Height = 20, Padding = new Thickness(6, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
        Child = new TextBlock { Text = count.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    /// <summary>One line of the list. The buttons appear on the one that is open.</summary>
    private UIElement Entry(string key, UIElement face, UIElement words, int unread, params UIElement[] buttons)
    {
        var chosen = Is(_selected, key);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (unread > 0) right.Children.Add(Badge(unread));
        if (chosen) foreach (var b in buttons) right.Children.Add(b);
        var row = new DockPanel();
        DockPanel.SetDock(face, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        ((FrameworkElement)face).Margin = new Thickness(0, 0, 12, 0);
        row.Children.Add(face);
        row.Children.Add(right);
        row.Children.Add(words);
        var shell = new Border
        {
            Child = row, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 7, 10, 7), Cursor = System.Windows.Input.Cursors.Hand,
            Background = chosen ? Ui.Brush("#241B4A") : Brushes.Transparent, BorderThickness = new Thickness(1),
            BorderBrush = chosen ? Ui.Brush("#3A2B78") : Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2),
        };
        if (!chosen)
        {
            shell.MouseEnter += (_, _) => shell.Background = Ui.Brush("#1A1530");
            shell.MouseLeave += (_, _) => shell.Background = Brushes.Transparent;
        }
        shell.MouseLeftButtonUp += (_, _) => Choose(key);
        return shell;
    }

    private UIElement FriendEntry(Friend f)
    {
        var words = Ui.Stack(Named(f.Name, 14), Ui.Label(Line(f), 12, Ui.Dim));
        words.VerticalAlignment = VerticalAlignment.Center;
        var buttons = new List<UIElement>();
        buttons.Add(Mini("\uE717", "Call", () => CallThem(f)));
        buttons.Add(More(f, true));
        return Entry(f.Name, Face(f.Name, 46, null, f.Online), words, _service.UnreadFrom(f.Name), [.. buttons]);
    }

    private static FrameworkElement GroupFace(double size)
    {
        var glyph = Glyph("\uE716", size * 0.45, Brushes.White);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Ui.Brush("#3A2B8F"),
            BorderBrush = Ui.Brush("#6D4CFF"), BorderThickness = new Thickness(size > 50 ? 3 : 0), VerticalAlignment = VerticalAlignment.Center, Child = glyph,
        };
    }

    private UIElement GroupEntry(Group g)
    {
        var key = ChatWindow.KeyOf(g.Id);
        var words = Ui.Stack(Ui.Label(g.Name, 14, Brushes.White, bold: true),
            Ui.Label(g.Calling.Count > 0 ? "In a call: " + string.Join(", ", g.Calling) : g.Members.Count + " people", 12, g.Calling.Count > 0 ? Ui.Good : Ui.Dim));
        words.VerticalAlignment = VerticalAlignment.Center;
        return Entry(key, GroupFace(46), words, g.Unread,
            Mini("\uE717", g.Calling.Count > 0 ? "Join the call" : "Call", () => _service.CallGroup?.Invoke(g.Id), g.Calling.Count > 0),
            GroupMore(g));
    }

    private Button GroupMore(Group g)
    {
        Button more = null!;
        more = Round("\uE712", "More for " + g.Name, () => Menu(more,
            ("Add a friend to it", () => AddTo(g)),
            ("Leave group", () =>
            {
                if (Dialog.Ask($"Leave {g.Name}?", "Someone in it would have to add you again.", "Leave", "Cancel", careful: true))
                    _ = _service.Group(() => Account.LeaveGroup(g.Id));
            })));
        more.Width = more.Height = 36;
        more.Margin = new Thickness(6, 0, 0, 0);
        return more;
    }

    private void Choose(string key)
    {
        _selected = key;
        ChatPane.Viewing = key;
        Render();
    }

    private ChatPane Pane(string key, Friend? friend, Group? group)
    {
        if (_panes.TryGetValue(key, out var have)) return have;
        var pane = friend != null
            ? new ChatPane(friend.Name, text => Account.SendMessage(friend.Name, text), after => Account.Messages(friend.Name, after), n => _service.Picture(n), () => _ = _service.Refresh())
            : new ChatPane("", text => Account.SendGroupMessage(group!.Id, text), after => Account.GroupMessages(group!.Id, after), n => _service.Picture(n), () => _ = _service.Refresh());
        pane.ChatKey = friend?.Name ?? ChatWindow.KeyOf(group!.Id);
        pane.Typing = () => _ = Task.Run(async () =>
        {
            try { await Account.Typing(friend?.Name ?? "", friend == null ? group!.Id : 0, _settings.TypingWord); } catch { }
        });
        if (friend != null)
        {
            pane.SendImage = async jpeg => await Account.SendMessage(friend.Name, "[img:" + await Account.SendMedia(friend.Name, 0, jpeg) + "]");
            pane.Offers = () => _service.List.Gifts?.Where(g => Is(g.From, friend.Name)).ToList() ?? [];
            pane.Answer = async (gift, add) => { await _service.Answer(gift, add); _ = _service.Refresh(); };
        }
        else pane.SendImage = async jpeg => await Account.SendGroupMessage(group!.Id, "[img:" + await Account.SendMedia("", group.Id, jpeg) + "]");
        return _panes[key] = pane;
    }

    // the open conversation: who it is with and what they're doing, the buttons, and the messages
    private void RenderOpen(List<Friend> friends, List<Group> groups)
    {
        var friend = friends.FirstOrDefault(f => Is(_selected, f.Name));
        var group = friend == null ? groups.FirstOrDefault(g => Is(_selected, ChatWindow.KeyOf(g.Id))) : null;
        if (friend == null && group == null)
        {
            _shown = null;
            _top.Content = null;
            _body.Content = new TextBlock { Text = "Pick a friend to start chatting.", Foreground = Ui.Dim, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            return;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        UIElement face, words;
        string key;
        if (friend != null)
        {
            key = friend.Name;
            face = Face(friend.Name, 64, Ui.Brush("#6D4CFF"), friend.Online);
            var state = Ui.Label(Status(friend), 13, Ui.Brush("#B9B6D0"));
            state.TextWrapping = TextWrapping.NoWrap;
            state.TextTrimming = TextTrimming.CharacterEllipsis;
            words = Ui.Stack(Named(friend.Name, 22), state);
            if (friend.Game.Length > 0) buttons.Children.Add(Action("\uE768", "Join Game", () => _service.Join?.Invoke(friend.Game), true));
            buttons.Children.Add(Action("\uE717", "Call", () => CallThem(friend), friend.Game.Length == 0));
            buttons.Children.Add(More(friend, false));
        }
        else
        {
            key = ChatWindow.KeyOf(group!.Id);
            face = GroupFace(64);
            words = Ui.Stack(Ui.Label(group.Name, 22, Brushes.White, bold: true),
                Ui.Label(group.Calling.Count > 0 ? "In a call: " + string.Join(", ", group.Calling) : string.Join(", ", group.Members), 13, group.Calling.Count > 0 ? Ui.Good : Ui.Brush("#B9B6D0")));
            buttons.Children.Add(Action("\uE717", group.Calling.Count > 0 ? "Join" : "Call", () => _service.CallGroup?.Invoke(group.Id), group.Calling.Count > 0));
            buttons.Children.Add(GroupMore(group));
            ((Button)buttons.Children[1]).Margin = new Thickness(10, 0, 0, 0);
            ((Button)buttons.Children[1]).Width = ((Button)buttons.Children[1]).Height = 40;
        }
        ((FrameworkElement)face).Margin = new Thickness(0, 0, 16, 0);
        ((FrameworkElement)words).VerticalAlignment = VerticalAlignment.Center;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(buttons, Dock.Right);
        DockPanel.SetDock(face, Dock.Left);
        head.Children.Add(buttons);
        head.Children.Add(face);
        head.Children.Add(words);
        _top.Content = new Border { Child = head, BorderBrush = Ui.Brush("#2A2447"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 12), Margin = new Thickness(0, 0, 0, 6) };

        var pane = Pane(key, friend, group);
        if (_shown != pane) { _shown = pane; _body.Content = pane; }
        pane.ShowOffers();
    }

    private static Window Small(string title, UIElement content)
    {
        var window = new Window
        {
            Title = title, Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Ui.Brush("#0E0D14"), Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), Content = new Border { Padding = new Thickness(20), Child = content },
        };
        Ui.DarkTitle(window);
        return window;
    }

    private void NewGroup()
    {
        var friends = _service.List.Friends;
        if (friends.Count == 0) { Dialog.Info("Add a friend first, then you can make a group.", "Groups"); return; }
        var name = Field(30);
        var picked = friends.Select(f => new CheckBox { Content = f.Name, Foreground = Brushes.White, Margin = new Thickness(0, 4, 0, 4) }).ToList();
        var list = new StackPanel();
        foreach (var box in picked) list.Children.Add(box);
        var note = Ui.Label("", 12, Ui.Accent);
        Window window = null!;
        var make = Ui.Button("Make group", async () =>
        {
            var members = picked.Where(b => b.IsChecked == true).Select(b => (string)b.Content).ToList();
            if (name.Text.Trim().Length == 0 || members.Count == 0) { note.Text = "Give it a name and pick at least one friend."; return; }
            if (await _service.Group(() => Account.CreateGroup(name.Text.Trim(), members))) window.Close();
        }, true, 38);
        window = Small("New group", Ui.Stack(Hinted(name, "Group name"),
            new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Margin = new Thickness(0, 10, 0, 10) }, note, make));
        window.ShowDialog();
    }

    private void AddTo(Group group)
    {
        var others = _service.List.Friends.Where(f => !group.Members.Contains(f.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (others.Count == 0) { Dialog.Info("All your friends are already in it.", "Groups"); return; }
        var list = new StackPanel();
        Window window = null!;
        foreach (var friend in others)
            list.Children.Add(Ui.Button(friend.Name, async () =>
            {
                if (await _service.Group(() => Account.AddToGroup(group.Id, friend.Name))) window.Close();
            }, false, 36));
        window = Small("Add to " + group.Name, new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
        window.ShowDialog();
    }

    private void Profile(Friend friend)
    {
        var window = new Window
        {
            Title = friend.Name, Width = 360, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Ui.Brush("#0E0D14"), Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
        };
        Ui.DarkTitle(window);
        var face = Face(friend.Name, 200, Ui.Brush("#6D4CFF"), friend.Online);
        var name = Named(friend.Name, 22);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.Margin = new Thickness(0, 14, 0, 0);
        var status = Ui.Label(Status(friend), 13, Ui.Dim);
        status.TextAlignment = TextAlignment.Center;
        window.Content = new Border { Padding = new Thickness(24), Child = Ui.Stack(face, name, status) };
        window.ShowDialog();
    }

    private async void Upload()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Choose your picture", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.jfif" };
        if (pick.ShowDialog() != true) return;
        CropWindow crop;
        try { crop = new CropWindow(Avatar.Open(pick.FileName)); }
        catch (Exception e)
        {
            Log.Warn("Profile picture: " + e.Message);
            _pictureNote.Text = "Could not open that picture. Try a JPG or PNG under 30 MB.";
            return;
        }
        crop.ShowDialog();
        if (crop.Result is not { } jpeg) return;
        _pictureNote.Text = "Uploading...";
        _pictureNote.Text = await _service.SetPicture(jpeg) ? "Saved. Your friends see it within a few minutes." : _service.Problem;
    }

    // your own picture, in the corner: press it to change or remove it
    private void RenderMe()
    {
        Button mine = null!;
        mine = Round("\uE77B", "Your picture", () =>
        {
            var items = new List<(string, Action)> { (_service.List.Mine > 0 ? "Change picture" : "Upload picture", Upload) };
            foreach (var (mode, label) in new[] { ("", "Online"), ("dnd", "Do not disturb"), ("sleep", "Sleep"), ("invisible", "Appear offline") })
                items.Add(((_settings.StatusMode == mode ? "\u2713 " : "") + "Status: " + label, () => _ = _service.SetStatus(mode)));
            items.Add(($"Typing text: \u201c{_settings.TypingWord}\u201d (change)", () =>
            {
                var word = Ui.Prompt(Application.Current.MainWindow, "Friends see: " + Account.Name + " is ...", _settings.TypingWord);
                if (word == null) return;
                word = word.Replace("|", "").Trim();
                _settings.TypingWord = word.Length == 0 ? "typing" : word[..Math.Min(24, word.Length)];
                _settings.Save();
            }));
            items.Add(((_settings.MessageAlerts ? "\u2713 " : "") + (_settings.StatusMode is "dnd" or "sleep" ? "Message popups and sound (off while Do not disturb or Sleep is on)" : "Message popups and sound"), () => { _settings.MessageAlerts = !_settings.MessageAlerts; _settings.Save(); }));
            items.Add(((_settings.ShareGame ? "\u2713 " : "") + "Show friends what I'm playing", () => { _settings.ShareGame = !_settings.ShareGame; _settings.Save(); }));
            items.Add(((_settings.FriendAlerts ? "\u2713 " : "") + "Pop up when a friend starts a game", () => { _settings.FriendAlerts = !_settings.FriendAlerts; _settings.Save(); }));
            if (_service.List.Mine > 0)
                items.Add(("Remove picture", async () => _pictureNote.Text = await _service.SetPicture(null) ? "Picture removed." : _service.Problem));
            Menu(mine, [.. items]);
        });
        if (_service.Picture(Account.Name) != null) {
            var face = Avatar.Circle(Account.Name, _service.Picture(Account.Name), 44, Brushes.Transparent);
            face.Margin = new Thickness(-16, -2, -16, -2);
            mine.Content = face;
        }
        if (_settings.StatusMode.Length > 0)
        {
            var badge = Badge(_settings.StatusMode, 18);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            badge.VerticalAlignment = VerticalAlignment.Bottom;
            badge.IsHitTestVisible = false;
            _me.Content = new Grid { Children = { mine, badge } };
        }
        else _me.Content = mine;
    }

    private UIElement Request(string who, string status, params UIElement[] buttons)
    {
        var right = Ui.Row(buttons);
        right.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        var face = Face(who, 48, null, null);
        face.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(face, Dock.Left);
        row.Children.Add(face);
        var words = Ui.Stack(Named(who, 14), Ui.Label(status, 12, Ui.Dim));
        words.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(words);
        return row;
    }

    private void BlockOrReport(string who)
    {
        var window = new Window
        {
            Title = "Block or report " + who, Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Ui.Brush("#08090C"), Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
        };
        Ui.DarkTitle(window);
        var reason = new TextBox { Height = 70, MaxLength = 500, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 10) };
        var note = Ui.Label("", 12, Ui.Warn);
        window.Content = new Border
        {
            Padding = new Thickness(20),
            Child = Ui.Stack(
                Ui.Label($"Blocking removes {who} and stops them sending you requests, messages or calls. They are not told.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 12)),
                Ui.Label("To report them as well, say why. The owner of STXCORE gets your reason, their profile picture and their latest messages to you.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 6)),
                reason, note,
                Ui.Row(
                    Ui.Button("Block", async () => { if (await _service.Act("block", who)) window.Close(); else note.Text = _service.Problem; }, true),
                    Ui.Button("Report and block", async () =>
                    {
                        if (reason.Text.Trim().Length == 0) { note.Text = "Say in a few words what is wrong."; return; }
                        if (await _service.Report(who, reason.Text.Trim())) window.Close(); else note.Text = _service.Problem;
                    }),
                    Ui.Button("Cancel", window.Close))),
        };
        window.ShowDialog();
    }

    private static TextBlock Count(string heading, int count) => Ui.Label($"{heading}  \u2022  {count}", 15, Brushes.White, bold: true, margin: new Thickness(2, 6, 0, 8));

    private void Render()
    {
        var list = _service.List;
        RenderMe();

        var term = _search.Text.Trim();
        var friends = list.Friends.Where(f => f.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        var groups = (list.Groups ?? []).Where(g => g.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();

        // something is always open: whoever is playing, else whoever is on, else the first in the list
        if (_selected == null || (!list.Friends.Any(f => Is(_selected, f.Name)) && !(list.Groups ?? []).Any(g => Is(_selected, ChatWindow.KeyOf(g.Id)))))
        {
            var first = list.Friends.Where(f => f.Online).OrderByDescending(f => f.Game.Length > 0).ThenBy(f => f.Name).FirstOrDefault() ?? list.Friends.FirstOrDefault();
            var firstGroup = (list.Groups ?? []).FirstOrDefault();
            _selected = first?.Name ?? (firstGroup != null ? ChatWindow.KeyOf(firstGroup.Id) : null);
            if (IsVisible) ChatPane.Viewing = _selected;
        }
        RenderOpen(list.Friends, list.Groups ?? []);

        var waiting = list.Incoming.Count;
        var tabs = new[] { "Friends", "Groups", waiting > 0 ? $"Requests ({waiting})" : "Requests" };
        var shown = _tab == "Requests" ? tabs[2] : _tab;
        _tabs.Content = Ui.Segments(tabs, shown, name => { _tab = name.StartsWith("Requests", StringComparison.Ordinal) ? "Requests" : name; Render(); });

        _list.Children.Clear();
        if (_tab == "Requests") RenderRequests(list);
        else if (_tab == "Groups") RenderGroups(groups, term);
        else RenderFriends(list, friends, term);
    }

    private void RenderRequests(FriendList list)
    {
        _list.Children.Add(Count("Requests for you", list.Incoming.Count));
        if (list.Incoming.Count == 0) _list.Children.Add(Ui.Label("No one has asked to be your friend.", 12, Ui.Dim, margin: new Thickness(2, 0, 0, 8)));
        else
        {
            var incoming = new StackPanel();
            foreach (var who in list.Incoming)
                incoming.Children.Add(Request(who, "wants to be your friend",
                    Ui.Button("Accept", () => _ = _service.Act("accept", who), true),
                    Ui.Button("Decline", () => _ = _service.Act("remove", who)),
                    Ui.Button("Block or report", () => BlockOrReport(who))));
            _list.Children.Add(Panel(incoming));
        }
        _list.Children.Add(Count("Waiting for an answer", list.Outgoing.Count));
        if (list.Outgoing.Count == 0) _list.Children.Add(Ui.Label("Everyone you asked has answered.", 12, Ui.Dim, margin: new Thickness(2, 0, 0, 8)));
        else
        {
            var pending = new StackPanel();
            foreach (var who in list.Outgoing)
                pending.Children.Add(Request(who, "hasn't answered yet", Ui.Button("Cancel", () => _ = _service.Act("remove", who))));
            _list.Children.Add(Panel(pending));
        }
    }

    private void RenderGroups(List<Group> groups, string term)
    {
        var make = Mini("\uE710", "New group", NewGroup);
        make.Margin = new Thickness(0);
        make.Width = make.Height = 34;
        var icon = GroupFace(30);
        icon.Margin = new Thickness(0, 0, 10, 0);
        var head = new DockPanel { Margin = new Thickness(0, 4, 0, 8) };
        DockPanel.SetDock(make, Dock.Right);
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(make);
        head.Children.Add(icon);
        var title = Count("Groups", groups.Count);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(0);
        head.Children.Add(title);
        _list.Children.Add(head);
        if (groups.Count == 0) _list.Children.Add(Ui.Label(term.Length > 0 ? "No group by that name." : "Make a group to chat and call with several friends at once. Press + to start one.", 12, Ui.Dim, margin: new Thickness(2, 0, 0, 8)));
        foreach (var g in groups) _list.Children.Add(GroupEntry(g));
    }

    private void RenderFriends(FriendList list, List<Friend> friends, string term)
    {
        var on = friends.Where(f => f.Online).OrderByDescending(f => f.Game.Length > 0).ThenBy(f => f.Name).ToList();
        if (on.Count > 0)
        {
            _list.Children.Add(Count("Online", on.Count));
            foreach (var f in on) _list.Children.Add(FriendEntry(f));
        }

        var rest = friends.Where(f => !f.Online);
        var others = (_byName ? rest.OrderBy(f => f.Name) : rest.OrderByDescending(f => f.Last).ThenBy(f => f.Name)).ToList();
        if (friends.Count == 0)
        {
            var why = _service.Problem.Length > 0 ? _service.Problem : term.Length > 0 ? "No friend by that name." : "No friends added yet. Press Add Friend.";
            _list.Children.Add(Ui.Label(why, 13, Ui.Dim, margin: new Thickness(2, 8, 0, 8)));
        }
        else if (others.Count > 0)
        {
            var sort = Ui.Combo(new[] { ("Sort by: Last on", false), ("Sort by: Name", true) }, _byName, v => { _byName = v; Render(); });
            sort.Margin = new Thickness(0);
            sort.MinWidth = 150;
            sort.Height = 34;
            var bar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(sort, Dock.Right);
            bar.Children.Add(sort);
            bar.Children.Add(Count("All Friends", list.Friends.Count));
            _list.Children.Add(bar);
            foreach (var f in others) _list.Children.Add(FriendEntry(f));
        }

        if ((list.Blocked ?? []).Count > 0)
        {
            _list.Children.Add(Count("Blocked", list.Blocked!.Count));
            var blocked = new StackPanel();
            foreach (var who in list.Blocked!)
                blocked.Children.Add(Request(who, "can't send you anything", Ui.Button("Unblock", () => _ = _service.Act("unblock", who))));
            _list.Children.Add(Panel(blocked));
        }
    }
}
