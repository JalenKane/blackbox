using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Blackbox.App.Studio;
using Blackbox.Core;
using Blackbox.Core.Streaming;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Key = Blackbox.Core.Streaming.Key;
using Layout = Blackbox.Core.Streaming.Layout;

namespace Blackbox.App.Streaming;

/// <summary>Counters, their look and layout, gift rules and connections.</summary>
public sealed class StreamPage : DockPanel
{
    private static readonly string[] Tabs = ["Counters", "Layout", "Gifts"];
    private readonly StreamService _service;
    private readonly AppSettings _settings;
    private StreamEngine Engine => _service.Engine;
    private readonly ContentControl _header = new() { Focusable = false }, _picker = new() { Focusable = false }, _body = new() { Focusable = false };
    private readonly Dictionary<string, TextBlock> _values = [];
    private readonly ContentControl _layoutPanel = new() { Focusable = false };
    private Grid? _layout;
    private string _tab = "Counters";
    private bool _pending;

    public StreamPage(StreamService service, AppSettings settings)
    {
        _service = service;
        _settings = settings;
        Margin = new Thickness(26, 18, 8, 12);
        var top = Ui.Stack(_header, _picker);
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(_body);
        Engine.Changed += Refresh;
        service.TikFinity.Changed += Refresh;
        service.Socket.Changed += Refresh;
        IsVisibleChanged += (_, _) => { if (IsVisible) Show(_tab); };
        Show("Counters");
    }

    /// <summary>Something changed, possibly from another thread: update what is on screen without stealing focus.</summary>
    private void Refresh()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _pending = false;
            if (!IsVisible) return;
            foreach (var counter in Engine.Profile.Counters)
                if (_values.TryGetValue(counter.Id, out var text)) text.Text = counter.Sentence();
            Header();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Show(string tab)
    {
        _tab = tab;
        _values.Clear();
        Header();
        _picker.Content = Ui.Segments(Tabs, tab, Show);
        if (!_service.Server.Running && IsVisible && Engine.Profile.Counters.Count > 0) _service.Server.Start();
        if (tab == "Layout" && !_service.Server.Running) _service.Server.Start();
        _body.Content = tab switch
        {
            "Layout" => LayoutEditor(),
            "Gifts" => Scroll(Ui.Stack(Gifts(), Connect())),
            _ => Scroll(Counters())
        };
        Header();
    }

