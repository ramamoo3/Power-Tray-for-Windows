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

    // Windows CCD (QueryDisplayConfig) constants for stable physical monitor device path binding (F18).
    private const uint QdcOnlyActivePaths = 0x00000002;
    private const int DisplayConfigDeviceInfoGetSourceName = 1;
    private const int DisplayConfigDeviceInfoGetTargetName = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigRational { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DisplayConfigRational refreshRate;
        public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)] public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo sourceInfo;
        public DisplayConfigPathTargetInfo targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigModeInfo
    {
        public uint infoType;
        public uint id;
        public Luid adapterId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)]
        public byte[] modeData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigDeviceInfoHeader
    {
        public int type;
        public uint size;
        public Luid adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayConfigSourceDeviceName
    {
        public DisplayConfigDeviceInfoHeader header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayConfigTargetDeviceName
    {
        public DisplayConfigDeviceInfoHeader header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DisplayConfigPathInfo[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DisplayConfigModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigSourceDeviceName requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigTargetDeviceName requestPacket);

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
        Dictionary<string, string?> targetPathByDevice = ReadActiveMonitorDevicePaths();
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
                targetPathByDevice.TryGetValue(dd.DeviceName, out string? monitorPath);
                result.Add(new DisplayModeInfo(dd.DeviceName, (int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmBitsPerPel, (int)dm.dmDisplayFrequency, isPrimary, true, monitorPath));
            }
        }
        return result;
    }

    /// <summary>
    /// Returns ONLY an explicitly marked primary display (never falls back to an arbitrary secondary display — F18).
    /// </summary>
    public DisplayModeInfo? GetPrimaryCurrentMode() =>
        GetCurrentModes().FirstOrDefault(m => m.IsPrimary);

    private static Dictionary<string, string?> ReadActiveMonitorDevicePaths()
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0 ||
                pathCount == 0 || pathCount > 64)
            {
                return map;
            }

            var paths = new DisplayConfigPathInfo[pathCount];
            var modes = new DisplayConfigModeInfo[Math.Max(1u, modeCount)];
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
            {
                return map;
            }

            var perSourceTargets = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pathCount; i++)
            {
                var srcReq = new DisplayConfigSourceDeviceName
                {
                    header = new DisplayConfigDeviceInfoHeader
                    {
                        type = DisplayConfigDeviceInfoGetSourceName,
                        size = (uint)Marshal.SizeOf<DisplayConfigSourceDeviceName>(),
                        adapterId = paths[i].sourceInfo.adapterId,
                        id = paths[i].sourceInfo.id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref srcReq) != 0 || string.IsNullOrWhiteSpace(srcReq.viewGdiDeviceName))
                {
                    continue;
                }

                var tgtReq = new DisplayConfigTargetDeviceName
                {
                    header = new DisplayConfigDeviceInfoHeader
                    {
                        type = DisplayConfigDeviceInfoGetTargetName,
                        size = (uint)Marshal.SizeOf<DisplayConfigTargetDeviceName>(),
                        adapterId = paths[i].targetInfo.adapterId,
                        id = paths[i].targetInfo.id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref tgtReq) != 0 || string.IsNullOrWhiteSpace(tgtReq.monitorDevicePath))
                {
                    continue;
                }

                if (!perSourceTargets.TryGetValue(srcReq.viewGdiDeviceName, out List<string>? list))
                {
                    list = new List<string>();
                    perSourceTargets[srcReq.viewGdiDeviceName] = list;
                }
                if (!list.Contains(tgtReq.monitorDevicePath, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(tgtReq.monitorDevicePath);
                }
            }

            foreach (var kv in perSourceTargets)
            {
                kv.Value.Sort(StringComparer.OrdinalIgnoreCase);
                // Bind single monitor path directly, or deterministic sorted composite for cloned displays (F18).
                map[kv.Key] = kv.Value.Count == 1
                    ? kv.Value[0]
                    : "CLONE:" + string.Join("|", kv.Value);
            }
        }
        catch
        {
            // Keep graceful fallback when CCD query is unavailable (e.g. headless/RDP virtual display).
        }
        return map;
    }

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
            current.DeviceName, current.Width, current.Height, current.BitsPerPixel, hz, true, hz == current.RefreshHz, current.MonitorDevicePath)).ToList();
    }

    public bool TryValidateRefreshRate(int refreshHz, out string error)
    {
        if (!TryBuildTargetDevMode(expectedTarget: null, refreshHz, out string deviceName, out DevMode target, out error))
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
        DisplayModeInfo? current = GetPrimaryCurrentMode();
        if (current is null)
        {
            error = "No primary active display found.";
            return false;
        }
        return TrySetRefreshRateForTarget(current, refreshHz, out error);
    }

    public bool TrySetRefreshRateForTarget(DisplayModeInfo expectedTarget, int refreshHz, out string error)
    {
        if (!TryBuildTargetDevMode(expectedTarget, refreshHz, out string deviceName, out DevMode target, out error))
        {
            return false;
        }

        int testRc = ChangeDisplaySettingsEx(deviceName, ref target, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (testRc != DispChangeSuccessful)
        {
            error = $"Display pre-check failed for {refreshHz} Hz (code {testRc}).";
            return false;
        }

        // Re-verify physical monitor identity right before CDS_UPDATEREGISTRY so hotplug/dock swaps cannot misdirect the write (F18).
        DisplayModeInfo? recheck = GetPrimaryCurrentMode();
        if (!MatchesExpectedTarget(expectedTarget, recheck))
        {
            error = "Display topology or physical monitor changed immediately before refresh switch; aborted safely.";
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

    private static bool MatchesExpectedTarget(DisplayModeInfo expected, DisplayModeInfo? live) =>
        live is not null &&
        live.IsPrimary &&
        string.Equals(live.DeviceName, expected.DeviceName, StringComparison.OrdinalIgnoreCase) &&
        live.Width == expected.Width &&
        live.Height == expected.Height &&
        (string.IsNullOrWhiteSpace(expected.MonitorDevicePath) ||
         string.Equals(live.MonitorDevicePath, expected.MonitorDevicePath, StringComparison.OrdinalIgnoreCase));

    private bool TryBuildTargetDevMode(DisplayModeInfo? expectedTarget, int refreshHz, out string deviceName, out DevMode target, out string error)
    {
        deviceName = string.Empty;
        target = default;

        DisplayModeInfo? current = GetPrimaryCurrentMode();
        if (current is null)
        {
            error = "No primary active display found.";
            return false;
        }
        if (expectedTarget is not null && !MatchesExpectedTarget(expectedTarget, current))
        {
            error = "Primary display identity or physical monitor path changed before mode construction.";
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
