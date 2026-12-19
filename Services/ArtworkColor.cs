namespace MediaPill.Services;

/// <summary>
/// Extracts a vivid accent color from album artwork, the way Apple Music tints its player.
/// Pure math over a BGRA32 pixel buffer, so it is unit-testable without WPF.
/// </summary>
public static class ArtworkColor
{
    private const int HueBuckets = 12;
    private const double MinSaturation = 0.25;
    private const double MinValue = 0.20;

    /// <summary>
    /// Returns the dominant saturated color in <paramref name="bgra"/> (4 bytes per pixel),
    /// or null when the artwork is essentially grayscale (then the system accent should be used).
    /// </summary>
    /// <summary>Stand-in for black-and-white artwork; <see cref="ForTheme"/> turns it into a neutral tint.</summary>
    public static readonly (byte R, byte G, byte B) Monochrome = (128, 128, 128);

    public static (byte R, byte G, byte B)? Dominant(byte[] bgra) => Dominant(bgra.AsSpan());

    public static (byte R, byte G, byte B)? Dominant(ReadOnlySpan<byte> bgra) => Dominant(bgra, out _);

    public static (byte R, byte G, byte B)? Dominant(ReadOnlySpan<byte> bgra,
        out (byte R, byte G, byte B)? secondary)
    {
        secondary = null;
        Span<double> weight = stackalloc double[HueBuckets];
        Span<double> sumR = stackalloc double[HueBuckets];
        Span<double> sumG = stackalloc double[HueBuckets];
        Span<double> sumB = stackalloc double[HueBuckets];
        int counted = 0, total = 0;

        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte b = bgra[i], g = bgra[i + 1], r = bgra[i + 2], a = bgra[i + 3];
            if (a < 128) continue;
            total++;

            var (h, s, v) = ToHsv(r, g, b);
            if (s < MinSaturation || v < MinValue) continue;

            int bucket = Math.Min(HueBuckets - 1, (int)(h / 360.0 * HueBuckets));
            double w = s * v; // favor vivid, bright pixels over muddy ones
            weight[bucket] += w;
            sumR[bucket] += r * w;
            sumG[bucket] += g * w;
            sumB[bucket] += b * w;
            counted++;
        }

        // Require at least ~4% of the opaque pixels to be colorful
        if (total == 0 || counted < Math.Max(1, total / 25)) return null;

        int best = 0;
        for (int k = 1; k < HueBuckets; k++)
        {
            if (weight[k] > weight[best]) best = k;
        }

        int second = (best + 2) % HueBuckets;
        for (int offset = 2; offset <= HueBuckets - 2; offset++)
        {
            int k = (best + offset) % HueBuckets;
            if (weight[k] > weight[second]) second = k;
        }
        double ws = weight[second];
        if (ws >= weight[best] * 0.05)
            secondary = ((byte)Math.Round(sumR[second] / ws), (byte)Math.Round(sumG[second] / ws),
                (byte)Math.Round(sumB[second] / ws));

        double wb = weight[best];
        return ((byte)Math.Round(sumR[best] / wb), (byte)Math.Round(sumG[best] / wb), (byte)Math.Round(sumB[best] / wb));
    }

    public static (byte R, byte G, byte B) Background((byte R, byte G, byte B) color, bool light, bool subtle)
    {
        // Bound every channel even when the cover is pure white or black.
        double amount = subtle ? 0.09 : 0.20;
        byte Mix(byte value) => (byte)Math.Round((light ? 250 : 18) * (1 - amount) + value * amount);
        return (Mix(color.R), Mix(color.G), Mix(color.B));
    }

    /// <summary>
    /// Adjusts lightness so the color reads well as an accent on the flyout:
    /// bright enough on dark backgrounds, dark enough on light ones. Saturation gets a mild boost.
    /// </summary>
    public static (byte R, byte G, byte B) ForTheme((byte R, byte G, byte B) color, bool isLightTheme)
    {
        // Gray input (black-and-white artwork): a neutral accent, near-white on dark, charcoal on light,
        // instead of inventing a hue
        if (ToHsv(color.R, color.G, color.B).S < 0.08)
        {
            byte v = isLightTheme ? (byte)56 : (byte)232;
            return (v, v, v);
        }

        var (h, s, l) = ToHsl(color.R, color.G, color.B);
        s = Math.Clamp(s * 1.15, 0.35, 0.95);
        l = isLightTheme ? Math.Clamp(l, 0.30, 0.45) : Math.Clamp(l, 0.60, 0.75);
        return FromHsl(h, s, l);
    }

    public static (double H, double S, double V) ToHsv(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;

        double h = 0;
        if (delta > 0)
        {
            if (max == rf) h = 60 * (((gf - bf) / delta) % 6);
            else if (max == gf) h = 60 * (((bf - rf) / delta) + 2);
            else h = 60 * (((rf - gf) / delta) + 4);
        }
        if (h < 0) h += 360;

        double s = max == 0 ? 0 : delta / max;
        return (h, s, max);
    }

    private static (double H, double S, double L) ToHsl(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double l = (max + min) / 2;
        double delta = max - min;
        if (delta == 0) return (0, 0, l);

        double s = delta / (1 - Math.Abs(2 * l - 1));
        var (h, _, _) = ToHsv(r, g, b);
        return (h, s, l);
    }

    private static (byte R, byte G, byte B) FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        double m = l - c / 2;

        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x)
        };

        static byte To(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return (To(r + m), To(g + m), To(b + m));
    }
}
