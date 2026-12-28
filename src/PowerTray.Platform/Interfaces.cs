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
/// Typed dual-zone 0x0d82 verification snapshot requiring distinct Zone 1 and Zone 2 responses.
/// </summary>
public sealed record RazerDualZoneFanModeState(
    string? Zone1PerfMode,
    string? Zone1FanMode,
    string? Zone2PerfMode,
    string? Zone2FanMode)
{
    public bool BothZonesConfirmedAuto =>
        string.Equals(Zone1FanMode, "Auto", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Zone2FanMode, "Auto", StringComparison.OrdinalIgnoreCase);

    public bool AnyZoneReportsManual =>
        string.Equals(Zone1FanMode, "Manual", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Zone2FanMode, "Manual", StringComparison.OrdinalIgnoreCase);

    public bool BothZonesMatchPresetAndAuto(RazerSafePerfPreset preset) =>
        BothZonesConfirmedAuto &&
        string.Equals(Zone1PerfMode, preset.ToString(), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Zone2PerfMode, preset.ToString(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Audited, opt-in standard-user USB HID control interface for verified Razer Blade 16 (2023, PID 0x029F).
/// Zero kernel drivers, zero admin privileges, zero voltage/overclock/BIOS writes.
/// </summary>
public interface IRazerOemControlBackend
{
    bool IsVerifiedBlade16Available { get; }
    bool SupportsNonCoolingOemControls => true;
    bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error);
    bool TrySetFanManualRpm(int rpm, out string error);

    // A curve tick must never re-enter Manual after another controller selected Auto.
    bool TryUpdateFanTarget(int previousRpm, int rpm, out string error)
    {
        error = "This controller cannot verify an active manual session.";
        return false;
    }

    bool TrySetBatteryChargeLimit(int percent, out string error);
    bool TrySetKeyboardBrightness(int percent, out string error);
    bool TrySetLidLogoPower(bool enabled, out string error);
    bool TryReadBatteryChargeLimit(out int percent);
    bool TryReadKeyboardBrightness(out int percent);
    bool TryReadLidLogoPower(out bool enabled);
    bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode);
    bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state);

    bool TryConfirmBothZonesFanAuto() =>
        TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state) &&
        state is { BothZonesConfirmedAuto: true };

    OemWriteOutcome SetFanAutoDetailed(RazerSafePerfPreset perfPreset, out string error) =>
        TrySetFanAuto(perfPreset, out error) ? OemWriteOutcome.VerifiedApplied : OemWriteOutcome.WriteSentUnconfirmed;

    OemWriteOutcome SetBatteryChargeLimitDetailed(int percent, out string error) =>
        TrySetBatteryChargeLimit(percent, out error) ? OemWriteOutcome.VerifiedApplied : OemWriteOutcome.WriteSentUnconfirmed;

    OemWriteOutcome SetKeyboardBrightnessDetailed(int percent, out string error) =>
        TrySetKeyboardBrightness(percent, out error) ? OemWriteOutcome.VerifiedApplied : OemWriteOutcome.WriteSentUnconfirmed;

    OemWriteOutcome SetLidLogoPowerDetailed(bool enabled, out string error) =>
        TrySetLidLogoPower(enabled, out error) ? OemWriteOutcome.VerifiedApplied : OemWriteOutcome.WriteSentUnconfirmed;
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
    bool TryReadRawPreferenceValue(string executablePath, out string? rawValue, out string error)
    {
        rawValue = ReadRawPreferenceValue(executablePath);
        error = string.Empty;
        return true;
    }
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

    /// <summary>
    /// Target-bound refresh switch verifying device name, geometry, and stable monitor device path
    /// immediately before applying so a hotplug or dock topology swap cannot redirect the write (F18).
    /// </summary>
    bool TrySetRefreshRateForTarget(DisplayModeInfo expectedTarget, int refreshHz, out string error)
    {
        DisplayModeInfo? live = GetPrimaryCurrentMode();
        if (live is null ||
            !string.Equals(live.DeviceName, expectedTarget.DeviceName, StringComparison.OrdinalIgnoreCase) ||
            live.Width != expectedTarget.Width ||
            live.Height != expectedTarget.Height ||
            (!string.IsNullOrWhiteSpace(expectedTarget.MonitorDevicePath) &&
             !string.Equals(live.MonitorDevicePath, expectedTarget.MonitorDevicePath, StringComparison.OrdinalIgnoreCase)))
        {
            error = "Display topology or physical monitor changed before refresh rate apply.";
            return false;
        }
        return TrySetRefreshRate(refreshHz, out error);
    }
}

public interface IPowerBackend
{
    IReadOnlyList<PowerSchemeInfo> ListSchemes();
    PowerPlanSettingsSnapshot? ReadActiveSchemeSettings();
    PowerPlanSettingsSnapshot? ReadSchemeSettings(Guid schemeGuid);
    bool TryGetOrCreateManagedScheme(Guid baseSchemeGuid, out Guid managedSchemeGuid, out string error, Guid? knownManagedSchemeGuid = null);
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
