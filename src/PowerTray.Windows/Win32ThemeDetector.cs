using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PowerTray.Windows;

public sealed record WindowsThemeInfo(
    bool IsDarkMode,
    bool IsTaskbarDark,
    bool TransparencyEnabled,
    byte AccentR,
    byte AccentG,
    byte AccentB,
    bool IsWindows11);

/// <summary>
/// Reads live native Windows theme (Light/Dark), transparency, and user accent color,
/// and applies native Windows 11 DWM rounded corners, dark frame, and Acrylic/Mica backdrop.
/// </summary>
public static class Win32ThemeDetector
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2;       // Mica
    private const int DwmsbtTransientWindow = 3;  // Acrylic

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetColorizationColor(out uint pcrColorization, [MarshalAs(UnmanagedType.Bool)] out bool pfOpaqueBlend);

    public static WindowsThemeInfo ReadCurrentTheme()
    {
        bool appsDark = ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) == 0;
        bool sysDark = ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) == 0;
        bool transparency = ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) != 0;

        byte r = 0, g = 120, b = 212; // Windows default accent fallback only if OS read fails.
        bool gotAccent = false;

        // HKCU\Software\Microsoft\Windows\DWM\AccentColor is ABGR.
        int? abgr = ReadNullableDword(Registry.CurrentUser, @"Software\Microsoft\Windows\DWM", "AccentColor");
        if (abgr.HasValue)
        {
            uint val = unchecked((uint)abgr.Value);
            r = (byte)(val & 0xFF);
            g = (byte)((val >> 8) & 0xFF);
            b = (byte)((val >> 16) & 0xFF);
            gotAccent = true;
        }

        if (!gotAccent)
        {
            try
            {
                if (DwmGetColorizationColor(out uint argb, out _) == 0)
                {
                    r = (byte)((argb >> 16) & 0xFF);
                    g = (byte)((argb >> 8) & 0xFF);
                    b = (byte)(argb & 0xFF);
                }
            }
            catch
            {
                // Keep fallback.
            }
        }

        int build = 0;
        string? buildStr = Win32SystemInfoReader.ReadRegString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild");
        int.TryParse(buildStr, out build);

        return new WindowsThemeInfo(appsDark, sysDark, transparency, r, g, b, build >= 22000);
    }

    public static void ApplyNativeWindowChrome(IntPtr hwnd, bool isDark, bool useAcrylicBackdrop, bool isFlyout)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int dark = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            int round = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));

            if (isFlyout)
            {
                // COLORREF is 0x00BBGGRR: crisp subtle Win11 DWM rounded border with zero XAML corner mismatch.
                int borderColor = isDark ? 0x00423D3D : 0x00D4CECC;
                DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
            }

            int backdrop = useAcrylicBackdrop
                ? (isFlyout ? DwmsbtTransientWindow : DwmsbtMainWindow)
                : DwmsbtNone;
            DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
        }
        catch
        {
            // Older OS builds safely ignore unsupported DWM attributes.
        }
    }

    private static int ReadDword(RegistryKey root, string subKey, string name, int defaultValue) =>
        ReadNullableDword(root, subKey, name) ?? defaultValue;

    private static int? ReadNullableDword(RegistryKey root, string subKey, string name)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey(subKey, writable: false);
            object? val = key?.GetValue(name);
            return val is int i ? i : null;
        }
        catch
        {
            return null;
        }
    }
}
