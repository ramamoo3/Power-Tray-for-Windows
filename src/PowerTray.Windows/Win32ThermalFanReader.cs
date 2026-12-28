using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Thermal, fan tachometer, and opt-in audited OEM control provider for verified
/// Razer Blade 16 (2023, PID 0x029F) over standard-user USB HID Feature Reports.
///
/// Primary read-only telemetry:
///   0x0d85 EC CPU/GPU temp, 0x0d88 Fan 1/2 actual RPM, 0x0d82 OEM Auto/Manual &amp; Perf mode,
///   0x078c adapter class, 0x0d81 manual setpoint.
/// The only supported changes are Auto or manual fan mode, built-in presets
/// and a bounded RPM request. No battery, lighting or custom performance writes.
///   - ZERO kernel drivers (no WinRing0/PawnIO), ZERO admin privileges.
///   - ZERO undervolting, overclocking, voltage control, or BIOS/EC flashing.
///   - ZERO discrete GPU wake (never loads NVML/D3D).
///
/// Fallback (when EC HID is unavailable or disabled):
///   Documented Windows PDH ACPI Thermal Zones (\Thermal Zone Information(*)\High Precision Temperature).
/// </summary>
public sealed partial class Win32ThermalFanReader : IThermalFanReader, IRazerOemControlBackend
{
    private static readonly Guid HidInterfaceGuid = new("4D1E55B2-F16F-11CF-88CB-001111000030");
    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const uint FileShareRead = 0x01;
    private const uint FileShareWrite = 0x02;
    private const uint OpenExisting = 3;
    private const int HidpStatusSuccess = 0x00110000;
    private const uint PdhFmtDouble = 0x00000200;

    private readonly object _lock = new();
    private Mutex? _ecBusMutex;
    private SafeFileHandle? _hidHandle;
    private bool _hidOpenAttempted;
    private int _consecutiveFailures;
    private bool _wasDisconnected;
    private DateTimeOffset _backoffUntilUtc = DateTimeOffset.MinValue;

    /// <summary>
    /// Raised (outside internal locks) when the verified 0x029F HID interface successfully recovers
    /// after a prior disconnect/error so the fan coordinator can retry RecoveryPending immediately (F02).
    /// </summary>
    public event Action? DeviceReconnected;
    private DateTimeOffset _lastSampleUtc = DateTimeOffset.MinValue;
    private ThermalFanSnapshot? _lastCachedSnapshot;
    private int? _prevFan1;
    private int? _prevFan2;
    private string? _cachedChargerKind;
    private int? _cachedChargerWatts;
    private byte? _cachedChargerRawCode;
    private DateTimeOffset _cachedChargerReadUtc = DateTimeOffset.MinValue;
    private bool _chargerCacheValid;
    private bool? _cachedDevicePresent;
    private DateTimeOffset _nextDiscovery;

    // Fallback Windows PDH ACPI Thermal Zone state
    private IntPtr _pdhQuery;
    private IntPtr _pdhTzRz;
    private IntPtr _pdhTz00;
    private bool _pdhInitialized;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HiddAttributes
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public uint Padding;
        public double DoubleValue;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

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

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HiddAttributes attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

    // Used ONLY by SendReadOnlyQuery() (0x8x GET allowlist) and TrySendAuditedWrite() (SafeCore-gated allowlist).
    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    /// <summary>
    /// Invalidates cached charger rating (called on AC/USB-C plug/unplug events so 0x078c is re-queried).
    /// </summary>
    public void InvalidateChargerCache()
    {
        lock (_lock)
        {
            _chargerCacheValid = false;
            _lastSampleUtc = DateTimeOffset.MinValue;
        }
    }

