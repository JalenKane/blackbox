using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Keeps the friends list fresh, also while STXCORE is in the tray, and pops up when a friend starts a game.</summary>
public sealed class FriendsService : IDisposable
{
    // every two minutes, five with nobody to watch: this keeps the free service within its daily limit
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly AppSettings _settings;
    private readonly FriendNews _news = new();
    private string _game = "";
    private readonly Dictionary<string, (long Version, ImageSource Image)> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy, _again;

    public FriendList List { get; private set; } = new([], [], []);
    public string Problem { get; private set; } = "";
    public event Action? Changed;

    public FriendsService(AppSettings settings) => _settings = settings;

    private Live? _live;
    public bool LiveNow => _live?.Connected == true;
    /// <summary>"ring", "message", or "live" when the open line comes or goes.</summary>
    public event Action<string>? Pushed;

    public void Start()
    {
        _timer.Tick += async (_, _) => await Refresh();
        _timer.Start();
        _ = Refresh();
        if (!Account.SignedIn) return;
        _live = new Live(Live.AddressOf(Account.Server), () => Account.Token);
        var screen = Dispatcher.CurrentDispatcher;
        _live.Said += what => screen.BeginInvoke(() =>
        {
            Pushed?.Invoke(what);
            if (what == "message") ChatWindow.Nudge();
            if (what != "ring") _ = Refresh();
        });
        // catch up after any gap, and check less often while the line is open
        _live.ConnectedChanged += () => screen.BeginInvoke(() =>
        {
            Pushed?.Invoke("live");
            _ = Refresh();
        });
        _live.Start();
    }

    public async Task<bool> Report(string name, string reason)
    {
        try
        {
            Take(await Account.ReportPerson(name, reason));
            return true;
        }
        catch (Exception e) { Fail(e); return false; }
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

    public Func<(string Name, string Json)>? ProfileToSend { get; set; }
    public Action<string>? Join { get; set; }
    public Action<string>? Call { get; set; }
    private readonly Dictionary<string, long> _announced = new(StringComparer.OrdinalIgnoreCase);

    public int UnreadFrom(string friend) => List.Unread?.FirstOrDefault(u => u.From.Equals(friend, StringComparison.OrdinalIgnoreCase))?.Count ?? 0;

    public void Chat(string friend) => ChatWindow.Show(friend, () => _ = Refresh());
    public Action<string>? ProfileReceived { get; set; }
    private readonly HashSet<long> _offered = [];

    public async Task Send(string friend)
    {
        if (ProfileToSend is not { } choose) return;
        var (name, json) = choose();
        if (!Dialog.Ask($"Send \u201c{name}\u201d to {friend}?", "They get your stick, trigger, button and light settings from this profile, and choose whether to add it.", "Send", "Cancel")) return;
        try
        {
            await Account.SendProfile(friend, name, json);
            Toast.Show("Friends", $"Sent to {friend}.");
        }
        catch (Exception e)
        {
            Log.Warn("Sending a profile: " + e.Message);
            Dialog.Info(e is AccountProblem ? e.Message : "Could not send it. Check your internet.", "Not sent");
        }
    }

    public async Task Answer(Gift gift, bool add)
    {
        try
        {
            if (add && await Account.OpenGift(gift.Id) is { } json) ProfileReceived?.Invoke(json);
            await Account.CloseGift(gift.Id);
        }
        catch (Exception e) { Log.Warn("A sent profile: " + e.Message); }
    }

    public ImageSource? Picture(string name) => _pictures.TryGetValue(name, out var p) ? p.Image : null;

    // fetches only the pictures that are new or changed; they are kept in memory
    private async Task FetchPictures(FriendList list)
    {
        var wanted = new Dictionary<string, long>(list.Pictures ?? [], StringComparer.OrdinalIgnoreCase);
        if (list.Mine > 0) wanted[Account.Name] = list.Mine;
        var changed = false;
        foreach (var name in _pictures.Keys.Where(n => !wanted.ContainsKey(n)).ToList()) changed |= _pictures.Remove(name);
        foreach (var (name, version) in wanted)
        {
            if (_pictures.TryGetValue(name, out var have) && have.Version == version) continue;
            try
            {
                if (await Account.Picture(name) is not { } jpeg) continue;
                _pictures[name] = (version, Avatar.Read(jpeg));
                changed = true;
            }
            catch (Exception e) { Log.Warn("Friend picture: " + e.Message); }
        }
        if (changed) Changed?.Invoke();
    }

    public async Task<bool> SetPicture(byte[]? jpeg)
    {
        try
        {
            Take(await Account.SetPicture(jpeg));
            return true;
        }
        catch (Exception e) { Fail(e); return false; }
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
        // sooner while a friend is on, so their messages don't sit
        var wait = TimeSpan.FromMinutes(LiveNow ? 15 : list.Friends.Any(f => f.Online) ? 1 : list.Friends.Count + list.Incoming.Count + list.Outgoing.Count > 0 ? 2 : 5);
        if (_timer.Interval != wait) _timer.Interval = wait;
        var news = _news.Update(list);
        if (news.Count > 0 && _settings.FriendAlerts) Toast.Show("Friends", string.Join("\n", news.Take(4)));
        foreach (var who in _news.NewRequests) RequestPopup.Add(this, who);
        foreach (var u in (list.Unread ?? []).Where(u => !ChatWindow.IsOpen(u.From) && u.Id > _announced.GetValueOrDefault(u.From)))
        {
            _announced[u.From] = u.Id;
            Toast.Show(u.From, u.Text.Length > 90 ? u.Text[..90] + "\u2026" : u.Text);
        }
        foreach (var gift in (list.Gifts ?? []).Where(g => _offered.Add(g.Id))) RequestPopup.Offer(this, gift);
        Changed?.Invoke();
        _ = FetchPictures(list);
    }

    private void Fail(Exception e)
    {
        Log.Warn("Friends: " + e.Message);
        Problem = e is AccountProblem ? e.Message : "Could not reach the friends service. Trying again shortly.";
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _timer.Stop();
        _live?.Dispose();
    }
}

/// <summary>A friend request in the corner of the screen, answered right there. One at a time; it does not take over the keyboard.</summary>
public static class RequestPopup
{
    private static readonly Queue<string> Waiting = new();
    private static Window? _open;
    private static readonly Queue<Gift> Offers = new();

