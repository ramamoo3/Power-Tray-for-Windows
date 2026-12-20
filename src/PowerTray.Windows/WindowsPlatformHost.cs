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
    public SafeExecutor Executor { get; }
    public AdaptiveGovernor Governor { get; } = new();

    public WindowsPlatformHost()
    {
        // Do NOT create files/directories on construction so `probe --read-only` leaves zero disk footprint.
        Executor = new SafeExecutor(SafeCore, Journal, Power, Display, GpuPreferences, SystemInfo);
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
            Gpus: Gpu.ReadAdaptersWakeSafe(),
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

    public void HandleSuspend()
    {
        ThermalFans.Suspend();
        Battery.InvalidateCache(clearCapacityHistory: true);
        Gpu.InvalidateCache(closePdh: true);
    }

    public void HandlePowerSourceChanged()
    {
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
            ThermalFanSnapshot bgThermal = ThermalFans.ReadChargerOnlyCached(config.EnableReadOnlyEcSensors);
            IReadOnlyList<GpuAdapterInfo> bgGpus = config.AdaptiveEnabled
                ? Gpu.ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: false)
                : Array.Empty<GpuAdapterInfo>();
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
                CpuPowerOverride: CpuPowerSnapshot.Empty());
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
            CpuPowerOverride: cpuPower);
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
            PowerSource: snapshot.DetectedPowerSource);
    }

    public IReadOnlyList<CapabilityEntry> EvaluateCapabilities(AppConfig config, SystemInventory inventory)
    {
        bool level1 = config.AccessLevel == AccessLevel.Level1WindowsSafe;
        bool hasConflict = Win32ConflictDetector.HasActivePowerControllerConflict(inventory.Conflicts);
        bool hasDiscrete = inventory.Gpus.Any(g => g.IsDiscrete);
        bool hasMultipleHz = inventory.AvailablePrimaryRefreshRates.Count > 1;
        bool hasRazer = inventory.RazerUsbDevices.Count > 0;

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
                    ? "Live PnP DEVPKEY_Device_PowerData state verified (no NVML/D3D — zero risk of waking RTX 4080)."
                    : "Uses PnP DEVPKEY_Device_PowerData (no NVML/D3D); live D-state currently unavailable or restricted."),
            new CapabilityEntry("windows_power_scheme", "Duplicated Windows Power Scheme (EPP & Boost)", AccessLevel.Level1WindowsSafe,
                hasConflict ? CapabilityState.ConflictingSoftwareDetected
                    : level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                hasConflict ? "Conflicting active power controller detected."
                    : level1 ? "Active via separate 'Power Tray' scheme; original plan untouched."
                    : "Disabled in Level 0. Enable Level 1 (Windows Safe Control) to use."),
            new CapabilityEntry("display_refresh_rate", "Display Refresh Rate Switching", AccessLevel.Level1WindowsSafe,
                !hasMultipleHz ? CapabilityState.Unavailable
                    : level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                hasMultipleHz
                    ? $"Detected {string.Join(", ", inventory.AvailablePrimaryRefreshRates.Select(m => m.RefreshHz + " Hz"))} (CDS_TEST verified before apply)."
                    : "Single refresh rate reported."),
            new CapabilityEntry("app_gpu_prefs", "Per-App GPU Preferences (HKCU)", AccessLevel.Level1WindowsSafe,
                config.AllowRegistryGpuPreferences && level1 ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                "Optional reversible HKCU\\DirectX\\UserGpuPreferences editing for Win32 .exe apps; Windows Graphics Settings link always available."),
            new CapabilityEntry("charger_exact_wattage", "USB-C vs. 330W Charger Auto-Detection (Read-Only EC)", AccessLevel.Level0Monitoring,
                hasRazer && config.EnableReadOnlyEcSensors ? CapabilityState.SupportedVerified : CapabilityState.ReadOnly,
                hasRazer && config.EnableReadOnlyEcSensors
                    ? "Automatically detects 40–100W USB-C PD vs. 330W barrel charger via audited read-only Razer EC query (0x078c)."
                    : "Manual charger selection available in Quick Panel; enable Read-Only EC Sensors for automatic detection."),
            new CapabilityEntry("ec_readonly_sensors", "Razer EC Thermal & Fan Telemetry (Read-Only)", AccessLevel.Level0Monitoring,
                !hasRazer ? CapabilityState.Unavailable
                    : config.EnableReadOnlyEcSensors ? CapabilityState.ReadOnly : CapabilityState.DisabledBySafetyPolicy,
                hasRazer
                    ? "Audited read-only HID GET queries (0x0d85 temp, 0x0d88 fan RPM, 0x078c charger rating) on 0x029F. Zero EC writes, zero GPU wake."
                    : "No Razer 0x029F EC HID detected; falls back to Windows ACPI thermal zones."),
            new CapabilityEntry("razer_hid_writes", "Razer Charge Limit / Presets / Lighting (HID Writes)", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                hasRazer ? "Razer USB HID detected (read-only). Writes excluded in v1.0 until independently audited." : "No Razer USB HID detected."),
            new CapabilityEntry("cpu_exact_pl1_pl2", "Exact CPU PL1/PL2 Wattage Limits", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "Deferred indefinitely — avoids raw MSR writes and vulnerable kernel drivers (e.g., WinRing0)."),
            new CapabilityEntry("gpu_power_limits", "NVIDIA NVML Power Limit Writes", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "Excluded in v1.0; NVML is not loaded so Power Tray cannot wake a sleeping RTX 4080."),
            new CapabilityEntry("custom_fan_curves", "Custom Fan Curves / Manual Fan Speed", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "Excluded in v1.0 — cooling stays 100% under Razer OEM automatic protection."),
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
