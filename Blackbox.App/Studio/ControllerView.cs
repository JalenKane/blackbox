using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Blackbox.Core.Controllers;
using Transform = Blackbox.Core.Controllers.Transform;

namespace Blackbox.App.Studio;

/// <summary>Vector controller diagram. Lights up live input; clicking a control selects it for remapping.</summary>
public sealed class ControllerView : Viewbox
{
    private readonly Canvas _canvas = new() { Width = 640, Height = 430 };
    private readonly Dictionary<Pad, Shape> _parts = [];
    private readonly Ellipse[] _sticks = new Ellipse[2];
    private readonly Point[] _centers = new Point[2];
    private static readonly Brush Body = Ui.Brush("#1A1F2B"), Edge = Ui.Brush("#384157"), Key = Ui.Brush("#272D3D"), Lit = Ui.Accent;
    private Pad? _selected;

    public ControllerKind Kind { get; private set; }
    public event Action<Pad>? Clicked;

    public ControllerView()
    {
        Child = _canvas;
        Build(ControllerKind.DualSense);
    }

    public void Build(ControllerKind kind)
    {
        Kind = kind;
        _canvas.Children.Clear();
        _parts.Clear();
        var ps = kind is ControllerKind.DualSense or ControllerKind.DualShock4;

        // triggers and bumpers sit behind the body
        Rect(Pad.LT, 120, 12, 92, 40, 14, ps ? "L2" : "LT");
        Rect(Pad.RT, 428, 12, 92, 40, 14, ps ? "R2" : "RT");
        Rect(Pad.LB, 112, 58, 112, 24, 10, ps ? "L1" : "LB");
        Rect(Pad.RB, 416, 58, 112, 24, 10, ps ? "R1" : "RB");

        var outline = kind switch
        {
            ControllerKind.DualSense => "M 150,88 C 220,76 420,76 490,88 C 560,100 590,190 610,310 C 622,390 570,425 530,385 C 495,345 475,310 430,305 L 210,305 C 165,310 145,345 110,385 C 70,425 18,390 30,310 C 50,190 80,100 150,88 Z",
            ControllerKind.DualShock4 => "M 140,88 L 500,88 C 555,90 572,150 594,270 C 618,390 575,428 532,400 C 502,376 482,318 440,305 L 200,305 C 158,318 138,376 108,400 C 65,428 22,390 46,270 C 68,150 85,90 140,88 Z",
            _ => "M 185,86 C 240,100 400,100 455,86 C 540,90 578,170 602,295 C 620,395 565,420 525,380 C 488,340 462,316 420,314 L 220,314 C 178,316 152,340 115,380 C 75,420 20,395 38,295 C 62,170 100,90 185,86 Z"
        };
        _canvas.Children.Add(new Path
        {
            Data = Geometry.Parse(outline), Fill = new LinearGradientBrush(Color.FromRgb(36, 43, 62), Color.FromRgb(17, 20, 31), 90),
            Stroke = Ui.Brush("#434E72"), StrokeThickness = 1.5,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 45, ShadowDepth = 10, Opacity = 0.55, Color = Color.FromRgb(70, 60, 170) }
        });

        // Xbox: left stick high and d-pad low. PlayStation: d-pad high, sticks side by side.
        var dpad = ps ? new Point(150, 165) : new Point(232, 252);
        var left = ps ? new Point(232, 250) : new Point(150, 165);
        var right = new Point(408, 250);
        var face = new Point(490, 165);

        Rect(Pad.Up, dpad.X - 13, dpad.Y - 42, 26, 29, 5, "▲");
        Rect(Pad.Down, dpad.X - 13, dpad.Y + 13, 26, 29, 5, "▼");
        Rect(Pad.Left, dpad.X - 42, dpad.Y - 13, 29, 26, 5, "◀");
        Rect(Pad.Right, dpad.X + 13, dpad.Y - 13, 29, 26, 5, "▶");

