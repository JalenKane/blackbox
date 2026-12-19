using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Draws one crosshair, centred in a square of the given side.</summary>
public sealed class CrosshairView : FrameworkElement
{
    private CrosshairStyle _style;

    public CrosshairView(CrosshairStyle style, double side)
    {
        _style = style;
        Width = Height = side;
        IsHitTestVisible = false;
    }

    public void Show(CrosshairStyle style)
    {
        _style = style;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(Width / 2, Height / 2);
        var colour = new SolidColorBrush(CrosshairOverlay.Parse(_style.Color));
        var t = Math.Max(1, _style.Thickness);
        var (s, g) = (_style.Size, _style.Gap);
        var passes = _style.Outline
            ? new[] { (Brush)Brushes.Black, colour }
            : new[] { (Brush)colour };
        foreach (var brush in passes)
        {
            var extra = _style.Outline && brush == Brushes.Black ? 2.0 : 0;
            var pen = new Pen(brush, t + extra) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square };
            if (extra == 0) pen.StartLineCap = pen.EndLineCap = PenLineCap.Flat;
            else pen.StartLineCap = pen.EndLineCap = PenLineCap.Square;
            void Line(double x1, double y1, double x2, double y2) => dc.DrawLine(pen, new Point(c.X + x1, c.Y + y1), new Point(c.X + x2, c.Y + y2));
            void Dot(double radius) => dc.DrawEllipse(brush, null, c, radius + extra / 2, radius + extra / 2);
            switch (_style.Shape)
            {
                case CrosshairShape.Dot: Dot(Math.Max(1.5, s / 4)); break;
                case CrosshairShape.Circle: dc.DrawEllipse(null, pen, c, s / 2 + g, s / 2 + g); Dot(t / 2); break;
                case CrosshairShape.Square: dc.DrawRectangle(null, pen, new Rect(c.X - s / 2 - g / 2, c.Y - s / 2 - g / 2, s + g, s + g)); Dot(t / 2); break;
                case CrosshairShape.Chevron: Line(-s, s, 0, 0); Line(0, 0, s, s); break;
                default:
                    Line(-g - s, 0, -g, 0); Line(g, 0, g + s, 0); Line(0, g, 0, g + s);
                    if (_style.Shape != CrosshairShape.TShape) Line(0, -g - s, 0, -g);
                    if (_style.Shape == CrosshairShape.CrossDot) Dot(t);
                    break;
            }
        }
    }
}

/// <summary>
/// The crosshair in the middle of the screen: a see-through window that the mouse passes straight through.
/// Nothing is put into the game.
/// </summary>
public sealed class CrosshairOverlay : IDisposable
{
    private const double Side = 240;
    private readonly AppSettings _settings;
    private Window? _window;
    private CrosshairView? _view;
    private bool _inGame;

    public CrosshairOverlay(AppSettings settings) => _settings = settings;

    public static Color Parse(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return Colors.Lime; }
    }

    /// <summary>The crosshair in use; there is always at least one.</summary>
    public CrosshairStyle Current
    {
        get
        {
            if (_settings.Crosshairs.Count == 0) _settings.Crosshairs.Add(new CrosshairStyle());
            _settings.CrosshairSelected = Math.Clamp(_settings.CrosshairSelected, 0, _settings.Crosshairs.Count - 1);
            return _settings.Crosshairs[_settings.CrosshairSelected];
        }
    }

    public void SetRunning(bool inGame)
    {
        _inGame = inGame;
        Apply();
    }

    /// <summary>A running game's own choice: a saved crosshair's number, -1 for none, or null to follow the settings.</summary>
    public int? Override { get; set; }

    private CrosshairStyle Shown => Override is >= 0 and var i && i < _settings.Crosshairs.Count ? _settings.Crosshairs[i] : Current;

    public void Apply()
    {
        var wanted = Override switch
        {
            GameSetting.NoCrosshair => false,
            >= 0 when _inGame => true,
            _ => _settings.CrosshairOn && (_inGame || !_settings.CrosshairOnlyInGame)
        };
        if (!wanted || OverlayState.Hidden) { Close(); return; }
        if (_window == null)
        {
            _view = new CrosshairView(Shown, Side);
            _window = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, IsHitTestVisible = false, Width = Side, Height = Side, Content = _view,
                Left = (SystemParameters.PrimaryScreenWidth - Side) / 2, Top = (SystemParameters.PrimaryScreenHeight - Side) / 2
            };
            _window.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(_window).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80 | 0x08000000); // click-through, tool window, no focus
            };
            _window.Show();
        }
        _view!.Show(Shown);
        _window.Topmost = true;
    }

    private void Close()
    {
        _window?.Close();
        _window = null;
        _view = null;
    }

    public void Dispose() => Close();

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}

