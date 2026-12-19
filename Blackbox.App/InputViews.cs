using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Blackbox.App.Studio;
using Blackbox.Core;
using Blackbox.Core.Controllers;

namespace Blackbox.App;

/// <summary>A photo of the real controller with the pressed controls lit. Coordinates are photo pixels.</summary>
public sealed class ControllerPhoto : Viewbox
{
    private const double Header = 110; // room for triggers and bumpers, which a front photo cannot show

    private sealed record Layout(string File, double Tilt, Dictionary<Pad, (double X, double Y, double R)> Spots, Point LeftStick, Point RightStick);

    private static Dictionary<Pad, (double, double, double)> Spots(
        (double, double) south, (double, double) east, (double, double) west, (double, double) north, double face,
        (double, double) up, (double, double) down, (double, double) left, (double, double) right, double dpad,
        (double, double) back, (double, double) start, (double, double) guide, double small) => new()
    {
        [Pad.South] = (south.Item1, south.Item2, face), [Pad.East] = (east.Item1, east.Item2, face),
        [Pad.West] = (west.Item1, west.Item2, face), [Pad.North] = (north.Item1, north.Item2, face),
        [Pad.Up] = (up.Item1, up.Item2, dpad), [Pad.Down] = (down.Item1, down.Item2, dpad),
        [Pad.Left] = (left.Item1, left.Item2, dpad), [Pad.Right] = (right.Item1, right.Item2, dpad),
        [Pad.Back] = (back.Item1, back.Item2, small), [Pad.Start] = (start.Item1, start.Item2, small),
        [Pad.Guide] = (guide.Item1, guide.Item2, small + 8)
    };

    private static Layout For(OverlayModel model)
    {
        switch (model)
        {
            case OverlayModel.DualShock4:
                return new("ds4", 17, Spots((1004, 505), (1119, 467), (969, 407), (1085, 373), 43, (449, 139), (388, 237), (366, 163), (470, 213), 36,
                    (577, 151), (991, 314), (651, 455), 28), new Point(483, 345), new Point(807, 463));
            case OverlayModel.XboxOne:
                return new("xboxone", -14, Spots((875, 317), (906, 231), (773, 265), (808, 171), 40, (508, 494), (548, 592), (469, 558), (583, 532), 32,
                    (509, 346), (657, 300), (523, 206), 26), new Point(340, 368), new Point(815, 394));
            case OverlayModel.Xbox360:
                return new("xbox360", 12, Spots((1003, 310), (1109, 268), (943, 233), (1048, 188), 40, (522, 236), (486, 324), (446, 264), (562, 296), 32,
                    (604, 182), (826, 220), (716, 205), 28), new Point(405, 92), new Point(808, 303));
            default:
                var spots = Spots((1064, 464), (1168, 439), (1013, 372), (1113, 345), 40, (452, 124), (397, 197), (366, 137), (478, 175), 34,
                    (551, 117), (1040, 293), (695, 397), 26);
                spots[Pad.Mute] = (668, 458, 26);
                return new("dualsense", 14, spots, new Point(518, 275), new Point(876, 400));
        }
    }

    private readonly Canvas _canvas = new();
    private readonly Dictionary<Pad, Shape> _lights = [];
    private readonly Dictionary<Pad, (Border Box, TextBlock Text)> _top = [];
    private readonly Ellipse[] _dots = new Ellipse[2];
    private Layout _layout = null!;

    public OverlayModel Model { get; private set; }

    public ControllerPhoto(OverlayModel model)
    {
        Child = _canvas;
        Build(model);
    }

    public void Build(OverlayModel model)
    {
        Model = model;
        _layout = For(model);
        _canvas.Children.Clear();
        _lights.Clear();
        _top.Clear();
        var photo = new BitmapImage(new Uri($"pack://application:,,,/Assets/{_layout.File}.png"));
        _canvas.Width = photo.PixelWidth;
        _canvas.Height = photo.PixelHeight + Header;
        Place(new Image { Source = photo, Width = photo.PixelWidth, Height = photo.PixelHeight }, 0, Header);

        foreach (var (pad, spot) in _layout.Spots) Light(pad, spot.X, spot.Y, spot.R, spot.R, 0);
        if (model is OverlayModel.DualSense) Light(Pad.Touchpad, 798, 197, 168, 66, _layout.Tilt);
        if (model is OverlayModel.DualShock4) Light(Pad.Touchpad, 765, 268, 178, 80, 19);
        Light(Pad.L3, _layout.LeftStick.X, _layout.LeftStick.Y, 62, 56, 0);
        Light(Pad.R3, _layout.RightStick.X, _layout.RightStick.Y, 62, 56, 0);
        for (var i = 0; i < 2; i++)
        {
            _dots[i] = new Ellipse { Width = 34, Height = 34, Fill = Ui.Accent, Stroke = Brushes.White, StrokeThickness = 4 };
            _canvas.Children.Add(_dots[i]);
        }

        var ps = model is OverlayModel.DualSense or OverlayModel.DualShock4;
        var (w, x) = (_canvas.Width, 0.0);
        foreach (var (pad, label) in new[] { (Pad.LT, ps ? "L2" : "LT"), (Pad.LB, ps ? "L1" : "LB"), (Pad.RB, ps ? "R1" : "RB"), (Pad.RT, ps ? "R2" : "RT") })
        {
            var text = new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 40, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var box = new Border { Width = 220, Height = 74, CornerRadius = new CornerRadius(18), Background = Idle, Child = text };
            x = pad switch { Pad.LT => 30, Pad.LB => 270, Pad.RB => w - 490, _ => w - 250 };
            Place(box, x, 14);
            _top[pad] = (box, text);
        }
        Show(default);
    }