    public static void Offer(FriendsService service, Gift gift)
    {
        Offers.Enqueue(gift);
        Next(service);
    }

    public static void Add(FriendsService service, string name)
    {
        if (!Waiting.Contains(name)) Waiting.Enqueue(name);
        Next(service);
    }

    private static void Next(FriendsService service)
    {
        if (_open != null) return;
        while (Waiting.Count > 0)
        {
            var name = Waiting.Dequeue();
            if (!service.List.Incoming.Contains(name)) continue; // already answered
            _open = Make(service, name);
            _open.Show();
            return;
        }
        if (Offers.Count == 0) return;
        _open = MakeOffer(service, Offers.Dequeue());
        _open.Show();
    }

    private static Window MakeOffer(FriendsService service, Gift gift)
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Width = 340, SizeToContent = SizeToContent.Height,
        };
        var face = Avatar.Circle(gift.From, service.Picture(gift.From), 56, Ui.Accent);
        face.Margin = new Thickness(0, 0, 12, 0);
        var words = Ui.Stack(Ui.Label(gift.From, 15, bold: true), Ui.Label($"sent you the controller profile \u201c{gift.Label}\u201d", 12, Ui.Dim));
        words.VerticalAlignment = VerticalAlignment.Center;
        var top = new DockPanel();
        DockPanel.SetDock(face, Dock.Left);
        top.Children.Add(face);
        top.Children.Add(words);
        void Answer(bool add) { window.Close(); _ = service.Answer(gift, add); }
        var buttons = Ui.Row(Ui.Button("Add it", () => Answer(true), true), Ui.Button("No thanks", () => Answer(false)));
        buttons.Margin = new Thickness(68, 8, 0, 0);
        window.Content = new Border
        {
            Background = Ui.Panel, BorderBrush = Ui.Accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 12, 8), Child = Ui.Stack(top, buttons),
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        timer.Tick += (_, _) => window.Close(); // left unanswered, it is offered again next time STXCORE opens
        window.Closed += (_, _) => { timer.Stop(); _open = null; Next(service); };
        window.Loaded += (_, _) =>
        {
            window.Left = SystemParameters.WorkArea.Right - window.ActualWidth - 16;
            window.Top = SystemParameters.WorkArea.Bottom - window.ActualHeight - 100;
            timer.Start();
        };
        return window;
    }

    private static Window Make(FriendsService service, string name)
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Width = 340, SizeToContent = SizeToContent.Height,
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        void Draw() => window.Content = Card(service, name, action =>
        {
            window.Close();
            if (action != null) _ = service.Act(action, name);
        });
        void Changed()
        {
            if (!service.List.Incoming.Contains(name)) window.Close(); // answered on the Friends page
            else Draw(); // their picture may have arrived
        }
        Draw();
        service.Changed += Changed;
        timer.Tick += (_, _) => window.Close();
        window.Closed += (_, _) =>
        {
            timer.Stop();
            service.Changed -= Changed;
            _open = null;
            Next(service);
        };
        window.Loaded += (_, _) =>
        {
            window.Left = SystemParameters.WorkArea.Right - window.ActualWidth - 16;
            window.Top = SystemParameters.WorkArea.Bottom - window.ActualHeight - 100; // above the other notices
            Ui.FadeIn((UIElement)window.Content);
            timer.Start();
        };
        return window;
    }

    /// <param name="answer">accept, remove (decline), or null to leave it for later.</param>
    internal static FrameworkElement Card(FriendsService service, string name, Action<string?> answer)
    {
        var face = Avatar.Circle(name, service.Picture(name), 56, Ui.Accent);
        face.Margin = new Thickness(0, 0, 12, 0);
        var words = Ui.Stack(Ui.Label(name, 15, bold: true), Ui.Label("wants to be your friend", 12, Ui.Dim));
        words.VerticalAlignment = VerticalAlignment.Center;
        var later = Ui.Button("\u2715", () => answer(null));
        later.VerticalAlignment = VerticalAlignment.Top;
        later.ToolTip = "Later";
        var top = new DockPanel();
        DockPanel.SetDock(face, Dock.Left);
        DockPanel.SetDock(later, Dock.Right);
        top.Children.Add(face);
        top.Children.Add(later);
        top.Children.Add(words);
        var buttons = Ui.Row(Ui.Button("Accept", () => answer("accept"), true), Ui.Button("Decline", () => answer("remove")));
        buttons.Margin = new Thickness(68, 8, 0, 0);
        return new Border
        {
            Background = Ui.Panel, BorderBrush = Ui.Accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 12, 8), Child = Ui.Stack(top, buttons),
        };
    }
}

