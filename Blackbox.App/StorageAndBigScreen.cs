using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using Blackbox.Core.Controllers;

namespace Blackbox.App;

public sealed class StoragePage : ScrollViewer
{
    private readonly Dictionary<string, long> _sizes = [];
    private readonly Func<IReadOnlyList<Game>> _games;
    private readonly StackPanel _drives = new(), _list = new();
    private bool _working;

    public StoragePage(Func<IReadOnlyList<Game>> games)
    {
        _games = games;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);
        Content = Ui.Stack(Ui.Title("Storage"),
            Ui.Card(Ui.Stack(Ui.Heading("Drives"), _drives)),
            Ui.Card(Ui.Stack(Ui.Heading("Installed games, largest first"), _list, Ui.Row(Ui.Button("Measure again", () => { _sizes.Clear(); _ = Refresh(); })))));
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Refresh(); };
    }

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1L << 20):0} MB";

    private static ProgressBar Bar(double fraction, Brush color) => new()
    {
        Maximum = 1, Value = fraction, Height = 8, Margin = new Thickness(0, 4, 0, 10), Foreground = color, Background = Ui.Line, BorderThickness = new Thickness(0)
    };

    public async Task Refresh()
    {
        _drives.Children.Clear();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var used = d.TotalSize - d.AvailableFreeSpace;
            var full = used / (double)d.TotalSize;
            _drives.Children.Add(Ui.Label($"{d.Name.TrimEnd('\\')}   {Size(d.AvailableFreeSpace)} free of {Size(d.TotalSize)}"));
            _drives.Children.Add(Bar(full, full > 0.9 ? Ui.Warn : Ui.Accent));
        }
        List();
        if (_working) return;
        _working = true;
        foreach (var game in Installed().Where(g => !_sizes.ContainsKey(g.Key)).ToList())
        {
            var dir = FolderSize.GameRoot(game.InstallDir!);
            _sizes[game.Key] = await Task.Run(() => FolderSize.Of(dir));
            List();
        }
        _working = false;
    }

    // An added program may sit in a shared folder, so its folder size would be meaningless.
    private IEnumerable<Game> Installed() => _games().Where(g => g.Install == InstallState.Installed && g.Platform != Platform.Custom && Directory.Exists(g.InstallDir));

    private void List()
    {
        _list.Children.Clear();
        var games = Installed().OrderByDescending(g => _sizes.GetValueOrDefault(g.Key, -1)).ToList();
        var largest = Math.Max(1, games.Select(g => _sizes.GetValueOrDefault(g.Key)).DefaultIfEmpty().Max());
        if (games.Count == 0) _list.Children.Add(Ui.Label("Scanning your library…", color: Ui.Dim));
        foreach (var g in games)
        {
            var dir = g.InstallDir!;
            var row = new DockPanel();
            var open = Ui.Button("Open folder", () => Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true })?.Dispose(), height: 28);
            DockPanel.SetDock(open, Dock.Right);
            open.Margin = new Thickness(16, 0, 0, 0);
            open.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(open);
            var known = _sizes.TryGetValue(g.Key, out var bytes);
            row.Children.Add(Ui.Stack(Ui.Label($"{g.Title}   ·   {(known ? Size(bytes) : "measuring…")}   ·   {Path.GetPathRoot(dir)?.TrimEnd('\\')}"),
                Bar(known ? bytes / (double)largest : 0, Ui.Accent)));
            _list.Children.Add(row);
        }
    }
}

/// <summary>A full-screen library driven by a controller: stick or d-pad to move, A to play, B to leave.</summary>
public sealed class BigScreenWindow : Window
{
    private static readonly string[] Tabs = ["Installed", "Favorites", "Recently played"];
    private readonly ListBox _list = new();
    private readonly TextBlock _tabs = new() { FontSize = 20 };
    private readonly Func<string, List<Card>> _cards;
    private readonly Func<IReadOnlyList<Device>> _devices;
    private readonly Action<Game> _play;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private Pad _held;
    private DateTime _repeatAt;
    private int _tab;
    private bool _armed;
    /// <summary>Options / Menu: leave the games for the rest of the app.</summary>
    public Action? Everything { get; set; }