/// <summary>Pick any colour: the angle is the hue, the distance from the middle is how strong it is.</summary>
public sealed class ColorWheel : Grid
{
    private const int Size = 150;
    private readonly Ellipse _marker = new() { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false };
    private double _hue, _saturation, _value = 1;

    public event Action<string>? Picked;

    public ColorWheel()
    {
        Width = Height = Size;
        HorizontalAlignment = HorizontalAlignment.Left;
        Cursor = Cursors.Cross;
        Children.Add(new Image { Source = Wheel(), Width = Size, Height = Size });
        var layer = new Canvas();
        layer.Children.Add(_marker);
        Children.Add(layer);
        MouseLeftButtonDown += (_, e) => { CaptureMouse(); Pick(e.GetPosition(this)); };
        MouseMove += (_, e) => { if (IsMouseCaptured) Pick(e.GetPosition(this)); };
        MouseLeftButtonUp += (_, _) => ReleaseMouseCapture();
    }

    public double Brightness
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 1); Raise(); }
    }

    public void Set(string hex)
    {
        var colour = CrosshairOverlay.Parse(hex);
        (_hue, _saturation, _value) = Hsv.FromRgb(colour.R, colour.G, colour.B);
        Mark();
    }

    private void Pick(Point at)
    {
        var (dx, dy) = (at.X - Size / 2.0, at.Y - Size / 2.0);
        _hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
        _saturation = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / (Size / 2.0));
        if (_value < 0.05) _value = 1; // picking from black should give the colour that was clicked
        Mark();
        Raise();
    }

    private void Mark()
    {
        var angle = _hue * Math.PI / 180;
        Canvas.SetLeft(_marker, Size / 2.0 + Math.Cos(angle) * _saturation * (Size / 2.0 - 2) - 7);
        Canvas.SetTop(_marker, Size / 2.0 + Math.Sin(angle) * _saturation * (Size / 2.0 - 2) - 7);
    }

    private void Raise()
    {
        var (r, g, b) = Hsv.ToRgb(_hue, _saturation, _value);
        Picked?.Invoke($"#{r:X2}{g:X2}{b:X2}");
    }

    private static BitmapSource Wheel()
    {
        var pixels = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                var (dx, dy) = (x + 0.5 - Size / 2.0, y + 0.5 - Size / 2.0);
                var distance = Math.Sqrt(dx * dx + dy * dy);
                var alpha = Math.Clamp(Size / 2.0 - distance, 0, 1); // smooth edge
                if (alpha <= 0) continue;
                var (r, g, b) = Hsv.ToRgb(Math.Atan2(dy, dx) * 180 / Math.PI, Math.Min(1, distance / (Size / 2.0)), 1);
                var i = (y * Size + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(b * alpha), (byte)(g * alpha), (byte)(r * alpha), (byte)(255 * alpha));
            }
        var image = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Pbgra32, null, pixels, Size * 4);
        image.Freeze();
        return image;
    }
}

/// <summary>The crosshair settings card: saved crosshairs, a preview, shape, colour and size.</summary>
public static class CrosshairEditor
{
    private static readonly (string, CrosshairShape)[] Shapes =
    [
        ("Cross", CrosshairShape.Cross), ("Dot", CrosshairShape.Dot), ("Circle", CrosshairShape.Circle),
        ("Cross with dot", CrosshairShape.CrossDot), ("T shape", CrosshairShape.TShape),
        ("Chevron", CrosshairShape.Chevron), ("Square", CrosshairShape.Square)
    ];

