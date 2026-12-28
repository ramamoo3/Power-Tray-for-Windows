namespace PowerTray.Core;

public sealed record HardwareFingerprint(
    string Manufacturer,
    string Model,
    string BaseBoardProduct,
    string BiosVersion,
    string CpuName,
    int OsBuild)
{
    public string ComputeSummaryKey() =>
        $"{Manufacturer}|{Model}|{BaseBoardProduct}|{BiosVersion}|{CpuName}|{OsBuild}";

    public bool Matches(HardwareFingerprint other) =>
        string.Equals(Manufacturer, other.Manufacturer, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Model, other.Model, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(BaseBoardProduct, other.BaseBoardProduct, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(BiosVersion, other.BiosVersion, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(CpuName, other.CpuName, StringComparison.OrdinalIgnoreCase) &&
        OsBuild == other.OsBuild;
}

public sealed record CpuTopologyInfo(
    int LogicalProcessors,
    int PhysicalCores,
    int EfficiencyClassCount,
    int PerformanceCoreCount,
    int EfficiencyCoreCount,
    bool IsHybrid);

/// <summary>
/// Typed per-process GPU dedicated VRAM allocation record keyed by PID and process start time
/// so same-name processes (e.g. multiple chrome.exe workers) and reused PIDs never cross-attribute (F31).
/// </summary>
public sealed record GpuProcessVramRecord(
    uint Pid,
    string ProcessName,
    double DedicatedVramMb,
    DateTimeOffset SampledAtUtc,
    long? StartTimeUtcTicks = null,
    string? AdapterInstanceId = null);

public sealed record GpuAdapterInfo(
    string Name,
    string DriverVersion,
    string Provider,
    string DeviceInstanceId,
    bool IsDiscrete,
    bool IsIntegrated,
    GpuPowerState PowerState,
    bool HasAttachedDisplay,
    IReadOnlyList<string> AttachedDisplays,
    double? UtilizationPercent = null,
    double? DedicatedVramUsedMb = null,
    double? DedicatedVramTotalMb = null,
    IReadOnlyList<string>? ActiveVramProcesses = null,
    double? PowerWatts = null,
    double? PowerLimitWatts = null,
    double? PowerPercent = null,
    int? TemperatureC = null,
    IReadOnlyList<GpuProcessVramRecord>? ActiveVramRecords = null);

/// <summary>
/// Pure classifier refining a wake-safe D0 PnP state into AwakeD0Idle vs AwakeD0Active
/// using live DxgKrnl utilization and VRAM measurements. Never overrides SleepingD3 or DisplayRequired.
/// </summary>
public static class GpuActivityClassifier
{
    /// <summary>
    /// Maps Win32 CM_POWER_DATA.PD_MostRecentPowerState (DEVICE_POWER_STATE) strictly:
    /// 1 = D0 (confirmed awake), 2 = D1 / 3 = D2 / 4 = D3 (non-D0 low-power sleep — NEVER triggers live GPU polling) (F09).
    /// </summary>
    public static (GpuPowerState State, bool ConfirmedHardwareD0) MapWin32DevicePowerState(
        int mostRecentPowerState,
        bool displayRequired)
    {
        return mostRecentPowerState switch
        {
            1 when displayRequired => (GpuPowerState.DisplayRequired, true),
            1 => (GpuPowerState.AwakeD0Idle, true),
            2 or 3 or 4 => (GpuPowerState.SleepingD3, false),
            _ => (GpuPowerState.Unknown, false),
        };
    }

    public static GpuPowerState RefineAwakeState(
        GpuPowerState pnpState,
        double? utilizationPercent,
        double? dedicatedVramUsedMb)
    {
        if (pnpState != GpuPowerState.AwakeD0Idle)
        {
            return pnpState;
        }

        if ((utilizationPercent.HasValue && utilizationPercent.Value >= 2.0) ||
            (dedicatedVramUsedMb.HasValue && dedicatedVramUsedMb.Value >= 128.0))
        {
            return GpuPowerState.AwakeD0Active;
        }

        return GpuPowerState.AwakeD0Idle;
    }

    public static string FormatVramCompact(double usedMb, double? totalMb)
    {
        string used = usedMb >= 1024.0 ? $"{usedMb / 1024.0:F1} GB" : $"{Math.Round(usedMb):F0} MB";
        if (!totalMb.HasValue || totalMb.Value <= 0)
        {
            return used;
        }
        string total = totalMb.Value >= 1024.0 ? $"{totalMb.Value / 1024.0:F1} GB" : $"{Math.Round(totalMb.Value):F0} MB";
        return $"{used} / {total}";
    }
}

/// <summary>
/// Strict codec for documented Windows power mode overlay GUIDs.
/// Refuses unknown/OEM custom overlay GUIDs instead of silently coercing them to Balanced (F07).
/// </summary>
public static class PowerOverlayCodec
{
    public static Guid ToGuid(WindowsPowerModeOverlay overlay) => overlay switch
    {
        WindowsPowerModeOverlay.BestPowerEfficiency => WindowsPowerGuids.PowerModeOverlayBestEfficiency,
        WindowsPowerModeOverlay.BestPerformance => WindowsPowerGuids.PowerModeOverlayBestPerformance,
        _ => WindowsPowerGuids.PowerModeOverlayBalanced,
    };

    public static bool TryFromGuid(Guid guid, out WindowsPowerModeOverlay overlay)
    {
        if (guid == WindowsPowerGuids.PowerModeOverlayBalanced)
        {
            overlay = WindowsPowerModeOverlay.Balanced;
            return true;
        }

        if (guid == WindowsPowerGuids.PowerModeOverlayBestEfficiency)
        {
            overlay = WindowsPowerModeOverlay.BestPowerEfficiency;
            return true;
        }

        if (guid == WindowsPowerGuids.PowerModeOverlayBestPerformance)
        {
            overlay = WindowsPowerModeOverlay.BestPerformance;
            return true;
        }

        overlay = default;
        return false;
    }
}

/// <summary>
/// Pure workload activity classifier distinguishing active GPU compute/heavy work from mere process presence
/// or an external monitor holding the dGPU in DisplayRequired at 0% idle (F19).
/// </summary>
public static class WorkloadActivityClassifier
{
    private static readonly string[] AiInferenceProcesses = { "ollama_llama_server", "llama-server", "lm studio", "lmstudio" };
    private static readonly string[] HeavyProcesses = { "blender", "fusion360" };

    public static bool IsDiscreteGpuActivelyComputing(IReadOnlyList<GpuAdapterInfo> gpus)
    {
        foreach (GpuAdapterInfo g in gpus)
        {
            if (!g.IsDiscrete) continue;
            if (g.PowerState == GpuPowerState.AwakeD0Active && g.UtilizationPercent is >= 2.0)
            {
                return true;
            }
            if (g.PowerState == GpuPowerState.DisplayRequired && g.UtilizationPercent is >= 5.0)
            {
                return true;
            }
        }
        return false;
    }

    public static (IReadOnlyList<string> Hints, bool HasActiveAi, bool HasActiveHeavy) Evaluate(
        IReadOnlyList<string> runningProcessNames,
        string? foregroundProcessName,
        IReadOnlyList<GpuAdapterInfo> gpus)
    {
        var hints = new List<string>();
        bool gpuComputing = IsDiscreteGpuActivelyComputing(gpus);
        bool hasActiveAi = false;
        bool hasActiveHeavy = false;
        int ollamaCount = 0;
        var heavyMatched = new List<string>();

        foreach (string name in runningProcessNames)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;

            if (AiInferenceProcesses.Any(a => name.Contains(a, StringComparison.OrdinalIgnoreCase)))
            {
                hints.Add(name);
                if (!gpuComputing && gpus.Any(g => g.IsDiscrete && g.UtilizationPercent is null))
                    hints.Add("Compute activity unconfirmed (no live counters)");
                if (gpuComputing)
                {
                    hasActiveAi = true;
                }
            }
            else if (name.Equals("ollama", StringComparison.OrdinalIgnoreCase))
            {
                ollamaCount++;
            }
            else if (HeavyProcesses.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase)))
            {
                hints.Add(name);
                heavyMatched.Add(name);
            }
        }

        if (ollamaCount >= 2)
        {
            if (gpuComputing)
            {
                hints.Add("ollama (active GPU runner)");
                hasActiveAi = true;
            }
            else
            {
                hints.Add("ollama (background processes, compute activity unconfirmed)");
            }
        }
        else if (ollamaCount == 1)
        {
            hints.Add("ollama (idle server ignored unless inference active)");
        }

        foreach (string heavy in heavyMatched)
        {
            // Require active GPU compute — OR foreground presence without treating idle background DisplayRequired as active (F19).
            if (gpuComputing || string.Equals(foregroundProcessName, heavy, StringComparison.OrdinalIgnoreCase))
            {
                hasActiveHeavy = true;
                break;
            }
        }

        return (hints.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), hasActiveAi, hasActiveHeavy);
    }
}

