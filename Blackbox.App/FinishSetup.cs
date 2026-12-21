using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using Blackbox.Core.Controllers;

namespace Blackbox.App;

/// <summary>
/// Shown once when something that needs Windows' permission is still missing. One button adds them all in turn;
/// Windows asks before each, and nothing installs unless the person presses it.
/// </summary>
public partial class MainWindow
{
    private sealed record Extra(string Name, string Why, Func<bool> Present, Func<Task> Add);

    private void OfferSetup()
    {
        if (_preview || _settings.SetupSeen) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            // wait for the window, and for the tour or an update to be out of the way
            if (!IsVisible || _tour != null || _updateScreen != null || _runningKeys.Count > 0) return;
            timer.Stop();
            ShowSetup();
        };
        timer.Start();
    }

    private void ShowSetup()
    {
        Extra[] extras =
        [
            new("Virtual controller driver", "Lets games see your deadzones, remaps and macros.", () => _controllers.Engine.ViGEmAvailable,
                () => DriverSetup.Install(DriverSetup.ViGEmRepo)),
            new("Controller hiding driver", "Stops games counting every button press twice.", () => HidHide.Cli() != null,
                () => DriverSetup.Install(DriverSetup.HidHideRepo)),
            new("Voice commands", "Windows' speech pack, for saying \u201Ccore clip that\u201D.", () => SpeechSetup.Installed,
                () => SpeechSetup.Install()),
        ];
        var missing = extras.Where(x => !x.Present()).ToList();
        _settings.SetupSeen = true;
        _settings.Save();
        if (missing.Count == 0) return;

        var screen = new Grid { Background = Studio.Ui.Brush("#E6080710") };
        Grid.SetColumnSpan(screen, 2);
        Panel.SetZIndex(screen, 90);
        var list = new StackPanel { Width = 520 };
        list.Children.Add(Studio.Ui.Label("Finish setup", 24, bold: true));
        list.Children.Add(Studio.Ui.Label("These change Windows, so it asks your permission for each one.", 12, Studio.Ui.Dim));
        var states = new List<TextBlock>();
        foreach (var extra in missing)
        {
            var state = Studio.Ui.Label(extra.Why, 12, Studio.Ui.Dim);
            states.Add(state);
            list.Children.Add(Studio.Ui.Label(extra.Name, 14, bold: true, margin: new Thickness(0, 16, 0, 2)));
            list.Children.Add(state);
        }
        Button all = null!, later = null!;
        all = Studio.Ui.Button("Install all", async () =>
        {
            all.IsEnabled = later.IsEnabled = false;
            for (var i = 0; i < missing.Count; i++)
            {
                states[i].Text = "Installing\u2026 say Yes when Windows asks.";
                try { await missing[i].Add(); }
                catch (Exception e) { Log.Warn("Setup: " + e.Message); }
                states[i].Text = missing[i].Present() ? "Installed." : "Not installed yet. It may need a restart; you can also add it later from its page.";
            }
            later.Content = "Done";
            later.IsEnabled = true;
        }, true, 40);
        later = Studio.Ui.Button("Not now", () => Root.Children.Remove(screen), false, 40);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 24, 0, 0), Children = { all, later } };
        list.Children.Add(buttons);
        screen.Children.Add(new Border
        {
            Child = list, Padding = new Thickness(30), CornerRadius = new CornerRadius(18), Background = Studio.Ui.Brush("#121022"),
            BorderBrush = Studio.Ui.Brush("#3A2E78"), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        Root.Children.Add(screen);
    }
}