        Circle(Pad.South, face.X, face.Y + 38, 20, ps ? "✕" : "A", ps ? "#8FA8FF" : "#6FD672", 18);
        Circle(Pad.East, face.X + 38, face.Y, 20, ps ? "○" : "B", ps ? "#FF7A82" : "#FF6B6B", 20);
        Circle(Pad.West, face.X - 38, face.Y, 20, ps ? "□" : "X", ps ? "#E79BE0" : "#6DA8FF", 20);
        Circle(Pad.North, face.X, face.Y - 38, 20, ps ? "△" : "Y", ps ? "#5FE0B7" : "#FFD24D", 18);

        Stick(0, Pad.L3, left);
        Stick(1, Pad.R3, right);

        switch (kind)
        {
            case ControllerKind.DualSense:
                Rect(Pad.Touchpad, 232, 96, 176, 92, 18, "");
                Rect(Pad.Back, 206, 102, 14, 34, 7, "");
                Rect(Pad.Start, 420, 102, 14, 34, 7, "");
                Circle(Pad.Guide, 320, 250, 15, "PS", "#C9CFDD", 10);
                Rect(Pad.Mute, 304, 278, 32, 10, 5, "");
                break;
            case ControllerKind.DualShock4:
                Rect(Pad.Touchpad, 240, 92, 160, 100, 8, "");
                Rect(Pad.Back, 214, 106, 14, 30, 5, "");
                Rect(Pad.Start, 412, 106, 14, 30, 5, "");
                Circle(Pad.Guide, 320, 250, 16, "PS", "#C9CFDD", 10);
                break;
            default:
                Circle(Pad.Guide, 320, 125, 22, "X", "#C9CFDD", 18);
                Circle(Pad.Back, 278, 175, 13, "⧉", "#C9CFDD", 11);
                Circle(Pad.Start, 362, 175, 13, "≡", "#C9CFDD", 13);
                break;
        }
        Select(_selected);
    }

    private void Place(FrameworkElement e, double x, double y)
    {
        Canvas.SetLeft(e, x);
        Canvas.SetTop(e, y);
        _canvas.Children.Add(e);
    }

    private void Add(Pad pad, Shape shape, double x, double y, string label, string color, double size)
    {
        shape.Fill = Key;
        shape.Stroke = Edge;
        shape.StrokeThickness = 1.5;
        shape.Cursor = Cursors.Hand;
        shape.ToolTip = PadNames.Name(pad, Kind);
        shape.MouseLeftButtonDown += (_, _) => Clicked?.Invoke(pad);
        _parts[pad] = shape;
        Place(shape, x, y);
        if (label.Length == 0) return;
        var text = new Grid { Width = shape.Width, Height = shape.Height, IsHitTestVisible = false };
        text.Children.Add(new TextBlock
        {
            Text = label, Foreground = Ui.Brush(color), FontSize = size, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        });
        Place(text, x, y);
    }

    private void Rect(Pad pad, double x, double y, double w, double h, double radius, string label) =>
        Add(pad, new Rectangle { Width = w, Height = h, RadiusX = radius, RadiusY = radius }, x, y, label, "#C9CFDD", 11);

    private void Circle(Pad pad, double cx, double cy, double r, string label, string color, double size) =>
        Add(pad, new Ellipse { Width = r * 2, Height = r * 2 }, cx - r, cy - r, label, color, size);

    private void Stick(int index, Pad click, Point c)
    {
        Place(new Ellipse { Width = 88, Height = 88, Fill = Ui.Brush("#10131B"), Stroke = Edge, StrokeThickness = 2 }, c.X - 44, c.Y - 44);
        var knob = new Ellipse { Width = 56, Height = 56, Fill = Key, Stroke = Edge, StrokeThickness = 3, Cursor = Cursors.Hand, ToolTip = PadNames.Name(click, Kind) };
        knob.MouseLeftButtonDown += (_, _) => Clicked?.Invoke(click);
        _parts[click] = knob;
        _sticks[index] = knob;
        _centers[index] = c;
        Place(knob, c.X - 28, c.Y - 28);
    }

    public void Select(Pad? pad)
    {
        _selected = pad;
        foreach (var (p, shape) in _parts)
        {
            shape.Stroke = p == pad ? Ui.Warn : Edge;
            shape.StrokeThickness = p == pad ? 3.5 : 1.5;
        }
    }

    public void Show(in PadState s)
    {
        foreach (var (pad, shape) in _parts)
        {
            var on = (s.Buttons & pad) != 0 || (pad == Pad.LT && s.LT > 0.05f) || (pad == Pad.RT && s.RT > 0.05f);
            var fill = on ? Lit : Key;
            if (!ReferenceEquals(shape.Fill, fill)) shape.Fill = fill;
        }
        MoveStick(0, s.LX, s.LY);
        MoveStick(1, s.RX, s.RY);
    }

    private void MoveStick(int i, float x, float y)
    {
        Canvas.SetLeft(_sticks[i], _centers[i].X - 28 + x * 16);
        Canvas.SetTop(_sticks[i], _centers[i].Y - 28 - y * 16);
    }
}

