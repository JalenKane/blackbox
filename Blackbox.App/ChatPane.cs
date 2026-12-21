using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.IO;
using System.Text.RegularExpressions;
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

    /// <summary>True only while the STXCORE window is open, in front and in use. A chat on a minimized or background window is not being read.</summary>
    public static bool Foreground => Application.Current?.MainWindow is { IsVisible: true, IsActive: true, WindowState: not WindowState.Minimized };

    /// <summary>Whether this conversation is being read right now.</summary>
    public static bool Reading(string key) => Foreground && Viewing != null && Viewing.Equals(key, StringComparison.OrdinalIgnoreCase);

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
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Dim);
    private readonly TextBox _box;
    private readonly StackPanel _offers = new();
    private readonly WrapPanel _tray = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly List<(BitmapSource Picture, string Name)> _staged = [];
    private readonly TextBlock _typing = Ui.Label("", 12, Ui.Brush("#B9B6D0"), margin: new Thickness(4, 2, 0, 2));
    private readonly DispatcherTimer _typingOff = new() { Interval = TimeSpan.FromSeconds(5) };
    private DateTime _toldAt;

    /// <summary>Which conversation this is, as typing news names it: the friend's name, or # and the group's number.</summary>
    public string ChatKey { get; set; } = "";
    /// <summary>Called, at most every few seconds, while you type.</summary>
    public Action? Typing { get; set; }

    /// <summary>Someone in a conversation is typing; shows "name is word" for a few seconds.</summary>
    public static void Someone(string key, string name, string word)
    {
        foreach (var pane in Live.ToList().Where(p => p.ChatKey.Equals(key, StringComparison.OrdinalIgnoreCase)))
        {
            pane._typing.Text = $"{name} is {word}...";
            pane._typingOff.Stop();
            pane._typingOff.Start();
        }
    }
    private readonly Button _attach;
    private static readonly Dictionary<long, ImageSource> Pictures = [];
    private static readonly Dictionary<long, byte[]> Originals = [];
    /// <summary>A reaction travels as a tiny message, "[re:ID:emoji]", that is never shown as text; sending the same one again takes it back.</summary>
    public static readonly Regex Reaction = new(@"^\[re:(\d+):(.+)\]$", RegexOptions.Compiled);
    private readonly Dictionary<long, Dictionary<string, HashSet<string>>> _reacted = [];
    private readonly Dictionary<long, WrapPanel> _strips = [];
    private readonly Dictionary<long, UIElement> _rows = [];
    private static readonly Regex Removal = new(@"^\[del:(\d+)\]$", RegexOptions.Compiled);
    private const string Erased = "[deleted]";

    /// <summary>Behind-the-scenes messages (reactions, deletions, erased text) that are never shown or announced.</summary>
    public static bool Silent(string text) => Reaction.IsMatch(text) || Removal.IsMatch(text) || text == Erased;

    // "delete for me" is remembered on this PC only
    private static readonly string HiddenFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BLACKBOX", "hidden-messages.txt");
    private static HashSet<string>? _hidden;
    private static HashSet<string> Hidden => _hidden ??= File.Exists(HiddenFile) ? File.ReadAllLines(HiddenFile).ToHashSet() : [];
    private string HideKey(long id) => ChatKey + ":" + id;

    private void Remove(long id)
    {
        if (_rows.Remove(id, out var row)) _lines.Children.Remove(row);
    }

    private async Task DeleteFor(long id, bool everyone)
    {
        try
        {
            if (everyone)
            {
                await Account.DeleteMessage(id, ChatKey.StartsWith('#') ? long.Parse(ChatKey[1..]) : 0);
                await _send($"[del:{id}]");
            }
            else
            {
                Hidden.Add(HideKey(id));
                Directory.CreateDirectory(Path.GetDirectoryName(HiddenFile)!);
                File.WriteAllLines(HiddenFile, Hidden);
            }
            Remove(id);
            if (everyone) await Refresh();
        }
        catch (Exception e) { Log.Warn("Delete: " + e.Message); _note.Text = e is AccountProblem ? e.Message : "Could not delete. Check your internet."; }
    }
    private static readonly string[] Emojis = ["\U0001F602", "\U0001F923", "\U0001F44D", "\u2705", "\u274C", "\U0001F44E", "\u2764\uFE0F", "\U0001F62E", "\U0001F525", "\U0001F480"];

    // WPF draws emoji in black and white, so these are colour pictures of them
    private static FrameworkElement Emoji(string emoji, double size)
    {
        var at = Array.IndexOf(Emojis, emoji);
        if (at < 0) return new TextBlock { Text = emoji, FontSize = size * 0.8, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
        var picture = new Image { Source = new BitmapImage(new Uri($"pack://application:,,,/Emoji/e{at}.png")), Width = size, Height = size };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        return picture;
    }

    // a rounded dark menu without the grey gutter Windows gives menus
    private static readonly ControlTemplate MenuShell = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ContextMenu'><Border Background='#15101F' BorderBrush='#3A2E78' BorderThickness='1' CornerRadius='14' Padding='6'><StackPanel IsItemsHost='True'/></Border></ControlTemplate>");
    private static readonly ControlTemplate MenuLine = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='MenuItem'><Border x:Name='b' Background='Transparent' CornerRadius='8' Padding='10,7'><ContentPresenter ContentSource='Header'/></Border><ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='#2A2447'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
    private static readonly ControlTemplate MenuBare = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='MenuItem'><ContentPresenter ContentSource='Header'/></ControlTemplate>");

    private void React(long id, string emoji, string who)
    {
        if (!_reacted.TryGetValue(id, out var byEmoji)) _reacted[id] = byEmoji = [];
        if (!byEmoji.TryGetValue(emoji, out var people)) byEmoji[emoji] = people = new(StringComparer.OrdinalIgnoreCase);
        if (!people.Remove(who)) people.Add(who);
        ShowReactions(id);
    }

    private void ShowReactions(long id)
    {
        if (!_strips.TryGetValue(id, out var strip)) return;
        strip.Children.Clear();
        if (!_reacted.TryGetValue(id, out var byEmoji)) return;
        foreach (var (emoji, people) in byEmoji.Where(e => e.Value.Count > 0))
        {
            var mine = people.Contains(Account.Name);
            var chip = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 4, 6, 0), Cursor = Cursors.Hand,
                Background = Ui.Brush(mine ? "#3A2E78" : "#1A1530"), BorderBrush = Ui.Brush(mine ? "#6D4CFF" : "#2A2447"), BorderThickness = new Thickness(1),
                ToolTip = string.Join(", ", people),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { Emoji(emoji, 18), new TextBlock { Text = people.Count.ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            chip.MouseLeftButtonUp += async (_, _) => { try { await _send($"[re:{id}:{emoji}]"); await Refresh(); } catch (Exception e) { Log.Warn("React: " + e.Message); } };
            strip.Children.Add(chip);
        }
    }

    private ContextMenu ReactMenu(long id, TextBox? text, bool mine)
    {
        var menu = new ContextMenu { Foreground = Brushes.White, Template = MenuShell, HasDropShadow = false };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var emoji in Emojis)
        {
            var grow = new ScaleTransform(1, 1);
            var pick = new Border
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = Brushes.Transparent, Cursor = Cursors.Hand,
                Child = Emoji(emoji, 26), RenderTransform = grow, RenderTransformOrigin = new Point(0.5, 0.5),
            };
            pick.MouseEnter += (_, _) => { pick.Background = Ui.Brush("#2A2447"); grow.ScaleX = grow.ScaleY = 1.2; };
            pick.MouseLeave += (_, _) => { pick.Background = Brushes.Transparent; grow.ScaleX = grow.ScaleY = 1; };
            pick.MouseLeftButtonUp += async (_, _) =>
            {
                menu.IsOpen = false;
                try { await _send($"[re:{id}:{emoji}]"); await Refresh(); } catch (Exception e) { Log.Warn("React: " + e.Message); }
            };
            row.Children.Add(pick);
        }
        menu.Items.Add(new MenuItem { Header = row, StaysOpenOnClick = true, Focusable = false, Template = MenuBare });
        if (text != null)
        {
            var copy = new MenuItem { Header = "Copy", Foreground = Brushes.White, Background = Ui.Brush("#15101F") };
            copy.Click += (_, _) => { try { Clipboard.SetText(text.SelectedText.Length > 0 ? text.SelectedText : text.Text); } catch { } };
            menu.Items.Add(copy);
        }
        var forMe = new MenuItem { Header = "Delete for me", Foreground = Brushes.White, Background = Ui.Brush("#15101F") };
        forMe.Click += async (_, _) => await DeleteFor(id, false);
        menu.Items.Add(forMe);
        if (mine)
        {
            var all = new MenuItem { Header = "Delete for everyone", Foreground = Ui.Brush("#FF6B7A"), Background = Ui.Brush("#15101F") };
            all.Click += async (_, _) => await DeleteFor(id, true);
            menu.Items.Add(all);
        }
        foreach (var item in menu.Items.OfType<MenuItem>().Skip(1)) item.Template = MenuLine;
        return menu;
    }

    private static readonly Regex Picture = new(@"^\[img:(\d+)\]$", RegexOptions.Compiled);

    /// <summary>Sends a picture (a small JPEG) here. Set it and the paperclip appears.</summary>
    public Func<byte[], Task>? SendImage { get => _sendImage; set { _sendImage = value; _attach!.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible; } }
    private Func<byte[], Task>? _sendImage;

    /// <summary>Controller profiles this friend has sent and you have not answered yet.</summary>
    public Func<List<Gift>>? Offers { get; set; }
    public Func<Gift, bool, Task>? Answer { get; set; }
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
        var hint = Ui.Label("Type a message...", 13, Ui.Dim, margin: new Thickness(28, 0, 0, 0));
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.IsHitTestVisible = false;
        _typingOff.Tick += (_, _) => { _typingOff.Stop(); _typing.Text = ""; };
        _box.TextChanged += (_, _) =>
        {
            hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_box.Text.Length > 0 && Typing != null && DateTime.UtcNow - _toldAt > TimeSpan.FromSeconds(3)) { _toldAt = DateTime.UtcNow; Typing(); }
        };
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Send(); };
        // paste a picture (a screenshot, or a copied file) straight into the chat
        _box.PreviewKeyDown += (_, e) =>
        {
            var paste = (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) || (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);
            if (paste && _sendImage != null && PictureIn(Clipboard.GetDataObject()) is { } pasted) { e.Handled = true; Stage(pasted.Picture, pasted.Name); }
        };
        // drag a picture from anywhere onto the chat
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            e.Effects = _sendImage != null && (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap)) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        PreviewDrop += (_, e) =>
        {
            if (_sendImage == null || PictureIn(e.Data) is not { } dropped) return;
            e.Handled = true;
            Stage(dropped.Picture, dropped.Name);
        };

        var go = Ui.Button("", Send, true, 46);
        go.Content = Icon("\uE724");
        go.Width = 46;
        go.Padding = new Thickness(0);
        go.Margin = new Thickness(10, 0, 0, 0);
        go.ToolTip = "Send";
        System.Windows.Automation.AutomationProperties.SetName(go, "Send");
        _attach = Ui.Button("", Attach, false, 46);
        _attach.Content = Icon("\uE91B");
        _attach.Width = 46;
        _attach.Padding = new Thickness(0);
        _attach.Margin = new Thickness(0, 0, 10, 0);
        _attach.ToolTip = "Send a picture (you can also paste or drag one in)";
        _attach.Visibility = Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(_attach, "Send a picture");
        var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(go, Dock.Right);
        DockPanel.SetDock(_attach, Dock.Left);
        bottom.Children.Add(go);
        bottom.Children.Add(_attach);
        bottom.Children.Add(new Grid { Children = { _box, hint } });

        var foot = Ui.Stack(_offers, _note, _typing, _tray, bottom);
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

    private static TextBlock Icon(string code) => new()
    {
        Text = code, FontFamily = new FontFamily(Icons), FontSize = 17, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
        Margin = new Thickness(-16, 0, -16, 0),
    };

    private static readonly string[] PictureTypes = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];

    /// <summary>A picture on the clipboard or being dragged: raw image data, or the first picture file.</summary>
    private static (BitmapSource Picture, string Name)? PictureIn(IDataObject? data)
    {
        try
        {
            if (data == null) return null;
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files
                && files.FirstOrDefault(f => PictureTypes.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) is { } file)
                return (Open(file), Path.GetFileName(file));
            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource image) return (image, "image.png");
        }
        catch (Exception e) { Log.Warn("Picture paste: " + e.Message); }
        return null;
    }

    private static BitmapSource Open(string path)
    {
        var source = new BitmapImage();
        source.BeginInit();
        source.UriSource = new Uri(path);
        source.CacheOption = BitmapCacheOption.OnLoad;
        source.EndInit();
        source.Freeze();
        return source;
    }

    private void Attach()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Title = "Send a picture", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp" };
        if (pick.ShowDialog() != true) return;
        Stage(Open(pick.FileName), Path.GetFileName(pick.FileName));
    }

    /// <summary>Puts a picture next to the message box, ready to send with the message. Nothing is sent yet.</summary>
    private void Stage(BitmapSource picture, string name)
    {
        if (_sendImage == null) return;
        if (_staged.Count >= 4) { _note.Text = "Up to four pictures at a time."; return; }
        _staged.Add((picture, name));
        ShowTray();
        _box.Focus();
    }

    private void ShowTray()
    {
        _tray.Children.Clear();
        foreach (var item in _staged.ToList())
        {
            var thumb = new Image { Source = item.Picture, Width = 132, Height = 112, Stretch = Stretch.UniformToFill };
            var remove = new Button
            {
                Content = new TextBlock { Text = "\uE74D", FontFamily = new FontFamily(Icons), FontSize = 13, Foreground = Ui.Brush("#FF6B6B"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                Width = 30, Height = 30, Background = Ui.Brush("#15101F"), BorderBrush = Ui.Brush("#2A2447"), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0), ToolTip = "Remove",
                Template = Round(),
            };
            remove.Click += (_, _) => { _staged.Remove(item); ShowTray(); };
            var picture = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = new Grid { Children = { thumb, remove } } };
            var name = Ui.Label(item.Name, 12, Brushes.White, margin: new Thickness(2, 6, 2, 0));
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            _tray.Children.Add(new Border
            {
                Background = Ui.Brush("#1A1530"), BorderBrush = Ui.Brush("#2A2447"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6), Margin = new Thickness(0, 0, 8, 0), Width = 146, Child = Ui.Stack(picture, name),
            });
        }
        _tray.Visibility = _staged.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static ControlTemplate Round()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    /// <summary>The picture at no more than 1280 pixels across, as a JPEG small enough for the service.</summary>
    private static byte[] Shrink(BitmapSource source)
    {
        var scale = Math.Min(1, 1280.0 / Math.Max(source.PixelWidth, source.PixelHeight));
        BitmapSource shown = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
        foreach (var quality in new[] { 82, 65, 50, 35, 20 })
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(shown));
            using var memory = new MemoryStream();
            encoder.Save(memory);
            if (memory.Length <= 380000) return memory.ToArray();
        }
        throw new AccountProblem("That picture is too big to send.");
    }

    /// <summary>Shows a card for each controller profile this friend sent, to add or turn down.</summary>
    public void ShowOffers()
    {
        var gifts = Offers?.Invoke() ?? [];
        _offers.Children.Clear();
        foreach (var gift in gifts)
        {
            var words = Ui.Stack(Ui.Label($"{gift.From} sent you a controller profile", 13, Brushes.White, bold: true),
                Ui.Label($"\u201c{gift.Label}\u201d: stick, trigger, button and light settings", 12, Ui.Dim));
            words.VerticalAlignment = VerticalAlignment.Center;
            var card = new Border
            {
                Background = Ui.Brush("#1A1530"), BorderBrush = Ui.Accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 4, 0, 4),
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            async void Decide(bool add)
            {
                card.Child = Ui.Label(add ? "Added to your profiles." : "Turned down.", 13, Ui.Dim);
                if (Answer != null) await Answer(gift, add);
            }
            var yes = Ui.Button("Add it", () => Decide(true), true, 34);
            var no = Ui.Button("No thanks", () => Decide(false), false, 34);
            no.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(yes);
            buttons.Children.Add(no);
            var row = new DockPanel();
            SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(words);
            card.Child = row;
            _offers.Children.Add(card);
        }
    }

    private UIElement PictureView(long id)
    {
        var image = new Image { MaxWidth = 320, MaxHeight = 240, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left };
        var frame = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = image, ClipToBounds = true, MinWidth = 120, MinHeight = 60, Background = Ui.Brush("#1A1530") };
        async void Load()
        {
            try
            {
                if (!Pictures.TryGetValue(id, out var have))
                {
                    if (await Account.OpenMedia(id) is not { } jpeg) { frame.Child = Ui.Label("Picture no longer available", 12, Ui.Dim, margin: new Thickness(10)); return; }
                    Pictures[id] = have = Avatar.Read(jpeg)!;
                    Originals[id] = jpeg;
                }
                image.Source = have;
                frame.MinWidth = frame.MinHeight = 0;
            }
            catch (Exception e) { Log.Warn("Picture: " + e.Message); }
        }
        Load();
        // right-click: copy it, or save it as a file
        var menu = new ContextMenu { Background = Ui.Brush("#15101F"), BorderBrush = Ui.Brush("#2A2447"), Foreground = Brushes.White };
        MenuItem Item(string label, Action act)
        {
            var item = new MenuItem { Header = label, Foreground = Brushes.White, Background = Ui.Brush("#15101F") };
            item.Click += (_, _) => act();
            return item;
        }
        menu.Items.Add(Item("Copy picture", () =>
        {
            try { if (image.Source is BitmapSource bitmap) Clipboard.SetImage(bitmap); }
            catch (Exception e) { Log.Warn("Copy picture: " + e.Message); }
        }));
        menu.Items.Add(Item("Save picture as...", () =>
        {
            if (image.Source == null) return;
            var save = new Microsoft.Win32.SaveFileDialog { Title = "Save picture", Filter = "JPEG picture|*.jpg", FileName = "stxcore-picture.jpg" };
            if (save.ShowDialog() != true) return;
            try
            {
                if (Originals.TryGetValue(id, out var raw)) File.WriteAllBytes(save.FileName, raw);
                else
                {
                    var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
                    encoder.Frames.Add(BitmapFrame.Create((BitmapSource)image.Source));
                    using var file = File.Create(save.FileName);
                    encoder.Save(file);
                }
            }
            catch (Exception e) { Log.Warn("Save picture: " + e.Message); _note.Text = "Could not save the picture."; }
        }));
        image.ContextMenu = menu;
        image.MouseLeftButtonUp += (_, _) =>
        {
            if (image.Source == null) return;
            // inside STXCORE: the picture almost fills the window over a dimmed copy of the page, and a click or Esc closes it
            if (Window.GetWindow(this) is MainWindow main)
            {
                var backdrop = new Grid { Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x07, 0x06, 0x0D)), Focusable = true };
                Grid.SetColumnSpan(backdrop, 2);
                Panel.SetZIndex(backdrop, 200);
                var big = new Image { Source = image.Source, Stretch = Stretch.Uniform, Margin = new Thickness(48), ContextMenu = menu };
                var x = new Border
                {
                    Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = Ui.Brush("#1A1530"), BorderBrush = Ui.Brush("#2A2447"), BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 14, 14, 0), Cursor = Cursors.Hand, ToolTip = "Close",
                    Child = new TextBlock { Text = "\uE711", FontFamily = new FontFamily(Icons), FontSize = 15, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                void Close() => main.Root.Children.Remove(backdrop);
                backdrop.MouseLeftButtonUp += (_, _) => Close();
                big.MouseLeftButtonUp += (_, e) => { e.Handled = true; Close(); };
                x.MouseLeftButtonUp += (_, e) => { e.Handled = true; Close(); };
                backdrop.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
                backdrop.Children.Add(big);
                backdrop.Children.Add(x);
                main.Root.Children.Add(backdrop);
                backdrop.Focus();
                return;
            }
            var bigWindow = new Window
            {
                Title = "Picture", Width = 1000, Height = 720, WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Brushes.Black,
                Content = new Image { Source = image.Source, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly },
            };
            Ui.DarkTitle(bigWindow);
            bigWindow.Show();
        };
        return frame;
    }

    private async void Send()
    {
        var text = _box.Text.Trim();
        var pictures = _staged.ToList();
        if (text.Length == 0 && pictures.Count == 0) return;
        _box.Clear();
        _staged.Clear();
        ShowTray();
        UiSounds.Play("send");
        try
        {
            if (pictures.Count > 0) _note.Text = "Sending...";
            foreach (var picture in pictures) await _sendImage!(Shrink(picture.Picture));
            if (text.Length > 0) await _send(text);
            _note.Text = "";
            await Refresh();
        }
        catch (Exception e)
        {
            Log.Warn("Message: " + e.Message);
            _box.Text = text;
            _staged.AddRange(pictures);
            ShowTray();
            _note.Text = e is AccountProblem ? e.Message : "Not sent. Check your internet.";
        }
    }

    public async Task Refresh()
    {
        // while minimized or behind a game, nothing here is being read, so the messages stay unread and a popup can say so
        if (_busy || !Foreground) return;
        _busy = true;
        try
        {
            ShowOffers();
            var fresh = (await _fetch(_last)).Where(m => m.Id > _last).ToList();
            foreach (var message in fresh)
            {
                if (Removal.Match(message.Text) is { Success: true } gone)
                {
                    Remove(long.Parse(gone.Groups[1].Value));
                    _last = message.Id;
                    continue;
                }
                if (message.Text == Erased || Hidden.Contains(HideKey(message.Id)))
                {
                    _last = message.Id;
                    continue;
                }
                if (Reaction.Match(message.Text) is { Success: true } react)
                {
                    React(long.Parse(react.Groups[1].Value), react.Groups[2].Value, message.Mine ? Account.Name : message.From.Length > 0 ? message.From : _other);
                    _last = message.Id;
                    continue;
                }
                if (!message.Mine) { _typing.Text = ""; _typingOff.Stop(); }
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

        // a read-only box, so the words can be selected and copied (hover, drag over them, Ctrl+C or right-click)
        var text = new TextBox
        {
            Text = message.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Brushes.White, IsReadOnly = true, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(0), Margin = new Thickness(-2, 2, 0, 0), Cursor = Cursors.IBeam,
            SelectionBrush = Ui.Brush("#6D4CFF"), IsTabStop = false,
        };
        // a box would otherwise swallow the mouse wheel, and the chat would stop scrolling over a message
        text.PreviewMouseWheel += (_, e) => { e.Handled = true; _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - e.Delta); };
        var when = DateTimeOffset.FromUnixTimeSeconds(message.At).LocalDateTime.ToString("h:mm tt");
        var body = new StackPanel();
        if (!joined)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Ui.Label(who, 14, Brushes.White, bold: true, margin: new Thickness(0)));
            head.Children.Add(Ui.Label(when, 11, Ui.Brush("#8F8BA8"), margin: new Thickness(10, 2, 0, 0)));
            body.Children.Add(head);
        }
        if (Picture.Match(message.Text) is { Success: true } found) body.Children.Add(PictureView(long.Parse(found.Groups[1].Value)));
        else body.Children.Add(text);
        var strip = new WrapPanel();
        _strips[message.Id] = strip;
        body.Children.Add(strip);
        ShowReactions(message.Id);
        var menu = ReactMenu(message.Id, Picture.IsMatch(message.Text) ? null : text, message.Mine);
        text.ContextMenu = menu;
        body.ContextMenu = menu;

        var row = new DockPanel { Margin = new Thickness(0, joined ? 0 : 12, 0, 0) };
        FrameworkElement side = joined ? new Border { Width = 38 } : Avatar.Circle(who, _picture(who), 38, Brushes.Transparent);
        side.VerticalAlignment = VerticalAlignment.Top;
        side.Margin = new Thickness(0, 0, 12, 0);
        SetDock(side, Dock.Left);
        row.Children.Add(side);
        row.Children.Add(body);
        _rows[message.Id] = row;
        return row;
    }
}
