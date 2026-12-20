using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PowerTray.Windows;
using Color = System.Windows.Media.Color;

namespace PowerTray.App;

/// <summary>
/// Synchronizes WPF resources live with Windows Settings Light/Dark mode
/// and the user's Windows Accent Color. Zero hardcoded neon/custom palettes.
/// </summary>
internal static class ThemeManager
{
    public static WindowsThemeInfo Current { get; private set; } = Win32ThemeDetector.ReadCurrentTheme();

    public static System.Drawing.Color AccentDrawingColor =>
        System.Drawing.Color.FromArgb(Current.AccentR, Current.AccentG, Current.AccentB);

    public static void ApplySystemTheme(System.Windows.Application app)
    {
        Current = Win32ThemeDetector.ReadCurrentTheme();
        bool dark = Current.IsDarkMode;
        ResourceDictionary res = app.Resources;

        Color accent = Color.FromRgb(Current.AccentR, Current.AccentG, Current.AccentB);
        Color accentHover = dark ? Lighten(accent, 0.14) : Darken(accent, 0.10);
        Color accentPressed = dark ? Lighten(accent, 0.24) : Darken(accent, 0.20);
        Color accentFg = GetReadableForeground(accent);

        if (dark)
        {
            // Clean opaque Windows 11 Fluent surfaces (avoids black-box artifacts under WPF SoftwareOnly).
            SetBrush(res, "PbWindowBg", Color.FromRgb(32, 32, 32));
            SetBrush(res, "PbSolidBg", Color.FromRgb(32, 32, 32));
            SetBrush(res, "PbCardBg", Color.FromRgb(43, 43, 43));
            SetBrush(res, "PbCardHoverBg", Color.FromRgb(52, 52, 52));
            SetBrush(res, "PbControlBg", Color.FromRgb(45, 45, 45));
            SetBrush(res, "PbControlHoverBg", Color.FromRgb(56, 56, 56));
            SetBrush(res, "PbBorderBrush", Color.FromRgb(64, 64, 64));
            SetBrush(res, "PbDividerBrush", Color.FromRgb(54, 54, 54));
            SetBrush(res, "PbTextPrimary", Color.FromRgb(255, 255, 255));
            SetBrush(res, "PbTextSecondary", Color.FromRgb(200, 200, 200));
            SetBrush(res, "PbTextMuted", Color.FromRgb(154, 154, 154));
            SetBrush(res, "PbWarningBrush", Color.FromRgb(252, 200, 50));
            SetBrush(res, "PbWarningSubtleBg", Color.FromRgb(54, 48, 28));
            SetBrush(res, "PbErrorBrush", Color.FromRgb(255, 107, 107));
            SetBrush(res, "PbErrorFillBrush", Color.FromArgb(46, 255, 107, 107));
            SetBrush(res, "PbSuccessBrush", Color.FromRgb(76, 209, 102));
            SetBrush(res, "PbSuccessFillBrush", Color.FromArgb(44, 76, 209, 102));
            SetBrush(res, "PbRamBrush", Color.FromRgb(165, 138, 255));
            SetBrush(res, "PbRamFillBrush", Color.FromArgb(42, 165, 138, 255));
            SetBrush(res, "PbThermalBrush", Color.FromRgb(245, 158, 11));
            SetBrush(res, "PbThermalFillBrush", Color.FromArgb(44, 245, 158, 11));
            SetBrush(res, "PbFanBrush", Color.FromRgb(56, 189, 248));
            SetBrush(res, "PbFanFillBrush", Color.FromArgb(42, 56, 189, 248));
            SetBrush(res, "PbChartBg", Color.FromRgb(30, 30, 30));
            SetBrush(res, "PbChartGrid", Color.FromArgb(26, 255, 255, 255));
            SetBrush(res, "PbComboPopupBg", Color.FromRgb(44, 44, 44));
        }
        else
        {
            SetBrush(res, "PbWindowBg", Color.FromRgb(243, 243, 243));
            SetBrush(res, "PbSolidBg", Color.FromRgb(243, 243, 243));
            SetBrush(res, "PbCardBg", Color.FromRgb(251, 251, 251));
            SetBrush(res, "PbCardHoverBg", Color.FromRgb(255, 255, 255));
            SetBrush(res, "PbControlBg", Color.FromRgb(255, 255, 255));
            SetBrush(res, "PbControlHoverBg", Color.FromRgb(240, 240, 240));
            SetBrush(res, "PbBorderBrush", Color.FromRgb(224, 224, 224));
            SetBrush(res, "PbDividerBrush", Color.FromRgb(230, 230, 230));
            SetBrush(res, "PbTextPrimary", Color.FromRgb(26, 26, 26));
            SetBrush(res, "PbTextSecondary", Color.FromRgb(92, 92, 92));
            SetBrush(res, "PbTextMuted", Color.FromRgb(125, 125, 125));
            SetBrush(res, "PbWarningBrush", Color.FromRgb(178, 102, 0));
            SetBrush(res, "PbWarningSubtleBg", Color.FromRgb(255, 244, 206));
            SetBrush(res, "PbErrorBrush", Color.FromRgb(196, 43, 28));
            SetBrush(res, "PbErrorFillBrush", Color.FromArgb(36, 196, 43, 28));
            SetBrush(res, "PbSuccessBrush", Color.FromRgb(16, 124, 16));
            SetBrush(res, "PbSuccessFillBrush", Color.FromArgb(36, 16, 124, 16));
            SetBrush(res, "PbRamBrush", Color.FromRgb(116, 77, 169));
            SetBrush(res, "PbRamFillBrush", Color.FromArgb(36, 116, 77, 169));
            SetBrush(res, "PbThermalBrush", Color.FromRgb(199, 107, 0));
            SetBrush(res, "PbThermalFillBrush", Color.FromArgb(36, 199, 107, 0));
            SetBrush(res, "PbFanBrush", Color.FromRgb(0, 120, 168));
            SetBrush(res, "PbFanFillBrush", Color.FromArgb(36, 0, 120, 168));
            SetBrush(res, "PbChartBg", Color.FromRgb(246, 246, 246));
            SetBrush(res, "PbChartGrid", Color.FromArgb(24, 0, 0, 0));
            SetBrush(res, "PbComboPopupBg", Color.FromRgb(252, 252, 252));
        }

        SetBrush(res, "PbAccentBrush", accent);
        SetBrush(res, "PbAccentHoverBrush", accentHover);
        SetBrush(res, "PbAccentPressedBrush", accentPressed);
        SetBrush(res, "PbAccentTextBrush", accentFg);
        SetBrush(res, "PbAccentSubtleBg", Color.FromArgb(dark ? (byte)42 : (byte)28, accent.R, accent.G, accent.B));
        SetBrush(res, "PbAccentFillBrush", Color.FromArgb(dark ? (byte)46 : (byte)36, accent.R, accent.G, accent.B));
    }