/// <summary>Profile pictures: a small square JPEG, shown in a circle.</summary>
public static class Avatar
{
    private const int Size = 192;

    public static BitmapSource Read(byte[] bytes)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(bytes);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Turns any picture the person picks into the middle square of it, upright and small.</summary>
    public static byte[] Prepare(string file)
    {
        if (new FileInfo(file).Length > 30_000_000) throw new NotSupportedException("That picture is too big.");
        using var stream = File.OpenRead(file);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        var side = Math.Min(frame.PixelWidth, frame.PixelHeight);
        BitmapSource picture = new CroppedBitmap(frame, new Int32Rect((frame.PixelWidth - side) / 2, (frame.PixelHeight - side) / 2, side, side));

        // phone photos are often stored sideways with a note saying which way is up
        var turn = 0;
        try
        {
            if (frame.Metadata is BitmapMetadata data && data.GetQuery("/app1/ifd/{ushort=274}") is ushort way)
                turn = way switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        }
        catch (NotSupportedException) { } // this kind of file has no such note

        var shrink = (double)Size / side;
        var moves = new TransformGroup();
        moves.Children.Add(new ScaleTransform(shrink, shrink));
        moves.Children.Add(new RotateTransform(turn));
        picture = new TransformedBitmap(picture, moves);

        // see-through parts would turn black in a JPEG, so draw on the card colour
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(Ui.Brush("#15171E"), null, new Rect(0, 0, Size, Size));
            dc.DrawImage(picture, new Rect(0, 0, Size, Size));
        }
        var square = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        square.Render(drawing);

