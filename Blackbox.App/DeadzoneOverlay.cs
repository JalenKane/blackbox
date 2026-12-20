using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;
using Blackbox.Core.Controllers;

namespace Blackbox.App;

/// <summary>The sticks and their deadzones, live, on top of a game. Clicks pass through it except while it is being moved.</summary>
public sealed class DeadzoneOverlay : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Func<(PadState State, Tuning Tuning)> _read;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly StickPlot _left = new(), _right = new();
    private Window? _window;
    private bool _inGame, _moving;

    public DeadzoneOverlay(AppSettings settings, Func<(PadState, Tuning)> read)
    {
        (_settings, _read) = (settings, read);
        _timer.Tick += (_, _) => Draw();
    }

    public void SetRunning(bool inGame)
    {
        if (_inGame == inGame) return;
        _inGame = inGame;
        Apply();
    }

    private void Draw()
    {
        var (state, tuning) = _read();
        _left.Update(state.LX, state.LY, tuning.LeftStick);
        _right.Update(state.RX, state.RY, tuning.RightStick);
    }

    /// <summary>Shows, hides and places the overlay to match the settings.</summary>
    public void Apply()
    {
        var wanted = _moving || (_settings.DeadzoneOn && !OverlayState.Hidden && (_inGame || !_settings.DeadzoneOnlyInGame));
        Close();
        if (!wanted) return;

        var sticks = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (plot, label, number) in new[] { (_left, "L", 1), (_right, "R", 2) })
        {
            (plot.Parent as Panel)?.Children.Remove(plot);
            if (_settings.DeadzoneSticks != 0 && _settings.DeadzoneSticks != number) continue;
            var caption = Ui.Label(label, 13, Brushes.White, bold: true);
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            sticks.Children.Add(Ui.Stack(plot, caption));
        }
        var box = new Border
        {
            Padding = new Thickness(8, 8, 8, 4), CornerRadius = new CornerRadius(14), Background = Ui.Brush("#A608090C"),
            BorderThickness = new Thickness(2), BorderBrush = _moving ? Ui.Accent : Brushes.Transparent,
            Child = sticks, LayoutTransform = new ScaleTransform(_settings.DeadzoneScale * 0.75, _settings.DeadzoneScale * 0.75),
        };
        TextElement(box);
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Content = box,
            Left = -10000, Top = -10000,
        };
        if (_moving)
        {
            box.Cursor = Cursors.SizeAll;
            box.MouseLeftButtonDown += (_, _) =>
            {
                window.DragMove();
                (_settings.DeadzoneCustom, _settings.DeadzoneX, _settings.DeadzoneY) = (true, window.Left, window.Top);
                _settings.Save();
            };
        }
        else
            window.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(window).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x08000000); // click-through, tool window, no focus
            };
        window.Loaded += (_, _) =>
        {
            var (x, y) = _settings.DeadzoneCustom
                // kept on a screen even if the monitor it was dragged to is gone
                ? (Math.Clamp(_settings.DeadzoneX, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - window.ActualWidth),
                   Math.Clamp(_settings.DeadzoneY, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - window.ActualHeight))
                : OverlayLayout.Place(_settings.DeadzonePosition, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight, window.ActualWidth, window.ActualHeight);
            (window.Left, window.Top) = (x, y);
        };
        _window = window;
        Draw();
        window.Show();
        _timer.Start();
    }

    private static void TextElement(Border box) =>
        System.Windows.Documents.TextElement.SetFontFamily(box, new FontFamily("Segoe UI Variable Display, Segoe UI"));

    /// <summary>The Deadzone tab on the Overlays page.</summary>
    public UIElement Editor()
    {
        Button move = null!;
        void Moving(bool on)
        {
            _moving = on;
            move.Content = on ? "Done moving" : "Move it with the mouse";
            Apply();
        }
        move = Ui.Button("Move it with the mouse", () => Moving(!_moving));
        var positions = Enum.GetValues<OverlayPosition>()
            .Select(p => (System.Text.RegularExpressions.Regex.Replace(p.ToString(), "(?<=.)([A-Z])", " $1"), p)).ToArray();
        void Changed() { _settings.Save(); Apply(); }

        var panel = Ui.Stack(Ui.Heading("Deadzone overlay"),
            Ui.Label("Your sticks and deadzones on screen while you play. It uses the controller profile that is active.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 8)),
            Ui.Check("Show the deadzone overlay", _settings.DeadzoneOn, v => { _settings.DeadzoneOn = v; Changed(); }),
            Ui.Check("Only while a game is running", _settings.DeadzoneOnlyInGame, v => { _settings.DeadzoneOnlyInGame = v; Changed(); }),
            Ui.Setting("Sticks", Ui.Combo(new[] { ("Both", 0), ("Left only", 1), ("Right only", 2) }, _settings.DeadzoneSticks, v => { _settings.DeadzoneSticks = v; Changed(); })),
            Ui.Setting("Corner", Ui.Combo(positions, _settings.DeadzonePosition, v => { _settings.DeadzonePosition = v; _settings.DeadzoneCustom = false; Changed(); })),
            Ui.Slider("Size", _settings.DeadzoneScale, 0.5, 2, v => { _settings.DeadzoneScale = v; Changed(); }),
            Ui.Row(move));
        panel.IsVisibleChanged += (_, _) => { if (!panel.IsVisible && _moving) Moving(false); };
        return panel;
    }

    private void Close()
    {
        _timer.Stop();
        _window?.Close();
        _window = null;
    }

    public void Dispose() => Close();

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}
