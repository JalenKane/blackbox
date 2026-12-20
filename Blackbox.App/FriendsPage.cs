using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

public sealed class FriendsPage : ScrollViewer
{
    // usernames are one of a kind, so only the owner of STXCORE can have this one
    private const string Owner = "stxtic";
    private const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    private readonly FriendsService _service;
    private readonly ContentControl _hero = new() { Focusable = false }, _me = new() { Focusable = false };
    private readonly StackPanel _requests = new(), _online = new(), _all = new(), _blocked = new(), _groups = new();
    private readonly Border _requestsCard, _blockedCard;
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Accent), _pictureNote = Ui.Label("", 12, Ui.Accent);
    private readonly TextBox _search, _name;
    private bool _byName, _grid;

    public FriendsPage(FriendsService service, AppSettings settings)
    {
        _service = service;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);

        _search = Field(24);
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

        var search = Hinted(_search, "Search for friends...");
        search.Width = 270;
        var add = Round("\uE8FA", "Add a friend", () => { _name.BringIntoView(); _name.Focus(); });
        var buttonsBeside = new StackPanel { Orientation = Orientation.Horizontal, Children = { add, _me } };
        search.Width = double.NaN;
        search.MaxWidth = 420;
        var tools = new DockPanel { Margin = new Thickness(0, 12, 14, 0), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Width = 520 };
        DockPanel.SetDock(buttonsBeside, Dock.Right);
        tools.Children.Add(buttonsBeside);
        tools.Children.Add(search);
        SizeChanged += (_, _) => tools.Width = Math.Max(240, Math.Min(520, ActualWidth - 30));
        // the Support, Discord and TikTok buttons sit above the top right corner
        var heading = Ui.Stack(Ui.Label("Friends", 28, Brushes.White, bold: true), Ui.Label("See who's on and what they're up to.", 13, Ui.Dim));
        heading.Margin = new Thickness(0, 0, 230, 0);
        var header = Ui.Stack(heading, tools);
        header.Margin = new Thickness(0, 0, 0, 16);

        _requestsCard = Panel(Ui.Stack(Ui.Heading("Requests"), _requests));
        _blockedCard = Panel(Ui.Stack(Ui.Heading("Blocked"), _blocked));

        var send = Ui.Button("Send request", Add, true, 40);
        send.Margin = new Thickness(10, 0, 0, 0);
        var entry = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(send, Dock.Right);
        entry.Children.Add(send);
        entry.Children.Add(Hinted(_name, "Username"));
        var glyph = Glyph("\uE8FA", 28, Ui.Brush("#8B6CFF"));
        glyph.Margin = new Thickness(0, 0, 16, 0);
        var title = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, Ui.Stack(Ui.Label("Add a friend", 15, Brushes.White, bold: true), Ui.Label("Send a friend request to someone.", 12, Ui.Dim)) } };

        var newGroup = Action("\uE710", "New group", NewGroup, true);
        newGroup.HorizontalAlignment = HorizontalAlignment.Left;
        newGroup.Margin = new Thickness(0, 8, 0, 0);
        var groups = Panel(Ui.Stack(Ui.Heading("Groups"), _groups, newGroup));

        Content = Column(Ui.Stack(header, _pictureNote, _hero, _requestsCard, groups, _online, _all,
            Panel(Ui.Stack(title, entry, _note)),
            Panel(Ui.Stack(
                Ui.Check("Let my friends see what I'm playing", settings.ShareGame, v => { settings.ShareGame = v; settings.Save(); _ = service.Refresh(); }),
                Ui.Check("Pop up when a friend starts a game", settings.FriendAlerts, v => { settings.FriendAlerts = v; settings.Save(); }))),
            _blockedCard));
        service.Changed += RenderGroups;
        IsVisibleChanged += (_, _) => { if (IsVisible) RenderGroups(); };
        RenderGroups();
        service.Changed += Render;
        IsVisibleChanged += (_, _) => { if (IsVisible) { Render(); _ = service.Refresh(); } };
        Render();
    }

    private static FrameworkElement Column(FrameworkElement child)
    {
        child.MaxWidth = 980;
        child.HorizontalAlignment = HorizontalAlignment.Stretch;
        child.Margin = new Thickness(0, 0, 14, 0);
        return child;
    }

    private static Border Panel(UIElement child) => new()
    {
        Background = Ui.Brush("#15141D"), BorderBrush = Ui.Brush("#262433"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(16), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 16), Child = child,
    };

    private static TextBox Field(int most) => new() { Height = 40, MaxLength = most, Padding = new Thickness(12, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };

    private static Grid Hinted(TextBox box, string hint)
    {
        var words = Ui.Label(hint, 13, Ui.Dim, margin: new Thickness(15, 0, 0, 0));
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
        if (online is { } on)
            face.Children.Add(new Ellipse
            {
                Width = size * 0.22, Height = size * 0.22, Fill = on ? Ui.Good : Ui.Brush("#5B5F73"), Stroke = Ui.Brush("#15141D"), StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            });
        return face;
    }

    /// <summary>A name, with an Owner tag after it for the person who made STXCORE.</summary>
    private StackPanel Named(string name, double size, Brush? colour = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Label(name, size, colour ?? Brushes.White, bold: true));
        void Tag(string text, string fill, string line, string ink) => row.Children.Add(new Border
        {
            Background = Ui.Brush(fill), BorderBrush = Ui.Brush(line), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, Child = Ui.Label(text, 10, Ui.Brush(ink), bold: true),
        });
        if (name.Equals(Owner, StringComparison.OrdinalIgnoreCase)) Tag("OWNER", "#3A2B12", "#C9962E", "#F2C55C");
        if (_service.List.Supporters?.Contains(name, StringComparer.OrdinalIgnoreCase) == true) Tag("\u2665 SUPPORTER", "#3A1226", "#D65C93", "#FF9CC6");
        return row;
    }

    private static string Status(Friend f)
    {
        if (f.Game.Length > 0) return "Online  \u2022  Playing " + f.Game + (f.Via.Length > 0 ? " on " + f.Via : "");
        if (f.Online) return "Online";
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

    private Button More(Friend friend)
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
        return more;
    }

    private Button Message(Friend friend)
    {
        var waiting = _service.UnreadFrom(friend.Name);
        return Action("\uE8F2", waiting > 0 ? $"Message ({waiting})" : "Message", () => _service.Chat(friend.Name), waiting > 0);
    }

    private UIElement Row(Friend friend)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        if (friend.Online) right.Children.Add(Action("\uE717", "Call", () => CallThem(friend)));
        right.Children.Add(Message(friend));
        right.Children.Add(More(friend));
        var words = Ui.Stack(Named(friend.Name, 15), Ui.Label(Status(friend), 12, Ui.Dim));
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(18, 0, 0, 0);
        var face = Face(friend.Name, 58, null, friend.Online);
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        DockPanel.SetDock(face, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(face);
        row.Children.Add(right);
        row.Children.Add(words);
        return row;
    }

    private UIElement Tile(Friend friend)
    {
        var face = Face(friend.Name, 72, null, friend.Online);
        face.HorizontalAlignment = HorizontalAlignment.Center;
        var name = Named(friend.Name, 14);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var status = Ui.Label(Status(friend), 11, Ui.Dim);
        status.TextAlignment = TextAlignment.Center;
        status.TextWrapping = TextWrapping.NoWrap;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        var message = Message(friend);
        message.Margin = new Thickness(0);
        buttons.Children.Add(message);
        buttons.Children.Add(More(friend));
        var tile = Panel(Ui.Stack(face, name, status, buttons));
        tile.Width = 210;
        tile.Margin = new Thickness(0, 0, 12, 12);
        return tile;
    }

    private UIElement Hero(Friend? friend)
    {
        var who = friend?.Name ?? Account.Name;
        var words = Ui.Stack(Named(who, 26),
            Ui.Label(friend == null ? "Friends add you by this name. No one is online right now." : Status(friend), 13, Ui.Brush("#B9B6D0")));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        if (friend == null) buttons.Children.Add(Action("\uE91B", "Change picture", Upload, true));
        else
        {
            if (friend.Game.Length > 0) buttons.Children.Add(Action("\uE768", "Join Game", () => _service.Join?.Invoke(friend.Game), true));
            buttons.Children.Add(Action("\uE717", "Call", () => CallThem(friend), friend.Game.Length == 0));
            buttons.Children.Add(Action("\uE8F2", "Message", () => _service.Chat(friend.Name)));
            buttons.Children.Add(Action("\uE77B", "View Profile", () => Profile(friend)));
            buttons.Children.Add(More(friend));
        }
        ((FrameworkElement)buttons.Children[0]).Margin = new Thickness(0);
        words.Children.Add(buttons);
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(24, 0, 0, 0);
        var face = Face(who, 116, Ui.Brush("#6D4CFF"), friend?.Online);
        var row = new DockPanel();
        DockPanel.SetDock(face, Dock.Left);
        row.Children.Add(face);
        row.Children.Add(words);

        var art = Glyph("\uE7FC", 150, Ui.Brush("#1FFFFFFF"));
        art.HorizontalAlignment = HorizontalAlignment.Right;
        art.Margin = new Thickness(0, 0, 8, 0);
        art.IsHitTestVisible = false;
        var card = Panel(new Grid { ClipToBounds = true, Children = { art, row } });
        card.Padding = new Thickness(24, 20, 24, 20);
        card.Background = new LinearGradientBrush(((SolidColorBrush)Ui.Brush("#17132E")).Color, ((SolidColorBrush)Ui.Brush("#2B1B6B")).Color, 0);
        card.BorderBrush = Ui.Brush("#3A2B78");
        return card;
    }

    private void RenderGroups()
    {
        _groups.Children.Clear();
        var groups = _service.List.Groups ?? [];
        if (groups.Count == 0) _groups.Children.Add(Ui.Label("Make a group to chat and call with several friends at once.", 12, Ui.Dim));
        foreach (var group in groups)
        {
            var words = Ui.Stack(Ui.Label(group.Name, 15, Brushes.White, bold: true),
                Ui.Label(group.Calling.Count > 0 ? "In a call: " + string.Join(", ", group.Calling) : string.Join(", ", group.Members), 12, group.Calling.Count > 0 ? Ui.Good : Ui.Dim));
            words.VerticalAlignment = VerticalAlignment.Center;
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(Action("\uE717", group.Calling.Count > 0 ? "Join" : "Call", () => _service.CallGroup?.Invoke(group.Id), group.Calling.Count > 0));
            right.Children.Add(Action("\uE8F2", group.Unread > 0 ? $"Message ({group.Unread})" : "Message", () => _service.Chat(group), group.Unread > 0));
            Button more = null!;
            more = Round("\uE712", "More for " + group.Name, () => Menu(more,
                ("Add a friend to it", () => AddTo(group)),
                ("Leave group", () =>
                {
                    if (Dialog.Ask($"Leave {group.Name}?", "Someone in it would have to add you again.", "Leave", "Cancel", careful: true))
                        _ = _service.Group(() => Account.LeaveGroup(group.Id));
                })));
            right.Children.Add(more);
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right);
            row.Children.Add(words);
            _groups.Children.Add(row);
        }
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
            if (_service.List.Mine > 0)
                items.Add(("Remove picture", async () => _pictureNote.Text = await _service.SetPicture(null) ? "Picture removed." : _service.Problem));
            Menu(mine, [.. items]);
        });
        if (_service.Picture(Account.Name) != null) {
            var face = Avatar.Circle(Account.Name, _service.Picture(Account.Name), 44, Brushes.Transparent);
            face.Margin = new Thickness(-16, -2, -16, -2);
            mine.Content = face;
        }
        _me.Content = mine;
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

    private static TextBlock Count(string heading, int count) => Ui.Label($"{heading}  \u2022  {count}", 15, Brushes.White, bold: true, margin: new Thickness(2, 0, 0, 10));

    private void Render()
    {
        var list = _service.List;
        RenderMe();

        var term = _search.Text.Trim();
        var friends = list.Friends.Where(f => f.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        // the big card: whoever is playing, else whoever is on
        var featured = term.Length > 0 ? null : friends.Where(f => f.Online).OrderByDescending(f => f.Game.Length > 0).ThenBy(f => f.Name).FirstOrDefault();
        _hero.Content = term.Length > 0 ? null : Hero(featured);

        _requests.Children.Clear();
        foreach (var who in list.Incoming)
            _requests.Children.Add(Request(who, "wants to be your friend",
                Ui.Button("Accept", () => _ = _service.Act("accept", who), true),
                Ui.Button("Decline", () => _ = _service.Act("remove", who)),
                Ui.Button("Block or report", () => BlockOrReport(who))));
        foreach (var who in list.Outgoing)
            _requests.Children.Add(Request(who, "hasn't answered yet", Ui.Button("Cancel", () => _ = _service.Act("remove", who))));
        _requestsCard.Visibility = _requests.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _blocked.Children.Clear();
        foreach (var who in list.Blocked ?? [])
            _blocked.Children.Add(Request(who, "can't send you anything", Ui.Button("Unblock", () => _ = _service.Act("unblock", who))));
        _blockedCard.Visibility = _blocked.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _online.Children.Clear();
        var on = friends.Where(f => f.Online && f != featured).OrderByDescending(f => f.Game.Length > 0).ThenBy(f => f.Name).ToList();
        if (on.Count > 0)
        {
            _online.Children.Add(Count("Online", on.Count));
            _online.Children.Add(Panel(Ui.Stack([.. on.Select(Row)])));
        }

        _all.Children.Clear();
        var rest = friends.Where(f => !f.Online);
        var others = (_byName ? rest.OrderBy(f => f.Name) : rest.OrderByDescending(f => f.Last).ThenBy(f => f.Name)).ToList();
        if (friends.Count == 0)
        {
            var why = _service.Problem.Length > 0 ? _service.Problem : term.Length > 0 ? "No friend by that name." : "No friends added yet. Add one below.";
            _all.Children.Add(Panel(Ui.Label(why, 13, Ui.Dim)));
            return;
        }
        var sort = Ui.Combo(new[] { ("Sort by: Last on", false), ("Sort by: Name", true) }, _byName, v => { _byName = v; Render(); });
        sort.Margin = new Thickness(0);
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                sort,
                Round("\uF0E2", "Show as a grid", () => { _grid = true; Render(); }, _grid),
                Round("\uE8FD", "Show as a list", () => { _grid = false; Render(); }, !_grid),
            },
        };
        var heading = Count("All Friends", list.Friends.Count);
        heading.VerticalAlignment = VerticalAlignment.Center;
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = false };
        DockPanel.SetDock(tools, Dock.Right);
        bar.Children.Add(tools);
        bar.Children.Add(heading);
        _all.Children.Add(bar);
        if (others.Count == 0) return;
        if (_grid)
        {
            var tiles = new WrapPanel();
            foreach (var friend in others) tiles.Children.Add(Tile(friend));
            _all.Children.Add(tiles);
        }
        else _all.Children.Add(Panel(Ui.Stack([.. others.Select(Row)])));
    }
}