        var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
        jpeg.Frames.Add(BitmapFrame.Create(square));
        using var bytes = new MemoryStream();
        jpeg.Save(bytes);
        return bytes.ToArray();
    }

    /// <summary>The picture in a circle with a coloured ring; their first letter when there is no picture.</summary>
    public static FrameworkElement Circle(string name, ImageSource? picture, double size, Brush ring)
    {
        var inner = size - 10;
        var face = new Grid { Width = size, Height = size };
        face.Children.Add(new Ellipse { Stroke = ring, StrokeThickness = 2.5 });
        if (picture != null)
            face.Children.Add(new Ellipse { Width = inner, Height = inner, Fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill } });
        else
        {
            string[] colours = ["#6D4AE8", "#2F6FDB", "#C2417A", "#1F8A70", "#B8621B", "#7A3FB5"];
            var colour = colours[name.ToLowerInvariant().Sum(c => c) % colours.Length];
            face.Children.Add(new Ellipse { Width = inner, Height = inner, Fill = Ui.Brush(colour) });
            var letter = Ui.Label(name.Length > 0 ? name[..1].ToUpperInvariant() : "?", size * 0.36, Brushes.White, bold: true);
            letter.HorizontalAlignment = HorizontalAlignment.Center;
            letter.VerticalAlignment = VerticalAlignment.Center;
            face.Children.Add(letter);
        }
        return face;
    }
}

