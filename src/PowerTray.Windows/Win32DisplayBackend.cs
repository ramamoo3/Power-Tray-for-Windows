using System.Runtime.InteropServices;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Documented Win32 Display Configuration wrapper (EnumDisplaySettingsEx + ChangeDisplaySettingsEx).
/// Always validates with CDS_TEST before applying, preserving resolution, orientation, and color depth.
/// </summary>
public sealed class Win32DisplayBackend : IDisplayBackend
{
    private const int EnumCurrentSettings = -1;
    private const uint DisplayDeviceAttachedToDesktop = 0x00000001;
    private const uint DisplayDevicePrimaryDevice = 0x00000004;
    private const uint DmPosition = 0x00000020;
    private const uint DmDisplayOrientation = 0x00000080;
    private const uint DmBitsPerPel = 0x00040000;
    private const uint DmPelsWidth = 0x00080000;
    private const uint DmPelsHeight = 0x00100000;
    private const uint DmDisplayFrequency = 0x00400000;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const uint CdsTest = 0x00000002;
    private const int DispChangeSuccessful = 0;
    public const int ExpectedDevModeWSize = 220;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsEx(string? lpszDeviceName, int iModeNum, ref DevMode lpDevMode, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, ref DevMode lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    public IReadOnlyList<DisplayModeInfo> GetCurrentModes()
    {
        var result = new List<DisplayModeInfo>();
        for (uint i = 0; i < 16; i++)
        {
            var dd = new DisplayDevice { cb = (uint)Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref dd, 0))
            {
                break;
            }
            if ((dd.StateFlags & DisplayDeviceAttachedToDesktop) == 0)
            {
                continue;
            }

            var dm = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
            if (EnumDisplaySettingsEx(dd.DeviceName, EnumCurrentSettings, ref dm, 0))
            {
                bool isPrimary = (dd.StateFlags & DisplayDevicePrimaryDevice) != 0;
                result.Add(new DisplayModeInfo(dd.DeviceName, (int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmBitsPerPel, (int)dm.dmDisplayFrequency, isPrimary, true));
            }
        }
        return result;
    }

    public DisplayModeInfo? GetPrimaryCurrentMode() =>
        GetCurrentModes().FirstOrDefault(m => m.IsPrimary) ?? GetCurrentModes().FirstOrDefault();

    public IReadOnlyList<DisplayModeInfo> GetPrimaryAvailableModes()
    {
        DisplayModeInfo? current = GetPrimaryCurrentMode();
        if (current is null)
        {
            return Array.Empty<DisplayModeInfo>();
        }

        var hzSet = new SortedSet<int>();
        for (int i = 0; i < 4096; i++)
        {
            // Re-initialize dmSize and dmDriverExtra on every iteration per Win32 documentation.
            var dm = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>(), dmDriverExtra = 0 };
            if (!EnumDisplaySettingsEx(current.DeviceName, i, ref dm, 0))
            {
                break;
            }
            if (dm.dmPelsWidth == current.Width &&
                dm.dmPelsHeight == current.Height &&
                dm.dmBitsPerPel == current.BitsPerPixel &&
                dm.dmDisplayFrequency >= 30 &&
                dm.dmDisplayFrequency <= 480)
            {
                hzSet.Add((int)dm.dmDisplayFrequency);
            }
        }

        return hzSet.Select(hz => new DisplayModeInfo(
            current.DeviceName, current.Width, current.Height, current.BitsPerPixel, hz, true, hz == current.RefreshHz)).ToList();
    }

    public bool TryValidateRefreshRate(int refreshHz, out string error)
    {
        if (!TryBuildTargetDevMode(refreshHz, out string deviceName, out DevMode target, out error))
        {
            return false;
        }

        int testRc = ChangeDisplaySettingsEx(deviceName, ref target, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (testRc != DispChangeSuccessful)
        {
            error = $"Windows rejected test switch to {refreshHz} Hz (code {testRc}).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public bool TrySetRefreshRate(int refreshHz, out string error)
    {
        if (!TryBuildTargetDevMode(refreshHz, out string deviceName, out DevMode target, out error))
        {
            return false;
        }

        int testRc = ChangeDisplaySettingsEx(deviceName, ref target, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (testRc != DispChangeSuccessful)
        {
            error = $"Display pre-check failed for {refreshHz} Hz (code {testRc}).";
            return false;
        }

        int applyRc = ChangeDisplaySettingsEx(deviceName, ref target, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
        if (applyRc != DispChangeSuccessful)
        {
            error = $"Display refresh switch failed (code {applyRc}).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private bool TryBuildTargetDevMode(int refreshHz, out string deviceName, out DevMode target, out string error)
    {
        deviceName = string.Empty;
        target = default;

        DisplayModeInfo? current = GetPrimaryCurrentMode();
        if (current is null)
        {
            error = "No primary active display found.";
            return false;
        }

        deviceName = current.DeviceName;
        int structSize = Marshal.SizeOf<DevMode>();
        if (structSize != ExpectedDevModeWSize)
        {
            error = $"Unexpected DEVMODEW marshaled size ({structSize} != {ExpectedDevModeWSize}); aborted safely.";
            return false;
        }

        var currentDm = new DevMode { dmSize = (ushort)structSize, dmDriverExtra = 0 };
        if (!EnumDisplaySettingsEx(deviceName, EnumCurrentSettings, ref currentDm, 0))
        {
            error = "Could not query current display mode.";
            return false;
        }

        // Match an exact driver-enumerated mode for the requested refresh rate while preserving
        // current resolution, color depth, orientation, and desktop position.
        bool foundExact = false;
        DevMode matched = currentDm;
        for (int i = 0; i < 4096; i++)
        {
            var candidate = new DevMode { dmSize = (ushort)structSize, dmDriverExtra = 0 };
            if (!EnumDisplaySettingsEx(deviceName, i, ref candidate, 0))
            {
                break;
            }
            if (candidate.dmPelsWidth == currentDm.dmPelsWidth &&
                candidate.dmPelsHeight == currentDm.dmPelsHeight &&
                candidate.dmBitsPerPel == currentDm.dmBitsPerPel &&
                candidate.dmDisplayOrientation == currentDm.dmDisplayOrientation &&
                candidate.dmDisplayFrequency == (uint)refreshHz)
            {
                matched = candidate;
                foundExact = true;
                break;
            }
        }

        if (!foundExact)
        {
            error = $"No exact driver display mode matched {currentDm.dmPelsWidth}x{currentDm.dmPelsHeight} @ {refreshHz} Hz.";
            return false;
        }

        matched.dmPositionX = currentDm.dmPositionX;
        matched.dmPositionY = currentDm.dmPositionY;
        matched.dmFields = DmPelsWidth | DmPelsHeight | DmBitsPerPel | DmDisplayFrequency | DmDisplayOrientation | DmPosition;
        target = matched;
        error = string.Empty;
        return true;
    }
}
