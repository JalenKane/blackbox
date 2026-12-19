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
    private static readonly string[] Tabs = ["Dashboard", "Counters", "Design", "Layout", "Gifts", "Connect"];
    private readonly StreamService _service;
    private readonly AppSettings _settings;
    private StreamEngine Engine => _service.Engine;
    private readonly ContentControl _header = new() { Focusable = false }, _picker = new() { Focusable = false }, _body = new() { Focusable = false };
    private readonly Dictionary<string, TextBlock> _values = [];
    private readonly ContentControl _designPanel = new() { Focusable = false }, _layoutPanel = new() { Focusable = false };
    private Grid? _design, _layout;
    private string _tab = "Dashboard", _styleFor = "";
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
        Show("Dashboard");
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
                if (_values.TryGetValue(counter.Id, out var text)) text.Text = $"{counter.Value} / {counter.Target}";
            if (_tab is "Dashboard") _body.Content = Dashboard();
            Header();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Show(string tab)
    {
        _tab = tab;
        _values.Clear();
        Header();
        _picker.Content = Ui.Segments(Tabs, tab, Show);
        if (tab is "Design" or "Layout" && !_service.Server.Running) _service.Server.Start();
        _body.Content = tab switch
        {
            "Counters" => Scroll(Counters()), "Design" => Design(), "Layout" => LayoutEditor(),
            "Gifts" => Scroll(Gifts()), "Connect" => Scroll(Connect()), _ => Dashboard()
        };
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

    // ---------- header: profile and overlay state ----------

    private void Header()
    {
        if (_header.IsKeyboardFocusWithin) return;
        var profiles = Engine.Data.Profiles.Select(p => (p.Name, p.Id)).ToArray();
        var profile = Engine.Profile;
        var running = _service.Server.Running;
        var right = Ui.Row(
            Pick(profiles, profile.Id, id => { Engine.Edit(d => d.ProfileId = id); _styleFor = ""; Show(_tab); }, 170),
            Ui.Button("New", () => { Engine.Edit(d => { var p = new StreamProfile { Name = $"Profile {d.Profiles.Count + 1}" }; d.Profiles.Add(p); d.ProfileId = p.Id; }); Show(_tab); }),
            Ui.Button("Duplicate", () =>
            {
                Engine.Edit(d =>
                {
                    var copy = JsonSerializer.Deserialize<StreamProfile>(JsonSerializer.Serialize(Engine.Profile))!;
                    (copy.Id, copy.Name) = (Ids.New(), Engine.Profile.Name + " copy");
                    d.Profiles.Add(copy);
                    d.ProfileId = copy.Id;
                });
                Show(_tab);
            }),
            Ui.Button("Delete", () =>
            {
                if (!Dialog.Ask($"Delete {profile.Name}?", "Its counters, design, layouts and rules are removed.", "Delete", "Cancel", careful: true)) return;
                Engine.Edit(d => d.Profiles.RemoveAll(p => p.Id == profile.Id));
                Show(_tab);
            }));
        var title = Ui.Stack(Ui.Label("Streaming", 22, bold: true),
            Ui.Label(running ? $"Overlay is on  •  {_service.Server.Watchers} viewing" : "Overlay is off", 12, running ? Ui.Good : Ui.Dim));
        var row = new DockPanel { Margin = new Thickness(0, 0, 10, 10) };
        SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(title);
        _header.Content = row;
    }

    // ---------- dashboard ----------

    private UIElement Dashboard()
    {
        _values.Clear();
        var data = Engine.Data;
        var note = Ui.Label("", 11, Ui.Accent);
        var server = Ui.Stack(Ui.Heading("Overlay for TikTok LIVE Studio"),
            Ui.Label(_service.Server.SecureUrl, 14, Ui.Accent, true),
            Ui.Row(Ui.Button(_service.Server.Running ? "Stop overlay" : "Start overlay", () =>
                {
                    if (_service.Server.Running) _service.Server.Stop(); else _service.Server.Start();
                    Show("Dashboard");
                }, !_service.Server.Running),
                Ui.Button("Copy TikTok link", () => Copy(_service.Server.SecureUrl, note)),
                Ui.Button("Copy OBS link", () => Copy(_service.Server.OverlayUrl, note))),
            Ui.Check("Start the overlay when STXCORE opens", data.AutoStart, v => Engine.Edit(d => d.AutoStart = v)),
            Ui.Label("In TikTok LIVE Studio press + next to Sources, choose Link and paste the TikTok link. Keep STXCORE running with the overlay started. In OBS, add the OBS link as a Browser source.", 11, Ui.Dim),
            Ui.Label(_service.Server.Problem, 11, Ui.Warn), note);

        var counters = new StackPanel();
        foreach (var counter in Engine.Profile.Counters)
        {
            var id = counter.Id;
            var value = Ui.Label($"{counter.Value} / {counter.Target}", 18, bold: true, margin: new Thickness(0, 0, 14, 0));
            value.VerticalAlignment = VerticalAlignment.Center;
            _values[id] = value;
            var buttons = Ui.Row(value,
                Ui.Button("−", () => Engine.Apply(id, "subtract", counter.Step, "button")),
                Ui.Button("+", () => Engine.Apply(id, "add", counter.Step, "button"), true),
                Ui.Button("Reset", () => Engine.Apply(id, "reset", 0, "button")));
            counters.Children.Add(Line(counter.Name, buttons));
        }
        if (counters.Children.Count == 0) counters.Children.Add(Ui.Row(Ui.Button("Create your first counter", () => Show("Counters"), true)));

        var c = data.Connections;
        UIElement State(string name, bool on, string status) =>
            Line(name, Ui.Label(on ? status : "Off", 12, on && status is "Connected" or "Listening" ? Ui.Good : on ? Ui.Warn : Ui.Dim));
        var connections = Ui.Stack(Ui.Heading("Connections"),
            State("TikFinity", c.TikFinity, _service.TikFinity.Status),
            State("Custom WebSocket", c.Socket, _service.Socket.Status),
            State("Webhook", c.Webhook, _service.Server.Running ? "Listening" : "Start the overlay to receive calls"));

        UIElement History(string title, List<Entry> entries, string empty)
        {
            var list = Ui.Stack(Ui.Heading(title));
            foreach (var entry in entries.Take(8))
                list.Children.Add(Ui.Label($"{entry.At:HH:mm:ss}   {entry.Text}", 12, entry.Problem ? Ui.Warn : Ui.Dim));
            if (entries.Count == 0) list.Children.Add(Ui.Label(empty, 12, Ui.Dim));
            return list;
        }

        return Scroll(Ui.Stack(Ui.Card(server), Ui.Card(Ui.Stack(Ui.Heading("Counters"), counters)), Ui.Card(connections),
            Ui.Card(History("Recent gifts", Engine.RecentGifts, "No gifts yet.")),
            Ui.Card(History("Recent actions", Engine.RecentActions, "Nothing has happened yet."))));
    }

    // ---------- counters ----------

    private Button KeyButton(Key key, TextBlock note)
    {
        string Text() => key.Code == 0 ? "Set key" : Hotkeys.Name(key.Modifiers, key.Code);
        var listening = false;
        Button button = null!;
        button = Ui.Button(Text(), () => { listening = true; button.Content = "Press keys… (Esc clears)"; button.Focus(); });
        button.Width = 190;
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

    private UIElement KeyRow(string name, Key key, TextBlock note)
    {
        var on = new CheckBox { IsChecked = key.Enabled, Width = 44, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Switch this shortcut on or off" };
        on.Click += (_, _) => { Engine.Edit(_ => key.Enabled = on.IsChecked == true); _service.RegisterKeys(); };
        return Line(name, Ui.Row(KeyButton(key, note), on));
    }

    private UIElement Counters()
    {
        var data = Engine.Data;
        var note = Ui.Label("", 12, Ui.Warn);
        var top = Ui.Stack(Ui.Heading("Shortcuts"),
            Ui.Check("Shortcuts work (also while you play)", data.Hotkeys, v => { Engine.Edit(d => d.Hotkeys = v); _service.RegisterKeys(); }),
            KeyRow("Key that switches them on and off", data.ToggleHotkeys, note),
            Ui.Label("A shortcut key is taken away from games and typing, so pick F-keys, the number pad or combinations.", 11, Ui.Dim), note);
        var list = Ui.Stack(Ui.Card(top), Ui.Row(Ui.Button("+ Add counter", () => { Engine.Edit(_ => Engine.Profile.Counters.Add(new Counter { Name = $"Counter {Engine.Profile.Counters.Count + 1}" })); Show("Counters"); }, true, 38)));

        var counters = Engine.Profile.Counters;
        foreach (var counter in counters.ToList())
        {
            var id = counter.Id;
            var index = counters.IndexOf(counter);
            var value = Ui.Label($"{counter.Value} / {counter.Target}", 22, bold: true, margin: new Thickness(0, 0, 14, 0));
            _values[id] = value;
            void Set(Action change, bool redraw = false) { Engine.Edit(_ => change()); if (redraw) Show("Counters"); }
            void Move(int by) => Set(() => { var at = counters.IndexOf(counter); var to = Math.Clamp(at + by, 0, counters.Count - 1); counters.RemoveAt(at); counters.Insert(to, counter); }, true);
            var up = Ui.Button("▲", () => Move(-1));
            var down = Ui.Button("▼", () => Move(1));
            up.IsEnabled = index > 0;
            down.IsEnabled = index < counters.Count - 1;

            list.Children.Add(Ui.Card(Ui.Stack(
                Ui.Row(value,
                    Ui.Button("−", () => Engine.Apply(id, "subtract", counter.Step, "button")),
                    Ui.Button("+", () => Engine.Apply(id, "add", counter.Step, "button"), true),
                    Ui.Button("Reset", () => Engine.Apply(id, "reset", 0, "button")),
                    up, down,
                    Ui.Button("Duplicate", () => Set(() =>
                    {
                        var copy = JsonSerializer.Deserialize<Counter>(JsonSerializer.Serialize(counter))!;
                        (copy.Id, copy.Name, copy.Add, copy.Subtract, copy.Reset) = (Ids.New(), counter.Name + " copy", new(), new(), new());
                        counters.Insert(counters.IndexOf(counter) + 1, copy);
                    }, true)),
                    Ui.Button("Delete", () =>
                    {
                        if (Dialog.Ask($"Delete {counter.Name}?", "The counter and its shortcuts are removed.", "Delete", "Cancel", careful: true))
                            Set(() => counters.Remove(counter), true);
                    })),
                Ui.Row(Field("Name", Input(counter.Name, v => { if (v.Length > 0) Set(() => counter.Name = v); }, 220)),
                    Field("Current", Number(counter.Value, v => Set(() => counter.Value = v), 80, -999_999)),
                    Field("Target (0 = none)", Number(counter.Target, v => Set(() => counter.Target = v), 100)),
                    Field("Step", Number(counter.Step, v => Set(() => counter.Step = Math.Max(1, v)))),
                    Field("At target", Pick([("Confetti", "confetti"), ("Pulse", "pulse"), ("Flash", "flash"), ("Shake", "shake"), ("Nothing", "none")], counter.Completion, v => Set(() => counter.Completion = v), 130))),
                Field("Label above it (optional, e.g. 50K LIKES= -10)", Input(counter.Note, v => Set(() => counter.Note = v), 320)),
                Ui.Check("Show on the overlay", counter.Visible, v => Set(() => counter.Visible = v)),
                KeyRow("Add", counter.Add, note), KeyRow("Remove", counter.Subtract, note), KeyRow("Reset", counter.Reset, note))));
        }
        return list;
    }

    // ---------- design and layout: controls on the left, the real overlay on the right ----------

    private static Grid Split(ContentControl panel, UIElement preview)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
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

    private UIElement Design()
    {
        _design ??= Split(_designPanel, Preview(() => _service.Server.OverlayUrl));
        _designPanel.Content = DesignControls();
        return _design;
    }

    private CounterStyle Style => Engine.Profile.Counters.FirstOrDefault(c => c.Id == _styleFor)?.Style ?? Engine.Profile.Style;

    private UIElement DesignControls()
    {
        var profile = Engine.Profile;
        var own = profile.Counters.FirstOrDefault(c => c.Id == _styleFor);
        var style = Style;
        void Change(Action<CounterStyle> change) => Engine.Edit(_ => change(Style));
        void Redraw() => _designPanel.Content = DesignControls();

        var targets = profile.Counters.Select(c => (c.Name, c.Id)).Prepend(("All counters", "")).ToArray();
        var presets = Ui.Row(CounterStyle.Presets.Select(p => (UIElement)Ui.Button(p.Name, () =>
        {
            Engine.Edit(_ =>
            {
                var copy = p.Style.Copy();
                if (own != null) own.Style = copy; else profile.Style = copy;
            });
            Redraw();
        })).ToArray());

        UIElement Colour(string name, string value, Action<string> set)
        {
            var swatch = new Border { Width = 46, Height = 26, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(CrosshairOverlay.Parse(value)), BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            var wheel = new ColorWheel();
            TextBox hex = null!;
            hex = Input(value, v => { if (v.Length == 7 && v[0] == '#') Apply(v); }, 150);
            void Apply(string colour)
            {
                swatch.Background = new SolidColorBrush(CrosshairOverlay.Parse(colour));
                hex.Text = colour;
                set(colour);
            }
            wheel.Picked += Apply;
            var popup = new Popup
            {
                PlacementTarget = swatch, Placement = PlacementMode.Right, StaysOpen = false, AllowsTransparency = true,
                Child = new Border
                {
                    Background = Ui.Brush("#161B29"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14),
                    Child = Ui.Stack(wheel, Ui.Slider("Brightness", 1, 0, 1, v => wheel.Brightness = v), hex)
                }
            };
            swatch.MouseLeftButtonUp += (_, _) => { wheel.Set(hex.Text); popup.IsOpen = true; };
            return Line(name, swatch);
        }

        UIElement Slide(string name, double value, double min, double max, Action<CounterStyle, double> set, string format = "0", double step = 1) =>
            Ui.Slider(name, value, min, max, v => Change(s => set(s, v)), format, step);

        var fonts = new[] { "Arial Black", "Segoe UI Variable Display", "Segoe UI", "Bahnschrift", "Impact", "Trebuchet MS", "Verdana", "Calibri", "Century Gothic", "Consolas" }
            .Select(f => (f, f)).ToArray();

        var scope = Ui.Stack(Ui.Heading("Styling"), Pick(targets, _styleFor, v => { _styleFor = v; Redraw(); }, 240));
        if (own != null)
            scope.Children.Add(Ui.Check("Give this counter its own style", own.Style != null, v => { Engine.Edit(_ => own.Style = v ? profile.Style.Copy() : null); Redraw(); }));
        var panel = Ui.Stack(Ui.Card(scope));
        if (own != null && own.Style == null) return panel;

        panel.Children.Add(Ui.Card(Ui.Stack(Ui.Heading("Presets"), presets,
            Line("Look", Pick([("Stream text", "text"), ("Card", "card")], style.Look, v => { Change(s => s.Look = v); Redraw(); }, 150)),
            Ui.Label("Stream text uses the Number colour for the whole line.", 11, Ui.Dim))));
        panel.Children.Add(Ui.Card(Ui.Stack(Ui.Heading("Colours"),
            Colour("Label pill", style.Pill, v => Change(s => s.Pill = v)),
            Colour("Background", style.Background, v => Change(s => s.Background = v)),
            Colour("Title", style.Title, v => Change(s => s.Title = v)),
            Colour("Number", style.Number, v => Change(s => s.Number = v)),
            Colour("Target", style.Target, v => Change(s => s.Target = v)),
            Colour("Divider", style.Text, v => Change(s => s.Text = v)),
            Colour("Progress bar", style.Bar, v => Change(s => s.Bar = v)),
            Colour("Border", style.Border, v => Change(s => s.Border = v)),
            Colour("Glow", style.Glow, v => Change(s => s.Glow = v)))));
        panel.Children.Add(Ui.Card(Ui.Stack(Ui.Heading("Text"),
            Line("Font", Pick(fonts, style.Font, v => Change(s => s.Font = v))),
            Slide("Size", style.Size, 16, 140, (s, v) => s.Size = v),
            Slide("Weight", style.Weight, 300, 900, (s, v) => s.Weight = (int)Math.Round(v / 100) * 100, "0", 100),
            Slide("Title letter spacing", style.Spacing, 0, 12, (s, v) => s.Spacing = v))));
        panel.Children.Add(Ui.Card(Ui.Stack(Ui.Heading("Shape and effects"),
            Slide("Rounded corners", style.Radius, 0, 60, (s, v) => s.Radius = v),
            Slide("Border thickness", style.BorderWidth, 0, 8, (s, v) => s.BorderWidth = v),
            Slide("Background opacity", style.Opacity, 0, 1, (s, v) => s.Opacity = v, "P0", 0.01),
            Slide("Shadow", style.Shadow, 0, 1, (s, v) => s.Shadow = v, "P0", 0.01),
            Slide("Glow", style.GlowStrength, 0, 1, (s, v) => s.GlowStrength = v, "P0", 0.01),
            Line("When a number changes", Pick([("Pop", "pop"), ("Slide", "slide"), ("Flash", "flash"), ("Nothing", "none")], style.Animation, v => Change(s => s.Animation = v), 120)),
            Ui.Check("Progress bar", style.ShowBar, v => Change(s => s.ShowBar = v)))));
        return panel;
    }

    private UIElement LayoutEditor()
    {
        _layout ??= Split(_layoutPanel, Preview(() => $"{_service.Server.OverlayUrl}?edit={_service.Server.EditToken}"));
        _layoutPanel.Content = LayoutControls();
        return _layout;
    }

    private UIElement LayoutControls()
    {
        var profile = Engine.Profile;
        var layout = Engine.Layout;
        void Change(Action<Layout> change) => Engine.Edit(_ => change(Engine.Layout));
        void Redraw() => _layoutPanel.Content = LayoutControls();
        void Add(Layout made) { Engine.Edit(_ => { profile.Layouts.Add(made); profile.LayoutId = made.Id; }); Redraw(); }

        var saved = Ui.Stack(Ui.Heading("Saved layouts"),
            Pick(profile.Layouts.Select(l => (l.Name, l.Id)).ToArray(), layout.Id, v => { Engine.Edit(_ => profile.LayoutId = v); Redraw(); }, 240),
            Field("Name", Input(layout.Name, v => { if (v.Length > 0) { Change(l => l.Name = v); Redraw(); } }, 240)),
            Ui.Row(Ui.Button("New", () => Add(new Layout { Name = $"Layout {profile.Layouts.Count + 1}" })),
                Ui.Button("Duplicate", () =>
                {
                    var copy = JsonSerializer.Deserialize<Layout>(JsonSerializer.Serialize(layout))!;
                    (copy.Id, copy.Name) = (Ids.New(), layout.Name + " copy");
                    Add(copy);
                }),
                Ui.Button("Delete", () => { if (profile.Layouts.Count > 1) { Engine.Edit(_ => profile.Layouts.Remove(layout)); Redraw(); } })));

        UIElement Slide(string name, double value, double min, double max, Action<Layout, double> set, string format = "0", double step = 1) =>
            Ui.Slider(name, value, min, max, v => Change(l => set(l, v)), format, step);

        var arrange = Ui.Stack(Ui.Heading("Arrange"),
            Ui.Label("Drag counters in the preview to place them yourself. Pull the dot to resize.", 11, Ui.Dim),
            Line("Arrangement", Pick([("Stacked", "vertical"), ("In a row", "horizontal"), ("Grid", "grid"), ("Free", "free")], layout.Direction, v => { Change(l => { l.Direction = v; if (v != "free") l.Positions.Clear(); }); Redraw(); })),
            Line("Grid columns", Number(layout.Columns, v => Change(l => l.Columns = Math.Clamp(v, 1, 8)))),
            Line("Position", Pick([("Top left", "top-left"), ("Top middle", "top-center"), ("Top right", "top-right"), ("Middle left", "center-left"), ("Centre", "center"), ("Middle right", "center-right"), ("Bottom left", "bottom-left"), ("Bottom middle", "bottom-center"), ("Bottom right", "bottom-right")], layout.Anchor, v => Change(l => l.Anchor = v))),
            Line("Text alignment", Pick([("Left", "left"), ("Centre", "center"), ("Right", "right")], layout.Align, v => Change(l => l.Align = v))),
            Slide("Space between counters", layout.Gap, 0, 80, (l, v) => l.Gap = v),
            Slide("Distance from the edge", layout.Margin, 0, 300, (l, v) => l.Margin = v),
            Slide("Size of everything", layout.Scale, 0.4, 3, (l, v) => l.Scale = v, "P0", 0.05),
            Line("Resolution", Pick([("1080 × 1920 (upright)", "1080x1920"), ("720 × 1280 (upright)", "720x1280"), ("1920 × 1080 (wide)", "1920x1080"), ("2560 × 1440 (wide)", "2560x1440")],
                $"{layout.Width}x{layout.Height}", v => { var p = v.Split('x'); Change(l => (l.Width, l.Height, l.Positions) = (int.Parse(p[0]), int.Parse(p[1]), [])); Redraw(); })));

        var file = Ui.Label(layout.File.Length > 0 ? Path.GetFileName(layout.File) : "No picture or video chosen.", 11, Ui.Dim);
        var background = Ui.Stack(Ui.Heading("Background"),
            Pick([("Transparent", "transparent"), ("Solid colour", "color"), ("Picture or video", "media"), ("Animated", "animated")], layout.Background, v => { Change(l => l.Background = v); Redraw(); }, 240));
        if (layout.Background == "color") background.Children.Add(Field("Colour (#RRGGBB)", Input(layout.Color, v => { if (v.Length == 7 && v[0] == '#') Change(l => l.Color = v); }, 150)));
        if (layout.Background == "media")
        {
            background.Children.Add(Ui.Row(Ui.Button("Choose file", () =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures and video|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.mp4;*.webm" };
                if (dialog.ShowDialog() != true) return;
                Change(l => l.File = dialog.FileName);
                Redraw();
            })));
            background.Children.Add(file);
        }
        return Ui.Stack(Ui.Card(saved), Ui.Card(arrange), Ui.Card(background));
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