    public BigScreenWindow(Func<string, List<Card>> cards, Func<IReadOnlyList<Device>> devices, Action<Game> play)
    {
        (_cards, _devices, _play) = (cards, devices, play);
        Title = "STXCORE";
        WindowStyle = WindowStyle.None;
        WindowState = WindowState.Maximized;
        Background = Ui.Brush("#06070B");
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");

        _list.Background = Brushes.Transparent;
        _list.BorderThickness = new Thickness(0);
        _list.HorizontalContentAlignment = HorizontalAlignment.Center;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemsPanel = (ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><WrapPanel/></ItemsPanelTemplate>");
        _list.ItemTemplate = (DataTemplate)XamlReader.Parse(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><StackPanel Width='230'>" +
            "<Grid Height='330'><Border CornerRadius='14' Background='{Binding Tint}'><TextBlock Text='{Binding Title}' Foreground='White' FontSize='24' FontWeight='Bold' TextWrapping='Wrap' TextAlignment='Center' VerticalAlignment='Center' Margin='14' Visibility='{Binding NameVisible}'/></Border>" +
            "<Border CornerRadius='14'><Border.Background><ImageBrush ImageSource='{Binding Art}' Stretch='{Binding ArtStretch}'/></Border.Background></Border></Grid>" +
            "<TextBlock Text='{Binding Title}' Foreground='White' FontSize='16' Margin='4,10,4,0' TextTrimming='CharacterEllipsis' TextAlignment='Center'/></StackPanel></DataTemplate>");
        _list.ItemContainerStyle = (Style)XamlReader.Parse(
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>" +
            "<Setter Property='FocusVisualStyle' Value='{x:Null}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
            "<Border x:Name='b' Margin='10' Padding='8' CornerRadius='20' BorderThickness='3' BorderBrush='Transparent'><ContentPresenter/></Border>" +
            "<ControlTemplate.Triggers><Trigger Property='IsSelected' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#8B7CFF'/><Setter TargetName='b' Property='Background' Value='#1A1F33'/></Trigger></ControlTemplate.Triggers>" +
            "</ControlTemplate></Setter.Value></Setter></Style>");
        _list.MouseDoubleClick += (_, _) => Play();

        var head = new DockPanel { Margin = new Thickness(48, 34, 48, 18) };
        var logo = new TextBlock { Text = "◼  STXCORE", FontSize = 24, FontWeight = FontWeights.Bold };
        DockPanel.SetDock(logo, Dock.Left);
        head.Children.Add(logo);
        _tabs.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(_tabs);
        var help = new TextBlock
        {
            Text = "Move: stick or D-pad     A / Cross: play     LB · RB: change list     Options / Menu: the whole app     B / Circle: exit",
            Foreground = Ui.Dim, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 18)
        };
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(help, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(help);
        root.Children.Add(_list);
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            var button = e.Key switch
            {
                Key.Left => Pad.Left, Key.Right => Pad.Right, Key.Up => Pad.Up, Key.Down => Pad.Down,
                Key.Enter => Pad.South, Key.Escape => Pad.East, Key.PageUp => Pad.LB, Key.PageDown => Pad.RB, Key.Tab => Pad.Start, _ => Pad.None
            };
            if (button == Pad.None) return;
            Press(button);
            e.Handled = true;
        };
        _timer.Tick += (_, _) => Poll();
        Loaded += (_, _) => { Show(0); _timer.Start(); Activate(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void Show(int tab)
    {
        _tab = (tab + Tabs.Length) % Tabs.Length;
        _tabs.Text = string.Join("      ", Tabs.Select((t, i) => i == _tab ? $"● {t}" : t));
        _list.ItemsSource = _cards(Tabs[_tab]);
        if (_list.Items.Count > 0) Select(0);
    }

    private void Select(int index)
    {
        _list.SelectedIndex = Math.Clamp(index, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private int Columns => Math.Max(1, (int)((_list.ActualWidth - 20) / 270));

    private void Play()
    {
        if (_list.SelectedItem is not Card card) return;
        Close();
        _play(card.Game);
    }

    private void Press(Pad button)
    {
        if (button == Pad.East) { Close(); return; }
        if (button == Pad.Start) { Close(); Everything?.Invoke(); return; }
        if (button == Pad.LB) { Show(_tab - 1); return; }
        if (button == Pad.RB) { Show(_tab + 1); return; }
        if (_list.Items.Count == 0) return;
        if (button == Pad.South) Play();
        else if (button == Pad.Left) Select(_list.SelectedIndex - 1);
        else if (button == Pad.Right) Select(_list.SelectedIndex + 1);
        else if (button == Pad.Up) Select(_list.SelectedIndex - Columns);
        else if (button == Pad.Down) Select(_list.SelectedIndex + Columns);
    }

    private void Poll()
    {
        if (!IsActive) return; // never react to a controller while a game has the screen
        var now = Pad.None;
        foreach (var d in _devices())
        {
            var s = d.Read();
            now |= s.Buttons & (Pad.South | Pad.East | Pad.Start | Pad.LB | Pad.RB | Pad.Up | Pad.Down | Pad.Left | Pad.Right);
            if (s.LX < -0.6f) now |= Pad.Left;
            if (s.LX > 0.6f) now |= Pad.Right;
            if (s.LY > 0.6f) now |= Pad.Up;
            if (s.LY < -0.6f) now |= Pad.Down;
        }
        // Wait until everything is released once, so the press that opened this is not acted on.
        if (!_armed) { _armed = now == Pad.None; _held = now; return; }
        var fresh = now & ~_held;
        var moving = now & (Pad.Up | Pad.Down | Pad.Left | Pad.Right);
        if (fresh != Pad.None) _repeatAt = DateTime.UtcNow.AddMilliseconds(420);
        else if (moving != Pad.None && DateTime.UtcNow >= _repeatAt) { fresh = moving; _repeatAt = DateTime.UtcNow.AddMilliseconds(130); }
        _held = now;
        foreach (var button in PadNames.All.Where(b => (fresh & b) != 0)) Press(button);
    }
}
