using PowerTray.Core;

namespace PowerTray.Platform;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public interface IMonotonicClock
{
    double ElapsedSeconds { get; }
}

public sealed class StopwatchMonotonicClock : IMonotonicClock
{
    private static readonly long StartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
    public double ElapsedSeconds =>
        (System.Diagnostics.Stopwatch.GetTimestamp() - StartTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
}

public interface ISystemInfoReader
{
    HardwareFingerprint ReadFingerprint();
    CpuTopologyInfo ReadCpuTopology();
    IReadOnlyList<RazerDeviceInfo> ReadRazerUsbDevices();
    string ReadBiosReleaseDate();
    string ReadWindowsDisplayVersion();
    bool IsProcessElevated();
}

public interface IBatteryReader
{
    BatterySnapshot ReadBattery();
}

public interface ICpuTelemetryReader
{
    Measurement<double> ReadTotalUtilizationPercent();
}

public interface IMemoryReader
{
    MemorySnapshot ReadMemory();
}

public interface ICpuFrequencyReader
{
    CpuFrequencySnapshot ReadFrequency();
}

public interface ICpuPowerReader : IDisposable
{
    /// <summary>
    /// Standard-user read-only CPU package/cores/iGPU wattage via Windows Energy Meter PDH counters
    /// (zero WinRing0, zero kernel drivers, zero admin).
    /// </summary>
    CpuPowerSnapshot ReadCpuPower(int primeDelayMs = 0);
}

public interface IThermalFanReader : IDisposable
{
    /// <summary>
    /// Strictly read-only temperature and fan RPM telemetry (zero EC writes, zero GPU wake).
    /// </summary>
    ThermalFanSnapshot ReadThermalAndFans(bool allowEcHid);
}

/// <summary>
/// Audited, opt-in standard-user USB HID control interface for verified Razer Blade 16 (2023, PID 0x029F).
/// Zero kernel drivers, zero admin privileges, zero voltage/overclock/BIOS writes.
/// </summary>
public interface IRazerOemControlBackend
{
    bool IsVerifiedBlade16Available { get; }
    bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error);
    bool TrySetFanManualRpm(int rpm, out string error);
    bool TrySetBatteryChargeLimit(int percent, out string error);
    bool TrySetKeyboardBrightness(int percent, out string error);
    bool TrySetLidLogoPower(bool enabled, out string error);
    bool TryReadBatteryChargeLimit(out int percent);
    bool TryReadKeyboardBrightness(out int percent);
    bool TryReadLidLogoPower(out bool enabled);
    bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode);
    bool TryConfirmBothZonesFanAuto() =>
        TryReadPerfAndFanMode(out _, out string? fanMode) &&
        string.Equals(fanMode, "Auto", StringComparison.OrdinalIgnoreCase);
}

public interface IGpuMonitor
{
    /// <summary>
    /// Must NEVER wake a sleeping discrete GPU (no NVML, no Direct3D device creation).
    /// </summary>
    IReadOnlyList<GpuAdapterInfo> ReadAdaptersWakeSafe();
}

public interface IGpuPreferenceStore
{
    IReadOnlyList<GpuPreferenceEntry> ReadKnownPreferences();
    GpuPreferenceMode ReadPreference(string executablePath);
    string? ReadRawPreferenceValue(string executablePath);
    bool TrySetPreference(string executablePath, GpuPreferenceMode mode, out string error);
    bool TrySetRawPreferenceValue(string executablePath, string? rawValue, out string error);
    bool TryRemovePreference(string executablePath, out string error);
    void OpenWindowsGraphicsSettings();
}

public interface IDisplayBackend
{
    IReadOnlyList<DisplayModeInfo> GetCurrentModes();
    IReadOnlyList<DisplayModeInfo> GetPrimaryAvailableModes();
    DisplayModeInfo? GetPrimaryCurrentMode();
    bool TryValidateRefreshRate(int refreshHz, out string error);
    bool TrySetRefreshRate(int refreshHz, out string error);
}

public interface IPowerBackend
{
    IReadOnlyList<PowerSchemeInfo> ListSchemes();
    PowerPlanSettingsSnapshot? ReadActiveSchemeSettings();
    PowerPlanSettingsSnapshot? ReadSchemeSettings(Guid schemeGuid);
    bool TryGetOrCreateManagedScheme(Guid baseSchemeGuid, out Guid managedSchemeGuid, out string error);
    bool TryApplyPolicyToScheme(Guid schemeGuid, ProfilePolicy policy, out string error, ProfilePolicy? dcPolicy = null);
    bool TryActivateScheme(Guid schemeGuid, out string error);
    bool TrySetPowerModeOverlays(WindowsPowerModeOverlay acOverlay, WindowsPowerModeOverlay dcOverlay, out string error);
    bool TryReadPowerModeOverlays(out WindowsPowerModeOverlay? acOverlay, out WindowsPowerModeOverlay? dcOverlay);
    bool VerifyPolicyApplied(Guid schemeGuid, ProfilePolicy expectedPolicy, out string details, ProfilePolicy? expectedDcPolicy = null);
}

public interface IConflictDetector
{
    IReadOnlyList<ConflictEntry> DetectConflicts();
}

public interface IWorkloadSignalReader
{
    (string? ForegroundProcess, IReadOnlyList<string> RunningKnownHints, bool HasActiveAiHint, bool HasActiveHeavyHint) ReadSignals(
        IReadOnlyList<GpuAdapterInfo> gpus);
}