public sealed record DisplayModeInfo(
    string DeviceName,
    int Width,
    int Height,
    int BitsPerPixel,
    int RefreshHz,
    bool IsPrimary,
    bool IsCurrent,
    string? MonitorDevicePath = null);

public static class DisplayRefreshSelector
{
    private static readonly int[] PreferredQuickTiers = { 60, 120, 240 };

    /// <summary>
    /// Selects up to 3 clean refresh-rate chips for the single-line tray row:
    /// prefers exact [60, 120, 240] tiers when >= 2 exist, otherwise picks [min, mid/current, max].
    /// </summary>
    public static int[] SelectQuickRefreshRates(IEnumerable<int> availableRates, int currentHz)
    {
        int[] sorted = availableRates
            .Where(hz => hz > 0)
            .Distinct()
            .OrderBy(hz => hz)
            .ToArray();

        if (sorted.Length == 0)
        {
            return Array.Empty<int>();
        }

        int[] preferred = PreferredQuickTiers
            .Where(tier => sorted.Contains(tier))
            .ToArray();

        if (preferred.Length >= 2)
        {
            return preferred;
        }

        if (sorted.Length <= 3)
        {
            return sorted;
        }

        int mid = sorted.Contains(currentHz) && currentHz != sorted[0] && currentHz != sorted[^1]
            ? currentHz
            : sorted[sorted.Length / 2];

        return new[] { sorted[0], mid, sorted[^1] }
            .Distinct()
            .OrderBy(hz => hz)
            .ToArray();
    }
}

