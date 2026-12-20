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
    private string _game = "", _via = "";
    private bool _fresh;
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
            if (what.StartsWith("typing|", StringComparison.Ordinal))
            {
                var part = what.Split('|');
                if (part.Length >= 4 && !Quiet) ChatPane.Someone(part[1], part[2], part[3]);
                return;
            }
            Pushed?.Invoke(what);
            if (what == "message") { ChatWindow.Nudge(); ChatPane.Nudge(); }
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
    /// <param name="fresh">False when it was already running before STXCORE started looking.</param>
    public void Playing(string title, string launcher = "", bool fresh = true)
    {
        title = title.Replace("®", "").Replace("™", "").Trim();
        if (title == _game) return;
        (_game, _via, _fresh) = (title, title.Length > 0 ? launcher : "", title.Length > 0 && fresh);
        if (_timer.IsEnabled) _ = Refresh();
    }

    public async Task Refresh()
    {
        if (_busy) { _again = true; return; }
        _busy = true;
        try { Take(await Account.Presence(_settings.ShareGame ? _game : "", _settings.ShareGame ? _via : "", _fresh, _settings.StatusMode)); }
        catch (Exception e) { Fail(e); }
        _busy = false;
        if (_again) { _again = false; await Refresh(); }
    }

    public Func<(string Name, string Json)>? ProfileToSend { get; set; }
    public bool FriendsVisible { get; set; }

    /// <summary>Asks the main window to open a conversation (a friend's name, or a group's key).</summary>
    public Action<string>? OpenChat { get; set; }
    /// <summary>Tells the Friends page to show a conversation.</summary>
    public event Action<string>? ShowChat;
    public void Show(string key) => ShowChat?.Invoke(key);

    private HashSet<string> _outgoing = new(StringComparer.OrdinalIgnoreCase);
    private bool _seenOnce;
    private int _answered;

    /// <summary>What is new for you in Friends: unread messages, requests waiting on you, and answers to your requests.</summary>
    public int Badge
    {
        get
        {
            var unread = (List.Unread ?? []).Sum(u => u.Count) + (List.Groups ?? []).Sum(g => g.Unread);
            return unread + List.Incoming.Count + _answered;
        }
    }

    /// <summary>The Friends page was opened: answers to your requests have been seen.</summary>
    public void SeenAnswers()
    {
        if (_answered == 0) return;
        _answered = 0;
        Changed?.Invoke();
    }

    /// <summary>Do not disturb and sleep both silence popups, sounds and ringing.</summary>
    public bool MessageAlerts => !Quiet && _settings.MessageAlerts;
    public bool Quiet => _settings.StatusMode is "dnd" or "sleep";

    public async Task SetStatus(string mode)
    {
        _settings.StatusMode = mode;
        _settings.Save();
        await Refresh();
    }

    private static byte[]? _ding;
    private static void Ding()
    {
        try
        {
            _ding ??= Chime.Ding();
            new System.Media.SoundPlayer(new MemoryStream(_ding)).Play();
        }
        catch (Exception e) { Log.Warn("Ding: " + e.Message); }
    }
    public Action<string>? Join { get; set; }
    public Action<string>? Call { get; set; }
    private readonly Dictionary<string, long> _announced = new(StringComparer.OrdinalIgnoreCase);

    public int UnreadFrom(string friend) => List.Unread?.FirstOrDefault(u => u.From.Equals(friend, StringComparison.OrdinalIgnoreCase))?.Count ?? 0;

    public void Chat(string friend) => ChatWindow.Show(friend, () => _ = Refresh());
    public void Chat(Group group) => ChatWindow.Show(group, () => _ = Refresh());
    public Action<long>? CallGroup { get; set; }

    /// <summary>Runs something on a group, then fetches the list again. A refusal is shown.</summary>
    public async Task<bool> Group(Func<Task> what)
    {
        try
        {
            await what();
            await Refresh();
            return true;
        }
        catch (Exception e)
        {
            Log.Warn("Group: " + e.Message);
            Dialog.Info(e is AccountProblem ? e.Message : "Could not reach the service. Check your internet.", "Groups");
            return false;
        }
    }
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
            try { await Account.SendMessage(friend, $"Sent a controller profile: \u201c{name}\u201d"); } catch (Exception e) { Log.Warn("Profile note: " + e.Message); }
            ChatPane.Nudge();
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
        // who answered a request of yours: they left your waiting list, and either joined your friends or did not
        var now = new HashSet<string>(list.Outgoing, StringComparer.OrdinalIgnoreCase);
        if (_seenOnce)
            foreach (var gone in _outgoing.Where(n => !now.Contains(n))) _answered++;
        _outgoing = now;
        _seenOnce = true;
        if (FriendsVisible) _answered = 0;
        var news = _news.Update(list);
        if (news.Count > 0 && _settings.FriendAlerts && !Quiet) Toast.Show("Friends", string.Join("\n", news.Take(4)));
        if (!Quiet) foreach (var who in _news.NewRequests) RequestPopup.Add(this, who);
        foreach (var u in (list.Unread ?? []).Where(u => !ChatPane.Silent(u.Text ?? "") && MessageAlerts && !ChatWindow.IsOpen(u.From) && !ChatPane.Reading(u.From) && u.Id > _announced.GetValueOrDefault(u.From)))
        {
            _announced[u.From] = u.Id;
            MessagePopup.Show(this, u.From, u.From, u.Text);
        }
        foreach (var g in (list.Groups ?? []).Where(g => MessageAlerts && g.Unread > 0 && !ChatWindow.IsOpen(ChatWindow.KeyOf(g.Id)) && !ChatPane.Reading(ChatWindow.KeyOf(g.Id)) && g.LastId > _announced.GetValueOrDefault(ChatWindow.KeyOf(g.Id))))
        {
            _announced[ChatWindow.KeyOf(g.Id)] = g.LastId;
            MessagePopup.Show(this, ChatWindow.KeyOf(g.Id), g.From, g.Text, g.Name);
        }
        foreach (var gift in (list.Gifts ?? []).Where(g => !Quiet && _offered.Add(g.Id))) RequestPopup.Offer(this, gift);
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

