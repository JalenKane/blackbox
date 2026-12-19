using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Blackbox.App;

/// <summary>BLACKBOX's own pop-ups. Self-contained so the installer can use the same file.</summary>
public static class Dialog
{
    public static void Info(string message, string title = "BLACKBOX") => Show(title, message, "OK", null, false);

    /// <param name="careful">For risky actions: Enter picks the "no" button.</param>
    public static bool Ask(string title, string message, string yes = "Yes", string no = "Not now", bool careful = false) =>
        Show(title, message, yes, no, careful);

    private static bool Show(string title, string message, string yes, string? no, bool careful)
    {
        var window = Build(title, message, yes, no, careful);
        return window.ShowDialog() == true;
    }

    public static Window Build(string title, string message, string yes, string? no, bool careful)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible);
        var window = new Window
        {
            Title = title, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, Width = 468, SizeToContent = SizeToContent.Height, ShowInTaskbar = owner == null,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), Topmost = owner == null
        };
        if (owner != null) window.Owner = owner;

        var accept = Button(yes, true);
        accept.IsDefault = !careful;
        accept.Click += (_, _) => window.DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (no != null)
        {
            var decline = Button(no, false);
            decline.IsCancel = true;
            decline.IsDefault = careful;
            decline.Click += (_, _) => window.DialogResult = false;
            buttons.Children.Add(decline);
        }
        else accept.IsCancel = true;
        buttons.Children.Add(accept);

        var body = new StackPanel();
        body.Children.Add(Text("◼  BLACKBOX", 11, "#7C86A0", FontWeights.Bold, new Thickness(0, 0, 0, 16)));
        if (title != "BLACKBOX") body.Children.Add(Text(title, 19, "#FFFFFF", FontWeights.SemiBold, new Thickness(0, 0, 0, 8)));
        body.Children.Add(Text(message, 13, "#AEB6CA", FontWeights.Normal, new Thickness(0, 0, 0, 22)));
        body.Children.Add(buttons);

        var card = new Border
        {
            Background = Brush("#121622"), BorderBrush = Brush("#2C354C"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18), Padding = new Thickness(26, 22, 22, 20), Margin = new Thickness(14), Child = body,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 8, Opacity = 0.55 }
        };
        card.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) window.DragMove(); };
        window.Content = card;
        window.Loaded += (_, _) => card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        return window;
    }

    /// <summary>Draws a dialog to a PNG without waiting for a person, for checking the design.</summary>
    public static void Capture(Window window, string path)
    {
        window.Show();
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        content.BeginAnimation(UIElement.OpacityProperty, null);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) png.Save(file);
        window.Close();
    }

    private static SolidColorBrush Brush(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    private static TextBlock Text(string text, double size, string color, FontWeight weight, Thickness margin) => new()
    {
        Text = text, FontSize = size, Foreground = Brush(color), FontWeight = weight, Margin = margin,
        TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5
    };

    private static Button Button(string label, bool primary)
    {
        var fill = primary
            ? "<LinearGradientBrush StartPoint='0,0' EndPoint='1,1'><GradientStop Color='#6E7BFF' Offset='0'/><GradientStop Color='#9A6BFF' Offset='1'/></LinearGradientBrush>"
            : "<SolidColorBrush Color='#1B2131'/>";
        var template = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
            $"<Border x:Name='b' CornerRadius='10' BorderThickness='1' BorderBrush='#22FFFFFF' Padding='20,0'><Border.Background>{fill}</Border.Background>" +
            "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>" +
            "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.86'/></Trigger>" +
            "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#C3CBFF'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
        return new Button
        {
            Content = label, Template = template, Height = 38, MinWidth = 104, Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand,
            Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.SemiBold, FocusVisualStyle = null
        };
    }
}