public sealed class FriendsPage : ScrollViewer
{
    private readonly FriendsService _service;
    private readonly ContentControl _me = new();
    private readonly StackPanel _requests = new(), _friends = new();
    private readonly Border _requestsCard, _blockedCard;
    private readonly StackPanel _blocked = new();
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Accent), _pictureNote = Ui.Label("", 12, Ui.Accent);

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

        // the top banner: your picture and name
        var banner = Ui.Card(_me);
        banner.Background = new LinearGradientBrush(((SolidColorBrush)Ui.Brush("#2A1B5C")).Color, ((SolidColorBrush)Ui.Brush("#12131A")).Color, 0);
        banner.BorderBrush = Ui.Brush("#3A2B78");
        _requestsCard = Ui.Card(Ui.Stack(Ui.Heading("Requests"), _requests));
        _blockedCard = Ui.Card(Ui.Stack(Ui.Heading("Blocked"), _blocked));

        Content = Ui.Stack(Ui.Label("Friends", 22, bold: true),
            Ui.Label("See who's on and what they're playing.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 12)),
            banner,
            _requestsCard,
            _friends,
            Ui.Card(Ui.Stack(Ui.Heading("Add a friend"), Ui.Row(name, Ui.Button("Send request", Add, true, 36)), _note)),
            Ui.Card(Ui.Stack(
                Ui.Check("Let my friends see what I'm playing", settings.ShareGame, v => { settings.ShareGame = v; settings.Save(); _ = service.Refresh(); }),
                Ui.Check("Pop up when a friend starts a game", settings.FriendAlerts, v => { settings.FriendAlerts = v; settings.Save(); }))),
            _blockedCard);
        service.Changed += Render;
        IsVisibleChanged += (_, _) => { if (IsVisible) { Render(); _ = service.Refresh(); } };
        Render();
    }

    private async void Upload()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Choose your picture", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.jfif" };
        if (pick.ShowDialog() != true) return;
        byte[] jpeg;
        try { jpeg = Avatar.Prepare(pick.FileName); }
        catch (Exception e)
        {
            Log.Warn("Profile picture: " + e.Message);
            _pictureNote.Text = "Could not open that picture. Try a JPG or PNG under 30 MB.";
            return;
        }
        _pictureNote.Text = "Uploading...";
        _pictureNote.Text = await _service.SetPicture(jpeg) ? "Saved. Your friends see it within a few minutes." : _service.Problem;
    }

    private void RenderMe()
    {
        var mine = _service.Picture(Account.Name);
        var buttons = Ui.Row(Ui.Button(_service.List.Mine > 0 ? "Change picture" : "Upload picture", Upload, true));
        if (_service.List.Mine > 0)
            buttons.Children.Add(Ui.Button("Remove picture", async () => _pictureNote.Text = await _service.SetPicture(null) ? "Picture removed." : _service.Problem));
        var online = _service.List.Friends.Count(f => f.Online);
        (_pictureNote.Parent as Panel)?.Children.Remove(_pictureNote);
        var words = Ui.Stack(Named(Account.Name, 24, Brushes.White),
            Ui.Label($"Friends add you by this name  ·  {online} of {_service.List.Friends.Count} online", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 10)),
            buttons, _pictureNote);
        words.VerticalAlignment = VerticalAlignment.Center;
        words.Margin = new Thickness(18, 0, 0, 0);
        var row = new DockPanel();
        var face = Avatar.Circle(Account.Name, mine, 96, Ui.Accent);
        DockPanel.SetDock(face, Dock.Left);
        row.Children.Add(face);
        row.Children.Add(words);
        _me.Content = row;
    }

    // usernames are one of a kind, so only the owner of STXCORE can have this one
    private const string Owner = "stxtic";

    /// <summary>A name, with an Owner tag after it for the person who made STXCORE.</summary>
    private StackPanel Named(string name, double size, Brush? colour = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.Label(name, size, colour, bold: true));
        if (name.Equals(Owner, StringComparison.OrdinalIgnoreCase))
            row.Children.Add(new Border
            {
                Background = Ui.Brush("#3A2B12"), BorderBrush = Ui.Brush("#C9962E"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Ui.Label("OWNER", 10, Ui.Brush("#F2C55C"), bold: true),
            });
        if (_service.List.Supporters?.Contains(name, StringComparer.OrdinalIgnoreCase) == true)
            row.Children.Add(new Border
            {
                Background = Ui.Brush("#3A1226"), BorderBrush = Ui.Brush("#D65C93"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Ui.Label("\u2665 SUPPORTER", 10, Ui.Brush("#FF9CC6"), bold: true),
            });
        return row;
    }

    private UIElement Request(string who, string status, Brush colour, params UIElement[] buttons)
    {
        var right = Ui.Row(buttons);
        right.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        var face = Avatar.Circle(who, _service.Picture(who), 48, colour);
        face.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(face, Dock.Left);
        row.Children.Add(face);
        var words = Ui.Stack(Named(who, 14), Ui.Label(status, 12, colour));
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

    private UIElement Tile(Friend friend)
    {
        var playing = friend.Game.Length > 0;
        var colour = playing ? Ui.Good : friend.Online ? Ui.Accent : Ui.Dim;
        var face = Avatar.Circle(friend.Name, _service.Picture(friend.Name), 84, colour);
        face.HorizontalAlignment = HorizontalAlignment.Center;
        if (!friend.Online) face.Opacity = 0.55;

        var title = Named(friend.Name, 15);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 8, 0, 0);
        var status = Ui.Label(playing ? $"Playing {friend.Game}" : friend.Online ? "Online" : "Offline", 12, colour);
        status.TextAlignment = TextAlignment.Center;
        status.TextWrapping = TextWrapping.NoWrap;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        status.ToolTip = playing ? friend.Game : null;

        var remove = Ui.Button("Remove", () =>
        {
            if (Dialog.Ask($"Remove {friend.Name}?", "You'll stop seeing each other's games.", "Remove", "Cancel", careful: true)) _ = _service.Act("remove", friend.Name);
        });
        remove.HorizontalAlignment = HorizontalAlignment.Center;
        remove.Margin = new Thickness(0, 4, 0, 0);
        var send = Ui.Button("Send profile", () => _ = _service.Send(friend.Name));
        send.HorizontalAlignment = HorizontalAlignment.Center;
        send.Margin = new Thickness(0, 4, 0, 0);
        var waiting = _service.UnreadFrom(friend.Name);
        var message = Ui.Button(waiting > 0 ? $"Message ({waiting})" : "Message", () => _service.Chat(friend.Name), waiting > 0);
        message.HorizontalAlignment = HorizontalAlignment.Center;
        message.Margin = new Thickness(0, 10, 0, 0);
        var join = Ui.Button("Join", () => _service.Join?.Invoke(friend.Game), true);
        join.HorizontalAlignment = HorizontalAlignment.Center;
        join.Margin = new Thickness(0, 8, 0, 0);
        join.ToolTip = "Opens " + friend.Game + " so you can invite each other";
        join.Visibility = playing ? Visibility.Visible : Visibility.Collapsed;
        var phone = Ui.Button("Call", () => _service.Call?.Invoke(friend.Name));
        phone.HorizontalAlignment = HorizontalAlignment.Center;
        phone.Margin = new Thickness(0, 4, 0, 0);
        phone.IsEnabled = friend.Online;
        phone.ToolTip = friend.Online ? "Voice call. The two of you connect directly, so each can learn the other's internet address." : "They are offline";
        remove.Opacity = 0; // shown while the pointer or keyboard is on the tile

        var block = Ui.Button("Block or report", () => BlockOrReport(friend.Name));
        block.HorizontalAlignment = HorizontalAlignment.Center;
        block.Margin = new Thickness(0, 4, 0, 0);
        var tile = new Border
        {
            Width = 190,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 16, 14, 12),
            Margin = new Thickness(0, 0, 12, 12),
            Background = Ui.Brush(playing ? "#122019" : "#14161D"),
            BorderBrush = Ui.Brush(playing ? "#1F5C3F" : "#252835"),
            BorderThickness = new Thickness(1),
            Child = Ui.Stack(face, title, status, join, message, phone, send, remove, block),
        };
        tile.MouseEnter += (_, _) => remove.Opacity = 1;
        tile.MouseLeave += (_, _) => remove.Opacity = remove.IsKeyboardFocused ? 1 : 0;
        remove.GotKeyboardFocus += (_, _) => remove.Opacity = 1;
        remove.LostKeyboardFocus += (_, _) => remove.Opacity = tile.IsMouseOver ? 1 : 0;
        return tile;
    }

    private void Render()
    {
        var list = _service.List;
        RenderMe();

        _requests.Children.Clear();
        foreach (var who in list.Incoming)
            _requests.Children.Add(Request(who, "wants to be your friend", Ui.Accent,
                Ui.Button("Accept", () => _ = _service.Act("accept", who), true),
                Ui.Button("Decline", () => _ = _service.Act("remove", who)),
                Ui.Button("Block or report", () => BlockOrReport(who))));
        foreach (var who in list.Outgoing)
            _requests.Children.Add(Request(who, "hasn't answered yet", Ui.Dim, Ui.Button("Cancel", () => _ = _service.Act("remove", who))));
        _requestsCard.Visibility = _requests.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _blocked.Children.Clear();
        foreach (var who in list.Blocked ?? [])
            _blocked.Children.Add(Request(who, "can't send you anything", Ui.Dim, Ui.Button("Unblock", () => _ = _service.Act("unblock", who))));
        _blockedCard.Visibility = _blocked.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _friends.Children.Clear();
        void Group(string heading, IEnumerable<Friend> who)
        {
            var members = who.OrderBy(f => f.Name).ToList();
            if (members.Count == 0) return;
            _friends.Children.Add(Ui.Label($"{heading}  ·  {members.Count}", 13, Ui.Dim, bold: true, margin: new Thickness(2, 4, 0, 8)));
            var tiles = new WrapPanel();
            foreach (var friend in members) tiles.Children.Add(Tile(friend));
            _friends.Children.Add(tiles);
        }
        Group("Playing now", list.Friends.Where(f => f.Game.Length > 0));
        Group("Online", list.Friends.Where(f => f.Game.Length == 0 && f.Online));
        Group("Offline", list.Friends.Where(f => f.Game.Length == 0 && !f.Online));
        if (list.Friends.Count == 0)
            _friends.Children.Add(Ui.Card(Ui.Label(_service.Problem.Length > 0 ? _service.Problem : "No friends added yet. Add one below.", 13, Ui.Dim)));
    }
}