public sealed record RazerDeviceInfo(
    string DeviceId,
    string VendorId,
    string ProductId,
    string Description);

public sealed record ConflictEntry(
    string Name,
    string Kind,
    bool IsRunning,
    bool IsInstalledService,
    string Impact);

public sealed record PowerSchemeInfo(
    Guid Guid,
    string Name,
    bool IsActive,
    bool IsPowerTrayManaged);

public sealed record PowerPlanSettingsSnapshot(
    Guid SchemeGuid,
    string SchemeName,
    WindowsPercent? AcEpp,
    WindowsPercent? DcEpp,
    WindowsPercent? AcEppClass1,
    WindowsPercent? DcEppClass1,
    CpuBoostMode? AcBoostMode,
    CpuBoostMode? DcBoostMode,
    WindowsPercent? AcMinProcessor,
    WindowsPercent? DcMinProcessor,
    WindowsPercent? AcMaxProcessor,
    WindowsPercent? DcMaxProcessor,
    PcieAspmMode? AcPcieAspm,
    PcieAspmMode? DcPcieAspm,
    WindowsPowerModeOverlay? AcOverlay,
    WindowsPowerModeOverlay? DcOverlay,
    WindowsPercent? AcBoostPolicy = null,
    WindowsPercent? DcBoostPolicy = null);

public sealed record GpuPreferenceEntry(
    string ExecutablePath,
    string DisplayName,
    GpuPreferenceMode Mode,
    bool ExistsOnDisk,
    bool IsRecommendedIntegrated);

public sealed record BatterySnapshot(
    Measurement<bool> IsOnAcPower,
    Measurement<int> ChargePercent,
    Measurement<int> VoltageMv,
    Measurement<long> SignedRateMw,
    Measurement<uint> CurrentCapacityMwh,
    Measurement<uint> FullChargeCapacityMwh,
    Measurement<uint> DesignCapacityMwh,
    Measurement<double> HealthPercent,
    Measurement<int> EstimatedRuntimeMinutes,
    bool IsCharging,
    bool IsDischarging,
    bool IsCritical,
    bool IsBatteryPresent,
    bool IsRelativeUnits,
    bool HasCapacityTrend = false)
{
    public bool AwaitingAcDirection { get; init; }

    // On this Blade both Windows battery flags can agree on the wrong direction.
    // Suppress unconfirmed AC flow when the pack can provide absolute energy.
    public bool DirectionUncertain => IsOnAcPower is { IsAvailable: true, Value: true } &&
        !HasCapacityTrend && !IsRelativeUnits && SignedRateMw.IsAvailable &&
        (SignedRateMw.Value > 200 || (SignedRateMw.Value < -200 && AwaitingAcDirection)) &&
        (CurrentCapacityMwh.IsAvailable || SignedRateMw.Value > 10000);

    public static BatterySnapshot Empty()
    {
        return new BatterySnapshot(
            Measurement<bool>.Unavailable("Battery"),
            Measurement<int>.Unavailable("Battery", "%"),
            Measurement<int>.Unavailable("Battery", "mV"),
            Measurement<long>.Unavailable("Battery", "mW"),
            Measurement<uint>.Unavailable("Battery", "mWh"),
            Measurement<uint>.Unavailable("Battery", "mWh"),
            Measurement<uint>.Unavailable("Battery", "mWh"),
            Measurement<double>.Unavailable("Battery", "%"),
            Measurement<int>.Unavailable("Battery", "min"),
            false, false, false, false, false, false);
    }
}

/// <summary>
/// <summary>
/// Tracks rolling 90-second battery capacity history while detecting recent charge/discharge
/// direction reversals within ~3..25 seconds so a stale historical drop never flips
/// a genuine post-load charging reading negative (F20 / Probe 19).
/// </summary>
public sealed class BatteryCapacityTrendAnalyzer
{
    private readonly TimeSpan _window;
    private readonly List<(DateTimeOffset TimestampUtc, uint CapacityMwh)> _history = new();
    private bool? _lastAc;

    public BatteryCapacityTrendAnalyzer(TimeSpan? window = null)
    {
        _window = window ?? TimeSpan.FromSeconds(90);
    }

