using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PowerTray.Core;
using PowerTray.Windows;
using Color = System.Windows.Media.Color;

namespace PowerTray.App;

/// <summary>
/// Power Tray Windows 11 semantic theme engine (Light &amp; Dark).
/// Follows the Windows system accent color by default with WCAG >= 4.5:1 foreground/background adjustment.
/// Uses crisp opaque layered surfaces so WPF SoftwareOnly NEVER wakes a sleeping discrete GPU.
/// </summary>
internal static class ThemeManager
{
    public static WindowsThemeInfo Current { get; private set; } = Win32ThemeDetector.ReadCurrentTheme();
    public static Color ActiveAccent { get; private set; } = Color.FromRgb(0x00, 0x78, 0xD4);

    public static System.Drawing.Color AccentDrawingColor =>
        System.Drawing.Color.FromArgb(ActiveAccent.R, ActiveAccent.G, ActiveAccent.B);

    public static void ApplySystemTheme(System.Windows.Application app, bool useWindowsAccent = true)
    {
        Current = Win32ThemeDetector.ReadCurrentTheme();
        bool dark = Current.IsDarkMode;
        ResourceDictionary res = app.Resources;

        Color rawAccent = useWindowsAccent
            ? Color.FromRgb(Current.AccentR, Current.AccentG, Current.AccentB)
            : Color.FromRgb(0x00, 0x78, 0xD4);
        var (bgR, bgG, bgB, fgR, fgG, fgB) = ContrastMath.EnsureAccessibleAccentPair(rawAccent.R, rawAccent.G, rawAccent.B, minRatio: 4.5);
        Color accent = Color.FromRgb(bgR, bgG, bgB);
        Color accentFg = Color.FromRgb(fgR, fgG, fgB);
        ActiveAccent = accent;

        Color accentHover = dark ? Lighten(accent, 0.10) : Darken(accent, 0.10);
        Color accentPressed = dark ? Lighten(accent, 0.18) : Darken(accent, 0.18);

        if (dark)
        {
            // Dark opaque layered surfaces (SoftwareOnly GPU-wake safe, WCAG >= 4.5:1 text hierarchy).
            SetBrush(res, "PbWindowBg", Color.FromRgb(0x1E, 0x1E, 0x20));
            SetBrush(res, "PbSolidBg", Color.FromRgb(0x1E, 0x1E, 0x20));
            SetBrush(res, "PbSidebarBg", Color.FromRgb(0x26, 0x26, 0x29));
            SetBrush(res, "PbCardBg", Color.FromRgb(0x2C, 0x2C, 0x2F));
            SetBrush(res, "PbCardHoverBg", Color.FromRgb(0x36, 0x36, 0x3A));
            SetBrush(res, "PbControlBg", Color.FromRgb(0x23, 0x23, 0x26));
            SetBrush(res, "PbControlSurfaceBg", Color.FromRgb(0x3A, 0x3A, 0x3D));
            SetBrush(res, "PbControlHoverBg", Color.FromRgb(0x46, 0x46, 0x4A));
            SetBrush(res, "PbSegmentActiveBg", Color.FromRgb(0x4A, 0x4A, 0x4F));
            SetBrush(res, "PbBorderBrush", Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbDividerBrush", Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbFocusBrush", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbTextPrimary", Color.FromRgb(0xF5, 0xF5, 0xF7));
            SetBrush(res, "PbTextSecondary", Color.FromRgb(0xC4, 0xC4, 0xCC));
            SetBrush(res, "PbTextMuted", Color.FromRgb(0xA1, 0xA1, 0xAA));
            SetBrush(res, "PbToggleOffBg", Color.FromRgb(0x4A, 0x4A, 0x50));
            SetBrush(res, "PbToggleKnobBrush", Color.FromRgb(0xFF, 0xFF, 0xFF));

            // Semantic status colors (Dark, >= 4.5:1 on #2C2C2F card)
            SetBrush(res, "PbSuccessBrush", Color.FromRgb(0x30, 0xD1, 0x58));
            SetBrush(res, "PbSuccessFillBrush", Color.FromArgb(0x32, 0x30, 0xD1, 0x58));
            SetBrush(res, "PbSuccessBadgeFg", Color.FromRgb(0x11, 0x11, 0x13));
            SetBrush(res, "PbWarningBrush", Color.FromRgb(0xFF, 0xB3, 0x40));
            SetBrush(res, "PbWarningSubtleBg", Color.FromRgb(0x3A, 0x30, 0x1E));
            SetBrush(res, "PbErrorBrush", Color.FromRgb(0xFF, 0x6B, 0x63));
            SetBrush(res, "PbErrorFillBrush", Color.FromArgb(0x32, 0xFF, 0x45, 0x3A));
            SetBrush(res, "PbRamBrush", Color.FromRgb(0xCF, 0x7A, 0xFF));
            SetBrush(res, "PbRamFillBrush", Color.FromArgb(0x30, 0xBF, 0x5A, 0xF2));
            SetBrush(res, "PbThermalBrush", Color.FromRgb(0xFF, 0xB3, 0x40));
            SetBrush(res, "PbThermalFillBrush", Color.FromArgb(0x30, 0xFF, 0x9F, 0x0A));
            SetBrush(res, "PbThermalBadgeFg", Color.FromRgb(0x11, 0x11, 0x13));
            SetBrush(res, "PbFanBrush", Color.FromRgb(0x64, 0xD2, 0xFF));
            SetBrush(res, "PbFanFillBrush", Color.FromArgb(0x30, 0x64, 0xD2, 0xFF));
            SetBrush(res, "PbIndigoBrush", Color.FromRgb(0x4E, 0x4C, 0xCC));
            SetBrush(res, "PbTealBrush", Color.FromRgb(0x00, 0x7B, 0x96));
            SetBrush(res, "PbGrayBadgeBrush", Color.FromRgb(0x5E, 0x5E, 0x63));
            SetBrush(res, "PbChartBg", Color.FromRgb(0x22, 0x22, 0x25));
            SetBrush(res, "PbChartGrid", Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbComboPopupBg", Color.FromRgb(0x2E, 0x2E, 0x32));
        }
        else
        {
            // Light opaque layered surfaces (WCAG >= 4.5:1 text & semantic hierarchy).
            SetBrush(res, "PbWindowBg", Color.FromRgb(0xF3, 0xF3, 0xF5));
            SetBrush(res, "PbSolidBg", Color.FromRgb(0xF3, 0xF3, 0xF5));
            SetBrush(res, "PbSidebarBg", Color.FromRgb(0xEB, 0xEB, 0xEF));
            SetBrush(res, "PbCardBg", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbCardHoverBg", Color.FromRgb(0xF8, 0xF8, 0xFA));
            SetBrush(res, "PbControlBg", Color.FromRgb(0xE8, 0xE8, 0xED));
            SetBrush(res, "PbControlSurfaceBg", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbControlHoverBg", Color.FromRgb(0xEF, 0xEF, 0xF4));
            SetBrush(res, "PbSegmentActiveBg", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbBorderBrush", Color.FromArgb(0x24, 0x00, 0x00, 0x00));
            SetBrush(res, "PbDividerBrush", Color.FromArgb(0x16, 0x00, 0x00, 0x00));
            SetBrush(res, "PbFocusBrush", Color.FromRgb(0x11, 0x11, 0x13));
            SetBrush(res, "PbTextPrimary", Color.FromRgb(0x1D, 0x1D, 0x1F));
            SetBrush(res, "PbTextSecondary", Color.FromRgb(0x4A, 0x4A, 0x52));
            SetBrush(res, "PbTextMuted", Color.FromRgb(0x59, 0x59, 0x60));
            SetBrush(res, "PbToggleOffBg", Color.FromRgb(0xC2, 0xC2, 0xC8));
            SetBrush(res, "PbToggleKnobBrush", Color.FromRgb(0xFF, 0xFF, 0xFF));

            // Semantic status colors (Light, >= 4.5:1 on #FFFFFF card)
            SetBrush(res, "PbSuccessBrush", Color.FromRgb(0x10, 0x7C, 0x10));
            SetBrush(res, "PbSuccessFillBrush", Color.FromArgb(0x24, 0x10, 0x7C, 0x10));
            SetBrush(res, "PbSuccessBadgeFg", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbWarningBrush", Color.FromRgb(0x9A, 0x57, 0x00));
            SetBrush(res, "PbWarningSubtleBg", Color.FromRgb(0xFF, 0xF4, 0xDC));
            SetBrush(res, "PbErrorBrush", Color.FromRgb(0xC4, 0x2B, 0x1C));
            SetBrush(res, "PbErrorFillBrush", Color.FromArgb(0x22, 0xC4, 0x2B, 0x1C));
            SetBrush(res, "PbRamBrush", Color.FromRgb(0x7B, 0x2C, 0xB8));
            SetBrush(res, "PbRamFillBrush", Color.FromArgb(0x24, 0x7B, 0x2C, 0xB8));
            SetBrush(res, "PbThermalBrush", Color.FromRgb(0x9A, 0x57, 0x00));
            SetBrush(res, "PbThermalFillBrush", Color.FromArgb(0x24, 0x9A, 0x57, 0x00));
            SetBrush(res, "PbThermalBadgeFg", Color.FromRgb(0xFF, 0xFF, 0xFF));
            SetBrush(res, "PbFanBrush", Color.FromRgb(0x00, 0x6C, 0x99));
            SetBrush(res, "PbFanFillBrush", Color.FromArgb(0x24, 0x00, 0x6C, 0x99));
            SetBrush(res, "PbIndigoBrush", Color.FromRgb(0x47, 0x45, 0xB5));
            SetBrush(res, "PbTealBrush", Color.FromRgb(0x00, 0x6E, 0x85));
            SetBrush(res, "PbGrayBadgeBrush", Color.FromRgb(0x5E, 0x5E, 0x64));
            SetBrush(res, "PbChartBg", Color.FromRgb(0xF8, 0xF8, 0xFA));
            SetBrush(res, "PbChartGrid", Color.FromArgb(0x16, 0x00, 0x00, 0x00));
            SetBrush(res, "PbComboPopupBg", Color.FromRgb(0xFF, 0xFF, 0xFF));
        }

        SetBrush(res, "PbAccentBrush", accent);
        SetBrush(res, "PbAccentHoverBrush", accentHover);
        SetBrush(res, "PbAccentPressedBrush", accentPressed);
        SetBrush(res, "PbAccentTextBrush", accentFg);
        SetBrush(res, "PbAccentSubtleBg", Color.FromArgb(dark ? (byte)0x38 : (byte)0x20, accent.R, accent.G, accent.B));
        SetBrush(res, "PbAccentFillBrush", Color.FromArgb(dark ? (byte)0x32 : (byte)0x24, accent.R, accent.G, accent.B));
    }

    public static void ApplyWindowChrome(Window window, bool isFlyout)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // Keep backdrop solid (DWMSBT_NONE) so SoftwareOnly WPF never renders black backdrop artifacts
                // or wakes a sleeping discrete GPU, while keeping native dark titlebar and rounded corners.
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
}
