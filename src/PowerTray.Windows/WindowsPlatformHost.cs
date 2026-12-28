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
    public Win32ThermalFanReader ThermalFans { get; }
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
        ThermalFans = new Win32ThermalFanReader
        {
            OnAcPower = () => Battery.ReadBattery().IsOnAcPower is { IsAvailable: true, Value: true }
        };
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
        Interlocked.Exchange(ref _lastAc, -1);
        Interlocked.Exchange(ref _lastQuickAc, -1);
        Interlocked.Exchange(ref _lastAcPlugInUtcTicks, 0);
        MismatchTracker.Reset();
        ThermalFans.Suspend();
        Battery.InvalidateCache(clearCapacityHistory: true);
        Gpu.InvalidateCache(closePdh: true);
    }

    // StatusChange also fires for charge-level notifications. Only measured AC
    // transitions start a new session. Suspend already invalidates the session.
    private int _lastAc = -1;
    private int _lastQuickAc = -1;
    private long _lastAcPlugInUtcTicks;

    private DateTimeOffset? ReadLastAcPlugInUtc()
    {
        long ticks = Interlocked.Read(ref _lastAcPlugInUtcTicks);
        return ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    }

    public bool IsInAcPlugInSettleWindow(DateTimeOffset nowUtc, bool isOnAcPower) =>
        PlugInSettlePolicy.IsWithinAcPlugInSettleWindow(ReadLastAcPlugInUtc(), nowUtc, isOnAcPower);

    public int RemainingAcPlugInSettleMs(DateTimeOffset nowUtc, bool isOnAcPower) =>
        PlugInSettlePolicy.RemainingAcPlugInSettleMs(ReadLastAcPlugInUtc(), nowUtc, isOnAcPower);

    public int HandlePowerSourceChanged()
    {
        DateTimeOffset now = Clock.UtcNow;
        bool? quickAc = Battery.ReadQuickAcOnline();
        int prevAcRaw = Volatile.Read(ref _lastAc);
        int prevQuickRaw = quickAc.HasValue
            ? Interlocked.Exchange(ref _lastQuickAc, quickAc.Value ? 1 : 0)
            : Volatile.Read(ref _lastQuickAc);
        bool? prevAc = (prevAcRaw == 0 || prevQuickRaw == 0)
            ? false
            : (prevAcRaw == 1 || prevQuickRaw == 1) ? true : null;
        DateTimeOffset? activePlugIn = ReadLastAcPlugInUtc();

        if (quickAc == false)
        {
            Interlocked.Exchange(ref _lastAcPlugInUtcTicks, 0);
            if (Interlocked.Exchange(ref _lastAc, 0) == 1)
            {
                // Record real AC -> Battery transition immediately so fast unplug+replug between polls
                // advances the unified connection epoch (F15).
                Interlocked.Increment(ref _connectionGeneration);
                MismatchTracker.Reset();
            }
            ThermalFans.InvalidateChargerCache();
            Battery.InvalidateCache(clearCapacityHistory: false);
            return PlugInSettlePolicy.DefaultStatusDebounceMs;
        }

        if (prevAc == false && quickAc == true)
        {
            if (Interlocked.Exchange(ref _lastAc, 1) == 0)
            {
                Interlocked.Increment(ref _connectionGeneration);
                MismatchTracker.Reset();
            }
            if (!PlugInSettlePolicy.IsWithinAcPlugInSettleWindow(activePlugIn, now, isOnAcPower: true))
            {
                Interlocked.Exchange(ref _lastAcPlugInUtcTicks, now.UtcTicks);
                activePlugIn = null;
            }
            int plugDebounceMs = PlugInSettlePolicy.ComputeStatusChangeDebounceMs(prevAc, quickAc, activePlugIn, now);
            ThermalFans.InvalidateChargerCache();
            Battery.InvalidateCache(clearCapacityHistory: false);
            return plugDebounceMs;
        }

        int debounceMs = PlugInSettlePolicy.ComputeStatusChangeDebounceMs(prevAc, quickAc, activePlugIn, now);
        if (!PlugInSettlePolicy.IsWithinAcPlugInSettleWindow(activePlugIn, now, quickAc == true))
        {
            ThermalFans.InvalidateChargerCache();
        }
        Battery.InvalidateCache(clearCapacityHistory: false);
        return debounceMs;
    }

    public void HandleDisplaySettingsChanged() => Gpu.InvalidateCache();

    public TelemetrySnapshot CollectTelemetry(
        AppConfig config,
        bool suspended = false,
        bool displayOff = false,
        int cpuPowerPrimeMs = 0,
        TelemetryPollScope scope = TelemetryPollScope.FullUiVisible,
        bool curveActive = false, bool sampleChargePower = false)
    {
        DateTimeOffset sampleNow = Clock.UtcNow;
        BatterySnapshot bat = Battery.ReadBattery();
        if (bat.IsOnAcPower.IsAvailable)
        {
            int ac = bat.IsOnAcPower.Value ? 1 : 0;
            int prior = Interlocked.Exchange(ref _lastAc, ac);
            Interlocked.Exchange(ref _lastQuickAc, ac);
            if (ac == 0)
            {
                Interlocked.Exchange(ref _lastAcPlugInUtcTicks, 0);
            }
            if (prior >= 0 && prior != ac)
            {
                if (prior == 0 && ac == 1)
                {
                    // Stamp only if HandlePowerSourceChanged has not already started the settle window.
                    Interlocked.CompareExchange(ref _lastAcPlugInUtcTicks, sampleNow.UtcTicks, 0);
                }
                Interlocked.Increment(ref _connectionGeneration);
                MismatchTracker.Reset();
                ThermalFans.InvalidateChargerCache();
            }
        }

        bool inAcPlugInSettle = bat.IsOnAcPower.IsAvailable &&
            IsInAcPlugInSettleWindow(sampleNow, bat.IsOnAcPower.Value);

        if (scope == TelemetryPollScope.BackgroundMinimal)
        {
            ThermalFanSnapshot bgThermal = curveActive
                ? ThermalFans.ReadThermalAndFans(config.EnableReadOnlyEcSensors, requireFresh: true, skipChargerQuery: inAcPlugInSettle)
                : ThermalWatchdog.IsSupervisionActive
                    ? ThermalFans.ReadWatchdogTemperaturesOnly(config.EnableReadOnlyEcSensors)
                    : ThermalFans.ReadChargerOnlyCached(config.EnableReadOnlyEcSensors, skipChargerQuery: inAcPlugInSettle);
            IReadOnlyList<GpuAdapterInfo> bgGpus;
            if (config.AdaptiveEnabled)
            {
                // Keep hidden background GPU checks strictly PDH-only (allowNvml: false) per F16 contract.
                bgGpus = Gpu.ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: sampleChargePower, allowNvml: false);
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
                CpuPowerOverride: sampleChargePower ? CpuPower.ReadCpuPower(0) : CpuPowerSnapshot.Empty(),
                ConnectionGeneration: ConnectionGeneration);
        }

        Measurement<double> cpu = Cpu.ReadTotalUtilizationPercent();
        CpuFrequencySnapshot cpuFreq = CpuFrequency.ReadFrequency();
        CpuPowerSnapshot cpuPower = CpuPower.ReadCpuPower(cpuPowerPrimeMs);
        MemorySnapshot mem = Memory.ReadMemory();
        ThermalFanSnapshot thermal = ThermalFans.ReadThermalAndFans(config.EnableReadOnlyEcSensors, requireFresh: curveActive, skipChargerQuery: inAcPlugInSettle);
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
        // Restrict discretionary shared-hardware mutations to the active physical console session (F26),
        // while always keeping read-only telemetry and emergency fan Auto recovery available.
        bool inactiveSessionBlocked = !isEmergencyRestore && !Win32SessionGuard.IsActiveConsoleSession(out _, out _);
        bool fresh = snapshot.Battery.IsOnAcPower.IsFresh(Clock.UtcNow, TimeSpan.FromSeconds(config.TelemetryStaleSeconds));

        return new SafeCoreContext(
            ConfiguredAccessLevel: config.AccessLevel,
            FingerprintValid: fpOk,
            TelemetryFresh: fresh,
            HasActivePowerConflict: activeConflict || inactiveSessionBlocked,
            JournalWritable: config.AccessLevel == AccessLevel.Level1WindowsSafe && Journal.CanWrite(),
            AllowRegistryGpuPreferences: config.AllowRegistryGpuPreferences,
            AutoSwitchRefreshRate: config.AutoSwitchRefreshRate,
            IsExplicitUserAction: isExplicitUserAction,
            IsEmergencyRestore: isEmergencyRestore,
            PowerSource: snapshot.DetectedPowerSource,
            AllowAuditedOemHidControls: config.AllowAuditedOemHidControls,
            VerifiedRazerBlade16Hid: ThermalFans.IsVerifiedBlade16Available,
            FirmwareTempsFresh: config.EnableReadOnlyEcSensors && OemThermalWatchdog.AreFirmwareTempsFresh(snapshot.Thermal, Clock.UtcNow));
    }

    public IReadOnlyList<CapabilityEntry> EvaluateCapabilities(AppConfig config, SystemInventory inventory)
    {
        bool level1 = config.AccessLevel == AccessLevel.Level1WindowsSafe;
        bool hasConflict = Win32ConflictDetector.HasActivePowerControllerConflict(inventory.Conflicts);
        bool hasDiscrete = inventory.Gpus.Any(g => g.IsDiscrete);
        bool hasMultipleHz = inventory.AvailablePrimaryRefreshRates.Count > 1;

        return new[]
        {
            new CapabilityEntry("read_discovery", "Hardware & OS Read-Only Discovery", AccessLevel.Level0Monitoring,
                CapabilityState.SupportedVerified, "Documented Win32 & registry read-only queries."),
            new CapabilityEntry("battery_telemetry", "Battery Rate & Health Telemetry", AccessLevel.Level0Monitoring,
                inventory.Battery.SignedRateMw.IsAvailable
                    ? CapabilityState.SupportedVerified
                    : CapabilityState.ReadOnly,
                inventory.Battery.SignedRateMw.IsAvailable
                    ? $"Battery telemetry available via {inventory.Battery.SignedRateMw.Source}."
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
            new CapabilityEntry("razer_ec", "Blade 16 EC temperatures and individual fan speeds", AccessLevel.Level0Monitoring,
                !ThermalFans.IsVerifiedBlade16Available ? CapabilityState.Unavailable :
                config.EnableReadOnlyEcSensors ? CapabilityState.ReadOnly : CapabilityState.DisabledBySafetyPolicy,
                "Razer Blade 16 (2023, PID 0x029F). Windows thermal zones cannot authorize a manual fan request."),
            new CapabilityEntry("razer_fan_control", "Razer Auto, dynamic curves, manual target and OEM presets", AccessLevel.Level1WindowsSafe,
                !ThermalFans.IsVerifiedBlade16Available ? CapabilityState.Unavailable :
                hasConflict ? CapabilityState.ConflictingSoftwareDetected :
                level1 && config.AllowAuditedOemHidControls && config.EnableReadOnlyEcSensors ? CapabilityState.SupportedVerified : CapabilityState.RequiresUserApproval,
                "Attended manual sessions only. Both fan zones must confirm return to Razer Auto."),
            new CapabilityEntry("oem_other", "Charge limits and lighting", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy, "These controls are disabled."),
            new CapabilityEntry("cpu_exact_pl1_pl2", "Exact CPU PL1/PL2 Wattage Limits", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "Deferred indefinitely — avoids raw MSR writes and vulnerable kernel drivers (e.g., WinRing0)."),
            new CapabilityEntry("gpu_power_limits", "NVIDIA NVML Power Limit Writes", AccessLevel.Level2OemReservedDisabled,
                CapabilityState.DisabledBySafetyPolicy,
                "GPU monitoring is read-only. Power limit changes are disabled."),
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