    public void Reset()
    {
        _history.Clear();
        _lastAc = null;
    }

    public void Clear() => Reset();

    public (long? FullDeltaMwh, long? RecentDeltaMwh, double FullSpanSeconds) RecordAndMeasure(
        DateTimeOffset nowUtc,
        uint currentMwh,
        bool ac)
    {
        if (_lastAc != ac) _history.Clear();
        _lastAc = ac;
        if (_history.Count > 0 && nowUtc < _history[^1].TimestampUtc)
        {
            _history.Clear();
        }

        _history.Add((nowUtc, currentMwh));
        int trimCount = 0;
        while (trimCount < _history.Count && (nowUtc - _history[trimCount].TimestampUtc) > _window)
        {
            trimCount++;
        }
        if (trimCount > 0)
        {
            _history.RemoveRange(0, trimCount);
        }

        if (_history.Count < 2)
        {
            return (null, null, 0);
        }

        var oldest = _history[0];
        double fullSpan = (nowUtc - oldest.TimestampUtc).TotalSeconds;
        if (fullSpan < 3.0)
        {
            return (null, null, 0);
        }

        long fullDelta = (long)currentMwh - (long)oldest.CapacityMwh;

        // Scan newest-to-oldest within ~3..25 s for the earliest measurable (>= 2 mWh) recent slope so
        // discharge -> charge or charge -> discharge reversals take effect promptly at 1 Hz, 5 s, or 15 s polling (F20).
        long? recentDelta = null;
        for (int i = _history.Count - 2; i >= 0; i--)
        {
            double age = (nowUtc - _history[i].TimestampUtc).TotalSeconds;
            if (age < 3.0) continue;
            if (age > 25.0) break;
            long delta = (long)currentMwh - (long)_history[i].CapacityMwh;
            recentDelta ??= delta;
            if (Math.Abs(delta) >= 2)
            {
                recentDelta = delta;
                break;
            }
        }

        return (fullDelta, recentDelta, fullSpan);
    }
}

/// <summary>
/// Resolves true battery charge/discharge sign on laptops (such as Razer Blade 16 RZ09-0483 on 60W USB-C)
/// whose ACPI battery driver reports an unsigned positive mW magnitude while setting both Charging &amp; Discharging
/// flags during battery drain. Combines physical RemainingCapacity mWh trend with OS power flags.
/// </summary>
public static class BatteryRateSignResolver
{
    public static (long SignedRateMw, bool IsCharging, bool IsDischarging, bool WasSignCorrected) Resolve(
        long rawRateMw,
        bool? isOnAcPower,
        bool ioctlCharging,
        bool ioctlDischarging,
        bool? ntCharging,
        bool? ntDischarging,
        long? observedCapacityDeltaMwh,
        long? recentCapacityDeltaMwh = null)
    {
        if (rawRateMw == 0)
        {
            bool chg0 = ioctlCharging && !(ntDischarging == true);
            bool dis0 = ioctlDischarging || (ntDischarging == true) || isOnAcPower == false;
            return (0, chg0 && !dis0, dis0, false);
        }

        long absRate = rawRateMw == long.MinValue ? 1_000_000 : Math.Abs(rawRateMw);

        // 1. Unforgeable physical truth #1: unplugged laptop can NEVER charge its own battery.
        if (isOnAcPower == false)
        {
            return (-absRate, false, true, rawRateMw > 0);
        }

        // 2. Unforgeable physical truth #2: measurable mWh energy change over >= 3 seconds.
        // If a recent sub-window (3..20 s) has ALREADY reversed direction relative to the 90 s window
        // (e.g. discharge -> charge after a load stops), trust the recent slope instead of the stale 90 s net drop (F20).
        long? effectiveDelta = observedCapacityDeltaMwh;
        if (recentCapacityDeltaMwh.HasValue)
        {
            if (recentCapacityDeltaMwh.Value >= 2 && observedCapacityDeltaMwh is <= -2)
            {
                effectiveDelta = recentCapacityDeltaMwh.Value;
            }
            else if (recentCapacityDeltaMwh.Value <= -2 && observedCapacityDeltaMwh is >= 2)
            {
                effectiveDelta = recentCapacityDeltaMwh.Value;
            }
        }

        if (effectiveDelta.HasValue)
        {
            if (effectiveDelta.Value <= -2)
            {
                return (-absRate, false, true, rawRateMw > 0);
            }
            if (effectiveDelta.Value >= 2)
            {
                return (absRate, true, false, rawRateMw < 0);
            }
        }

        // 3. OS-reported discharging flag (SystemBatteryState.Discharging catches Razer's Chg=1+Dischg=1 bug immediately).
        bool anyDischargingFlag = ioctlDischarging || ntDischarging == true;
        if (anyDischargingFlag)
        {
            return (-absRate, false, true, rawRateMw > 0);
        }

        bool anyChargingFlag = ioctlCharging || ntCharging == true;
        if (anyChargingFlag)
        {
            return (absRate, true, false, rawRateMw < 0);
        }

        return (rawRateMw, rawRateMw > 0, rawRateMw < 0, false);
    }
}