    public bool IsVerifiedBlade16Available
    {
        get
        {
            if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(80))) return false;
            try
            {
                if (_disposed) return false;
                if (_hidHandle is { IsInvalid: false, IsClosed: false }) return true;
                if (_cachedDevicePresent != true && DateTimeOffset.UtcNow >= _nextDiscovery)
                {
                    _cachedDevicePresent = EnumerateVerifiedBlade16Interfaces().Count > 0;
                    _nextDiscovery = DateTimeOffset.UtcNow.AddSeconds(3);
                }
                return _cachedDevicePresent == true;
            }
            finally { Monitor.Exit(_lock); }
        }
    }

    /// <summary>
    /// Closes the USB HID handle cleanly before Modern Standby / sleep so resume always opens a fresh handle.
    /// </summary>
    public void Suspend()
    {
        lock (_lock)
        {
            CloseHidHandle();
            _hidOpenAttempted = false;
            _consecutiveFailures = 0;
            _backoffUntilUtc = DateTimeOffset.MinValue;
            _lastSampleUtc = DateTimeOffset.MinValue;
            _lastCachedSnapshot = null;
            _chargerCacheValid = false;
            _cachedDevicePresent = null;
        }
    }

    /// <summary>
    /// Lightweight single 0x0d85 EC temperature read used while minimized in the tray
    /// whenever manual fan mode is active so the thermal watchdog always sees live temperatures.
    /// Uses bounded Monitor.TryEnter (400 ms) so competing operations never stall watchdog deadline evaluation,
    /// closes stale HID handles on failure, and fires DeviceReconnected upon recovery (F02).
    /// </summary>
    public ThermalFanSnapshot ReadWatchdogTemperaturesOnly(bool allowEcHid)
    {
        if (!allowEcHid)
        {
            return ThermalFanSnapshot.Empty("EC sensors disabled.");
        }

        bool lockTaken = false;
        bool fireReconnected = false;
        try
        {
            lockTaken = Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400));
            if (!lockTaken)
            {
                return ThermalFanSnapshot.Empty("EC lock busy; retrying watchdog sample.");
            }

            if (_disposed)
            {
                return ThermalFanSnapshot.Empty("Thermal reader closed.");
            }

            bool busBusy = false;
            if (EnsureHidControlHandle() &&
                TrySendReadOnlyQuery(RazerReadOnlyCommand.GetEcTemperatures, new byte[] { 0, 0, 0 }, out byte[] tempArgs, out busBusy) &&
                RazerEcProtocol.TryParseEcTemperatures(tempArgs, out int? cpuC, out int? gpuC))
            {
                _consecutiveFailures = 0;
                if (_wasDisconnected)
                {
                    _wasDisconnected = false;
                    fireReconnected = true;
                }

                DateTimeOffset now = DateTimeOffset.UtcNow;
                // Only attach cached charger reading when fresh (<= 45 s) so stale charger class never leaks into governor (F10).
                bool chargerFresh = _chargerCacheValid && (now - _cachedChargerReadUtc) <= TimeSpan.FromSeconds(45);
                return ThermalFanSnapshot.Empty("Watchdog background temperature sample.") with
                {
                    CpuTempC = cpuC.HasValue
                        ? Measurement<int>.Ok(cpuC.Value, "Razer EC (CPU-side)", MeasurementQuality.FirmwareReported, "°C")
                        : Measurement<int>.Unavailable("Razer EC (CPU-side)", "°C"),
                    GpuTempC = gpuC.HasValue
                        ? Measurement<int>.Ok(gpuC.Value, "Razer EC (GPU)", MeasurementQuality.FirmwareReported, "°C")
                        : Measurement<int>.Unavailable("Razer EC (GPU)", "°C"),
                    EcChargerWatts = chargerFresh && _cachedChargerWatts.HasValue
                        ? Measurement<int>.Ok(_cachedChargerWatts.Value, "Razer EC", MeasurementQuality.FirmwareReported, "W", _cachedChargerReadUtc)
                        : Measurement<int>.Unavailable("Razer EC", "W"),
                    EcChargerKind = chargerFresh ? _cachedChargerKind : null,
                    EcChargerRawCode = chargerFresh ? _cachedChargerRawCode : null,
                    IsVerifiedBlade16Hid = true,
                };
            }

            // Close stale handle on non-busy I/O failure so the next 1 s tick cleanly re-enumerates (F02).
            if (!busBusy)
            {
                CloseHidHandle();
                _wasDisconnected = true;
                RegisterFailure(DateTimeOffset.UtcNow);
            }
            return ThermalFanSnapshot.Empty(busBusy ? "EC bus busy; retrying watchdog sample." : "Watchdog EC temperature query failed.");
        }
        finally
        {
            if (lockTaken)
            {
                Monitor.Exit(_lock);
            }
            if (fireReconnected)
            {
                try { DeviceReconnected?.Invoke(); } catch { }
            }
        }
    }

    /// <summary>
    /// Ultra-low-overhead background reader used when Power Tray is minimized to the tray.
    /// Returns cached charger rating with ZERO USB HID traffic; only sends a single 0x078c GET
    /// when charger state has not yet been read or after a power-source change event, and skips
    /// 0x078c completely while USB-C PD negotiation is settling.
    /// </summary>
    public ThermalFanSnapshot ReadChargerOnlyCached(bool allowEcHid, bool skipChargerQuery = false)
    {
        if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400)))
        {
            return ThermalFanSnapshot.Empty("EC lock busy; skipping background charger refresh.");
        }
        try
        {
            if (_disposed || !allowEcHid)
            {
                return ThermalFanSnapshot.Empty(allowEcHid ? "Thermal reader closed." : "Read-only EC sensors disabled.");
            }

            if (skipChargerQuery)
            {
                return ThermalFanSnapshot.Empty("AC plug-in settling — waiting before querying EC charger class.");
            }

            // Refresh 0x078c periodically (every 15s) even without a Windows AC plug event to catch cable swaps.
            DateTimeOffset now = DateTimeOffset.UtcNow;
            bool chargerExpired = !_chargerCacheValid || (now - _cachedChargerReadUtc) >= TimeSpan.FromSeconds(15);
            if (chargerExpired && now >= _backoffUntilUtc)
            {
                if (EnsureHidControlHandle() &&
                    TrySendReadOnlyQuery(RazerReadOnlyCommand.GetPowerSource, new byte[] { 0, 0 }, out byte[] pwrArgs))
                {
                    (_cachedChargerKind, _cachedChargerWatts, _cachedChargerRawCode) = RazerEcProtocol.ParsePowerSourceDetailed(pwrArgs);
                    _cachedChargerReadUtc = now;
                    _chargerCacheValid = true;
                    _consecutiveFailures = 0;
                }
                else
                {
                    RegisterFailure(now);
                }
            }

            if (_chargerCacheValid && (_cachedChargerWatts.HasValue || _cachedChargerRawCode.HasValue))
            {
                return ThermalFanSnapshot.Empty("Background tray mode (thermal/fan polling paused while UI hidden).") with
                {
                    EcChargerWatts = _cachedChargerWatts.HasValue
                        ? Measurement<int>.Ok(_cachedChargerWatts.Value, "Razer EC", MeasurementQuality.FirmwareReported, "W", _cachedChargerReadUtc)
                        : Measurement<int>.Unavailable("Razer EC", "W"),
                    EcChargerKind = _cachedChargerKind,
                    EcChargerRawCode = _cachedChargerRawCode,
                };
            }

            return ThermalFanSnapshot.Empty("Background tray mode (thermal/fan polling paused while UI hidden).");
        }
        finally { Monitor.Exit(_lock); }
    }

    public ThermalFanSnapshot ReadThermalAndFans(bool allowEcHid) =>
        ReadThermalAndFans(allowEcHid, requireFresh: false, skipChargerQuery: false);

    internal ThermalFanSnapshot ReadThermalAndFans(bool allowEcHid, bool requireFresh, bool skipChargerQuery = false)
    {
        if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400)))
        {
            return ThermalFanSnapshot.Empty("EC lock busy; skipping thermal sample.");
        }
        try
        {
            if (_disposed)
            {
                return ThermalFanSnapshot.Empty("Thermal reader closed.");
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;

            // Gentle 1.5s rate limit so rapid UI show/hide events never hammer the HID EC bus.
            if (!requireFresh && !skipChargerQuery && allowEcHid && _lastCachedSnapshot is not null && now >= _lastSampleUtc && (now - _lastSampleUtc) < TimeSpan.FromMilliseconds(1500))
            {
                return _lastCachedSnapshot;
            }

            if (allowEcHid && now >= _backoffUntilUtc)
            {
                ThermalFanSnapshot? ec = TryReadRazerEcReadOnly(now, skipChargerQuery);
                if (ec is not null)
                {
                    _consecutiveFailures = 0;
                    if (!skipChargerQuery)
                    {
                        _lastCachedSnapshot = ec;
                        _lastSampleUtc = now;
                    }
                    return ec;
                }
            }

            // Fallback: read-only Windows ACPI Thermal Zone (never writes anything, zero HID traffic).
            ThermalFanSnapshot fallback = ReadAcpiThermalFallback(allowEcHid);
            if (!skipChargerQuery)
            {
                _lastCachedSnapshot = fallback;
                _lastSampleUtc = now;
            }
            return fallback;
        }
        finally { Monitor.Exit(_lock); }
    }

    private ThermalFanSnapshot? TryReadRazerEcReadOnly(DateTimeOffset now, bool skipChargerQuery)
    {
        if (!EnsureHidControlHandle())
        {
            RegisterFailure(now);
            return null;
        }

        // 1. Read EC CPU & GPU temperatures (0x0d85) — zero discrete GPU wake.
        int? cpuTemp = null;
        int? gpuTemp = null;
        bool anySuccess = false;
        bool anyBusBusy = false;

        if (TrySendReadOnlyQuery(RazerReadOnlyCommand.GetEcTemperatures, new byte[] { 0, 0, 0 }, out byte[] tempArgs, out bool tempBusy))
        {
            if (RazerEcProtocol.TryParseEcTemperatures(tempArgs, out int? c, out int? g))
            {
                cpuTemp = c;
                gpuTemp = g;
                anySuccess = true;
            }
        }
        anyBusBusy |= tempBusy;

        // 2. Read actual fan tachometers (0x0d88) for Zone 1 (CPU fan) and Zone 2 (GPU fan).
        int? rawFan1 = ReadSingleFanRpm(1);
        int? rawFan2 = ReadSingleFanRpm(2);
        if (rawFan1.HasValue || rawFan2.HasValue)
        {
            anySuccess = true;
        }

        var (fan1, fan2) = RazerEcProtocol.FilterTransientFanGlitch(rawFan1, rawFan2, _prevFan1, _prevFan2);
        if (fan1.HasValue) _prevFan1 = fan1;
        if (fan2.HasValue) _prevFan2 = fan2;

        // 3. Read OEM Perf & Fan Mode (0x0d82, zone 1) — strictly informational, validating zone byte == 1 (F01).
        string? oemPerf = null;
        string? oemFanMode = null;
        if (TryReadDualZonePerfAndFanMode(out var zones) && zones is not null)
        {
            if (string.Equals(zones.Zone1PerfMode, zones.Zone2PerfMode, StringComparison.OrdinalIgnoreCase))
                oemPerf = zones.Zone1PerfMode;
            if (zones.BothZonesConfirmedAuto) oemFanMode = "Auto";
            else if (zones.Zone1FanMode == "Manual" && zones.Zone2FanMode == "Manual") oemFanMode = "Manual";
            else oemFanMode = "Mixed";
            anySuccess = true;
        }

        // 4. Read EC Charger / Power Source rating (0x078c) — strictly informational firmware class.
        // Skipped during the brief AC plug-in settle window so Power Tray does not query 0x078c
        // mid-USB-C-PD handshake before the charger class settles.
        string? chargerKind = null;
        int? chargerWatts = null;
        byte? chargerRawCode = null;
        if (!skipChargerQuery)
        {
            if (TrySendReadOnlyQuery(RazerReadOnlyCommand.GetPowerSource, new byte[] { 0, 0 }, out byte[] pwrArgs, out bool pwrBusy))
            {
                (chargerKind, chargerWatts, chargerRawCode) = RazerEcProtocol.ParsePowerSourceDetailed(pwrArgs);
                _cachedChargerKind = chargerKind;
                _cachedChargerWatts = chargerWatts;
                _cachedChargerRawCode = chargerRawCode;
                _cachedChargerReadUtc = now;
                _chargerCacheValid = true;
                anySuccess = true;
            }
            anyBusBusy |= pwrBusy;
        }

        // 5. Read Zone 2 manual fan setpoint (0x0d81) whenever EC reports Manual mode.
        int? fanSetpoint = null;
        if (string.Equals(oemFanMode, "Manual", StringComparison.OrdinalIgnoreCase) &&
            TrySendReadOnlyQuery(RazerReadOnlyCommand.GetFanSetpoint, new byte[] { 0, 2, 0 }, out byte[] spArgs) &&
            RazerEcProtocol.TryParseFanSetpointRpm(spArgs, expectedZone: 2, out int parsedSp))
        {
            fanSetpoint = parsedSp;
        }


        if (!anySuccess)
        {
            // Keep the HID handle open and skip the 30 s UI backoff when another caller briefly held the EC bus mutex.
            if (!anyBusBusy)
            {
                CloseHidHandle();
                _wasDisconnected = true;
                RegisterFailure(now);
            }
            return null;
        }

        if (_wasDisconnected)
        {
            _wasDisconnected = false;
            Task.Run(() => { try { DeviceReconnected?.Invoke(); } catch { } });
        }

        _cachedDevicePresent = true;
        return new ThermalFanSnapshot(
            CpuTempC: cpuTemp.HasValue
                ? Measurement<int>.Ok(cpuTemp.Value, "Razer EC (CPU-side)", MeasurementQuality.FirmwareReported, "°C")
                : Measurement<int>.Unavailable("Razer EC (CPU-side)", "°C"),
            GpuTempC: gpuTemp.HasValue
                ? Measurement<int>.Ok(gpuTemp.Value, "Razer EC (GPU)", MeasurementQuality.FirmwareReported, "°C")
                : Measurement<int>.Unavailable("Razer EC (GPU)", "°C"),
            Fan1Rpm: fan1.HasValue
                ? Measurement<int>.Ok(fan1.Value, "Razer EC Tach (Fan 1)", MeasurementQuality.FirmwareReported, "RPM")
                : Measurement<int>.Unavailable("Razer EC Tach (Fan 1)", "RPM"),
            Fan2Rpm: fan2.HasValue
                ? Measurement<int>.Ok(fan2.Value, "Razer EC Tach (Fan 2)", MeasurementQuality.FirmwareReported, "RPM")
                : Measurement<int>.Unavailable("Razer EC Tach (Fan 2)", "RPM"),
            EcFanMode: oemFanMode is not null
                ? Measurement<string>.Ok(oemFanMode, "Razer EC", MeasurementQuality.FirmwareReported)
                : Measurement<string>.Unavailable("Razer EC"),
            EcPerfMode: oemPerf is not null
                ? Measurement<string>.Ok(oemPerf, "Razer EC", MeasurementQuality.FirmwareReported)
                : Measurement<string>.Unavailable("Razer EC"),
            EcChargerWatts: chargerWatts.HasValue
                ? Measurement<int>.Ok(chargerWatts.Value, "Razer EC", MeasurementQuality.FirmwareReported, "W", _cachedChargerReadUtc)
                : Measurement<int>.Unavailable("Razer EC", "W"),
            EcChargerKind: chargerKind,
            StatusNote: "Razer Blade 16 EC telemetry (0x029F). Actual fan speeds may differ from the requested target.",
            EcFanSetpointRpm: fanSetpoint.HasValue
                ? Measurement<int>.Ok(fanSetpoint.Value, "Razer EC Setpoint (Zone 2)", MeasurementQuality.FirmwareReported, "RPM")
                : Measurement<int>.Unavailable("Razer EC Setpoint", "RPM"),
            IsVerifiedBlade16Hid: true,
            EcChargerRawCode: chargerRawCode);
    }

    private void InvalidateSnapshotCache()
    {
        _lastSampleUtc = DateTimeOffset.MinValue;
        _lastCachedSnapshot = null;
    }

    private int? ReadSingleFanRpm(byte zone)
    {
        if (!TrySendReadOnlyQuery(RazerReadOnlyCommand.GetFanActualRpm, new byte[] { 0, zone, 0 }, out byte[] args))
        {
            return null;
        }
        return RazerEcProtocol.TryParseFanActualRpm(args, zone, out int rpm) ? rpm : null;
    }

    private bool EnsureHidControlHandle()
    {
        if (_hidHandle is { IsInvalid: false, IsClosed: false })
        {
            return true;
        }

        _hidOpenAttempted = true;
        var candidates = EnumerateVerifiedBlade16Interfaces();
        if (candidates.Count == 0)
        {
            return false;
        }

        foreach (var cand in candidates)
        {
            // On Windows, Razer's 91-byte Feature Report collection (e.g. MI_02 Usage 0x0002)
            // is held exclusively by mouhid/kbdhid for GENERIC_READ|GENERIC_WRITE, returning ERROR_ACCESS_DENIED (5).
            // Matching hidapi's Windows behavior, opening with dwDesiredAccess = 0 permits HidD_SetFeature/HidD_GetFeature
            // as a standard user with zero elevation and zero interference with input drivers.
            SafeFileHandle handle = CreateFile(
                cand.Path,
                0,
                FileShareRead | FileShareWrite,
                IntPtr.Zero,
                OpenExisting,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }

            // Confirm the control interface using side-effect-free GET 0x0084 probe (and drain reply).
            if (TryProbeControlInterface(handle))
            {
                _hidHandle = handle;
                return true;
            }

            handle.Dispose();
        }

        return false;
    }

    private List<(string Path, ushort UsagePage, bool IsMi00)> EnumerateVerifiedBlade16Interfaces()
    {
        var list = new List<(string Path, ushort UsagePage, bool IsMi00)>();
        Guid hidGuid = HidInterfaceGuid;
        IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
        {
            return list;
        }

        try
        {
            for (uint index = 0; ; index++)
            {
                var iface = new SpDeviceInterfaceData { cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref iface))
                {
                    break;
                }

                SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize == 0 || reqSize > 4096) continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref iface, detailBuf, reqSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    string? path = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4));
                    if (string.IsNullOrWhiteSpace(path)) continue;

                    // Fast string pre-filter for verified Blade 16 (2023) VID/PID before opening any handle.
                    if (!path.Contains("vid_1532", StringComparison.OrdinalIgnoreCase) ||
                        !path.Contains("pid_029f", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Query HID attributes & feature report length with access = 0 (metadata-only open).
                    using SafeFileHandle meta = CreateFile(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                    if (meta.IsInvalid) continue;

                    var attr = new HiddAttributes { Size = (uint)Marshal.SizeOf<HiddAttributes>() };
                    if (!HidD_GetAttributes(meta, ref attr) ||
                        attr.VendorID != RazerEcProtocol.RazerVendorId ||
                        attr.ProductID != RazerEcProtocol.Blade162023ProductId)
                    {
                        continue;
                    }

                    ushort usagePage = 0;
                    int featureLen = 0;
                    if (HidD_GetPreparsedData(meta, out IntPtr ppd))
                    {
                        try
                        {
                            if (HidP_GetCaps(ppd, out HidpCaps caps) == HidpStatusSuccess)
                            {
                                usagePage = caps.UsagePage;
                                featureLen = caps.FeatureReportByteLength;
                            }
                        }
                        finally
                        {
                            HidD_FreePreparsedData(ppd);
                        }
                    }

                    // Only Razer's 91-byte control interface carries EC feature reports (keyboard interfaces reject it).
                    if (featureLen == RazerEcProtocol.HidFeatureReportSize)
                    {
                        bool isMi00 = path.Contains("mi_00", StringComparison.OrdinalIgnoreCase);
                        list.Add((path, usagePage, isMi00));
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }

        // Deterministic priority matching razer-ctl: interface 0 (MI_00) and vendor usage page 0xFF00 first.
        list.Sort((a, b) =>
        {
            int c1 = (b.IsMi00 ? 1 : 0).CompareTo(a.IsMi00 ? 1 : 0);
            if (c1 != 0) return c1;
            int c2 = (b.UsagePage == 0xFF00 ? 1 : 0).CompareTo(a.UsagePage == 0xFF00 ? 1 : 0);
            return c2 != 0 ? c2 : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        });

        return list;
    }

    private bool TryProbeControlInterface(SafeFileHandle handle)
    {
        return WithBusLock(() =>
        {
            byte[] req = RazerEcProtocol.BuildRequestReport(RazerReadOnlyCommand.GetDeviceModeProbe, new byte[] { 0, 0 });
            if (!HidD_SetFeature(handle, req, req.Length))
            {
                return false;
            }

            Thread.Sleep(2);
            var drain = new byte[RazerEcProtocol.HidFeatureReportSize];
            drain[0] = 0x00;
            _ = HidD_GetFeature(handle, drain, drain.Length);
            return true;
        });
    }

    private bool TrySendReadOnlyQuery(RazerReadOnlyCommand command, byte[] args, out byte[] responseArgs) =>
        TrySendReadOnlyQuery(command, args, out responseArgs, out _);

    private bool TrySendReadOnlyQuery(RazerReadOnlyCommand command, byte[] args, out byte[] responseArgs, out bool busBusy)
    {
        responseArgs = Array.Empty<byte>();
        busBusy = false;
        if (_hidHandle is null || _hidHandle.IsInvalid || _hidHandle.IsClosed)
        {
            return false;
        }

        // Compile-time enum + runtime GET-only guard guarantees ZERO write opcodes can ever reach HidD_SetFeature.
        byte[] req = RazerEcProtocol.BuildRequestReport(command, args);
        byte[] capturedArgs = Array.Empty<byte>();

        bool ok = WithBusLock(() =>
        {
            // Up to 2 brief attempts on EC Busy (0x01) — never retry aggressively so we never fight Synapse.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) Thread.Sleep(15);

                if (!HidD_SetFeature(_hidHandle, req, req.Length))
                {
                    return false;
                }

                Thread.Sleep(2);

                var resp = new byte[RazerEcProtocol.HidFeatureReportSize];
                resp[0] = 0x00;
                if (!HidD_GetFeature(_hidHandle, resp, resp.Length))
                {
                    return false;
                }

                if (RazerEcProtocol.TryValidateResponse(req, resp, out RazerResponseStatus st, out byte[] parsed))
                {
                    capturedArgs = parsed;
                    return true;
                }

                if (st != RazerResponseStatus.Busy)
                {
                    return false;
                }
            }
            return false;
        }, out busBusy);

        responseArgs = capturedArgs;
        return ok;
    }

    private bool TrySendAuditedWrite(RazerAuditedWriteCommand command, byte[] args, out string error, out bool writeDispatched)
    {
        error = string.Empty;
        writeDispatched = false;
        if (!RazerEcProtocol.IsCoolingWrite(command))
        {
            error = "Only fan mode, fan RPM and built-in cooling presets are supported.";
            return false;
        }

        if (_hidHandle is null || _hidHandle.IsInvalid || _hidHandle.IsClosed)
        {
            error = "Razer HID control handle is not open.";
            return false;
        }

        byte[] req;
        try
        {
            req = RazerEcProtocol.BuildAuditedWriteReport(command, args);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        string localErr = string.Empty;
        bool dispatched = false;
        bool ok = WithBusLock(() =>
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) Thread.Sleep(15);

                dispatched = true;
                if (!HidD_SetFeature(_hidHandle, req, req.Length))
                {
                    localErr = $"HidD_SetFeature failed for 0x{(ushort)command:X4} (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                Thread.Sleep(2);

                var resp = new byte[RazerEcProtocol.HidFeatureReportSize];
                resp[0] = 0x00;
                if (!HidD_GetFeature(_hidHandle, resp, resp.Length))
                {
                    localErr = $"HidD_GetFeature failed for 0x{(ushort)command:X4} (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                if (RazerEcProtocol.TryValidateResponse(req, resp, out RazerResponseStatus st, out byte[] parsed))
                {
                    if (parsed.AsSpan(0, Math.Min(args.Length, parsed.Length)).SequenceEqual(args))
                    {
                        return true;
                    }
                    localErr = $"EC reply did not echo expected args for 0x{(ushort)command:X4}.";
                    return false;
                }

                if (st != RazerResponseStatus.Busy)
                {
                    localErr = $"EC rejected 0x{(ushort)command:X4} with status {st}.";
                    return false;
                }
            }

            localErr = $"EC stayed busy for 0x{(ushort)command:X4}.";
            return false;
        });

        writeDispatched = dispatched;
        error = localErr;
        return ok;
    }

    private bool WithBusLock(Func<bool> action) => WithBusLock(action, out _);

    private bool WithBusLock(Func<bool> action, out bool busBusy)
    {
        busBusy = false;
        _ecBusMutex ??= new Mutex(initiallyOwned: false, name: "Local\\PowerTray.RazerEcHid");
        bool acquired = false;
        FileStream? crossSessionLock = null;
        try
        {
            acquired = _ecBusMutex.WaitOne(250);
            if (!acquired)
            {
                busBusy = true;
                return false;
            }
            // Pair Local\ mutex with an unprivileged cross-session file lock so multiple sessions for the same user
            // never interleave multi-packet Razer EC HID transfers (F26).
            crossSessionLock = TryAcquireEcCrossSessionLock(250, out bool fileBusy);
            if (fileBusy)
            {
                busBusy = true;
                return false;
            }
            return action();
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
            crossSessionLock = TryAcquireEcCrossSessionLock(250, out bool fileBusy);
            if (fileBusy)
            {
                busBusy = true;
                return false;
            }
            return action();
        }
        catch
        {
            return false;
        }
        finally
        {
            if (crossSessionLock is not null)
            {
                try { crossSessionLock.Dispose(); } catch { }
            }
            if (acquired)
            {
                try { _ecBusMutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static FileStream? TryAcquireEcCrossSessionLock(int timeoutMs, out bool busy)
    {
        busy = false;
        try
        {
            PowerTrayPaths.EnsureDataDirectory();
            string lockPath = Path.Combine(PowerTrayPaths.DataDirectory, ".razer-ec-hid.lock");
            long deadline = System.Diagnostics.Stopwatch.GetTimestamp() +
                (long)(timeoutMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
            while (true)
            {
                try
                {
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                    {
                        busy = true;
                        return null;
                    }
                    Thread.Sleep(15);
                }
            }
        }
        catch
        {
            // Never block emergency Auto release if data directory is temporarily unwritable.
            return null;
        }
    }

    private void RegisterFailure(DateTimeOffset now)
    {
        _consecutiveFailures++;
        if (_consecutiveFailures >= 3)
        {
            // Circuit breaker: pause EC HID retries for 30 seconds instead of hammering an unavailable bus.
            _backoffUntilUtc = now.AddSeconds(30);
            _consecutiveFailures = 0;
        }
    }

    private ThermalFanSnapshot ReadAcpiThermalFallback(bool ecWasEnabled)
    {
        int? acpiC = TryReadPdhAcpiThermalCelsius();
        string note = !ecWasEnabled
            ? "Read-only Razer EC sensors disabled in Settings (using ACPI thermal fallback where available)."
            : _hidOpenAttempted
                ? "Razer EC HID sensor interface unavailable right now; using ACPI thermal fallback."
                : "Razer EC HID backing off briefly; using ACPI thermal fallback.";

        return new ThermalFanSnapshot(
            CpuTempC: acpiC.HasValue
                ? Measurement<int>.Ok(acpiC.Value, "Windows ACPI Thermal Zone", MeasurementQuality.OperatingSystemReported, "°C")
                : Measurement<int>.Unavailable("Thermal", "°C"),
            GpuTempC: Measurement<int>.Unavailable("Razer EC (GPU)", "°C"),
            Fan1Rpm: Measurement<int>.Unavailable("Fan 1", "RPM"),
            Fan2Rpm: Measurement<int>.Unavailable("Fan 2", "RPM"),
            EcFanMode: Measurement<string>.Unavailable("Razer EC"),
            EcPerfMode: Measurement<string>.Unavailable("Razer EC"),
            EcChargerWatts: Measurement<int>.Unavailable("Razer EC", "W"),
            EcChargerKind: null,
            StatusNote: note);
    }

    private int? TryReadPdhAcpiThermalCelsius()
    {
        try
        {
            if (!_pdhInitialized)
            {
                _pdhInitialized = true;
                if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) == 0 && _pdhQuery != IntPtr.Zero)
                {
                    // Real Razer Blade 16 ACPI EC thermal zone is \_SB.PC00.LPCB.EC0.TZRZ;
                    // avoid \_TZ.TZ00 which is a static 27.9 C (3010 dK) firmware stub on RZ09-0483.
                    _ = PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(\_SB.PC00.LPCB.EC0.TZRZ)\High Precision Temperature", IntPtr.Zero, out _pdhTzRz);
                    _ = PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(\_TZ.TZRZ)\High Precision Temperature", IntPtr.Zero, out _pdhTz00);
                    if (_pdhTzRz == IntPtr.Zero && _pdhTz00 == IntPtr.Zero)
                    {
                        PdhCloseQuery(_pdhQuery);
                        _pdhQuery = IntPtr.Zero;
                    }
                }
            }

            if (_pdhQuery == IntPtr.Zero) return null;
            if (PdhCollectQueryData(_pdhQuery) != 0) return null;

            foreach (IntPtr c in new[] { _pdhTzRz, _pdhTz00 })
            {
                if (c == IntPtr.Zero) continue;
                if (PdhGetFormattedCounterValue(c, PdhFmtDouble, out _, out PdhFmtCounterValue val) == 0 &&
                    val.CStatus is 0 or 1 &&
                    double.IsFinite(val.DoubleValue) &&
                    val.DoubleValue > 2740.0)
                {
                    int celsius = (int)Math.Round((val.DoubleValue / 10.0) - 273.15);
                    if (RazerEcProtocol.IsBelievableTempC(celsius))
                    {
                        return celsius;
                    }
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private void CloseHidHandle()
    {
        if (_hidHandle is not null)
        {
            try { _hidHandle.Dispose(); } catch { }
            _hidHandle = null;
            _cachedDevicePresent = null;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CloseHidHandle();
            if (_pdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
                _pdhTzRz = IntPtr.Zero;
                _pdhTz00 = IntPtr.Zero;
            }
            if (_ecBusMutex is not null)
            {
                try { _ecBusMutex.Dispose(); } catch { }
                _ecBusMutex = null;
            }
        }
    }
}