    public static void ApplyWindowChrome(Window window, bool isFlyout)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // Keep backdrop solid (DWMSBT_NONE) so SoftwareOnly WPF never renders black backdrop artifacts,
                // while applying native Windows 11 dark titlebar and rounded window corners.
                Win32ThemeDetector.ApplyNativeWindowChrome(
                    hwnd,
                    Current.IsDarkMode,
                    useAcrylicBackdrop: false,
                    isFlyout: isFlyout);
            }
        }
        catch
        {
            // Keep clean solid rendering fallback.
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }

    private static Color Lighten(Color c, double factor) => Color.FromRgb(
        (byte)Math.Clamp(c.R + ((255 - c.R) * factor), 0, 255),
        (byte)Math.Clamp(c.G + ((255 - c.G) * factor), 0, 255),
        (byte)Math.Clamp(c.B + ((255 - c.B) * factor), 0, 255));

    private static Color Darken(Color c, double factor) => Color.FromRgb(
        (byte)Math.Clamp(c.R * (1.0 - factor), 0, 255),
        (byte)Math.Clamp(c.G * (1.0 - factor), 0, 255),
        (byte)Math.Clamp(c.B * (1.0 - factor), 0, 255));

    private static Color GetReadableForeground(Color bg)
    {
        double luminance = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
        return luminance > 0.58 ? Color.FromRgb(18, 18, 18) : Color.FromRgb(255, 255, 255);
    }
}
