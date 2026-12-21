using PowerTray.Core;
using PowerTray.Governor;
using PowerTray.Platform;
using PowerTray.Safety;

namespace PowerTray.Windows;

public enum TelemetryPollScope
{
    FullUiVisible = 0,
    BackgroundMinimal = 1,
}

/// <summary>
/// Unified composition root for Power Tray's strictly standard-user Win32 backend.
/// Shared by both PowerTray.Cli and PowerTray.App.
/// </summary>
public sealed class WindowsPlatformHost : IDisposable
{
    public IClock Clock { get; } = new SystemClock();
    public Win32SystemInfoReader SystemInfo { get; } = new();
    public Win32BatteryReader Battery { get; } = new();
    public Win32CpuTelemetryReader Cpu { get; } = new();
    public Win32CpuFrequencyReader CpuFrequency { get; } = new();
    public Win32CpuPowerReader CpuPower { get; } = new();
    public Win32MemoryReader Memory { get; } = new();
    public Win32ThermalFanReader ThermalFans { get; } = new();
    public Win32GpuMonitor Gpu { get; } = new();
    public Win32GpuPreferenceStore GpuPreferences { get; } = new();
    public Win32DisplayBackend Display { get; } = new();
    public Win32PowerBackend Power { get; } = new();
    public Win32ConflictDetector Conflicts { get; } = new();
    public Win32WorkloadSignalReader Workloads { get; } = new();

    public ConfigStore ConfigStore { get; } = new();
    public SafeCore SafeCore { get; } = new();
    public RecoveryJournal Journal { get; } = new();
    public CrashGuard CrashGuard { get; } = new();
    public FingerprintCache FingerprintCache { get; } = new();
    public OemThermalWatchdog ThermalWatchdog { get; } = new();
    public SafeExecutor Executor { get; }
    public AdaptiveGovernor Governor { get; } = new();

    public WindowsPlatformHost()
    {
        // Do NOT create files/directories on construction so `probe --read-only` leaves zero disk footprint.
        Executor = new SafeExecutor(SafeCore, Journal, Power, Display, GpuPreferences, SystemInfo, ThermalFans);
    }