    private static readonly Brush Idle = Ui.Brush("#C0121622"), Glow = Ui.Brush("#B36E7BFF");

    private void Place(UIElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        _canvas.Children.Add(e);
    }

    private void Light(Pad pad, double cx, double cy, double rx, double ry, double angle)
    {
        var e = new Ellipse
        {
            Width = rx * 2, Height = ry * 2, Fill = Glow, Stroke = Brushes.White, StrokeThickness = 4, Visibility = Visibility.Hidden,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(angle)
        };
        Place(e, cx - rx, cy - ry + Header);
        _lights[pad] = e;
    }

    public void Show(in PadState s)
    {
        foreach (var (pad, light) in _lights) light.Visibility = (s.Buttons & pad) != 0 ? Visibility.Visible : Visibility.Hidden;
        var ps = Model is OverlayModel.DualSense or OverlayModel.DualShock4;
        foreach (var (pad, item) in _top)
        {
            var on = (s.Buttons & pad) != 0;
            var travel = pad == Pad.LT ? s.LT : pad == Pad.RT ? s.RT : 0;
            item.Box.Background = on || travel > 0.02f ? Glow : Idle;
            if (pad is Pad.LT or Pad.RT) item.Text.Text = (ps ? pad == Pad.LT ? "L2" : "R2" : pad == Pad.LT ? "LT" : "RT") + (travel > 0.02f ? $" {travel:P0}" : "");
        }
        Move(0, _layout.LeftStick, s.LX, s.LY);
        Move(1, _layout.RightStick, s.RX, s.RY);
    }

    private void Move(int i, Point center, float x, float y)
    {
        var (sin, cos) = Math.SinCos(_layout.Tilt * Math.PI / 180);
        var (dx, dy) = (x * 42.0, -y * 36.0); // follow the tilt of the photographed pad
        Canvas.SetLeft(_dots[i], center.X - 17 + dx * cos - dy * sin);
        Canvas.SetTop(_dots[i], center.Y + Header - 17 + dx * sin + dy * cos);
    }
}

/// <summary>A photo of a full-size keyboard with held keys lit. Keys are matched by physical position.</summary>
public sealed class KeyboardPhoto : Viewbox
{
    private readonly Canvas _canvas = new();
    private readonly List<(int Code, bool Scan, Border Light)> _keys = [];

    public KeyboardPhoto()
    {
        var photo = new BitmapImage(new Uri("pack://application:,,,/Assets/keyboard.png"));
        _canvas.Width = photo.PixelWidth;
        _canvas.Height = photo.PixelHeight;
        _canvas.Children.Add(new Image { Source = photo, Width = photo.PixelWidth, Height = photo.PixelHeight });
        Child = _canvas;

        // Coordinates below are from the uncropped photo (offset 20, 38).
        void Key(int code, bool scan, double cx, double cy, double w = 46, double h = 46)
        {
            var light = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(8), Background = Ui.Brush("#A06E7BFF"), Visibility = Visibility.Hidden };
            Canvas.SetLeft(light, cx - w / 2 - 20);
            Canvas.SetTop(light, cy - h / 2 - 38);
            _canvas.Children.Add(light);
            _keys.Add((code, scan, light));
        }
        void Row(int firstScan, double y, params double[] xs)
        {
            for (var i = 0; i < xs.Length; i++) Key(firstScan + i, true, xs[i], y);
        }
        void Keys(double y, params (int Vk, double X)[] keys)
        {
            foreach (var (vk, x) in keys) Key(vk, false, x, y);
        }

