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
    private readonly TextBlock _percent = Ui.Label("0%", 64, bold: true), _status = Ui.Label("", 13, Ui.Dim);
    private readonly ProgressBar _bar = new() { Height = 8, Width = 420, Maximum = 1, BorderThickness = new Thickness(0), Background = Ui.Brush("#1F2431"), Foreground = Ui.Brush("#8B7CFF") };
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
    private readonly Func<IProgress<double>, Task> _install;
    private readonly Action _installed;
    private bool _busy;

    public UpdateScreen(UpdateInfo update, Func<IProgress<double>, Task> install, Action installed, Action skip)
    {
        (_install, _installed) = (install, installed);
        Background = Ui.Brush("#08090C"); // solid: nothing behind can be seen or clicked
        _buttons.Children.Add(Ui.Button("Try again", () => _ = Run(), true, 40));
        _buttons.Children.Add(Ui.Button("Use this version for now", skip, false, 40));
        _buttons.Visibility = Visibility.Collapsed;

        var title = Ui.Label($"Updating STXCORE to {update.Version.ToString(3)}", 22, bold: true);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 520 };
        foreach (var text in new[] { title, _percent, _status })
        {
            text.TextAlignment = TextAlignment.Center;
            text.HorizontalAlignment = HorizontalAlignment.Center;
        }
        stack.Children.Add(title);
        stack.Children.Add(_percent);
        stack.Children.Add(_bar);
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