    private static ScrollViewer Scroll(UIElement content) => new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content };

    // ---------- small controls ----------

    private static TextBox Input(string value, Action<string> commit, double width = 180)
    {
        var box = new TextBox { Text = value, Width = width, Height = 32, Padding = new Thickness(9, 0, 9, 0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) };
        var last = value;
        void Commit() { if (box.Text == last) return; last = box.Text; commit(box.Text.Trim()); }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Commit(); };
        return box;
    }

    private static TextBox Number(int value, Action<int> commit, double width = 80, int lowest = 0) =>
        Input(value.ToString(), t => { if (int.TryParse(t, out var n)) commit(Math.Clamp(n, lowest, 999_999)); }, width);

    private static UIElement Field(string name, UIElement control) =>
        new StackPanel { Margin = new Thickness(0, 0, 10, 4), Children = { Ui.Label(name, 11, Ui.Dim), control } };

    private static ComboBox Pick<T>((string, T)[] items, T selected, Action<T> pick, double width = 180)
    {
        var combo = Ui.Combo(items, selected, pick);
        combo.Width = width;
        combo.Margin = new Thickness(0, 0, 8, 6);
        return combo;
    }

    private static void Copy(string text, TextBlock note)
    {
        try { Clipboard.SetText(text); note.Text = "Copied."; }
        catch (System.Runtime.InteropServices.COMException) { note.Text = "The clipboard is busy. Try again."; }
    }

    private static UIElement Line(string left, FrameworkElement right)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        var label = Ui.Label(left);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        return row;
    }

    // ---------- header ----------

    private void Header()
    {
        if (_header.IsKeyboardFocusWithin) return;
        var running = _service.Server.Running;
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (Engine.Data.Profiles.Count > 1)
            right.Children.Add(Pick(Engine.Data.Profiles.Select(p => (p.Name, p.Id)).ToArray(), Engine.Profile.Id, id => { Engine.Edit(d => d.ProfileId = id); Show(_tab); }, 170));
        var title = Ui.Stack(Ui.Label("Streaming", 22, bold: true),
            Ui.Label(running ? "Your overlay is on" : "Your overlay is off", 12, running ? Ui.Good : Ui.Warn));
        var row = new DockPanel { Margin = new Thickness(0, 0, 10, 10) };
        SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(title);
        _header.Content = row;
    }

    // ---------- counters ----------

    private Button KeyButton(string what, Key key, TextBlock note)
    {
        string Text() => $"{what}: {(key.Code == 0 ? "set key" : Hotkeys.Name(key.Modifiers, key.Code))}";
        var listening = false;
        Button button = null!;
        button = Ui.Button(Text(), () => { listening = true; button.Content = "Press a key… (Esc clears)"; button.Focus(); });
        button.MinWidth = 180;
        button.LostKeyboardFocus += (_, _) => { if (listening) { listening = false; button.Content = Text(); } };
        button.PreviewKeyDown += (_, e) =>
        {
            if (!listening) return;
            e.Handled = true;
            var pressed = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            uint modifiers = 0, code = 0;
            if (pressed != System.Windows.Input.Key.Escape)
            {
                (modifiers, code) = ((uint)Keyboard.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(pressed));
                var problem = Shortcut.Problem(modifiers, code) ?? (UsedKeys.Taken(_settings, modifiers, code, key) ? "Something else in STXCORE already uses that key." : null);
                if (problem != null) { note.Text = problem; return; } // keep listening
            }
            listening = false;
            Engine.Edit(_ => (key.Modifiers, key.Code, key.Enabled) = (modifiers, code, true));
            _service.RegisterKeys();
            button.Content = Text();
            note.Text = _service.Refused.Count > 0 ? $"Another program already uses: {string.Join(", ", _service.Refused)}." : "";
        };
        return button;
    }

    private UIElement Counters()
    {
        var data = Engine.Data;
        var note = Ui.Label("", 12, Ui.Warn);
        var copied = Ui.Label("", 12, Ui.Accent);
        var link = Ui.Stack(Ui.Heading("1. Put it on your stream"),
            Ui.Row(Ui.Button("Copy TikTok link", () =>
                {
                    if (!_service.Server.Running) _service.Server.Start();
                    Copy(_service.Server.SecureUrl, copied);
                    Header();
                }, true, 40),
                Ui.Button("Copy OBS link", () => { if (!_service.Server.Running) _service.Server.Start(); Copy(_service.Server.OverlayUrl, copied); Header(); }, false, 40)),
            Ui.Label("TikTok LIVE Studio: press +, choose Link, paste. Turn on Custom resolution and set 1080 × 1920 so the text is sharp.", 12, Ui.Dim),
            copied, Ui.Label(_service.Server.Problem, 11, Ui.Warn));

        var style = Engine.Profile.Style;
        void Style(Action<CounterStyle> change) => Engine.Edit(_ => change(Engine.Profile.Style));
        var fonts = new[] { "Arial Black", "Segoe UI", "Bahnschrift", "Impact", "Verdana", "Trebuchet MS", "Calibri", "Century Gothic", "Comic Sans MS", "Consolas" }
            .Select(f => (f, f)).ToArray();
        var colours = new[] { ("White", "#FFFFFF"), ("Yellow", "#FFD84D"), ("Red", "#FF5D73"), ("Green", "#3DDC97"), ("Blue", "#5CC8FF"), ("Purple", "#B08CFF"), ("Black", "#111111") };
        var look = Ui.Stack(Ui.Heading("2. Choose how the text looks"),
            Ui.Row(Field("Font", Pick(fonts, style.Font, v => Style(s => s.Font = v), 200)),
                Field("Colour", Pick(colours, style.Number, v => Style(s => s.Number = v), 130))),
            Ui.Slider("Size", style.Size, 20, 140, v => Style(s => s.Size = Math.Round(v)), "0", 1),
            Ui.Check("Black outline around the text", style.Outline, v => Style(s => s.Outline = v)));

        var list = Ui.Stack(Ui.Card(link), Ui.Card(look), Ui.Card(Ui.Stack(Ui.Heading("3. Your counters"),
            Ui.Check("Keys work while you play", data.Hotkeys, v => { Engine.Edit(d => d.Hotkeys = v); _service.RegisterKeys(); }),
            Ui.Row(Ui.Button("+ New counter", () =>
            {
                Engine.Edit(_ => Engine.Profile.Counters.Add(new Counter { Name = "Wins", Before = "", After = "wins" }));
                Show("Counters");
            }, true, 38)), note)));

        foreach (var counter in Engine.Profile.Counters.ToList())
        {
            var id = counter.Id;
            var shown = Ui.Label(counter.Sentence(), 24, bold: true, margin: new Thickness(0, 0, 0, 8));
            _values[id] = shown;
            void Set(Action change) => Engine.Edit(_ => { change(); counter.Rename(); });

            var fields = Ui.Row(
                Field("Text before", Input(counter.Before ?? "", v => Set(() => counter.Before = v), 150)),
                Field("Current", Number(counter.Value, v => Set(() => counter.Value = v), 80, -999_999)),
                Field("Between", Input(counter.Between, v => Set(() => counter.Between = v), 80)),
                Field("Target", Number(counter.Target, v => Set(() => counter.Target = v), 80)),
                Field("Text after", Input(counter.After ?? "", v => Set(() => counter.After = v), 150)),
                Field("Step", Number(counter.Step, v => Set(() => counter.Step = Math.Max(1, v)), 60)));
            var card = Ui.Stack(shown, fields,
                Ui.Row(KeyButton("Add", counter.Add, note), KeyButton("Remove", counter.Subtract, note), KeyButton("Reset", counter.Reset, note)),
                Ui.Row(Ui.Button("−", () => Engine.Apply(id, "subtract", counter.Step, "button")),
                    Ui.Button("+", () => Engine.Apply(id, "add", counter.Step, "button"), true),
                    Ui.Button("Reset to 0", () => Engine.Apply(id, "reset", 0, "button")),
                    Ui.Button("Delete", () =>
                    {
                        if (!Dialog.Ask("Delete this counter?", counter.Sentence(), "Delete", "Cancel", careful: true)) return;
                        Engine.Edit(_ => Engine.Profile.Counters.Remove(counter));
                        Show("Counters");
                    })));
            if (counter.Note.Length > 0) card.Children.Insert(2, Field("Small line above (clear it to remove)", Input(counter.Note, v => Set(() => counter.Note = v), 320)));
            list.Children.Add(Ui.Card(card));
        }
        return list;
    }

    // ---------- layout: a few choices on the left, the real overlay on the right ----------

    private static Grid Split(ContentControl panel, UIElement preview)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = Scroll(panel);
        left.Margin = new Thickness(0, 0, 12, 0);
        grid.Children.Add(left);
        Grid.SetColumn(preview, 1);
        grid.Children.Add(preview);
        return grid;
    }

    private UIElement Preview(Func<string> address)
    {
        var note = Ui.Label("", 12, Ui.Warn, margin: new Thickness(12));
        var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 11, 13, 19) };
        var holder = new Grid { Children = { view, note } };
        var started = false;
        view.Loaded += async (_, _) =>
        {
            try
            {
                if (!started)
                {
                    started = true;
                    var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Data, "webview"));
                    await view.EnsureCoreWebView2Async(environment);
                    view.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                }
                if (view.CoreWebView2 != null && view.Source?.ToString() != address()) view.CoreWebView2.Navigate(address());
            }
            catch (Exception e)
            {
                Log.Warn("Preview: " + e.Message);
                note.Text = "The preview needs Microsoft's WebView2 runtime. The overlay itself still works in your streaming program.";
                view.Visibility = Visibility.Collapsed;
            }
        };
        return new Border { Child = holder, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
    }

    private UIElement LayoutEditor()
    {
        _layout ??= Split(_layoutPanel, Preview(() => $"{_service.Server.OverlayUrl}?edit={_service.Server.EditToken}"));
        _layoutPanel.Content = LayoutControls();
        return _layout;
    }

    private UIElement LayoutControls()
    {
        var layout = Engine.Layout;
        void Change(Action<Layout> change) => Engine.Edit(_ => change(Engine.Layout));
        void Redraw() => _layoutPanel.Content = LayoutControls();

        return Ui.Card(Ui.Stack(Ui.Heading("Where your counters go"),
            Ui.Label("Drag a counter in the picture to move it.", 12, Ui.Dim),
            Line("Arrange", Pick([("One under another", "vertical"), ("Side by side", "horizontal"), ("Where I drag them", "free")], layout.Direction,
                v => { Change(l => { l.Direction = v; if (v != "free") l.Positions.Clear(); }); Redraw(); }, 190)),
            Line("Place", Pick([("Top left", "top-left"), ("Top middle", "top-center"), ("Top right", "top-right"), ("Middle", "center"), ("Bottom left", "bottom-left"), ("Bottom middle", "bottom-center"), ("Bottom right", "bottom-right")], layout.Anchor,
                v => { Change(l => { l.Anchor = v; if (l.Direction == "free") { l.Direction = "vertical"; l.Positions.Clear(); } }); Redraw(); }, 190)),
            Line("Stream shape", Pick([("Upright (phone)", "1080x1920"), ("Wide (PC)", "1920x1080")], $"{layout.Width}x{layout.Height}",
                v => { var p = v.Split('x'); Change(l => (l.Width, l.Height, l.Positions) = (int.Parse(p[0]), int.Parse(p[1]), [])); Redraw(); }, 190)),
            Ui.Slider("Space between counters", layout.Gap, 0, 80, v => Change(l => l.Gap = Math.Round(v)), "0", 1)));
    }

    // ---------- gift rules ----------

    private UIElement Gifts()
    {
        var profile = Engine.Profile;
        var counters = profile.Counters.Select(c => (c.Name, c.Id)).ToArray();
        var note = Ui.Label("", 12, Ui.Accent);
        var list = Ui.Stack(Ui.Row(Ui.Button("+ Add rule", () =>
        {
            if (profile.Counters.Count == 0) { note.Text = "Create a counter first."; return; }
            Engine.Edit(_ => profile.Rules.Add(new Rule { Gift = "Rose", CounterId = profile.Counters[0].Id }));
            Show("Gifts");
        }, true, 38)), note);

        foreach (var rule in profile.Rules.ToList())
        {
            void Set(Action change) => Engine.Edit(_ => change());
            var result = Ui.Label("", 11, Ui.Accent);
            list.Children.Add(Ui.Card(Ui.Stack(
                Ui.Check("Rule is on", rule.Enabled, v => Set(() => rule.Enabled = v)),
                Ui.Row(Field("Gift (empty = any gift)", Input(rule.Gift, v => Set(() => rule.Gift = v), 170)),
                    Field("When", Pick([("every", "every"), ("at least", "atleast")], rule.When, v => Set(() => rule.When = v), 110)),
                    Field("Gifts", Number(rule.Quantity, v => Set(() => rule.Quantity = Math.Max(1, v))))),
                Ui.Row(Field("Then", Pick([("Add", "add"), ("Remove", "subtract"), ("Set to", "set"), ("Reset", "reset")], rule.Action, v => Set(() => rule.Action = v), 110)),
                    Field("Amount", Number(rule.Amount, v => Set(() => rule.Amount = v))),
                    Field("Counter", Pick(counters, rule.CounterId, v => Set(() => rule.CounterId = v), 200))),
                Ui.Row(Ui.Button("Test this rule", () =>
                    {
                        if (!rule.Enabled) { result.Text = "Switch the rule on to test it."; return; }
                        var ran = Engine.Receive(new GiftEvent("Test", rule.Gift.Length > 0 ? rule.Gift : "Rose", "test_viewer", Math.Max(1, rule.Quantity)));
                        result.Text = ran > 0 ? "It ran. Every rule for this gift runs, so others may have too." : "Nothing ran. Check the counter is chosen.";
                    }),
                    Ui.Button("Delete", () => { Engine.Edit(_ => profile.Rules.Remove(rule)); Show("Gifts"); })),
                result)));
        }

        string gift = "Rose", sender = "viewer";
        var count = 1;
        var history = Ui.Stack();
        void History()
        {
            history.Children.Clear();
            foreach (var entry in Engine.RecentGifts.Take(20)) history.Children.Add(Ui.Label($"{entry.At:HH:mm:ss}   {entry.Text}", 12, Ui.Dim));
            if (history.Children.Count == 0) history.Children.Add(Ui.Label("No gifts yet.", 12, Ui.Dim));
        }
        History();
        list.Children.Add(Ui.Card(Ui.Stack(Ui.Heading("Pretend a viewer sends a gift"),
            Ui.Row(Field("Gift", Input(gift, v => gift = v, 170)), Field("How many", Number(count, v => count = Math.Max(1, v))), Field("Viewer", Input(sender, v => sender = v, 170))),
            Ui.Row(Ui.Button("Send", () => { Engine.Receive(new GiftEvent("Test", gift, sender, count)); History(); }, true)))));
        list.Children.Add(Ui.Card(Ui.Stack(Ui.Heading("Gift history"), history)));
        return list;
    }

    // ---------- connections ----------

    private UIElement Connect()
    {
        var c = Engine.Data.Connections;
        void Set(Action<Connections> change) { Engine.Edit(d => change(d.Connections)); _service.ApplyConnections(); }
        var note = Ui.Label("", 12, Ui.Accent);

        UIElement MappingFields(Mapping m)
        {
            UIElement One(string name, string value, Action<string> set) => Field(name, Input(value, v => Set(_ => set(v)), 150));
            return Ui.Stack(Ui.Label("Where to find things in their JSON (dot paths)", 11, Ui.Dim),
                Ui.Row(One("Event type at", m.TypePath, v => m.TypePath = v), One("Gift events are", m.TypeValue, v => m.TypeValue = v), One("Gift name", m.Gift, v => m.Gift = v),
                    One("Sender", m.Sender, v => m.Sender = v), One("Count", m.Count, v => m.Count = v), One("Event id", m.Id, v => m.Id = v)));
        }

        var tikfinity = Ui.Stack(Ui.Heading("TikFinity"),
            Ui.Label("Open the TikFinity desktop app and connect it to your LIVE, then switch this on.", 11, Ui.Dim),
            Ui.Check("Listen to TikFinity", c.TikFinity, v => Set(x => x.TikFinity = v)),
            Field("Address", Input(c.TikFinityUrl, v => Set(x => x.TikFinityUrl = v), 320)),
            Ui.Row(Ui.Button("Check connection", () => note.Text = c.TikFinity ? $"TikFinity: {_service.TikFinity.Status}" : "Switch it on first.")));

        var socket = Ui.Stack(Ui.Heading("Another WebSocket feed"),
            Ui.Label("For any tool that offers a WebSocket on your PC or online.", 11, Ui.Dim),
            Ui.Check("Listen to this address", c.Socket, v => Set(x => x.Socket = v)),
            Field("Address", Input(c.SocketUrl, v => Set(x => x.SocketUrl = v), 320)),
            MappingFields(c.SocketMapping),
            Ui.Row(Ui.Button("Check connection", () => note.Text = c.Socket ? $"WebSocket: {_service.Socket.Status}" : "Switch it on first.")));

        var webhook = Ui.Stack(Ui.Heading("Webhook"),
            Ui.Label("For tools that can call a web address, such as TikOps or a button deck. Only programs on this PC can reach it, and the address is a secret.", 11, Ui.Dim),
            Ui.Check("Accept webhook calls", c.Webhook, v => { Set(x => x.Webhook = v); if (v && !_service.Server.Running) _service.Server.Start(); Show("Connect"); }),
            Ui.Label(_service.Server.WebhookUrl, 12, Ui.Accent),
            Ui.Row(Ui.Button("Copy address", () => Copy(_service.Server.WebhookUrl, note)),
                Ui.Button("New secret", () => { Set(x => x.WebhookToken = Ids.Secret()); Show("Connect"); })),
            Ui.Row(Field("Method", Pick([("POST", "POST"), ("GET", "GET")], c.WebhookMethod, v => Set(x => x.WebhookMethod = v), 100)),
                Field("Required header (optional)", Input(c.HeaderName, v => Set(x => x.HeaderName = v), 180)),
                Field("Header value", Input(c.HeaderValue, v => Set(x => x.HeaderValue = v), 220))),
            MappingFields(c.WebhookMapping),
            Ui.Label("Or send a direct command: {\"counter\":\"Psychos\",\"action\":\"add\",\"amount\":1}. Actions: add, subtract, set, reset.", 11, Ui.Dim),
            Ui.Row(Ui.Button("Send a test gift to it", () => _ = TestWebhook(note), true)));

        return Ui.Stack(note, Ui.Card(tikfinity), Ui.Card(webhook), Ui.Card(socket));
    }

    /// <summary>Calls our own webhook the way another program would, and shows what came back.</summary>
    private async Task TestWebhook(TextBlock note)
    {
        var c = Engine.Data.Connections;
        if (!c.Webhook || !_service.Server.Running) { note.Text = "Switch webhooks on and start the overlay first."; return; }
        var map = c.WebhookMapping;
        var body = new Dictionary<string, object>();
        void Put(string path, object value)
        {
            if (path.Length == 0) return;
            var parts = path.Split('.');
            var at = body;
            foreach (var part in parts[..^1]) at = (Dictionary<string, object>)(at.TryGetValue(part, out var child) && child is Dictionary<string, object> d ? d : at[part] = new Dictionary<string, object>());
            at[parts[^1]] = value;
        }
        Put(map.TypePath, map.TypeValue);
        Put(map.Gift, "Rose");
        Put(map.Sender, "test_viewer");
        Put(map.Count, 1);
        Put(map.Id, Ids.New());
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var get = c.WebhookMethod == "GET";
            var url = _service.Server.WebhookUrl;
            if (get) url += "?" + string.Join("&", new[] { (map.Gift, "Rose"), (map.Sender, "test_viewer"), (map.Count, "1") }.Select(p => $"{Uri.EscapeDataString(p.Item1)}={p.Item2}"));
            using var request = new HttpRequestMessage(get ? HttpMethod.Get : HttpMethod.Post, url);
            if (!get) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            if (c.HeaderName.Length > 0) request.Headers.TryAddWithoutValidation(c.HeaderName, c.HeaderValue);
            using var response = await http.SendAsync(request);
            note.Text = $"The webhook answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or FormatException)
        {
            note.Text = "The test call failed: " + e.Message;
        }
    }
}