        Key(0x01, true, 71, 112);
        Row(0x3B, 111, 174, 224, 274, 326, 404, 456, 508, 562, 638, 690); // F1-F10
        Keys(111, (0x7A, 743), (0x7B, 797), (0x2C, 875), (0x91, 927), (0x13, 980));
        Key(0x29, true, 71, 215);
        Row(0x02, 215, 122, 174, 225, 276, 328, 380, 432, 482, 534, 586, 638, 690);
        Key(0x0E, true, 771, 215, 98);
        Key(0x0F, true, 82, 265, 64);
        Row(0x10, 265, 137, 188, 240, 291, 343, 395, 447, 499, 551, 603, 655, 708);
        Key(0x1C, true, 787, 290, 62, 96);
        Key(0x3A, true, 92, 317, 80);
        Row(0x1E, 317, 153, 204, 256, 307, 359, 410, 462, 514, 566, 620, 672);
        Key(0x2B, true, 724, 317);
        Key(0xA0, false, 82, 369, 60);
        Key(0x56, true, 134, 369);
        Row(0x2C, 369, 186, 238, 290, 341, 392, 444, 495, 547, 599, 650);
        Key(0xA1, false, 752, 369, 132);
        Key(0x0D, false, 1208, 395, 46, 96); // Windows reports both Enter keys alike
        Keys(421, (0xA2, 84), (0x5B, 146), (0xA4, 208), (0xA5, 596), (0x5C, 660), (0x5D, 716), (0xA3, 791));
        Key(0x39, true, 405, 421, 314);
        Keys(215, (0x2D, 872), (0x24, 924), (0x21, 977), (0x90, 1055), (0x6F, 1105), (0x6A, 1156), (0x6D, 1208));
        Keys(265, (0x2E, 872), (0x23, 924), (0x22, 977), (0x67, 1055), (0x68, 1105), (0x69, 1156));
        Key(0x6B, false, 1208, 292, 46, 96);
        Keys(317, (0x64, 1055), (0x65, 1106), (0x66, 1156));
        Keys(369, (0x26, 924), (0x61, 1055), (0x62, 1106), (0x63, 1156));
        Keys(421, (0x25, 873), (0x28, 925), (0x27, 977), (0x6E, 1156));
        Key(0x60, false, 1080, 421, 98);
    }

    /// <summary>Reads which keys are held right now. Nothing is recorded or sent anywhere.</summary>
    public void Poll()
    {
        foreach (var (code, scan, light) in _keys)
        {
            var vk = scan ? (int)MapVirtualKey((uint)code, 1) : code;
            light.Visibility = vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0 ? Visibility.Visible : Visibility.Hidden;
        }
    }

    public void LightAll()
    {
        foreach (var k in _keys) k.Light.Visibility = Visibility.Visible;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
}

/// <summary>Click-through window that holds one input view over the game.</summary>
public sealed class InputOverlayWindow : Window
{
    private OverlayPosition _position;

    public InputOverlayWindow(FrameworkElement view)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = view;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x08000000); // click-through, no focus
        };
    }

    public void Place(OverlayPosition position, double width)
    {
        _position = position;
        ((FrameworkElement)Content).Width = width;
        UpdateLayout();
        Move();
    }

    private void Move() => (Left, Top) = OverlayLayout.Place(_position, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight, ActualWidth, ActualHeight);

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Move();
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}

/// <summary>Shows and feeds the input overlays while a game is running.</summary>
public sealed class InputOverlays : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Func<Device?> _device;
    private readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private InputOverlayWindow? _pad, _keys;
    private bool _gameRunning;
    private DateTime _previewUntil;

    public InputOverlays(AppSettings settings, Func<Device?> device)
    {
        (_settings, _device) = (settings, device);
        _timer.Tick += (_, _) => Tick();
    }

    public void SetGameRunning(bool running)
    {
        _gameRunning = running;
        Refresh();
    }

    /// <summary>Shows the chosen overlays for a few seconds so settings can be checked without a game.</summary>
    public void Preview()
    {
        _previewUntil = DateTime.UtcNow.AddSeconds(5);
        Refresh();
    }

    private bool Visible => _gameRunning || DateTime.UtcNow < _previewUntil;

    private void Refresh()
    {
        var width = _settings.InputOverlaySize switch { OverlaySize.Small => 240.0, OverlaySize.Large => 460, _ => 340 };
        if (Visible && _settings.ControllerOverlay)
        {
            var model = Model();
            if (_pad == null) { _pad = new InputOverlayWindow(new ControllerPhoto(model)); _pad.Show(); }
            else if (((ControllerPhoto)_pad.Content).Model != model) ((ControllerPhoto)_pad.Content).Build(model);
            _pad.Place(_settings.ControllerOverlayPosition, width);
        }
        else { _pad?.Close(); _pad = null; }

        if (Visible && _settings.KeyboardOverlay)
        {
            if (_keys == null) { _keys = new InputOverlayWindow(new KeyboardPhoto()); _keys.Show(); }
            _keys.Place(_settings.KeyboardOverlayPosition, width * 1.6);
        }
        else { _keys?.Close(); _keys = null; }

        if (_pad != null || _keys != null) _timer.Start();
        else _timer.Stop();
    }

    private OverlayModel Model() => _settings.OverlayModel != OverlayModel.Auto ? _settings.OverlayModel : _device()?.Kind switch
    {
        ControllerKind.DualShock4 => OverlayModel.DualShock4,
        ControllerKind.Xbox => OverlayModel.XboxOne,
        ControllerKind.Generic => OverlayModel.Xbox360,
        _ => OverlayModel.DualSense
    };

    private void Tick()
    {
        if (!Visible) { Refresh(); return; }
        if (_pad?.Content is ControllerPhoto photo)
        {
            if (photo.Model != Model()) Refresh();
            photo.Show(_device()?.Read() ?? default);
        }
        (_keys?.Content as KeyboardPhoto)?.Poll();
    }

    public void Dispose()
    {
        _timer.Stop();
        _pad?.Close();
        _keys?.Close();
    }
}
