using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

public sealed class Win32SystemInfoReader : ISystemInfoReader
{
    private const int RelationProcessorCore = 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationshipType,
        IntPtr buffer,
        ref uint returnedLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);

    /// <summary>
    /// Returns elapsed time since the user's last mouse or keyboard input using documented Win32 GetLastInputInfo.
    /// </summary>
    public TimeSpan ReadUserIdleTime()
    {
        try
        {
            var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info))
            {
                return TimeSpan.Zero;
            }
            uint elapsedMs = unchecked((uint)Environment.TickCount - info.dwTime);
            return TimeSpan.FromMilliseconds(elapsedMs);
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    public HardwareFingerprint ReadFingerprint()
    {
        string manufacturer = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer") ?? "Unknown";
        string model = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName") ?? "Unknown";
        string board = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct") ?? "Unknown";
        string bios = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion") ?? "Unknown";
        string cpu = ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")?.Trim() ?? "Unknown";
        string buildStr = ReadRegString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild") ?? "0";
        int.TryParse(buildStr, out int osBuild);

        return new HardwareFingerprint(manufacturer, model, board, bios, cpu, osBuild);
    }

    public string ReadBiosReleaseDate() =>
        ReadRegString(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\BIOS", "BIOSReleaseDate") ?? "Unknown";

    public string ReadWindowsDisplayVersion()
    {
        string? dv = ReadRegString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
        string? build = ReadRegString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild");
        string? ubr = ReadRegValueAsString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR");
        return $"{dv ?? "Unknown"} (Build {build ?? "?"}.{ubr ?? "?"})";
    }

    public bool IsProcessElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public CpuTopologyInfo ReadCpuTopology()
    {
        int logicalCount = Environment.ProcessorCount;
        try
        {
            uint len = 0;
            GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
            if (len == 0)
            {
                return new CpuTopologyInfo(logicalCount, 0, 1, 0, 0, false);
            }

            IntPtr buffer = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref len))
                {
                    return new CpuTopologyInfo(logicalCount, 0, 1, 0, 0, false);
                }

                // Per Microsoft Win32 docs: higher EfficiencyClass = higher performance (P-cores > E-cores).
                var classCounts = new Dictionary<byte, int>();
                int offset = 0;
                int totalCores = 0;

                while (offset + 12 <= len)
                {
                    int relationship = Marshal.ReadInt32(buffer, offset);
                    int size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size <= 0 || offset + size > len)
                    {
                        break;
                    }

                    if (relationship == RelationProcessorCore)
                    {
                        byte effClass = Marshal.ReadByte(buffer, offset + 9);
                        classCounts[effClass] = classCounts.GetValueOrDefault(effClass) + 1;
                        totalCores++;
                    }

                    offset += size;
                }

                bool isHybrid = classCounts.Count > 1;
                int pCores = totalCores;
                int eCores = 0;

                if (isHybrid)
                {
                    byte maxClass = classCounts.Keys.Max();
                    pCores = classCounts[maxClass];
                    eCores = classCounts.Where(kv => kv.Key != maxClass).Sum(kv => kv.Value);
                }

                return new CpuTopologyInfo(logicalCount, totalCores, classCounts.Count, pCores, eCores, isHybrid);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return new CpuTopologyInfo(logicalCount, 0, 1, 0, 0, false);
        }
    }

    public IReadOnlyList<RazerDeviceInfo> ReadRazerUsbDevices()
    {
        var results = new List<RazerDeviceInfo>();
        try
        {
            using RegistryKey? usbRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB", writable: false);
            if (usbRoot is null)
            {
                return results;
            }

            foreach (string subName in usbRoot.GetSubKeyNames())
            {
                if (!subName.Contains("VID_1532", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Skip per-interface children to keep inventory clean unless needed.
                if (subName.Contains("&MI_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string pid = "Unknown";
                int pidIdx = subName.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
                if (pidIdx >= 0 && subName.Length >= pidIdx + 8)
                {
                    pid = subName.Substring(pidIdx + 4, 4).ToUpperInvariant();
                }

                string desc = "Razer USB HID Device";
                using RegistryKey? devKey = usbRoot.OpenSubKey(subName, writable: false);
                string? firstInstance = devKey?.GetSubKeyNames().FirstOrDefault();
                if (firstInstance is not null)
                {
                    using RegistryKey? instKey = devKey?.OpenSubKey(firstInstance, writable: false);
                    string? rawDesc = instKey?.GetValue("DeviceDesc")?.ToString();
                    if (!string.IsNullOrWhiteSpace(rawDesc))
                    {
                        int semi = rawDesc.LastIndexOf(';');
                        desc = semi >= 0 ? rawDesc[(semi + 1)..] : rawDesc;
                    }
                }

                results.Add(new RazerDeviceInfo($"USB\\{subName}", "1532", pid, desc));
            }
        }
        catch
        {
            // Read-only best effort.
        }

        return results;
    }

    internal static string? ReadRegString(RegistryKey root, string subKey, string name)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey(subKey, writable: false);
            return key?.GetValue(name)?.ToString();
        }
        catch
        {
            return null;
        }
    }

    internal static string? ReadRegValueAsString(RegistryKey root, string subKey, string name)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey(subKey, writable: false);
            object? value = key?.GetValue(name);
            return value?.ToString();
        }
        catch
        {
            return null;
        }
    }
}
