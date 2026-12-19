namespace Blackbox.Core;

public enum CrosshairShape { Cross, Dot, Circle, CrossDot, TShape, Chevron, Square }

public sealed class CrosshairStyle
{
    public CrosshairShape Shape { get; set; } = CrosshairShape.Cross;
    public string Color { get; set; } = "#00FF6A";
    public double Size { get; set; } = 12;
    public double Thickness { get; set; } = 2;
    public double Gap { get; set; } = 4;
    public bool Outline { get; set; } = true;

    public CrosshairStyle Copy() => (CrosshairStyle)MemberwiseClone();
}

/// <summary>Colour wheel arithmetic. Hue is in degrees, saturation and value run 0 to 1.</summary>
public static class Hsv
{
    public static (byte R, byte G, byte B) ToRgb(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        var c = value * saturation;
        var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        var m = value - c;
        var (r, g, b) = hue switch
        {
            < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x),
            < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x)
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static (double Hue, double Saturation, double Value) FromRgb(byte red, byte green, byte blue)
    {
        double r = red / 255.0, g = green / 255.0, b = blue / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var d = max - Math.Min(r, Math.Min(g, b));
        var hue = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        return (hue < 0 ? hue + 360 : hue, max == 0 ? 0 : d / max, max);
    }
}
