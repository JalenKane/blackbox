using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Blackbox.App.Studio;

/// <summary>Small builders so the studio pages match the existing STXCORE look.</summary>
public static class Ui
{
    public static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public static readonly Brush Text = Brush("#F2F4F8"), Dim = Brush("#8A92A6"), Panel = Brush("#141022"),
        Line = Brush("#2A2446"), Accent = Brush("#6C8CFF"), Good = Brush("#3DDC97"), Warn = Brush("#FFB547");

    public static TextBlock Label(string text, double size = 12, Brush? color = null, bool bold = false, Thickness? margin = null) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Text, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = margin ?? new Thickness(0, 2, 0, 2)
    };

    /// <summary>A pill-shaped segmented control.</summary>
    public static Border Segments(IEnumerable<string> names, string selected, Action<string> pick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var name in names)
        {
            var b = new Button { Content = name, Style = (Style)Application.Current.Resources[name == selected ? "TabActive" : "Tab"] };
            b.Click += (_, _) => pick(name);
            row.Children.Add(b);
        }
        return new Border
        {
            Child = row, Background = Brush("#10131C"), BorderBrush = Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(4), Margin = new Thickness(0, 0, 8, 10),
            HorizontalAlignment = HorizontalAlignment.Left
        };
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static void DarkTitle(Window window) => window.SourceInitialized += (_, _) =>
    {
        var on = 1;
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));
        var caption = 0x000D0907; // matches the window background (BGR)
        DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
    };

    /// <summary>A setting's name on the left and its control on the right, lined up like the switches.</summary>
    public static UIElement Setting(string name, FrameworkElement control)
    {
        var label = Label(name, 12);
        label.VerticalAlignment = VerticalAlignment.Center;
        control.Width = 250;
        control.Margin = new Thickness(0);
        DockPanel.SetDock(control, Dock.Right);
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        row.Children.Add(control);
        row.Children.Add(label);
        return row;
    }

    /// <summary>A page's name, and a line about it, with the same breathing room before the first card everywhere.</summary>
    public static StackPanel Title(string title, string? about = null)
    {
        var head = Stack(Label(title, 24, bold: true, margin: new Thickness(2, 0, 0, 0)));
        if (about != null) head.Children.Add(Label(about, 12, Dim, margin: new Thickness(2, 4, 110, 0)));
        head.Margin = new Thickness(0, 2, 0, 18);
        return head;
    }

    /// <summary>A text box with grey words in it until something is typed.</summary>
    public static Grid Hinted(TextBox box, string words)
    {
        var hint = Label(words, 12, Dim, margin: new Thickness(15, 0, 12, 0));
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.TextWrapping = TextWrapping.NoWrap;
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid { Margin = new Thickness(0, 0, 10, 6), VerticalAlignment = VerticalAlignment.Top };
        grid.Children.Add(box);
        grid.Children.Add(hint);
        return grid;
    }

    public static TextBlock Heading(string text) => Label(text, 15, Text, true, new Thickness(0, 6, 0, 10));

    public static Button Button(string text, Action click, bool primary = false, double height = 32)
    {
        var b = new Button
        {
            Content = text, Height = height, Margin = new Thickness(0, 0, 8, 6),
            Style = (Style)Application.Current.Resources[primary ? "Primary" : "Ghost"]
        };
        b.Click += (_, _) => click();
        return b;
    }

    public static Border Card(UIElement child) => new Column
    {
        Background = CardFill, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18),
        Padding = new Thickness(24, 18, 24, 20), Margin = new Thickness(0, 0, 0, 16), Child = child,
        HorizontalAlignment = HorizontalAlignment.Left
    };

    private static readonly Brush CardFill = Fade("#191430", "#110E20");

    private static Brush Fade(string from, string to)
    {
        var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(from), (Color)ColorConverter.ConvertFromString(to), 90);
        brush.Freeze();
        return brush;
    }

    /// <summary>A card as wide as the page allows, up to a comfortable reading width, so every page lines up.</summary>
    private sealed class Column : Border
    {
        private const double Widest = 920;

        protected override Size MeasureOverride(Size available)
        {
            var width = Math.Min(available.Width, Widest);
            var size = base.MeasureOverride(new Size(width, available.Height));
            return double.IsInfinity(width) ? size : new Size(width, size.Height);
        }
    }

    public static StackPanel Stack(params UIElement[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    public static WrapPanel Row(params UIElement[] children)
    {
        var s = new WrapPanel();
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    /// <summary>Label, live numeric value and slider. Percent sliders take 0..1.</summary>
    public static UIElement Slider(string label, double value, double min, double max, Action<double> changed, string format = "P0", double step = 0.01)
    {
        var number = Label(value.ToString(format), 12, Accent, true);
        number.HorizontalAlignment = HorizontalAlignment.Right;
        var head = new Grid();
        head.Children.Add(Label(label));
        head.Children.Add(number);
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = value, SmallChange = step, LargeChange = step * 5,
            IsMoveToPointEnabled = true, TickFrequency = step, IsSnapToTickEnabled = true
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, label);
        slider.ValueChanged += (_, e) => { number.Text = e.NewValue.ToString(format); changed(e.NewValue); };
        return Stack(head, slider);
    }

    public static ComboBox Combo<T>(IEnumerable<(string Name, T Value)> items, T selected, Action<T> changed)
    {
        var box = new ComboBox { Margin = new Thickness(0, 0, 8, 6), Height = 36, MinWidth = 180 };
        foreach (var (name, value) in items)
        {
            var item = new ComboBoxItem { Content = name, Tag = value };
            box.Items.Add(item);
            if (Equals(value, selected)) box.SelectedItem = item;
        }
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: T v }) changed(v); };
        return box;
    }

    public static CheckBox Check(string label, bool value, Action<bool> changed)
    {
        var c = new CheckBox { Content = label, IsChecked = value, Foreground = Text, Margin = new Thickness(0, 6, 0, 6) };
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    public static void FadeIn(UIElement element) =>
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));

    /// <summary>A single-line text prompt in the app's colors.</summary>
    public static string? Prompt(Window owner, string title, string value)
    {
        var box = new TextBox { Text = value, Margin = new Thickness(0, 8, 0, 14), Padding = new Thickness(6), MaxLength = 60 };
        var window = new Window
        {
            Title = title, Owner = owner, Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Panel
        };
        var ok = Button("OK", () => window.DialogResult = true, true);
        ok.IsDefault = true;
        var cancel = Button("Cancel", () => { });
        cancel.IsCancel = true;
        DarkTitle(window);
        window.Content = new Border { Padding = new Thickness(18), Child = Stack(Label(title, 14, bold: true), box, Row(ok, cancel)) };
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return window.ShowDialog() == true && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }
}

/// <summary>Small non-activating notification in the corner of the screen; does not steal focus from games.</summary>
public static class Toast
{
    private static Window? _current;

    public static void Show(string title, string message)
    {
        Close();
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, IsHitTestVisible = false, Width = 320, SizeToContent = SizeToContent.Height,
            Content = new Border
            {
                Background = Ui.Panel, BorderBrush = Ui.Accent, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10), Child = Ui.Stack(Ui.Label(title, 13, bold: true), Ui.Label(message, 11, Ui.Dim))
            }
        };
        window.Loaded += (_, _) =>
        {
            window.Left = SystemParameters.WorkArea.Right - window.ActualWidth - 16;
            window.Top = SystemParameters.WorkArea.Bottom - window.ActualHeight - 16;
            Ui.FadeIn((UIElement)window.Content);
        };
        _current = window;
        window.Show();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        timer.Tick += (_, _) => { timer.Stop(); if (_current == window) { _current = null; window.Close(); } };
        timer.Start();
    }

    public static void Close() { var open = _current; _current = null; open?.Close(); }
}