public sealed record SystemInventory(
    DateTimeOffset CapturedAtUtc,
    HardwareFingerprint Fingerprint,
    string WindowsDisplayVersion,
    string OsArchitecture,
    string BiosReleaseDate,
    CpuTopologyInfo CpuTopology,
    IReadOnlyList<GpuAdapterInfo> Gpus,
    IReadOnlyList<DisplayModeInfo> CurrentDisplayModes,
    IReadOnlyList<DisplayModeInfo> AvailablePrimaryRefreshRates,
    IReadOnlyList<RazerDeviceInfo> RazerUsbDevices,
    IReadOnlyList<PowerSchemeInfo> PowerSchemes,
    PowerPlanSettingsSnapshot? ActivePowerSettings,
    IReadOnlyList<ConflictEntry> Conflicts,
    IReadOnlyList<GpuPreferenceEntry> GpuPreferences,
    BatterySnapshot Battery,
    bool IsElevatedProcess);

public sealed record MemorySnapshot(
    Measurement<double> UsedGb,
    Measurement<double> TotalGb,
    Measurement<double> AvailableGb,
    Measurement<int> LoadPercent)
{
    public static MemorySnapshot Empty() => new(
        Measurement<double>.Unavailable("Memory", "GB"),
        Measurement<double>.Unavailable("Memory", "GB"),
        Measurement<double>.Unavailable("Memory", "GB"),
        Measurement<int>.Unavailable("Memory", "%"));
}

public sealed record CpuFrequencySnapshot(
    Measurement<double> EffectiveGhz,
    Measurement<double> BaseMaxGhz,
    Measurement<int> ActiveLimitMhz,
    bool IsTurboActive)
{
    public static CpuFrequencySnapshot Empty() => new(
        Measurement<double>.Unavailable("CPUFreq", "GHz"),
        Measurement<double>.Unavailable("CPUFreq", "GHz"),
        Measurement<int>.Unavailable("CPUFreq", "MHz"),
        false);
}

public sealed record CpuPowerSnapshot(
    Measurement<double> PackageWatts,
    Measurement<double> CoresWatts,
    Measurement<double> IntegratedGpuWatts)
{
    public static CpuPowerSnapshot Empty() => new(
        Measurement<double>.Unavailable("RAPL Energy Meter", "W"),
        Measurement<double>.Unavailable("RAPL Energy Meter", "W"),
        Measurement<double>.Unavailable("RAPL Energy Meter", "W"));

    /// <summary>
    /// Computes a partial diagnostic sum (CPU Package + positive battery charge W) when plugged in
    /// and NOT discharging. Excludes display, RAM, SSD, fans, dGPU, and conversion losses —
    /// NEVER measured wall input, negotiated PD contract, or a guaranteed lower bound.
    /// </summary>
    public static double? ComputeVerifiedMinChargerDrawWatts(
        double? cpuPackageWatts,
        double? signedBatteryWatts,
        bool? isOnAcPower)
    {
        if (isOnAcPower != true || !cpuPackageWatts.HasValue || !double.IsFinite(cpuPackageWatts.Value) || cpuPackageWatts.Value < 0)
        {
            return null;
        }

        if (!signedBatteryWatts.HasValue || !double.IsFinite(signedBatteryWatts.Value))
        {
            return Math.Round(cpuPackageWatts.Value, 1);
        }

        // If battery is actively discharging on AC, charger is failing to cover load — do not guess input.
        if (signedBatteryWatts.Value < -0.5)
        {
            return null;
        }

        double batIn = Math.Max(0.0, signedBatteryWatts.Value);
        return Math.Round(cpuPackageWatts.Value + batIn, 1);
    }
}

public sealed record ThermalFanSnapshot(
    Measurement<int> CpuTempC,
    Measurement<int> GpuTempC,
    Measurement<int> Fan1Rpm,
    Measurement<int> Fan2Rpm,
    Measurement<string> EcFanMode,
    Measurement<string> EcPerfMode,
    Measurement<int> EcChargerWatts,
    string? EcChargerKind,
    string StatusNote,
    Measurement<int>? EcFanSetpointRpm = null,
    Measurement<int>? EcBatteryChargeLimitPercent = null,
    Measurement<int>? EcKeyboardBrightnessPercent = null,
    Measurement<bool>? EcLidLogoOn = null,
    bool IsVerifiedBlade16Hid = false,
    byte? EcChargerRawCode = null)
{
    public static ThermalFanSnapshot Empty(string note = "Thermal & fan sensors unavailable.") => new(
        Measurement<int>.Unavailable("Thermal", "°C"),
        Measurement<int>.Unavailable("Thermal", "°C"),
        Measurement<int>.Unavailable("Fan", "RPM"),
        Measurement<int>.Unavailable("Fan", "RPM"),
        Measurement<string>.Unavailable("RazerEC"),
        Measurement<string>.Unavailable("RazerEC"),
        Measurement<int>.Unavailable("RazerEC", "W"),
        null,
        note);
}

