using System.Globalization;

namespace BACprobe.Core.Display;

/// <summary>An sRGB colour with alpha (0-255 each), as written in XAML: #RGB, #ARGB, #RRGGBB or #AARRGGBB.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static Rgba Parse(string text)
    {
        if (!TryParse(text, out var c)) throw new FormatException($"'{text}' is not a colour like #RRGGBB or #AARRGGBB.");
        return c;
    }

    public static bool TryParse(string? text, out Rgba colour)
    {
        colour = default;
        var s = text?.Trim();
        if (s is null || s.Length < 2 || s[0] != '#') return false;
        s = s[1..];
        if (s.Length is 3 or 4) s = string.Concat(s.Select(ch => new string(ch, 2))); // #RGB = #RRGGBB
        if (s.Length == 6) s = "FF" + s;
        if (s.Length != 8 || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        colour = new((byte)(v >> 16), (byte)(v >> 8), (byte)v, (byte)(v >> 24));
        return true;
    }

    public override string ToString() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{A:X2}{R:X2}{G:X2}{B:X2}";
}

/// <summary>
/// The arithmetic behind "can this colour be read on that background": WCAG 2 relative luminance and contrast ratio, alpha
/// blending (a translucent brush is judged by what it looks like over what is under it), and the CIEDE2000 colour difference, used to
/// keep the meaning colours (fault, alarm, override...) from looking alike. Pure, so the theme tests can pin every pair.
/// </summary>
public static class ColourContrast
{
    /// <summary>WCAG AA for normal-size text.</summary>
    public const double MinimumTextRatio = 4.5;

    /// <summary>What <paramref name="top"/> looks like drawn over the opaque <paramref name="under"/> (sRGB blending, as WPF draws it).</summary>
    public static Rgba Over(Rgba top, Rgba under)
    {
        if (top.A == 255) return top;
        var a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a), MidpointRounding.AwayFromZero);
        var result = new Rgba(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
        return under.A == 255 ? result : throw new ArgumentException("The colour underneath must be opaque.", nameof(under));
    }

    /// <summary>WCAG 2 relative luminance, 0 (black) to 1 (white). The colour must be opaque (blend it first).</summary>
    public static double Luminance(Rgba c)
    {
        if (c.A != 255) throw new ArgumentException("Blend a translucent colour over its background first (Over).", nameof(c));
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    /// <summary>WCAG 2 contrast ratio, 1 (none) to 21 (black on white); order does not matter.</summary>
    public static double Ratio(Rgba a, Rgba b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>
    /// CIEDE2000 colour difference between two opaque colours (D65). About 2 is just noticeable side by side; colours meant to say
    /// different things should be far apart (the themes keep every meaning pair at 18 or more).
    /// </summary>
    public static double DeltaE2000(Rgba c1, Rgba c2) => DeltaE2000(Lab(c1), Lab(c2));

    /// <summary>CIEDE2000 between two CIE L*a*b* colours (Sharma, Wu and Dalal 2005).</summary>
    public static double DeltaE2000((double L, double A, double B) lab1, (double L, double A, double B) lab2)
    {
        var (l1, a1, b1) = lab1;
        var (l2, a2, b2) = lab2;
        var cBar = (Math.Sqrt(a1 * a1 + b1 * b1) + Math.Sqrt(a2 * a2 + b2 * b2)) / 2;
        var g = 0.5 * (1 - Math.Sqrt(Pow7(cBar) / (Pow7(cBar) + Pow7(25))));
        var a1p = (1 + g) * a1;
        var a2p = (1 + g) * a2;
        var c1p = Math.Sqrt(a1p * a1p + b1 * b1);
        var c2p = Math.Sqrt(a2p * a2p + b2 * b2);
        var h1p = Hue(b1, a1p);
        var h2p = Hue(b2, a2p);

        var dL = l2 - l1;
        var dC = c2p - c1p;
        double dh = 0;
        if (c1p * c2p != 0)
        {
            dh = h2p - h1p;
            if (dh > 180) dh -= 360;
            else if (dh < -180) dh += 360;
        }
        var dH = 2 * Math.Sqrt(c1p * c2p) * Math.Sin(Rad(dh / 2));

        var lBar = (l1 + l2) / 2;
        var cBarP = (c1p + c2p) / 2;
        double hBar;
        if (c1p * c2p == 0) hBar = h1p + h2p;
        else if (Math.Abs(h1p - h2p) <= 180) hBar = (h1p + h2p) / 2;
        else hBar = h1p + h2p < 360 ? (h1p + h2p + 360) / 2 : (h1p + h2p - 360) / 2;

        var t = 1 - 0.17 * Math.Cos(Rad(hBar - 30)) + 0.24 * Math.Cos(Rad(2 * hBar)) + 0.32 * Math.Cos(Rad(3 * hBar + 6)) - 0.20 * Math.Cos(Rad(4 * hBar - 63));
        var dTheta = 30 * Math.Exp(-Math.Pow((hBar - 275) / 25, 2));
        var rc = 2 * Math.Sqrt(Pow7(cBarP) / (Pow7(cBarP) + Pow7(25)));
        var sl = 1 + 0.015 * Math.Pow(lBar - 50, 2) / Math.Sqrt(20 + Math.Pow(lBar - 50, 2));
        var sc = 1 + 0.045 * cBarP;
        var sh = 1 + 0.015 * cBarP * t;
        var rt = -Math.Sin(Rad(2 * dTheta)) * rc;
        return Math.Sqrt(Math.Pow(dL / sl, 2) + Math.Pow(dC / sc, 2) + Math.Pow(dH / sh, 2) + rt * (dC / sc) * (dH / sh));
    }

    /// <summary>CIE L*a*b* (D65) of an opaque sRGB colour.</summary>
    public static (double L, double A, double B) Lab(Rgba c)
    {
        if (c.A != 255) throw new ArgumentException("Blend a translucent colour over its background first (Over).", nameof(c));
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        var x = (0.4124564 * r + 0.3575761 * g + 0.1804375 * b) / 0.95047;
        var y = 0.2126729 * r + 0.7151522 * g + 0.0721750 * b;
        var z = (0.0193339 * r + 0.1191920 * g + 0.9503041 * b) / 1.08883;
        static double F(double v) => v > 216.0 / 24389 ? Math.Cbrt(v) : (24389.0 / 27 * v + 16) / 116;
        var (fx, fy, fz) = (F(x), F(y), F(z));
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    private static double Linear(byte channel)
    {
        var v = channel / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static double Hue(double b, double a)
    {
        if (a == 0 && b == 0) return 0;
        var h = Math.Atan2(b, a) * 180 / Math.PI;
        return h < 0 ? h + 360 : h;
    }

    private static double Rad(double degrees) => degrees * Math.PI / 180;
    private static double Pow7(double v) => Math.Pow(v, 7);
}
