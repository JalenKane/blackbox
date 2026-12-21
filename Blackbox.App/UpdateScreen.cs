using System.Windows;
using System.Windows.Controls;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>
/// Covers the whole window while a newer version downloads. If the download fails there is a way to try again
/// or carry on, so a bad connection never locks anyone out.
/// </summary>
public sealed class UpdateScreen : Border
{
    private readonly TextBlock _percent = Ui.Label("0%", 18, bold: true), _status = Ui.Label("", 13, Ui.Dim);
    private readonly ProgressBar _bar = new() { Height = 6, Width = 320, Maximum = 1, BorderThickness = new Thickness(0), Background = Ui.Brush("#1F2431"), Foreground = Ui.Brush("#8B7CFF") };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
    private readonly Func<IProgress<double>, Task> _install;
    private readonly Action _installed;
    private bool _busy;

    public UpdateScreen(UpdateInfo update, Func<IProgress<double>, Task> install, Action installed, Action skip)
    {
        (_install, _installed) = (install, installed);
        Background = Ui.Brush("#080710"); // solid: nothing behind can be seen or clicked
        _buttons.Children.Add(Ui.Button("Try again", () => _ = Run(), true, 40));
        _buttons.Children.Add(Ui.Button("Use this version for now", skip, false, 40));
        _buttons.Visibility = Visibility.Collapsed;

        // the same face as the opening screen: the glowing logo and the name, with the progress under them
        var icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico"));
        var logo = new Image
        {
            Source = icon.Decoder.Frames.OrderByDescending(f => f.PixelWidth).First(), Width = 112, Height = 112, Margin = new Thickness(0, 0, 0, 26),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = System.Windows.Media.Color.FromRgb(0x6D, 0x4C, 0xFF), BlurRadius = 40, ShadowDepth = 0 },
        };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(logo, System.Windows.Media.BitmapScalingMode.HighQuality);
        logo.Effect.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty,
            new System.Windows.Media.Animation.DoubleAnimation(20, 60, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        var name = Ui.Label("S T X C O R E", 34, bold: true);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        var title = Ui.Label($"Updating to {update.Version.ToString(3)}", 14, Ui.Dim);
        _percent.Margin = new Thickness(0, 10, 0, 4);
        _bar.Margin = new Thickness(0, 14, 0, 0);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 520 };
        foreach (var text in new[] { title, _percent, _status })
        {
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
        }
        stack.Children.Add(logo);
        stack.Children.Add(name);
        stack.Children.Add(title);
        stack.Children.Add(_bar);
        stack.Children.Add(_percent);
        stack.Children.Add(_status);
        stack.Children.Add(_buttons);
        Child = stack;
    }

    public void Show(double fraction)
    {
        _bar.Value = fraction;
        _percent.Text = $"{(int)Math.Floor(fraction * 100)}%";
        _status.Text = fraction >= 1 ? "Checking the download and installing…" : "Downloading. STXCORE will restart by itself.";
    }

    public async Task Run()
    {
        if (_busy) return;
        _busy = true;
        _buttons.Visibility = Visibility.Collapsed;
        Show(0);
        try
        {
            await _install(new Progress<double>(Show));
            _installed();
        }
        catch (Exception e)
        {
            Log.Warn("Update failed: " + e.Message);
            _status.Text = "The update didn't download. Check your internet and try again.";
            _buttons.Visibility = Visibility.Visible;
        }
        _busy = false;
    }
}
