namespace PowerTray.Core;

/// <summary>
/// Pure WCAG 2.1 sRGB relative luminance and contrast helpers used by ThemeManager
/// to guarantee readable foreground/background pairs across Windows system accent colors.
/// </summary>
public static class ContrastMath
{
    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(r)) + (0.7152 * Linear(g)) + (0.0722 * Linear(b));
    }

    public static double ContrastRatio(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
    {
        double l1 = RelativeLuminance(r1, g1, b1);
        double l2 = RelativeLuminance(r2, g2, b2);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>
    /// Selects white (#FFFFFF) or near-black (#111113) foreground ink with higher contrast,
    /// then darkens or lightens the filled background until contrast reaches at least <paramref name="minRatio"/>.
    /// </summary>
    public static (byte BgR, byte BgG, byte BgB, byte FgR, byte FgG, byte FgB) EnsureAccessibleAccentPair(
        byte r,
        byte g,
        byte b,
        double minRatio = 4.5)
    {
        double whiteRatio = ContrastRatio(r, g, b, 255, 255, 255);
        double darkRatio = ContrastRatio(r, g, b, 17, 17, 19);
        bool useWhite = whiteRatio >= darkRatio;
        byte fgR = useWhite ? (byte)255 : (byte)17;
        byte fgG = useWhite ? (byte)255 : (byte)17;
        byte fgB = useWhite ? (byte)255 : (byte)19;

        double curR = r;
        double curG = g;
        double curB = b;
        for (int step = 0; step < 30; step++)
        {
            byte br = (byte)Math.Clamp(Math.Round(curR), 0, 255);
            byte bg = (byte)Math.Clamp(Math.Round(curG), 0, 255);
            byte bb = (byte)Math.Clamp(Math.Round(curB), 0, 255);
            if (ContrastRatio(br, bg, bb, fgR, fgG, fgB) >= minRatio)
            {
                return (br, bg, bb, fgR, fgG, fgB);
            }

            if (useWhite)
            {
                curR *= 0.90;
                curG *= 0.90;
                curB *= 0.90;
            }
            else
            {
                curR += (255 - curR) * 0.12;
                curG += (255 - curG) * 0.12;
                curB += (255 - curB) * 0.12;
            }
        }

        return (
            (byte)Math.Clamp(Math.Round(curR), 0, 255),
            (byte)Math.Clamp(Math.Round(curG), 0, 255),
            (byte)Math.Clamp(Math.Round(curB), 0, 255),
            fgR,
            fgG,
            fgB);
    }
}
