using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PowerTray.App;

/// <summary>
/// Renders the Power Tray lightning-bolt logo as a crisp high-DPI Windows system tray icon,
/// adding subtle state indicators (slightly softer when monitoring-only, tiny amber badge when power-constrained).
/// </summary>
internal static class TrayIconGenerator
{
    private const string EmbeddedLogoResource = "PowerTray.App.Assets.powertray-icon-64.png";
    private static readonly Lazy<byte[]?> LogoPngBytes = new(LoadEmbeddedLogoBytes);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static byte[]? LoadEmbeddedLogoBytes()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedLogoResource);
            if (stream is null) return null;
            using var ms = new System.IO.MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public static Icon CreateIcon(
        bool isTaskbarDark,
        bool isLevel1Active,
        bool isConstrained,
        Color accentColor,
        bool isRecoveryWarning = false)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);

            byte[]? png = LogoPngBytes.Value;
            if (png is not null)
            {
                using var ms = new System.IO.MemoryStream(png, writable: false);
                using var logo = new Bitmap(ms);
                using var attrs = new ImageAttributes();

                // Full crisp brand bolt when active; slightly softer opacity in monitoring-only mode.
                float alpha = isLevel1Active ? 1.0f : 0.72f;
                var matrix = new ColorMatrix { Matrix33 = alpha };
                attrs.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);

                g.DrawImage(
                    logo,
                    new Rectangle(0, 0, size, size),
                    0, 0, logo.Width, logo.Height,
                    GraphicsUnit.Pixel,
                    attrs);
            }
            else
            {
                // Fallback vector bolt if embedded asset were ever unavailable.
                Color boltColor = Color.FromArgb(199, 246, 32);
                var pts = new[]
                {
                    new PointF(18.5f, 3.0f),
                    new PointF(8.0f, 17.5f),
                    new PointF(15.2f, 17.5f),
                    new PointF(13.0f, 29.0f),
                    new PointF(24.0f, 14.0f),
                    new PointF(16.6f, 14.0f),
                };
                using var brush = new SolidBrush(boltColor);
                g.FillPolygon(brush, pts);
            }

            if (isRecoveryWarning)
            {
                using var errBrush = new SolidBrush(Color.FromArgb(229, 72, 77));
                using var ringPen = new Pen(isTaskbarDark ? Color.FromArgb(28, 28, 28) : Color.White, 1.5f);
                g.FillEllipse(errBrush, 19, 19, 11, 11);
                g.DrawEllipse(ringPen, 19, 19, 11, 11);
            }
            else if (isConstrained)
            {
                using var warnBrush = new SolidBrush(Color.FromArgb(245, 166, 35));
                using var ringPen = new Pen(isTaskbarDark ? Color.FromArgb(28, 28, 28) : Color.White, 1.5f);
                g.FillEllipse(warnBrush, 20, 20, 10, 10);
                g.DrawEllipse(ringPen, 20, 20, 10, 10);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