/// <summary>A new message in the bottom right corner: their picture, name and what they said. Press it to open the chat.</summary>
public static class MessagePopup
{
    private static Window? _open;

    public static void Show(FriendsService service, string key, string from, string text, string? group = null)
    {
        Ding();
        _open?.Close();
        var said = System.Text.RegularExpressions.Regex.IsMatch(text, @"^\[img:\d+\]$") ? "Sent a picture" : text.Replace('\n', ' ');
        if (said.Length > 120) said = said[..120].TrimEnd() + "\u2026";
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(Ui.Label(group ?? from, 14, Brushes.White, bold: true, margin: new Thickness(0)));
        var line = Ui.Label(group != null ? from + ": " + said : said, 12, Ui.Brush("#CFCBE6"), margin: new Thickness(0, 2, 0, 0));
        line.TextWrapping = TextWrapping.Wrap;
        line.MaxHeight = 36;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        body.Children.Add(line);
        var face = Avatar.Circle(from, service.Picture(from), 46, Brushes.Transparent);
        face.Margin = new Thickness(0, 0, 12, 0);
        face.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel();
        DockPanel.SetDock(face, Dock.Left);
        row.Children.Add(face);
        row.Children.Add(body);
        var close = new Border
        {
            Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -6, 0), ToolTip = "Close",
            Child = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 11, Foreground = Ui.Brush("#B9B6D0"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        close.MouseEnter += (_, _) => close.Background = Ui.Brush("#2A2447");
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        row.Margin = new Thickness(0, 0, 14, 0);
        var card = new Border
        {
            Background = Ui.Brush("#15101F"), BorderBrush = Ui.Accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 12), Cursor = System.Windows.Input.Cursors.Hand, Child = new Grid { Children = { row, close } },
        };
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Width = 350, SizeToContent = SizeToContent.Height, Content = card,
        };
        window.Loaded += (_, _) =>
        {
            window.Left = SystemParameters.WorkArea.Right - window.ActualWidth - 16;
            window.Top = SystemParameters.WorkArea.Bottom - window.ActualHeight - 16;
            Ui.FadeIn(card);
        };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        void Done() { timer.Stop(); if (_open == window) _open = null; window.Close(); }
        timer.Tick += (_, _) => Done();
        card.MouseEnter += (_, _) => timer.Stop();
        card.MouseLeave += (_, _) => timer.Start();
        card.MouseLeftButtonUp += (_, _) => { Done(); service.OpenChat?.Invoke(key); };
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; Done(); };
        _open = window;
        window.Show();
        timer.Start();
    }

    private static byte[]? _sound;
    private static void Ding()
    {
        try
        {
            _sound ??= Chime.Ding();
            new System.Media.SoundPlayer(new MemoryStream(_sound)).Play();
        }
        catch (Exception e) { Log.Warn("Ding: " + e.Message); }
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

    /// <summary>Opens any picture the person picks, upright.</summary>
    public static BitmapSource Open(string file)
    {
        if (new FileInfo(file).Length > 30_000_000) throw new NotSupportedException("That picture is too big.");
        using var stream = File.OpenRead(file);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];

        // phone photos are often stored sideways with a note saying which way is up
        var turn = 0;
        try
        {
            if (frame.Metadata is BitmapMetadata data && data.GetQuery("/app1/ifd/{ushort=274}") is ushort way)
                turn = way switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        }
        catch (NotSupportedException) { } // this kind of file has no such note

        BitmapSource picture = turn == 0 ? frame : new TransformedBitmap(frame, new RotateTransform(turn));
        picture.Freeze();
        return picture;
    }

    /// <summary>The square the person chose, made small enough to send.</summary>
    public static byte[] Cut(BitmapSource picture, Int32Rect square)
    {
        // see-through parts would turn black in a JPEG, so draw on the card colour
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(Ui.Brush("#15171E"), null, new Rect(0, 0, Size, Size));
            dc.DrawImage(new CroppedBitmap(picture, square), new Rect(0, 0, Size, Size));
        }
        var small = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        small.Render(drawing);

        var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
        jpeg.Frames.Add(BitmapFrame.Create(small));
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

