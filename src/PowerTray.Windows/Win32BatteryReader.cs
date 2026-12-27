using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Read-only Windows Battery Class IOCTL + GetSystemPowerStatus reader.
/// Handles missing/unknown rates and relative capacity units honestly as Unavailable.
/// </summary>
public sealed class Win32BatteryReader : IBatteryReader
{
    private static readonly Guid GuidDeviceBattery = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    private const uint IoctlBatteryQueryTag = 0x00294040;
    private const uint IoctlBatteryQueryInformation = 0x00294044;
    private const uint IoctlBatteryQueryStatus = 0x0029404C;

    private const uint BatteryPowerOnline = 0x00000001;
    private const uint BatteryDischarging = 0x00000002;
    private const uint BatteryCharging = 0x00000004;
    private const uint BatteryCritical = 0x00000008;

    private const uint BatteryCapacityRelative = 0x40000000;
    private const uint BatteryUnknownCapacity = 0xFFFFFFFF;
    private const uint BatteryUnknownVoltage = 0xFFFFFFFF;
    private const int BatteryUnknownRate = unchecked((int)0x80000000);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryQueryInformation
    {
        public uint BatteryTag;
        public int InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryInformation
    {
        public uint Capabilities;
        public byte Technology;
        public byte Reserved1;
        public byte Reserved2;
        public byte Reserved3;
        public uint Chemistry;
        public uint DesignedCapacity;
        public uint FullChargedCapacity;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
        public uint CriticalBias;
        public uint CycleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryWaitStatus
    {
        public uint BatteryTag;
        public uint Timeout;
        public uint PowerState;
        public uint LowCapacity;
        public uint HighCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryStatus
    {
        public uint PowerState;
        public uint Capacity;
        public uint Voltage;
        public int Rate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemBatteryState
    {
        public byte AcOnLine;
        public byte BatteryPresent;
        public byte Charging;
        public byte Discharging;
        public byte Spare1;
        public byte Spare2;
        public byte Spare3;
        public byte Spare4;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public int Rate;
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }

    private const int InformationLevelSystemBatteryState = 5;

    private readonly object _historyLock = new();
    private readonly object _deviceCacheLock = new();
    private bool? _lastAc;
    private readonly Queue<(DateTimeOffset TimestampUtc, uint CapacityMwh)> _capacityHistory = new();
    private string? _cachedDevicePath;

    public void InvalidateCache(bool clearCapacityHistory = true)
    {
        lock (_deviceCacheLock)
        {
            _cachedDevicePath = null;
        }
        if (clearCapacityHistory)
        {
            lock (_historyLock)
            {
                _capacityHistory.Clear();
            }
        }
    }

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        out SystemBatteryState outputBuffer,
        uint outputBufferLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref uint lpInBuffer,
        uint nInBufferSize,
        out uint lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref BatteryQueryInformation lpInBuffer,
        uint nInBufferSize,
        out BatteryInformation lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref BatteryWaitStatus lpInBuffer,
        uint nInBufferSize,
        out BatteryStatus lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    /// <summary>
    /// Fast, lock-free kernel memory check of AC line status (zero IOCTL, zero HID).
    /// Used on PowerModes.StatusChange to detect Battery -> AC plug-in settle windows
    /// without blocking the Windows SystemEvents thread.
    /// </summary>
    public bool? ReadQuickAcOnline()
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus sps))
        {
            return null;
        }
        return sps.ACLineStatus switch
        {
            0 => false,
            1 => true,
            _ => null,
        };
    }

    public BatterySnapshot ReadBattery()
    {
        Measurement<bool> isAc = Measurement<bool>.Unavailable("GetSystemPowerStatus");
        Measurement<int> percent = Measurement<int>.Unavailable("GetSystemPowerStatus", "%");
        Measurement<int> runtimeMin = Measurement<int>.Unavailable("GetSystemPowerStatus", "min");
        bool present = false;
        bool charging = false;
        bool discharging = false;
        bool critical = false;

        if (GetSystemPowerStatus(out SystemPowerStatus sps))
        {
            if (sps.ACLineStatus == 0) isAc = Measurement<bool>.Ok(false, "GetSystemPowerStatus", MeasurementQuality.OperatingSystemReported);
            else if (sps.ACLineStatus == 1) isAc = Measurement<bool>.Ok(true, "GetSystemPowerStatus", MeasurementQuality.OperatingSystemReported);

            present = (sps.BatteryFlag & 128) == 0 && sps.BatteryFlag != 255;
            charging = (sps.BatteryFlag & 8) != 0;
            critical = (sps.BatteryFlag & 4) != 0;
            discharging = isAc.IsAvailable && !isAc.Value && present;

            if (sps.BatteryLifePercent <= 100)
            {
                percent = Measurement<int>.Ok(sps.BatteryLifePercent, "GetSystemPowerStatus", MeasurementQuality.OperatingSystemReported, "%");
            }

            if (sps.BatteryLifeTime != uint.MaxValue && sps.BatteryLifeTime > 0 && isAc.IsAvailable && !isAc.Value)
            {
                runtimeMin = Measurement<int>.Ok((int)(sps.BatteryLifeTime / 60), "GetSystemPowerStatus", MeasurementQuality.Estimated, "min");
            }
        }

        Measurement<int> voltageMv = Measurement<int>.Unavailable("BatteryIOCTL", "mV");
        Measurement<long> rateMw = Measurement<long>.Unavailable("BatteryIOCTL", "mW");
        Measurement<uint> currentMwh = Measurement<uint>.Unavailable("BatteryIOCTL", "mWh");
        Measurement<uint> fullMwh = Measurement<uint>.Unavailable("BatteryIOCTL", "mWh");
        Measurement<uint> designMwh = Measurement<uint>.Unavailable("BatteryIOCTL", "mWh");
        Measurement<double> healthPct = Measurement<double>.Unavailable("BatteryIOCTL", "%");
        bool relativeUnits = false;

        TryReadBatteryIoctl(ref present, ref charging, ref discharging, ref critical, ref isAc,
            ref voltageMv, ref rateMw, ref currentMwh, ref fullMwh, ref designMwh, ref healthPct, ref relativeUnits, ref percent);

        // Always read lightweight SystemBatteryState too:
        // 1) Supplies fallback capacity/rate if BatteryIOCTL handle was denied.
        // 2) Exposes Windows' Discharging flag, which catches Razer Blade 16's ACPI quirk on 60W USB-C
        //    where BatteryIOCTL reports positive unsigned mW + Charging=1 while the battery is draining.
        bool? ntCharging = null;
        bool? ntDischarging = null;
        if (!relativeUnits)
        {
            TryReadNtBatteryState(ref present, ref charging, ref discharging, ref isAc,
                ref rateMw, ref currentMwh, ref fullMwh, ref percent, ref runtimeMin,
                out ntCharging, out ntDischarging);
        }

        double trendSeconds = 0;
        long? capacityDeltaMwh = currentMwh.IsAvailable && !relativeUnits && isAc.IsAvailable
            ? RecordAndMeasureCapacityDelta(DateTimeOffset.UtcNow, currentMwh.Value, isAc.Value, out trendSeconds)
            : null;

        if (rateMw.IsAvailable && rateMw.Value == 0 && trendSeconds >= 15 &&
            capacityDeltaMwh is <= -2 or >= 2)
        {
            rateMw = Measurement<long>.Ok((long)Math.Round(capacityDeltaMwh.Value * 3600.0 / trendSeconds),
                "Capacity trend", MeasurementQuality.Estimated, "mW");
        }

        if (rateMw.IsAvailable)
        {
            var (signedMw, resolvedCharging, resolvedDischarging, corrected) = BatteryRateSignResolver.Resolve(
                rawRateMw: rateMw.Value,
                isOnAcPower: isAc.IsAvailable ? isAc.Value : null,
                ioctlCharging: charging,
                ioctlDischarging: discharging,
                ntCharging: ntCharging,
                ntDischarging: ntDischarging,
                observedCapacityDeltaMwh: capacityDeltaMwh);

            charging = resolvedCharging;
            discharging = resolvedDischarging;
            if (corrected || signedMw != rateMw.Value)
            {
                rateMw = Measurement<long>.Ok(
                    signedMw,
                    corrected ? $"{rateMw.Source} (sign-verified)" : rateMw.Source,
                    rateMw.Quality,
                    "mW");
            }
        }

        return new BatterySnapshot(
            isAc, percent, voltageMv, rateMw, currentMwh, fullMwh, designMwh,
            healthPct, runtimeMin, charging, discharging, critical, present, relativeUnits,
            HasCapacityTrend: capacityDeltaMwh is <= -2 or >= 2 ||
                (capacityDeltaMwh == 0 && rateMw.IsAvailable && rateMw.Value == 0))
        {
            AwaitingAcDirection = true
        };
    }

    private long? RecordAndMeasureCapacityDelta(DateTimeOffset nowUtc, uint currentMwh, bool ac, out double seconds)
    {
        seconds = 0;
        lock (_historyLock)
        {
            if (_lastAc != ac) _capacityHistory.Clear();
            _lastAc = ac;
            // Keep a rolling 90-second mWh history so coarse 10–15 mWh fuel gauges confirm light AC trickle cleanly (reset on backward clock jump).
            if (_capacityHistory.Count > 0 && nowUtc < _capacityHistory.Last().TimestampUtc)
            {
                _capacityHistory.Clear();
            }

            _capacityHistory.Enqueue((nowUtc, currentMwh));
            while (_capacityHistory.Count > 0 && (nowUtc - _capacityHistory.Peek().TimestampUtc) > TimeSpan.FromSeconds(90))
            {
                _capacityHistory.Dequeue();
            }

            if (_capacityHistory.Count < 2)
            {
                return null;
            }

            var oldest = _capacityHistory.Peek();
            if ((nowUtc - oldest.TimestampUtc) < TimeSpan.FromSeconds(3))
            {
                return null;
            }

            seconds = (nowUtc - oldest.TimestampUtc).TotalSeconds;
            return (long)currentMwh - (long)oldest.CapacityMwh;
        }
    }

    private static void TryReadNtBatteryState(
        ref bool present,
        ref bool charging,
        ref bool discharging,
        ref Measurement<bool> isAc,
        ref Measurement<long> rateMw,
        ref Measurement<uint> currentMwh,
        ref Measurement<uint> fullMwh,
        ref Measurement<int> percent,
        ref Measurement<int> runtimeMin,
        out bool? ntCharging,
        out bool? ntDischarging)
    {
        ntCharging = null;
        ntDischarging = null;
        try
        {
            int status = CallNtPowerInformation(
                InformationLevelSystemBatteryState,
                IntPtr.Zero,
                0,
                out SystemBatteryState state,
                (uint)Marshal.SizeOf<SystemBatteryState>());

            if (status != 0)
            {
                return;
            }

            ntCharging = state.Charging != 0;
            ntDischarging = state.Discharging != 0;

            if (!present) present = state.BatteryPresent != 0;
            if (!charging && !discharging)
            {
                charging = state.Charging != 0;
                discharging = state.Discharging != 0;
            }
            if (!isAc.IsAvailable)
            {
                isAc = Measurement<bool>.Ok(state.AcOnLine != 0, "SystemBatteryState", MeasurementQuality.OperatingSystemReported);
            }

            if (state.MaxCapacity > 0 && state.MaxCapacity != BatteryUnknownCapacity && !fullMwh.IsAvailable)
            {
                fullMwh = Measurement<uint>.Ok(state.MaxCapacity, "SystemBatteryState", MeasurementQuality.FirmwareReported, "mWh");
            }
            if (state.RemainingCapacity != BatteryUnknownCapacity && !currentMwh.IsAvailable)
            {
                currentMwh = Measurement<uint>.Ok(state.RemainingCapacity, "SystemBatteryState", MeasurementQuality.FirmwareReported, "mWh");
            }
            if (!percent.IsAvailable && state.MaxCapacity > 0 && state.RemainingCapacity != BatteryUnknownCapacity)
            {
                int pct = (int)Math.Clamp(Math.Round((state.RemainingCapacity / (double)state.MaxCapacity) * 100.0), 0, 100);
                percent = Measurement<int>.Ok(pct, "SystemBatteryState", MeasurementQuality.Estimated, "%");
            }
            if (state.Rate != BatteryUnknownRate && !rateMw.IsAvailable)
            {
                rateMw = Measurement<long>.Ok(state.Rate, "SystemBatteryState", MeasurementQuality.FirmwareReported, "mW");
            }
            if (discharging && state.EstimatedTime != uint.MaxValue && state.EstimatedTime > 0 && !runtimeMin.IsAvailable)
            {
                runtimeMin = Measurement<int>.Ok((int)(state.EstimatedTime / 60), "SystemBatteryState", MeasurementQuality.Estimated, "min");
            }
        }
        catch
        {
            // Keep existing fallback values.
        }
    }

    private void TryReadBatteryIoctl(
        ref bool present,
        ref bool charging,
        ref bool discharging,
        ref bool critical,
        ref Measurement<bool> isAc,
        ref Measurement<int> voltageMv,
        ref Measurement<long> rateMw,
        ref Measurement<uint> currentMwh,
        ref Measurement<uint> fullMwh,
        ref Measurement<uint> designMwh,
        ref Measurement<double> healthPct,
        ref bool relativeUnits,
        ref Measurement<int> percent)
    {
        string? devicePath = GetOrDiscoverBatteryDevicePath();
        if (string.IsNullOrEmpty(devicePath))
        {
            return;
        }

        SafeFileHandle handle = OpenBatteryHandle(devicePath);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            // Device path may have gone stale across sleep/resume — re-discover once.
            lock (_deviceCacheLock) { _cachedDevicePath = null; }
            devicePath = GetOrDiscoverBatteryDevicePath();
            if (string.IsNullOrEmpty(devicePath))
            {
                return;
            }
            handle = OpenBatteryHandle(devicePath);
        }

        using (handle)
        {
            if (handle.IsInvalid)
            {
                return;
            }

            try
            {
            uint waitTimeout = 0;
            if (!DeviceIoControl(handle, IoctlBatteryQueryTag, ref waitTimeout, sizeof(uint), out uint tag, sizeof(uint), out _, IntPtr.Zero) || tag == 0)
            {
                return;
            }

            present = true;
            // Require IOCTL_BATTERY_QUERY_INFORMATION to explicitly confirm non-relative mWh/mW units
            // before emitting capacity or signed power rate from IOCTL_BATTERY_QUERY_STATUS (F18).
            bool unitsVerifiedNonRelative = false;
            var qInfo = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 0 };
            if (DeviceIoControl(handle, IoctlBatteryQueryInformation, ref qInfo, (uint)Marshal.SizeOf<BatteryQueryInformation>(),
                out BatteryInformation info, (uint)Marshal.SizeOf<BatteryInformation>(), out _, IntPtr.Zero))
            {
                relativeUnits = (info.Capabilities & BatteryCapacityRelative) != 0;
                unitsVerifiedNonRelative = !relativeUnits;
                if (unitsVerifiedNonRelative)
                {
                    if (info.DesignedCapacity > 0 && info.DesignedCapacity != BatteryUnknownCapacity)
                    {
                        designMwh = Measurement<uint>.Ok(info.DesignedCapacity, "BatteryIOCTL", MeasurementQuality.FirmwareReported, "mWh");
                    }
                    if (info.FullChargedCapacity > 0 && info.FullChargedCapacity != BatteryUnknownCapacity)
                    {
                        fullMwh = Measurement<uint>.Ok(info.FullChargedCapacity, "BatteryIOCTL", MeasurementQuality.FirmwareReported, "mWh");
                    }
                    if (designMwh.IsAvailable && designMwh.Value > 0 && fullMwh.IsAvailable && fullMwh.Value > 0)
                    {
                        double health = Math.Round((fullMwh.Value / (double)designMwh.Value) * 100.0, 1);
                        healthPct = Measurement<double>.Ok(Math.Clamp(health, 0.0, 150.0), "BatteryIOCTL", MeasurementQuality.Estimated, "%");
                    }
                }
            }

            var waitStatus = new BatteryWaitStatus { BatteryTag = tag };
                if (DeviceIoControl(handle, IoctlBatteryQueryStatus, ref waitStatus, (uint)Marshal.SizeOf<BatteryWaitStatus>(),
                    out BatteryStatus status, (uint)Marshal.SizeOf<BatteryStatus>(), out _, IntPtr.Zero))
                {
                    charging = (status.PowerState & BatteryCharging) != 0;
                    discharging = (status.PowerState & BatteryDischarging) != 0;
                    critical = (status.PowerState & BatteryCritical) != 0;
                    isAc = Measurement<bool>.Ok((status.PowerState & BatteryPowerOnline) != 0, "BatteryIOCTL", MeasurementQuality.OperatingSystemReported);

                    if (unitsVerifiedNonRelative && status.Capacity != BatteryUnknownCapacity)
                    {
                        currentMwh = Measurement<uint>.Ok(status.Capacity, "BatteryIOCTL", MeasurementQuality.FirmwareReported, "mWh");
                        if (!percent.IsAvailable && fullMwh.IsAvailable && fullMwh.Value > 0)
                        {
                            int pct = (int)Math.Clamp(Math.Round((status.Capacity / (double)fullMwh.Value) * 100.0), 0, 100);
                            percent = Measurement<int>.Ok(pct, "BatteryIOCTL", MeasurementQuality.Estimated, "%");
                        }
                    }

                    if (status.Voltage != BatteryUnknownVoltage && status.Voltage > 0)
                    {
                        voltageMv = Measurement<int>.Ok((int)status.Voltage, "BatteryIOCTL", MeasurementQuality.FirmwareReported, "mV");
                    }

                    if (status.Rate != BatteryUnknownRate && unitsVerifiedNonRelative)
                    {
                        // Signed value: positive = charging, negative = discharging.
                        rateMw = Measurement<long>.Ok(status.Rate, "BatteryIOCTL", MeasurementQuality.FirmwareReported, "mW");
                    }
                }
            }
            catch
            {
                // Keep GetSystemPowerStatus fallback intact.
            }
        }
    }

    private static SafeFileHandle OpenBatteryHandle(string devicePath)
    {
        // Prefer read-only handle first; fall back to Microsoft's documented GenericRead|GenericWrite
        // only if the battery class driver refuses read-only open.
        SafeFileHandle handle = CreateFile(
            devicePath,
            GenericRead,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            handle = CreateFile(
                devicePath,
                GenericRead | GenericWrite,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                0,
                IntPtr.Zero);
        }

        return handle;
    }

    private string? GetOrDiscoverBatteryDevicePath()
    {
        lock (_deviceCacheLock)
        {
            if (!string.IsNullOrEmpty(_cachedDevicePath))
            {
                return _cachedDevicePath;
            }
        }

        Guid guid = GuidDeviceBattery;
        IntPtr devInfo = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == new IntPtr(-1) || devInfo == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var ifaceData = new SpDeviceInterfaceData
            {
                cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>(),
            };

            if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref guid, 0, ref ifaceData))
            {
                return null;
            }

            // On multi-battery systems (e.g., dual-pack laptops), skip single-pack IOCTL so we never mix
            // battery 0 capacity/rate with OS-aggregated SystemBatteryState (F18).
            var secondIface = new SpDeviceInterfaceData
            {
                cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>(),
            };
            if (SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref guid, 1, ref secondIface))
            {
                return null;
            }

            SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
            if (reqSize == 0 || reqSize > 4096)
            {
                return null;
            }

            IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
            try
            {
                // On x64 Windows, SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize must be 8.
                Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref ifaceData, detailBuf, reqSize, out _, IntPtr.Zero))
                {
                    return null;
                }

                string? path = Marshal.PtrToStringUni(detailBuf + 4);
                if (!string.IsNullOrEmpty(path))
                {
                    lock (_deviceCacheLock)
                    {
                        _cachedDevicePath = path;
                    }
                }
                return path;
            }
            finally
            {
                Marshal.FreeHGlobal(detailBuf);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
    }
}