public sealed record TelemetryHistorySample(
    DateTimeOffset TimestampUtc,
    double? SignedBatteryWatts,
    double? CpuPercent,
    double? CpuGhz,
    double? RamPercent,
    bool? DiscreteGpuAwake,
    double? CpuTempC = null,
    double? GpuTempC = null,
    double? FanAvgRpm = null,
    double? BatteryPercent = null,
    double? CpuPackageWatts = null,
    double? GpuUtilizationPercent = null,
    double? GpuPowerWatts = null,
    double? GpuPowerPercent = null,
    double? GpuVramPercent = null,
    PowerSourceKind Source = PowerSourceKind.Unknown,
    long Generation = 0);

/// <summary>
/// Bounded, thread-safe in-memory rolling ring buffer for Task-Manager-style live charts.
/// Never writes personal history to disk.
/// </summary>
public sealed class TelemetryHistoryBuffer
{
    private readonly object _lock = new();
    private readonly Queue<TelemetryHistorySample> _samples = new();
    private readonly int _capacity;

    public TelemetryHistoryBuffer(int capacity = 90)
    {
        _capacity = Math.Clamp(capacity, 10, 600);
    }

    public void Add(TelemetrySnapshot snap)
    {
        bool ambiguous = snap.Battery.DirectionUncertain;
        double? watts = !ambiguous && !snap.Battery.IsRelativeUnits && snap.Battery.IsBatteryPresent &&
            snap.Battery.SignedRateMw.IsFresh(snap.CapturedAtUtc, TimeSpan.FromSeconds(30))
            ? Math.Round(snap.Battery.SignedRateMw.Value / 1000.0, 2)
            : null;
        double? cpuPct = snap.CpuUtilizationPercent.IsAvailable ? snap.CpuUtilizationPercent.Value : null;
        double? cpuGhz = snap.CpuFrequency.EffectiveGhz.IsAvailable ? snap.CpuFrequency.EffectiveGhz.Value : null;
        double? ramPct = snap.Memory.LoadPercent.IsAvailable ? snap.Memory.LoadPercent.Value : null;
        GpuAdapterInfo? dgpu = snap.Gpus.FirstOrDefault(g => g.IsDiscrete);
        bool? dgpuAwake = dgpu is null || dgpu.PowerState == GpuPowerState.Unknown
            ? null
            : dgpu.PowerState != GpuPowerState.SleepingD3;

        double? cpuTemp = snap.Thermal.CpuTempC.IsAvailable ? snap.Thermal.CpuTempC.Value : null;
        double? gpuTemp = snap.Thermal.GpuTempC.IsAvailable ? snap.Thermal.GpuTempC.Value : null;
        double? fanAvg = null;
        if (snap.Thermal.Fan1Rpm.IsAvailable && snap.Thermal.Fan2Rpm.IsAvailable)
        {
            fanAvg = Math.Round((snap.Thermal.Fan1Rpm.Value + snap.Thermal.Fan2Rpm.Value) / 2.0, 0);
        }
        else if (snap.Thermal.Fan1Rpm.IsAvailable)
        {
            fanAvg = snap.Thermal.Fan1Rpm.Value;
        }
        else if (snap.Thermal.Fan2Rpm.IsAvailable)
        {
            fanAvg = snap.Thermal.Fan2Rpm.Value;
        }

        double? batPct = snap.Battery.ChargePercent.IsAvailable ? snap.Battery.ChargePercent.Value : null;
        double? cpuPkgW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;

        double? gpuUtil = null;
        double? gpuPowW = null;
        double? gpuPowPct = null;
        double? gpuVramPct = null;
        if (dgpu is not null)
        {
            if (dgpu.PowerState == GpuPowerState.SleepingD3)
            {
                gpuUtil = 0.0;
                gpuPowW = 0.0;
                gpuPowPct = 0.0;
                gpuVramPct = 0.0;
            }
            else
            {
                gpuUtil = dgpu.UtilizationPercent;
                gpuPowW = dgpu.PowerWatts;
                gpuPowPct = dgpu.PowerPercent;
                if (dgpu.DedicatedVramUsedMb is double u && dgpu.DedicatedVramTotalMb is double t && t > 0)
                {
                    gpuVramPct = Math.Round(Math.Clamp(u / t * 100.0, 0.0, 100.0), 1);
                }
            }
        }

        AddSample(new TelemetryHistorySample(
            snap.CapturedAtUtc, watts, cpuPct, cpuGhz, ramPct, dgpuAwake,
            cpuTemp, gpuTemp, fanAvg, batPct, cpuPkgW,
            gpuUtil, gpuPowW, gpuPowPct, gpuVramPct, snap.DetectedPowerSource, snap.ConnectionGeneration));
    }

