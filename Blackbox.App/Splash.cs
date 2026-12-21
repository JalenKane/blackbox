using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Blackbox.App;

/// <summary>The short loading screen when the window first opens: the logo lands, rings pulse out, light crosses it, the name rises.</summary>
internal static class Splash
{
    private static readonly Color Violet = Color.FromRgb(0x6D, 0x4C, 0xFF);

    public static void Play(Grid root)
    {
        var screen = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x08, 0x07, 0x10)) };
        Grid.SetColumnSpan(screen, 2);
        Panel.SetZIndex(screen, 500);

        static Duration Ms(int ms) => TimeSpan.FromMilliseconds(ms);
        static DoubleAnimation Move(double from, double to, int at, int ms, IEasingFunction? ease = null) =>
            new(from, to, Ms(ms)) { BeginTime = TimeSpan.FromMilliseconds(at), EasingFunction = ease };
        var soft = new CubicEase { EasingMode = EasingMode.EaseOut };

        var stage = new Grid { Width = 260, Height = 220 };
        // two rings that pulse out from behind the logo
        foreach (var at in new[] { 250, 550 })
        {
            var scale = new ScaleTransform(0.4, 0.4);
            var ring = new Ellipse { Width = 130, Height = 130, Stroke = new SolidColorBrush(Violet), StrokeThickness = 2, Opacity = 0, RenderTransform = scale, RenderTransformOrigin = new Point(0.5, 0.5) };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Move(0.6, 2.2, at, 900, soft));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Move(0.6, 2.2, at, 900, soft));
            ring.BeginAnimation(UIElement.OpacityProperty, Move(0.7, 0, at, 900));
            stage.Children.Add(ring);
        }

        var icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico"));
        var best = icon.Decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        var mark = new Grid { Width = 112, Height = 112, RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0 };
        var logo = new Image { Source = best, Effect = new DropShadowEffect { Color = Violet, BlurRadius = 40, ShadowDepth = 0, Opacity = 0.9 } };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        mark.Children.Add(logo);
        // the shine: a slanted band of light, cut to the logo's own shape
        var slide = new TranslateTransform(-1.2, 0);
        var light = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.6), RelativeTransform = slide };
        light.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.38));
        light.GradientStops.Add(new GradientStop(Color.FromArgb(0xD0, 255, 255, 255), 0.5));
        light.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.62));
        mark.Children.Add(new Rectangle { Fill = light, OpacityMask = new ImageBrush(best) });
        var pop = new ScaleTransform(0.3, 0.3);
        var turn = new RotateTransform(-40);
        mark.RenderTransform = new TransformGroup { Children = { pop, turn } };
        var land = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 };
        pop.BeginAnimation(ScaleTransform.ScaleXProperty, Move(0.3, 1, 0, 600, land));
        pop.BeginAnimation(ScaleTransform.ScaleYProperty, Move(0.3, 1, 0, 600, land));
        turn.BeginAnimation(RotateTransform.AngleProperty, Move(-40, 0, 0, 600, soft));
        mark.BeginAnimation(UIElement.OpacityProperty, Move(0, 1, 0, 250));
        slide.BeginAnimation(TranslateTransform.XProperty, Move(-1.2, 1.2, 750, 700, new SineEase()));
        stage.Children.Add(mark);

        // the name, one letter at a time, rising into place
        var name = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var index = 0;
        foreach (var letter in "STXCORE")
        {
            var rise = new TranslateTransform(0, 18);
            var glyph = new TextBlock { Text = letter.ToString(), FontSize = 34, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(4, 0, 4, 0), Opacity = 0, RenderTransform = rise };
            var at = 600 + index++ * 70;
            rise.BeginAnimation(TranslateTransform.YProperty, Move(18, 0, at, 350, soft));
            glyph.BeginAnimation(UIElement.OpacityProperty, Move(0, 1, at, 350));
            name.Children.Add(glyph);
        }

        // a thin loading bar under the name
        var fill = new Border { Width = 0, Height = 3, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Violet), HorizontalAlignment = HorizontalAlignment.Left };
        var bar = new Border { Width = 180, Height = 3, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x19, 0x30)), Margin = new Thickness(0, 22, 0, 0), Child = fill };
        fill.BeginAnimation(FrameworkElement.WidthProperty, Move(0, 180, 200, 1900, new SineEase { EasingMode = EasingMode.EaseInOut }));

        screen.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { stage, name, bar },
        });
        root.Children.Add(screen);

        var fade = Move(1, 0, 2300, 350);
        fade.Completed += (_, _) => root.Children.Remove(screen);
        screen.BeginAnimation(UIElement.OpacityProperty, fade);
        screen.MouseLeftButtonDown += (_, _) => root.Children.Remove(screen);
    }
}