/// <summary>Stick plot: deadzone rings, raw position (grey) and what the game receives (blue).</summary>
public sealed class StickPlot : FrameworkElement
{
    private StickSettings _settings = new();
    private float _x, _y;

    public StickPlot() => (Width, Height) = (170, 170);

    public void Update(float x, float y, StickSettings settings)
    {
        (_x, _y, _settings) = (x, y, settings);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(Width / 2, Height / 2);
        var r = Width / 2 - 5;
        var edge = new Pen(Ui.Line, 1.5);
        dc.DrawEllipse(Ui.Brush("#0B0D13"), edge, c, r, r);
        var outer = r * (1 - _settings.Outer);
        var inner = r * _settings.Inner;
        var full = new Pen(Ui.Good, 1) { DashStyle = DashStyles.Dash };
        var dead = Ui.Brush("#44FF6B6B");
        var deadEdge = new Pen(Ui.Brush("#FF6B6B"), 1);
        Rect Box(double half) => new(c.X - half, c.Y - half, half * 2, half * 2);
        if (_settings.Shape == DeadzoneShape.Circle)
        {
            dc.DrawEllipse(null, full, c, outer, outer);
            dc.DrawEllipse(dead, deadEdge, c, inner, inner);
        }
        else
        {
            dc.DrawRectangle(null, full, Box(outer));
            if (_settings.Shape == DeadzoneShape.Square) dc.DrawRectangle(dead, deadEdge, Box(inner));
            else
            {
                var cross = new CombinedGeometry(GeometryCombineMode.Union,
                    new RectangleGeometry(new Rect(c.X - inner, c.Y - r, inner * 2, r * 2)),
                    new RectangleGeometry(new Rect(c.X - r, c.Y - inner, r * 2, inner * 2)));
                dc.PushClip(new EllipseGeometry(c, r, r));
                dc.DrawGeometry(dead, deadEdge, cross);
                dc.Pop();
            }
        }
        dc.DrawLine(edge, new Point(c.X - r, c.Y), new Point(c.X + r, c.Y));
        dc.DrawLine(edge, new Point(c.X, c.Y - r), new Point(c.X, c.Y + r));
        var (ox, oy) = Transform.Stick(_x, _y, _settings);
        dc.DrawEllipse(Ui.Dim, null, new Point(c.X + _x * r, c.Y - _y * r), 4.5, 4.5);
        dc.DrawEllipse(Ui.Accent, null, new Point(c.X + ox * r, c.Y - oy * r), 5.5, 5.5);
    }
}

/// <summary>Input deflection (across) against output (up).</summary>
public sealed class CurvePlot : FrameworkElement
{
    private StickSettings _settings = new();

    public CurvePlot() => (Width, Height) = (170, 170);

    public void Update(StickSettings settings)
    {
        _settings = settings;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var edge = new Pen(Ui.Line, 1.5);
        dc.DrawRectangle(Ui.Brush("#0B0D13"), edge, new Rect(0, 0, Width, Height));
        dc.DrawLine(edge, new Point(0, Height), new Point(Width, 0));
        var line = new Pen(Ui.Accent, 2);
        var previous = new Point(0, Height);
        for (var i = 1; i <= 100; i++)
        {
            var next = new Point(i / 100.0 * Width, Height - Transform.Magnitude(i / 100.0, _settings) * Height);
            dc.DrawLine(line, previous, next);
            previous = next;
        }
    }
}