    public void AddSample(TelemetryHistorySample sample)
    {
        lock (_lock)
        {
            _samples.Enqueue(sample);
            while (_samples.Count > _capacity)
            {
                _samples.Dequeue();
            }
        }
    }

    public IReadOnlyList<TelemetryHistorySample> GetSamples()
    {
        lock (_lock)
        {
            return _samples.ToList();
        }
    }

    /// <summary>
    /// Recent time-weighted flow on one connection. Do not infer sleep during missing D-state
    /// readings or count a burst of dashboard refreshes as extra time in a state.
    /// </summary>
    public (double? NetWatts, double FlowSeconds, double? SleepPercent, double GpuSeconds) RecentTrend()
    {
        var samples = GetSamples();
        if (samples.Count < 2) return default;
        var end = samples[^1];
        double wattSeconds = 0, flowSeconds = 0, sleepSeconds = 0, gpuSeconds = 0;
        for (int i = samples.Count - 1; i > 0; i--)
        {
            var a = samples[i - 1];
            var b = samples[i];
            double dt = (b.TimestampUtc - a.TimestampUtc).TotalSeconds;
            if (a.Generation != end.Generation || a.Source != end.Source ||
                (end.TimestampUtc - a.TimestampUtc).TotalSeconds > 120 || dt < 0 || dt > 45)
                break;
            if (a.SignedBatteryWatts is double x && b.SignedBatteryWatts is double y)
            {
                wattSeconds += dt * (x + y) / 2;
                flowSeconds += dt;
            }
            if (a.DiscreteGpuAwake is bool awake && b.DiscreteGpuAwake.HasValue)
            {
                gpuSeconds += dt;
                if (!awake) sleepSeconds += dt;
            }
        }
        return (flowSeconds > 0 ? wattSeconds / flowSeconds : null, flowSeconds,
            gpuSeconds > 0 ? 100 * sleepSeconds / gpuSeconds : null, gpuSeconds);
    }

    public (double? AvgWatts, double? MinWatts, double? MaxWatts, double? GpuSleepPercent) GetSummary()
    {
        lock (_lock)
        {
            var watts = _samples.Where(s => s.SignedBatteryWatts.HasValue).Select(s => s.SignedBatteryWatts!.Value).ToList();
            double? avgW = watts.Count > 0 ? watts.Average() : null;
            double? minW = watts.Count > 0 ? watts.Min() : null;
            double? maxW = watts.Count > 0 ? watts.Max() : null;

            var gpu = _samples.Where(s => s.DiscreteGpuAwake.HasValue).Select(s => s.DiscreteGpuAwake!.Value).ToList();
            double? sleepPct = gpu.Count > 0 ? Math.Round((gpu.Count(awake => !awake) / (double)gpu.Count) * 100.0, 0) : null;

            return (avgW, minW, maxW, sleepPct);
        }
    }

    public (double? AvgCpuC, double? PeakCpuC, double? PeakGpuC, double? PeakFanRpm) GetThermalSummary()
    {
        lock (_lock)
        {
            var cpu = _samples.Where(s => s.CpuTempC.HasValue).Select(s => s.CpuTempC!.Value).ToList();
            var gpu = _samples.Where(s => s.GpuTempC.HasValue).Select(s => s.GpuTempC!.Value).ToList();
            var fan = _samples.Where(s => s.FanAvgRpm.HasValue).Select(s => s.FanAvgRpm!.Value).ToList();

            return (
                cpu.Count > 0 ? Math.Round(cpu.Average(), 1) : null,
                cpu.Count > 0 ? cpu.Max() : null,
                gpu.Count > 0 ? gpu.Max() : null,
                fan.Count > 0 ? fan.Max() : null);
        }
    }

    public (double? StartPercent, double? CurrentPercent, double? DeltaPercent) GetBatteryPercentSummary()
    {
        lock (_lock)
        {
            var pcts = _samples.Where(s => s.BatteryPercent.HasValue).Select(s => s.BatteryPercent!.Value).ToList();
            if (pcts.Count == 0)
            {
                return (null, null, null);
            }
            double start = pcts[0];
            double current = pcts[^1];
            return (start, current, Math.Round(current - start, 1));
        }
    }

    public (double? AvgCpuWatts, double? PeakCpuWatts) GetCpuPowerSummary()
    {
        lock (_lock)
        {
            var vals = _samples.Where(s => s.CpuPackageWatts.HasValue).Select(s => s.CpuPackageWatts!.Value).ToList();
            return (
                vals.Count > 0 ? Math.Round(vals.Average(), 1) : null,
                vals.Count > 0 ? Math.Round(vals.Max(), 1) : null);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _samples.Clear();
        }
    }
}