    public static UIElement Build(AppSettings settings, CrosshairOverlay overlay)
    {
        var body = new ContentControl { Focusable = false };
        void Save() { settings.Save(); overlay.Apply(); }

        void Render()
        {
            var style = overlay.Current;
            var preview = new CrosshairView(style, 150);
            var tile = new CrosshairView(style, 46);
            void Changed() { preview.Show(style); tile.Show(style); Save(); }

            var saved = new WrapPanel { Margin = new Thickness(0, 6, 0, 8) };
            for (var i = 0; i < settings.Crosshairs.Count; i++)
            {
                var index = i;
                var chosen = i == settings.CrosshairSelected;
                var picture = chosen ? tile : new CrosshairView(settings.Crosshairs[i], 46);
                var box = new Border
                {
                    Child = picture, Width = 52, Height = 52, Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(10),
                    Background = Ui.Brush("#2B3040"), BorderThickness = new Thickness(2), ClipToBounds = true,
                    BorderBrush = chosen ? Ui.Accent : Ui.Line, Cursor = Cursors.Hand, ToolTip = $"Crosshair {i + 1}"
                };
                box.MouseLeftButtonUp += (_, _) => { settings.CrosshairSelected = index; Save(); Render(); };
                saved.Children.Add(box);
            }
            var add = Ui.Button("+ Add", () =>
            {
                settings.Crosshairs.Add(style.Copy());
                settings.CrosshairSelected = settings.Crosshairs.Count - 1;
                Save();
                Render();
            }, true);
            var remove = Ui.Button("Delete", () =>
            {
                settings.Crosshairs.RemoveAt(settings.CrosshairSelected);
                settings.CrosshairSelected = Math.Max(0, settings.CrosshairSelected - 1);
                Save();
                Render();
            });
            remove.IsEnabled = settings.Crosshairs.Count > 1;

            var wheel = new ColorWheel();
            wheel.Set(style.Color);
            var code = Ui.Label(style.Color, 11, Ui.Dim);
            wheel.Picked += colour => { style.Color = colour; code.Text = colour; Changed(); };

            var left = Ui.Stack(
                new Border { Child = preview, Width = 170, Height = 170, CornerRadius = new CornerRadius(14), Background = Ui.Brush("#2B3040"), HorizontalAlignment = HorizontalAlignment.Left },
                Ui.Label("Colour", 12, margin: new Thickness(0, 12, 0, 6)), wheel, code);
            left.Width = 190;

            var right = Ui.Stack(
                Ui.Setting("Shape", Ui.Combo(Shapes, style.Shape, v => { style.Shape = v; Changed(); })),
                Ui.Slider("Size", style.Size, 2, 40, v => { style.Size = v; Changed(); }, "0", 1),
                Ui.Slider("Thickness", style.Thickness, 1, 8, v => { style.Thickness = v; Changed(); }, "0", 1),
                Ui.Slider("Gap in the middle", style.Gap, 0, 20, v => { style.Gap = v; Changed(); }, "0", 1),
                Ui.Slider("Colour brightness", wheel.Brightness, 0, 1, v => wheel.Brightness = v),
                Ui.Check("Black outline", style.Outline, v => { style.Outline = v; Changed(); }));

            var editor = new DockPanel();
            DockPanel.SetDock(left, Dock.Left);
            editor.Children.Add(left);
            editor.Children.Add(right);
            body.Content = Ui.Stack(saved, Ui.Row(add, remove), editor);
        }

        Render();
        return Ui.Stack(Ui.Heading("Crosshair"),
            Ui.Check("Show a crosshair in the middle of the screen", settings.CrosshairOn, v => { settings.CrosshairOn = v; Save(); }),
            Ui.Check("Only while a game is running", settings.CrosshairOnlyInGame, v => { settings.CrosshairOnlyInGame = v; Save(); }),
            Ui.Label("Works over windowed and borderless games. Some games don't allow crosshair overlays, so check a game's rules first.", 11, Ui.Dim),
            body);
    }
}