    public SystemInventory CollectInventory()
    {
        Gpu.InvalidateCache();
        HardwareFingerprint fp = SystemInfo.ReadFingerprint();
        return new SystemInventory(
            CapturedAtUtc: Clock.UtcNow,
            Fingerprint: fp,
            WindowsDisplayVersion: SystemInfo.ReadWindowsDisplayVersion(),
            OsArchitecture: System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            BiosReleaseDate: SystemInfo.ReadBiosReleaseDate(),
            CpuTopology: SystemInfo.ReadCpuTopology(),
            Gpus: Gpu.ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: false),
            CurrentDisplayModes: Display.GetCurrentModes(),
            AvailablePrimaryRefreshRates: Display.GetPrimaryAvailableModes(),
            RazerUsbDevices: SystemInfo.ReadRazerUsbDevices(),
            PowerSchemes: Power.ListSchemes(),
            ActivePowerSettings: Power.ReadActiveSchemeSettings(),
            Conflicts: Conflicts.DetectConflicts(),
            GpuPreferences: GpuPreferences.ReadKnownPreferences(),
            Battery: Battery.ReadBattery(),
            IsElevatedProcess: SystemInfo.IsProcessElevated());
    }

    private long _connectionGeneration = 1;
    public long ConnectionGeneration => Interlocked.Read(ref _connectionGeneration);
    public PowerClassMismatchTracker MismatchTracker { get; } = new();

    public void HandleSuspend()
    {
        Interlocked.Increment(ref _connectionGeneration);
        MismatchTracker.Reset();
        ThermalFans.Suspend();
        Battery.InvalidateCache(clearCapacityHistory: true);
        Gpu.InvalidateCache(closePdh: true);
    }

    public void HandlePowerSourceChanged()
    {
        Interlocked.Increment(ref _connectionGeneration);
        MismatchTracker.Reset();
        ThermalFans.InvalidateChargerCache();
        Battery.InvalidateCache(clearCapacityHistory: true);
    }

    public void HandleDisplaySettingsChanged()
    {
        Gpu.InvalidateCache();
    }

    public TelemetrySnapshot CollectTelemetry(
        AppConfig config,
        bool suspended = false,
        bool displayOff = false,
        int cpuPowerPrimeMs = 0,
        TelemetryPollScope scope = TelemetryPollScope.FullUiVisible)
    {
        BatterySnapshot bat = Battery.ReadBattery();

        if (scope == TelemetryPollScope.BackgroundMinimal)
        {
            ThermalFanSnapshot bgThermal = ThermalWatchdog.IsSupervisionActive
                ? ThermalFans.ReadWatchdogTemperaturesOnly(config.EnableReadOnlyEcSensors)
                : ThermalFans.ReadChargerOnlyCached(config.EnableReadOnlyEcSensors);
            IReadOnlyList<GpuAdapterInfo> bgGpus;
            if (config.AdaptiveEnabled)
            {
                bgGpus = Gpu.ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: false);
            }
            else
            {
                Gpu.ReleaseLivePollingHandles();
                bgGpus = Array.Empty<GpuAdapterInfo>();
            }
            var (bgFg, bgHints, bgAi, bgHeavy) = config.AdaptiveEnabled
                ? Workloads.ReadSignals(bgGpus, scanBackgroundProcesses: true)
                : (null, (IReadOnlyList<string>)Array.Empty<string>(), false, false);
            PowerSourceKind bgSource = AdaptiveGovernor.ClassifyPowerSource(bat, config.DeclaredExternalAdapter, false, bgThermal);

            return new TelemetrySnapshot(
                CapturedAtUtc: Clock.UtcNow,
                Battery: bat,
                CpuUtilizationPercent: Measurement<double>.Unavailable("BackgroundIdle", "%"),
                Gpus: bgGpus,
                PrimaryDisplay: null,
                DetectedPowerSource: bgSource,
                SystemSuspended: suspended,
                DisplayOff: displayOff,
                HasActiveHeavyWorkload: bgHeavy,
                HasActiveAiWorkload: bgAi,
                ActiveForegroundProcess: bgFg,
                DetectedWorkloadHints: bgHints,
                MemoryOverride: MemorySnapshot.Empty(),
                CpuFrequencyOverride: CpuFrequencySnapshot.Empty(),
                ThermalOverride: bgThermal,
                CpuPowerOverride: CpuPowerSnapshot.Empty(),
                ConnectionGeneration: ConnectionGeneration);
        }

        Measurement<double> cpu = Cpu.ReadTotalUtilizationPercent();
        CpuFrequencySnapshot cpuFreq = CpuFrequency.ReadFrequency();
        CpuPowerSnapshot cpuPower = CpuPower.ReadCpuPower(cpuPowerPrimeMs);
        MemorySnapshot mem = Memory.ReadMemory();
        ThermalFanSnapshot thermal = ThermalFans.ReadThermalAndFans(config.EnableReadOnlyEcSensors);
        IReadOnlyList<GpuAdapterInfo> gpus = Gpu.ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: true, primeDelayMs: cpuPowerPrimeMs);
        DisplayModeInfo? primaryDisplay = Display.GetPrimaryCurrentMode();
        var (fg, hints, aiActive, heavyActive) = Workloads.ReadSignals(gpus, scanBackgroundProcesses: config.AdaptiveEnabled);
        PowerSourceKind source = AdaptiveGovernor.ClassifyPowerSource(bat, config.DeclaredExternalAdapter, false, thermal);

        return new TelemetrySnapshot(
            CapturedAtUtc: Clock.UtcNow,
            Battery: bat,
            CpuUtilizationPercent: cpu,
            Gpus: gpus,
            PrimaryDisplay: primaryDisplay,
            DetectedPowerSource: source,
            SystemSuspended: suspended,
            DisplayOff: displayOff,
            HasActiveHeavyWorkload: heavyActive,
            HasActiveAiWorkload: aiActive,
            ActiveForegroundProcess: fg,
            DetectedWorkloadHints: hints,
            MemoryOverride: mem,
            CpuFrequencyOverride: cpuFreq,
            ThermalOverride: thermal,
            CpuPowerOverride: cpuPower,
            ConnectionGeneration: ConnectionGeneration);
    }

    public SafeCoreContext BuildSafeCoreContext(
        AppConfig config,
        TelemetrySnapshot snapshot,
        bool isExplicitUserAction,
        bool isEmergencyRestore = false)
    {
        HardwareFingerprint fp = SystemInfo.ReadFingerprint();
        bool fpOk = config.AccessLevel == AccessLevel.Level1WindowsSafe
            ? FingerprintCache.VerifyOrInitialize(fp).MatchesOrInitialized
            : FingerprintCache.VerifyReadOnly(fp).Valid;
        IReadOnlyList<ConflictEntry> conflicts = Conflicts.DetectConflicts();
        bool activeConflict = Win32ConflictDetector.HasActivePowerControllerConflict(conflicts);
        bool fresh = snapshot.Battery.IsOnAcPower.IsFresh(Clock.UtcNow, TimeSpan.FromSeconds(config.TelemetryStaleSeconds));
        bool firmwareTempsFresh = OemThermalWatchdog.AreFirmwareTempsFresh(snapshot.Thermal, Clock.UtcNow);

        return new SafeCoreContext(
            ConfiguredAccessLevel: config.AccessLevel,
            FingerprintValid: fpOk,
            TelemetryFresh: fresh,
            HasActivePowerConflict: activeConflict,
            JournalWritable: config.AccessLevel == AccessLevel.Level1WindowsSafe && Journal.CanWrite(),
            AllowRegistryGpuPreferences: config.AllowRegistryGpuPreferences,
            AutoSwitchRefreshRate: config.AutoSwitchRefreshRate,
            IsExplicitUserAction: isExplicitUserAction,
            IsEmergencyRestore: isEmergencyRestore,
            PowerSource: snapshot.DetectedPowerSource,
            AllowAuditedOemHidControls: config.AllowAuditedOemHidControls,
            VerifiedRazerBlade16Hid: ThermalFans.IsVerifiedBlade16Available || snapshot.Thermal.IsVerifiedBlade16Hid,
            FirmwareTempsFresh: firmwareTempsFresh);
    }

    public IReadOnlyList<CapabilityEntry> EvaluateCapabilities(AppConfig config, SystemInventory inventory)
    {
        bool level1 = config.AccessLevel == AccessLevel.Level1WindowsSafe;
        bool hasConflict = Win32ConflictDetector.HasActivePowerControllerConflict(inventory.Conflicts);
        bool hasDiscrete = inventory.Gpus.Any(g => g.IsDiscrete);
        bool hasMultipleHz = inventory.AvailablePrimaryRefreshRates.Count > 1;
        bool hasRazer = inventory.RazerUsbDevices.Count > 0;
        bool hasVerified029F = ThermalFans.IsVerifiedBlade16Available;
        bool oemOptIn = config.AllowAuditedOemHidControls;

        return new[]
        {
            new CapabilityEntry("read_discovery", "Hardware & OS Read-Only Discovery", AccessLevel.Level0Monitoring,
                CapabilityState.SupportedVerified, "Documented Win32 & registry read-only queries."),
            new CapabilityEntry("battery_telemetry", "Battery Rate & Health Telemetry", AccessLevel.Level0Monitoring,
                inventory.Battery.SignedRateMw.IsAvailable
                    ? CapabilityState.SupportedVerified
                    : CapabilityState.ReadOnly,
                inventory.Battery.SignedRateMw.IsAvailable
                    ? $"Live capacity and signed mW rate verified via {inventory.Battery.SignedRateMw.Source}."
                    : "Basic Windows battery status available; signed rate unavailable on current query."),
            new CapabilityEntry("gpu_dstate_wake_safe", "Wake-Safe dGPU Sleep Detection", AccessLevel.Level0Monitoring,
                !hasDiscrete ? CapabilityState.Unavailable
                    : inventory.Gpus.Any(g => g.IsDiscrete && g.PowerState != GpuPowerState.Unknown)
                        ? CapabilityState.SupportedVerified
                        : CapabilityState.ReadOnly,
                inventory.Gpus.Any(g => g.IsDiscrete && g.PowerState != GpuPowerState.Unknown)
                    ? $"Live PnP DEVPKEY_Device_PowerData state verified for {inventory.Gpus.FirstOrDefault(g => g.IsDiscrete)?.Name ?? "discrete GPU"}; D0-only WDDM PDH + NVML power/temp telemetry runs only while awake & UI visible (zero calls in D3 sleep or hidden background)."
                    : "Uses PnP DEVPKEY_Device_PowerData (zero NVML/D3D while sleeping); live D-state currently unavailable or restricted."),
            new CapabilityEntry("windows_power_scheme", "Duplicated Windows Power Scheme (EPP & Boost)", AccessLevel.Level1WindowsSafe,
                hasConflict ? CapabilityState.ConflictingSoftwareDetected
                    : level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                hasConflict ? "Conflicting active power controller detected."
                    : level1 ? "Active via separate 'Power Tray' scheme; original plan untouched."
                    : "Disabled in Monitoring mode. Turn on Power Control to use."),
            new CapabilityEntry("display_refresh_rate", "Display Refresh Rate Switching", AccessLevel.Level1WindowsSafe,
                !hasMultipleHz ? CapabilityState.Unavailable
                    : level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                hasMultipleHz
                    ? $"Detected {string.Join(", ", inventory.AvailablePrimaryRefreshRates.Select(m => m.RefreshHz + " Hz"))} (CDS_TEST verified before apply)."
                    : "Single refresh rate reported."),
            new CapabilityEntry("app_gpu_prefs", "Per-App GPU Preferences (HKCU)", AccessLevel.Level1WindowsSafe,
                config.AllowRegistryGpuPreferences && level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                "Optional reversible HKCU\\DirectX\\UserGpuPreferences editing for Win32 .exe apps; Windows Graphics Settings link always available."),
            new CapabilityEntry("charger_ec_class", "EC Charger Category (Read-Only 0x078c)", AccessLevel.Level0Monitoring,
                hasRazer && config.EnableReadOnlyEcSensors ? CapabilityState.SupportedVerified : CapabilityState.ReadOnly,
                hasRazer && config.EnableReadOnlyEcSensors
                    ? "Reads Razer EC charger table category (0x078c) as a firmware class hint — NOT a decoded USB-PD contract or live measured input."
                    : "Expected adapter policy hint available in Details; enable read-only EC sensors to inspect 0x078c category."),
            new CapabilityEntry("ec_readonly_sensors", "Razer EC Thermal & Fan Telemetry (Read-Only)", AccessLevel.Level0Monitoring,
                !hasRazer ? CapabilityState.Unavailable
                    : config.EnableReadOnlyEcSensors ? CapabilityState.SupportedVerified : CapabilityState.DisabledBySafetyPolicy,
                hasRazer
                    ? "Audited read-only HID GET queries (0x0d85 temp, 0x0d88 fan RPM, 0x078c charger, 0x0792 Battery Care, 0x0383 backlight, 0x0380 logo) on 0x029F. Zero GPU wake."
                    : "No Razer 0x029F EC HID detected; falls back to Windows ACPI thermal zones."),
            new CapabilityEntry("razer_fan_control", "Razer Fan Speed & Safe OEM Presets (0x029F HID)", AccessLevel.Level1WindowsSafe,
                !hasVerified029F ? CapabilityState.Unavailable
                    : !oemOptIn ? CapabilityState.RequiresUserApproval
                        : hasConflict ? CapabilityState.ConflictingSoftwareDetected
                            : level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                hasVerified029F
                    ? "Opt-in standard-user USB HID control (OEM Auto + bounded 2,000–5,000 RPM with automatic ≥82°C CPU / ≥78°C GPU watchdog revert to Auto; zero kernel drivers)."
                    : "No verified Razer Blade 16 (2023, PID 0x029F) HID control interface detected. Generic Windows fan control requires kernel drivers (WinRing0/PawnIO), which Power Tray refuses to ship."),
            new CapabilityEntry("razer_battery_care", "Razer Battery Care Charge Limit (50–100%)", AccessLevel.Level1WindowsSafe,
                !hasVerified029F ? CapabilityState.Unavailable
                    : oemOptIn && level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                hasVerified029F
                    ? "Opt-in hardware charge cap (0x0712/0x0792) with 50ms false-off double-read filter and read-back confirmation."
                    : "Requires a supported vendor HID/WMI battery-threshold interface (currently verified on Razer Blade 16 0x029F)."),
            new CapabilityEntry("razer_lighting", "Razer Keyboard Backlight & Lid Logo (0x029F HID)", AccessLevel.Level1WindowsSafe,
                !hasVerified029F ? CapabilityState.Unavailable
                    : oemOptIn && level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                hasVerified029F
                    ? "Opt-in Normal-mode brightness (0x0303/0x0383) and lid logo power (0x0300/0x0380) preserving native Fn keys."
                    : "Requires verified Razer Blade 16 (0x029F) HID interface."),
            new CapabilityEntry("cpu_exact_pl1_pl2", "Exact CPU PL1/PL2 Wattage Limits", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "Deferred indefinitely — avoids raw MSR writes and vulnerable kernel drivers (e.g., WinRing0)."),
            new CapabilityEntry("gpu_power_limits", "NVIDIA NVML Power Limit Writes", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "Excluded — NVML is not loaded so Power Tray cannot wake a sleeping discrete GPU."),
            new CapabilityEntry("voltage_oc_bios", "Undervolting, Overclocking, Voltage, BIOS/EC Flash", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "Permanently excluded (Level 3 does not exist in Power Tray)."),
        };
    }

    public void Dispose()
    {
        CpuFrequency.Dispose();
        CpuPower.Dispose();
        ThermalFans.Dispose();
        Gpu.Dispose();
    }
}