public sealed record TelemetrySnapshot(
    DateTimeOffset CapturedAtUtc,
    BatterySnapshot Battery,
    Measurement<double> CpuUtilizationPercent,
    IReadOnlyList<GpuAdapterInfo> Gpus,
    DisplayModeInfo? PrimaryDisplay,
    PowerSourceKind DetectedPowerSource,
    bool SystemSuspended,
    bool DisplayOff,
    bool HasActiveHeavyWorkload,
    bool HasActiveAiWorkload,
    string? ActiveForegroundProcess,
    IReadOnlyList<string> DetectedWorkloadHints,
    MemorySnapshot? MemoryOverride = null,
    CpuFrequencySnapshot? CpuFrequencyOverride = null,
    ThermalFanSnapshot? ThermalOverride = null,
    CpuPowerSnapshot? CpuPowerOverride = null,
    long ConnectionGeneration = 0)
{
    public MemorySnapshot Memory => MemoryOverride ?? MemorySnapshot.Empty();
    public CpuFrequencySnapshot CpuFrequency => CpuFrequencyOverride ?? CpuFrequencySnapshot.Empty();
    public ThermalFanSnapshot Thermal => ThermalOverride ?? ThermalFanSnapshot.Empty();
    public CpuPowerSnapshot CpuPower => CpuPowerOverride ?? CpuPowerSnapshot.Empty();
}

public sealed record CapabilityEntry(
    string Id,
    string Name,
    AccessLevel RequiredLevel,
    CapabilityState State,
    string Reason);

public sealed record OperationResult(
    bool Succeeded,
    string Operation,
    string Message,
    bool WasRejectedBySafeCore = false,
    bool WasVerifiedByReadBack = false,
    bool RolledBack = false)
{
    public static OperationResult Ok(string op, string message, bool verified = true) =>
        new(true, op, message, false, verified, false);

    public static OperationResult Rejected(string op, string reason) =>
        new(false, op, reason, true, false, false);

    public static OperationResult Failed(string op, string reason, bool rolledBack = false) =>
        new(false, op, reason, false, false, rolledBack);
}

public sealed record GovernorDecision(
    DateTimeOffset TimestampUtc,
    GovernorState State,
    ProfileId TargetProfile,
    ProfilePolicy EffectivePolicy,
    PowerSourceKind ClassifiedSource,
    int DrainConstraintStep,
    bool ShouldApply,
    string Headline,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings)
{
    public ProfileId? VerifiedProfile { get; init; }
    public bool TargetVerified { get; init; }
    public string? SupplyWarning { get; init; }
}

public enum OemWriteOutcome
{
    VerifiedApplied,
    RejectedBeforeWrite,
    WriteSentUnconfirmed,
}

public enum JournalReadStatus
{
    Missing,
    Valid,
    Corrupt,
    UnsupportedSchema,
    IoError,
    MissingPrimaryWithBackup,
}

public enum RestoreResourceOutcome
{
    Restored,
    AlreadyVerified,
    Deferred,
    Failed,
    MissingOriginal,
    AmbiguousLegacy,
    /// <summary>
    /// Legacy non-cooling OEM record retired with a durable migration receipt because
    /// the shipping backend intentionally restricts hardware writes to cooling only (F35).
    /// Distinct from AlreadyVerified because live non-cooling hardware state was not verified.
    /// </summary>
    RetiredUnsupported,
}

public sealed record RestoreResourceResult(
    string ResourceId,
    string ResourceLabel,
    RestoreResourceOutcome Outcome,
    string Message,
    bool IsSafetyCritical = false,
    string? RetryHint = null)
{
    public bool IsResolved => Outcome is RestoreResourceOutcome.Restored
        or RestoreResourceOutcome.AlreadyVerified
        or RestoreResourceOutcome.RetiredUnsupported;
}

public sealed record RestoreSummary(
    JournalReadStatus InitialJournalStatus,
    bool IsComplete,
    bool IsVerifiedNoOp,
    IReadOnlyList<RestoreResourceResult> Resources,
    int PendingCount,
    string? FinalizationError = null,
    string? RetryInstruction = null)
{
    public bool HasSafetyFailure => Resources.Any(r => r.IsSafetyCritical && !r.IsResolved);
    public IReadOnlyList<RestoreResourceResult> Unresolved => Resources.Where(r => !r.IsResolved).ToList();

    public IReadOnlyList<OperationResult> ToOperationResults()
    {
        var list = new List<OperationResult>(Resources.Count + (FinalizationError is null ? 0 : 1));
        foreach (RestoreResourceResult r in Resources)
        {
            list.Add(r.IsResolved
                ? OperationResult.Ok(r.ResourceId, r.Message, verified: true)
                : OperationResult.Failed(r.ResourceId, r.Message));
        }

        if (!string.IsNullOrWhiteSpace(FinalizationError))
        {
            list.Add(OperationResult.Failed("JournalFinalize", $"Recovery journal persistence failed: {FinalizationError}"));
        }

        if (list.Count == 0 && !IsComplete)
        {
            list.Add(OperationResult.Failed("Restore", RetryInstruction ?? "Recovery is incomplete."));
        }

        return list;
    }
}
