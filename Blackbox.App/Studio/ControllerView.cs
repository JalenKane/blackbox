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
    private sealed record Part(Shape Shape, Brush Fill, Brush Edge, double Thickness, TextBlock? Label, Brush? LabelColor);

    private readonly Canvas _canvas = new() { Width = 640, Height = 430 };
    private readonly Dictionary<Pad, Part> _parts = [];
    private readonly TranslateTransform[] _sticks = [new(), new()];
    private static readonly Brush Lit = Down("#8EA2FF", "#7C5CFF");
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
        switch (kind)
        {
            case ControllerKind.DualSense: DualSense(); break;
            case ControllerKind.DualShock4: DualShock4(); break;
            default: Xbox(); break;
        }
        Select(_selected);
    }

    // ---- the three controllers ----

    private void DualSense()
    {
        Shoulders("L2", "R2", "L1", "R1", Down("#FBFCFF", "#B9BFCE"), Down("#3A4050", "#171A22"), "#3B4252", "#C9CFDD");
        const string shell = "M 168,82 C 225,70 415,70 472,82 C 522,88 552,112 568,160 C 592,230 618,300 610,352 C 602,404 556,420 528,388 C 500,354 480,318 446,308 C 420,302 220,302 194,308 C 160,318 140,354 112,388 C 84,420 38,404 30,352 C 22,300 48,230 72,160 C 88,112 118,88 168,82 Z";
        Body(shell, Down("#FFFFFF", "#C3C9D8"), "#8D94A8");
        // grips catch the light on the outside and fall into shade underneath
        Decor("M 78,170 C 58,228 40,300 46,348 C 50,378 66,394 84,388 C 62,356 66,268 104,190 Z", Brush("#33FFFFFF"));
        Decor("M 562,170 C 582,228 600,300 594,348 C 590,378 574,394 556,388 C 578,356 574,268 536,190 Z", Brush("#33FFFFFF"));
        // the black inner section around the sticks
        Decor("M 220,190 C 260,200 380,200 420,190 C 452,194 474,222 470,262 C 466,300 446,306 420,304 L 220,304 C 194,306 174,300 170,262 C 166,222 188,194 220,190 Z",
            Down("#262A35", "#0C0E13"), "#05060A");
        // light bar down both sides of the touchpad
        Glow("M 228,94 C 220,120 222,166 240,188", "#4C8DFF");
        Glow("M 412,94 C 420,120 418,166 400,188", "#4C8DFF");

        var pad = Down("#FDFDFF", "#D3D8E4");
        AddPart(Pad.Touchpad, "M 236,90 C 280,84 360,84 404,90 C 414,92 416,100 413,112 L 400,176 C 397,188 390,192 378,192 L 262,192 C 250,192 243,188 240,176 L 227,112 C 224,100 226,92 236,90 Z", pad, "#9AA1B4");
        AddPart(Pad.Back, Pill(205, 104, 12, 30), pad, "#8D94A8");
        AddPart(Pad.Start, Pill(423, 104, 12, 30), pad, "#8D94A8");

        Well(150, 165, 55, Brush("#14000000"));
        SplitDpad(150, 165, Down("#F4F6FB", "#C9CFDD"), "#8D94A8", "#5A6276");
        Well(490, 165, 62, Brush("#14000000"));
        var glass = Radial("#FFFFFF", "#C6CCDA");
        FaceButtons(490, 165, glass, "#8D94A8", ["✕", "○", "□", "△"], ["#59627A", "#59627A", "#59627A", "#59627A"]);

        Stick(0, Pad.L3, new Point(232, 250), "#2A2F3B");
        Stick(1, Pad.R3, new Point(408, 250), "#2A2F3B");

        Speaker(320, 214);
        AddPart(Pad.Guide, Round(320, 250, 14), Radial("#4A5163", "#171A22"), "#05060A", "PS", "#E6E9F2", 10);
        AddPart(Pad.Mute, Pill(304, 276, 32, 10), Down("#3A4050", "#1B1E27"), "#05060A");
    }

    private void DualShock4()
    {
        Shoulders("L2", "R2", "L1", "R1", Down("#3A4051", "#161922"), Down("#343A4A", "#12141B"), "#C9CFDD", "#C9CFDD");
        const string shell = "M 150,84 C 180,78 210,84 226,86 L 414,86 C 430,84 460,78 490,84 C 535,88 556,112 566,152 C 588,232 620,320 610,370 C 600,418 552,424 530,394 C 504,356 488,318 448,308 C 420,300 220,300 192,308 C 152,318 136,356 110,394 C 88,424 40,418 30,370 C 20,320 52,232 74,152 C 84,112 105,88 150,84 Z";
        Body(shell, Down("#333949", "#10121A"), "#4A5268");
        Decor("M 80,165 C 60,232 36,318 44,368 C 48,392 62,404 80,398 C 60,362 70,262 108,180 Z", Brush("#12FFFFFF"));
        Decor("M 560,165 C 580,232 604,318 596,368 C 592,392 578,404 560,398 C 580,362 570,262 532,180 Z", Brush("#12FFFFFF"));

        AddPart(Pad.Touchpad, "M 236,88 L 404,88 C 412,88 416,92 416,100 L 410,180 C 409,190 402,194 392,194 L 248,194 C 238,194 231,190 230,180 L 224,100 C 224,92 228,88 236,88 Z",
            Down("#2B303D", "#1B1F29"), "#59627A");
        Glow("M 278,90 L 362,90", "#3F7CFF");
        AddPart(Pad.Back, Pill(207, 104, 11, 26), Down("#444B5E", "#20232E"), "#05060A");
        AddPart(Pad.Start, Pill(422, 104, 11, 26), Down("#444B5E", "#20232E"), "#05060A");
        Caption("SHARE", 212, 90);
        Caption("OPTIONS", 428, 90);

        Well(150, 165, 55, Brush("#40000000"));
        SplitDpad(150, 165, Down("#3B4153", "#1A1D27"), "#05060A", "#AEB6CC");
        Well(490, 165, 62, Brush("#40000000"));
        FaceButtons(490, 165, Radial("#424A5F", "#141720"), "#05060A", ["✕", "○", "□", "△"], ["#8FB0FF", "#FF7A82", "#E79BE0", "#5FE0B7"]);

        Stick(0, Pad.L3, new Point(232, 250), "#303646");
        Stick(1, Pad.R3, new Point(408, 250), "#303646");
        Speaker(320, 218);
        AddPart(Pad.Guide, Round(320, 256, 14), Radial("#454C60", "#141720"), "#05060A", "PS", "#E6E9F2", 10);
    }

    private void Xbox()
    {
        Shoulders("LT", "RT", "LB", "RB", Down("#363C4A", "#141720"), Down("#3D4454", "#161922"), "#D5DAE8", "#D5DAE8");
        const string shell = "M 196,80 C 222,74 244,86 270,88 L 370,88 C 396,86 418,74 444,80 C 500,84 540,104 560,150 C 590,220 622,316 610,366 C 598,416 552,424 522,394 C 488,358 462,322 420,318 L 220,318 C 178,322 152,358 118,394 C 88,424 42,416 30,366 C 18,316 50,220 80,150 C 100,104 140,84 196,80 Z";
        Body(shell, Down("#333844", "#0F1117"), "#474E61");
        Decor("M 86,162 C 66,226 36,314 44,362 C 48,386 62,400 82,396 C 62,356 74,256 116,176 Z", Brush("#14FFFFFF"));
        Decor("M 554,162 C 574,226 604,314 596,362 C 592,386 578,400 558,396 C 578,356 566,256 524,176 Z", Brush("#14FFFFFF"));
        // the lighter top plate between the bumpers
        Decor("M 262,89 L 378,89 C 372,128 352,150 320,150 C 288,150 268,128 262,89 Z", Down("#2D323E", "#1B1E27"));

        Well(232, 252, 56, Radial("#171A22", "#08090D"));
        CrossDpad(232, 252);
        Well(490, 165, 64, Brush("#30000000"));
        FaceButtons(490, 165, Radial("#3C4254", "#0B0C11"), "#05060A", ["A", "B", "X", "Y"], ["#6FD672", "#FF6B6B", "#6DA8FF", "#FFD24D"]);

        Stick(0, Pad.L3, new Point(150, 165), "#2E333F");
        Stick(1, Pad.R3, new Point(408, 250), "#2E333F");

        Well(320, 116, 26, Brush("#50000000"));
        AddPart(Pad.Guide, Round(320, 116, 21), Radial("#FFFFFF", "#9AA2B5"), "#05060A", "X", "#1B1E27", 19);
        AddPart(Pad.Back, Round(281, 168, 12), Radial("#3F4658", "#171A22"), "#05060A", "⧉", "#D5DAE8", 11);
        AddPart(Pad.Start, Round(359, 168, 12), Radial("#3F4658", "#171A22"), "#05060A", "≡", "#D5DAE8", 13);
        AddDecor(Pill(311, 190, 18, 9), Down("#2C313D", "#161922"), "#05060A");
    }

    // ---- pieces ----

    private void Shoulders(string lt, string rt, string lb, string rb, Brush trigger, Brush bumper, string triggerText, string bumperText)
    {
        AddPart(Pad.LT, "M 126,54 C 124,24 136,4 170,4 C 202,4 214,22 214,46 C 184,42 152,44 126,54 Z", trigger, "#59627A", lt, triggerText, 12);
        AddPart(Pad.RT, "M 514,54 C 516,24 504,4 470,4 C 438,4 426,22 426,46 C 456,42 488,44 514,54 Z", trigger, "#59627A", rt, triggerText, 12);
        AddPart(Pad.LB, "M 108,88 C 112,60 138,49 176,49 C 208,49 230,58 234,74 C 190,70 146,74 108,88 Z", bumper, "#59627A", lb, bumperText, 11);
        AddPart(Pad.RB, "M 532,88 C 528,60 502,49 464,49 C 432,49 410,58 406,74 C 450,70 494,74 532,88 Z", bumper, "#59627A", rb, bumperText, 11);
    }

    private void Body(string outline, Brush fill, string rim)
    {
        var shape = Geometry.Parse(outline);
        _canvas.Children.Add(new Path
        {
            Data = shape, Fill = fill, Stroke = Brush(rim), StrokeThickness = 1.5, CacheMode = new BitmapCache(2),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 38, ShadowDepth = 14, Opacity = 0.65, Color = Colors.Black }
        });
        // a soft highlight just inside the edge gives the shell its roundness
        _canvas.Children.Add(new Path
        {
            Data = shape, Stroke = Down("#70FFFFFF", "#00FFFFFF"), StrokeThickness = 5, Clip = shape, IsHitTestVisible = false
        });
    }

    private void SplitDpad(double x, double y, Brush fill, string edge, string arrow)
    {
        // four separate keys that point in towards the middle
        AddPart(Pad.Up, $"M {N(x - 13)},{N(y - 40)} Q {N(x - 13)},{N(y - 45)} {N(x - 8)},{N(y - 45)} L {N(x + 8)},{N(y - 45)} Q {N(x + 13)},{N(y - 45)} {N(x + 13)},{N(y - 40)} L {N(x + 13)},{N(y - 22)} L {N(x)},{N(y - 8)} L {N(x - 13)},{N(y - 22)} Z", fill, edge, "▲", arrow, 8);
        AddPart(Pad.Down, $"M {N(x - 13)},{N(y + 40)} Q {N(x - 13)},{N(y + 45)} {N(x - 8)},{N(y + 45)} L {N(x + 8)},{N(y + 45)} Q {N(x + 13)},{N(y + 45)} {N(x + 13)},{N(y + 40)} L {N(x + 13)},{N(y + 22)} L {N(x)},{N(y + 8)} L {N(x - 13)},{N(y + 22)} Z", fill, edge, "▼", arrow, 8);
        AddPart(Pad.Left, $"M {N(x - 40)},{N(y - 13)} Q {N(x - 45)},{N(y - 13)} {N(x - 45)},{N(y - 8)} L {N(x - 45)},{N(y + 8)} Q {N(x - 45)},{N(y + 13)} {N(x - 40)},{N(y + 13)} L {N(x - 22)},{N(y + 13)} L {N(x - 8)},{N(y)} L {N(x - 22)},{N(y - 13)} Z", fill, edge, "◀", arrow, 8);
        AddPart(Pad.Right, $"M {N(x + 40)},{N(y - 13)} Q {N(x + 45)},{N(y - 13)} {N(x + 45)},{N(y - 8)} L {N(x + 45)},{N(y + 8)} Q {N(x + 45)},{N(y + 13)} {N(x + 40)},{N(y + 13)} L {N(x + 22)},{N(y + 13)} L {N(x + 8)},{N(y)} L {N(x + 22)},{N(y - 13)} Z", fill, edge, "▶", arrow, 8);
    }

    private void CrossDpad(double x, double y)
    {
        var fill = Down("#434A5C", "#1C2029");
        AddDecor(new RectangleGeometry(new Rect(x - 14, y - 14, 28, 28)), fill, "#2A2F3B");
        AddPart(Pad.Up, new RectangleGeometry(new Rect(x - 14, y - 43, 28, 30), 5, 5), fill, "#05060A", "▲", "#AEB6CC", 8);
        AddPart(Pad.Down, new RectangleGeometry(new Rect(x - 14, y + 13, 28, 30), 5, 5), fill, "#05060A", "▼", "#AEB6CC", 8);
        AddPart(Pad.Left, new RectangleGeometry(new Rect(x - 43, y - 14, 30, 28), 5, 5), fill, "#05060A", "◀", "#AEB6CC", 8);
        AddPart(Pad.Right, new RectangleGeometry(new Rect(x + 13, y - 14, 30, 28), 5, 5), fill, "#05060A", "▶", "#AEB6CC", 8);
    }

    private void FaceButtons(double x, double y, Brush fill, string edge, string[] labels, string[] colors)
    {
        (Pad Pad, double X, double Y)[] spots = [(Pad.South, x, y + 38), (Pad.East, x + 38, y), (Pad.West, x - 38, y), (Pad.North, x, y - 38)];
        for (var i = 0; i < 4; i++)
        {
            var (pad, cx, cy) = spots[i];
            AddDecor(Round(cx, cy + 3, 19), Brush("#66000000"), null);
            AddPart(pad, Round(cx, cy, 19), fill, edge, labels[i], colors[i], i == 1 || i == 2 ? 20 : 18);
            // glossy crescent across the top of the cap
            Decor($"M {N(cx - 13)},{N(cy - 8)} C {N(cx - 8)},{N(cy - 19)} {N(cx + 8)},{N(cy - 19)} {N(cx + 13)},{N(cy - 8)} C {N(cx + 6)},{N(cy - 13)} {N(cx - 6)},{N(cy - 13)} {N(cx - 13)},{N(cy - 8)} Z", Brush("#45FFFFFF"));
        }
    }

    private void Stick(int index, Pad click, Point c, string rubber)
    {
        // the well it sits in, darkest at the bottom of the hole
        AddDecor(Round(c.X, c.Y, 45), Radial("#05060A", "#2A2F3B"), "#000000");
        AddDecor(Round(c.X, c.Y, 37), Brush("#08090D"), "#3A4150");
        var group = new Canvas { RenderTransform = _sticks[index] };
        _canvas.Children.Add(group);
        void Layer(double radius, Brush fill, Brush? edge = null, double thickness = 0, DoubleCollection? dashes = null, double dy = 0) =>
            group.Children.Add(new Path { Data = Round(c.X, c.Y + dy, radius), Fill = fill, Stroke = edge, StrokeThickness = thickness, StrokeDashArray = dashes, IsHitTestVisible = false });
        Layer(31, Brush("#80000000"), dy: 5);
        var cap = Radial(rubber, "#0C0E13");
        var shape = new Path
        {
            Data = Round(c.X, c.Y, 30), Fill = cap, Stroke = Brush("#4A5266"), StrokeThickness = 1.5,
            Cursor = Cursors.Hand, ToolTip = PadNames.Name(click, Kind)
        };
        shape.MouseLeftButtonDown += (_, _) => Clicked?.Invoke(click);
        group.Children.Add(shape);
        _parts[click] = new Part(shape, cap, shape.Stroke, 1.5, null, null);
        Layer(26, Brushes.Transparent, Brush("#596074"), 3, [0.6, 0.9]); // knurled rim
        // dished centre: shaded at the top, catching light at the bottom
        Layer(19, Down("#99000000", "#22FFFFFF"), Brush("#14FFFFFF"), 1);
    }

    private void Well(double x, double y, double radius, Brush fill) => AddDecor(Round(x, y, radius), fill, null);

    private void Speaker(double x, double y)
    {
        for (var row = 0; row < 3; row++)
            for (var i = -4 + row; i <= 4 - row; i++)
                AddDecor(Round(x + i * 6, y + row * 5, 1.4), Brush("#596074"), null);
    }

    private void Caption(string text, double centre, double y)
    {
        var label = new TextBlock { Text = text, FontSize = 7, Foreground = Brush("#8A92A6"), Width = 60, TextAlignment = TextAlignment.Center, IsHitTestVisible = false };
        Canvas.SetLeft(label, centre - 30);
        Canvas.SetTop(label, y);
        _canvas.Children.Add(label);
    }

    private void Glow(string line, string color) => _canvas.Children.Add(new Path
    {
        Data = Geometry.Parse(line), Stroke = Brush(color), StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        IsHitTestVisible = false, CacheMode = new BitmapCache(2),
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 1, Color = (Color)ColorConverter.ConvertFromString(color) }
    });

    private void Decor(string data, Brush fill, string? edge = null) => AddDecor(Geometry.Parse(data), fill, edge);

    private void AddDecor(Geometry data, Brush fill, string? edge) => _canvas.Children.Add(new Path
    {
        Data = data, Fill = fill, Stroke = edge == null ? null : Brush(edge), StrokeThickness = edge == null ? 0 : 1.2, IsHitTestVisible = false
    });

    private void AddPart(Pad pad, string data, Brush fill, string edge, string label = "", string color = "#C9CFDD", double size = 11) =>
        AddPart(pad, Geometry.Parse(data), fill, edge, label, color, size);

    private void AddPart(Pad pad, Geometry data, Brush fill, string edge, string label = "", string color = "#C9CFDD", double size = 11)
    {
        var shape = new Path { Data = data, Fill = fill, Stroke = Brush(edge), StrokeThickness = 1.2, Cursor = Cursors.Hand, ToolTip = PadNames.Name(pad, Kind) };
        shape.MouseLeftButtonDown += (_, _) => Clicked?.Invoke(pad);
        _canvas.Children.Add(shape);
        TextBlock? text = null;
        if (label.Length > 0)
        {
            var box = data.Bounds;
            text = new TextBlock { Text = label, Foreground = Brush(color), FontSize = size, FontWeight = FontWeights.Bold };
            var holder = new Grid { Width = box.Width, Height = box.Height, IsHitTestVisible = false };
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;
            holder.Children.Add(text);
            Canvas.SetLeft(holder, box.X);
            Canvas.SetTop(holder, box.Y);
            _canvas.Children.Add(holder);
        }
        _parts[pad] = new Part(shape, fill, shape.Stroke, 1.2, text, text?.Foreground);
    }

    // ---- shapes and paint ----

    private static string N(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static Geometry Round(double x, double y, double r) => new EllipseGeometry(new Point(x, y), r, r);
    private static Geometry Pill(double x, double y, double w, double h) => new RectangleGeometry(new Rect(x, y, w, h), Math.Min(w, h) / 2, Math.Min(w, h) / 2);
    private static Brush Brush(string hex) => Ui.Brush(hex);

    private static Brush Down(string top, string bottom)
    {
        var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);
        brush.Freeze();
        return brush;
    }

    private static Brush Radial(string middle, string rim)
    {
        var brush = new RadialGradientBrush((Color)ColorConverter.ConvertFromString(middle), (Color)ColorConverter.ConvertFromString(rim))
        {
            Center = new Point(0.5, 0.4), GradientOrigin = new Point(0.45, 0.3), RadiusX = 0.65, RadiusY = 0.65
        };
        brush.Freeze();
        return brush;
    }

    public void Select(Pad? pad)
    {
        _selected = pad;
        foreach (var (p, part) in _parts)
        {
            part.Shape.Stroke = p == pad ? Ui.Warn : part.Edge;
            part.Shape.StrokeThickness = p == pad ? 3.5 : part.Thickness;
        }
    }

    public void Show(in PadState s)
    {
        foreach (var (pad, part) in _parts)
        {
            var on = (s.Buttons & pad) != 0 || (pad == Pad.LT && s.LT > 0.05f) || (pad == Pad.RT && s.RT > 0.05f);
            var fill = on ? Lit : part.Fill;
            if (ReferenceEquals(part.Shape.Fill, fill)) continue;
            part.Shape.Fill = fill;
            if (part.Label != null) part.Label.Foreground = on ? Brushes.White : part.LabelColor;
        }
        MoveStick(0, s.LX, s.LY);
        MoveStick(1, s.RX, s.RY);
    }

    private void MoveStick(int i, float x, float y) => (_sticks[i].X, _sticks[i].Y) = (x * 14, -y * 14);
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
        else if (_settings.Shape == DeadzoneShape.Squircle)
        {
            StreamGeometry Squircle(double half)
            {
                Point At(int i)
                {
                    var (sin, cos) = Math.SinCos(i * Math.PI / 64);
                    return new(c.X + half * Math.Sign(cos) * Math.Sqrt(Math.Abs(cos)),
                        c.Y + half * Transform.SquircleHeight * Math.Sign(sin) * Math.Sqrt(Math.Abs(sin)));
                }
                var shape = new StreamGeometry();
                using (var g = shape.Open())
                {
                    g.BeginFigure(At(0), true, true);
                    g.PolyLineTo([.. Enumerable.Range(1, 127).Select(At)], true, true);
                }
                return shape;
            }
            dc.PushClip(new EllipseGeometry(c, r, r));
            dc.DrawGeometry(null, full, Squircle(outer));
            dc.DrawGeometry(dead, deadEdge, Squircle(inner));
            dc.Pop();
        }
        else if (_settings.Shape == DeadzoneShape.Hexagon)
        {
            dc.DrawEllipse(null, full, c, outer, outer);
            var reach = inner * 2 / Math.Sqrt(3); // middle to a point
            Point Corner(int i) => new(c.X + reach * Math.Cos(i * Math.PI / 3), c.Y + reach * Math.Sin(i * Math.PI / 3));
            var hexagon = new StreamGeometry();
            using (var g = hexagon.Open())
            {
                g.BeginFigure(Corner(0), true, true);
                g.PolyLineTo([.. Enumerable.Range(1, 5).Select(Corner)], true, false);
            }
            dc.PushClip(new EllipseGeometry(c, r, r));
            dc.DrawGeometry(dead, deadEdge, hexagon);
            dc.Pop();
        }
        else if (_settings.Shape == DeadzoneShape.Hybrid)
        {
            dc.DrawEllipse(null, full, c, outer, outer);
            dc.PushClip(new EllipseGeometry(c, r, r));
            dc.DrawRectangle(dead, deadEdge, Box(inner));
            dc.Pop();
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
