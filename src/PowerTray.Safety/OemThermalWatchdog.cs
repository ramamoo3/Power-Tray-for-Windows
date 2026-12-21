using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Safety;

public readonly record struct WatchdogVerdict(bool MustRevertToAuto, string? Reason);

/// <summary>
/// Mandatory safety watchdog for manual fan speed mode on Razer Blade 16 (2023, PID 0x029F).
/// Because manual fan mode does not auto-ramp under load on this firmware, the watchdog immediately
/// forces fans back to OEM Auto whenever CPU (&gt;=82°C) or GPU (&gt;=78°C) temperatures reach safety limits,
/// EC sensors are disabled, or either required temperature sensor becomes stale/unavailable (&gt;=10s).
/// Uses monotonic elapsed time so wall-clock adjustments cannot mask stale sensors.
/// </summary>
public sealed class OemThermalWatchdog
{
    public const int CpuAutoRevertThresholdC = FanCurves.CpuReleaseC;
    public const int GpuAutoRevertThresholdC = FanCurves.GpuReleaseC;
    public const int MaxMissingTelemetrySeconds = 10;

    /// <summary>
    /// Returns the sensor value only when it is available AND firmware-reported (never OS/ACPI fallback).
    /// </summary>
    public static int? GetFirmwareTempOrNull(Measurement<int> sample) =>
        sample.IsAvailable && sample.Quality == MeasurementQuality.FirmwareReported
            ? sample.Value
            : null;

    /// <summary>
    /// True only when both CPU and GPU temperatures are present, firmware-reported, and within the watchdog freshness window.
    /// </summary>
    public static bool AreFirmwareTempsFresh(
        ThermalFanSnapshot? thermal,
        DateTimeOffset nowUtc,
        int maxAgeSeconds = MaxMissingTelemetrySeconds)
    {
        if (thermal is null)
        {
            return false;
        }

        TimeSpan maxAge = TimeSpan.FromSeconds(maxAgeSeconds);
        return thermal.CpuTempC.IsAvailable &&
               thermal.CpuTempC.Quality == MeasurementQuality.FirmwareReported &&
               thermal.CpuTempC.IsFresh(nowUtc, maxAge) &&
               thermal.GpuTempC.IsAvailable &&
               thermal.GpuTempC.Quality == MeasurementQuality.FirmwareReported &&
               thermal.GpuTempC.IsFresh(nowUtc, maxAge);
    }

    private readonly IMonotonicClock _monoClock;
    private readonly object _lock = new();
    private bool _supervisionActive;
    private int? _activeManualFanRpm;
    private double? _lastCpuValidMono;
    private double? _lastGpuValidMono;
    private DateTimeOffset? _lastValidTempUtc;
    private double? _armUtcBaseMono;
    private DateTimeOffset? _armUtcBase;

    public OemThermalWatchdog(IMonotonicClock? monotonicClock = null)
    {
        _monoClock = monotonicClock ?? new StopwatchMonotonicClock();
    }

    public int? ActiveManualFanRpm
    {
        get { lock (_lock) { return _activeManualFanRpm; } }
    }

    public bool IsSupervisionActive
    {
        get { lock (_lock) { return _supervisionActive || _activeManualFanRpm.HasValue; } }
    }

    public DateTimeOffset? LastValidTempUtc
    {
        get { lock (_lock) { return _lastValidTempUtc; } }
    }

    public void SetManualFan(int rpm, DateTimeOffset nowUtc)
    {
        double mono = _monoClock.ElapsedSeconds;
        SetManualFan(rpm, nowUtc, mono);
    }

    public void SetManualFan(int rpm, DateTimeOffset nowUtc, double nowMonoSeconds)
    {
        lock (_lock)
        {
            _supervisionActive = true;
            _activeManualFanRpm = rpm;
            _lastCpuValidMono = nowMonoSeconds;
            _lastGpuValidMono = nowMonoSeconds;
            _lastValidTempUtc = nowUtc;
            _armUtcBase = nowUtc;
            _armUtcBaseMono = nowMonoSeconds;
        }
    }

    /// <summary>
    /// Marks supervision active without assuming a confirmed manual RPM (e.g., while applying or recovering).
    /// </summary>
    public void EnsureSupervisionActive(DateTimeOffset nowUtc, double? nowMonoSeconds = null)
    {
        double mono = nowMonoSeconds ?? _monoClock.ElapsedSeconds;
        lock (_lock)
        {
            _supervisionActive = true;
            _lastCpuValidMono ??= mono;
            _lastGpuValidMono ??= mono;
            _lastValidTempUtc ??= nowUtc;
            _armUtcBase ??= nowUtc;
            _armUtcBaseMono ??= mono;
        }
    }

    public void InvalidateSamples()
    {
        lock (_lock)
        {
            _lastCpuValidMono = null;
            _lastGpuValidMono = null;
            _lastValidTempUtc = null;
        }
    }

    public void ClearManualFan()
    {
        lock (_lock)
        {
            _supervisionActive = false;
            _activeManualFanRpm = null;
            _lastCpuValidMono = null;
            _lastGpuValidMono = null;
            _lastValidTempUtc = null;
            _armUtcBase = null;
            _armUtcBaseMono = null;
        }
    }

    /// <summary>
    /// Backward-compatible wrapper using wall-clock offset mapped relative to arm time
    /// when caller does not supply separate per-sensor monotonic acquisition timestamps.
    /// </summary>
    public WatchdogVerdict Evaluate(DateTimeOffset nowUtc, int? cpuTempC, int? gpuTempC, bool ecSensorsEnabled)
    {
        double nowMono;
        lock (_lock)
        {
            if (_armUtcBase.HasValue && _armUtcBaseMono.HasValue)
            {
                nowMono = _armUtcBaseMono.Value + (nowUtc - _armUtcBase.Value).TotalSeconds;
            }
            else
            {
                nowMono = _monoClock.ElapsedSeconds;
            }
        }

        double? cpuSampleMono = cpuTempC.HasValue ? nowMono : null;
        double? gpuSampleMono = gpuTempC.HasValue ? nowMono : null;
        return EvaluateMonotonic(nowMono, nowUtc, cpuTempC, cpuSampleMono, gpuTempC, gpuSampleMono, ecSensorsEnabled);
    }

    /// <summary>
    /// Evaluates thermal thresholds and per-sensor freshness using monotonic elapsed seconds.
    /// Cached repaints pass the original acquisition timestamp so they can NEVER refresh freshness.
    /// </summary>
    public WatchdogVerdict EvaluateMonotonic(
        double nowMonoSeconds,
        DateTimeOffset nowUtc,
        int? cpuTempC,
        double? cpuSampleMonoSeconds,
        int? gpuTempC,
        double? gpuSampleMonoSeconds,
        bool ecSensorsEnabled)
    {
        lock (_lock)
        {
            if (!_supervisionActive && !_activeManualFanRpm.HasValue)
            {
                return new WatchdogVerdict(false, null);
            }

            if (!ecSensorsEnabled)
            {
                return new WatchdogVerdict(
                    true,
                    "EC thermal sensors disabled while in manual fan mode — reverted to OEM Auto.");
            }

            if (cpuTempC is >= CpuAutoRevertThresholdC)
            {
                return new WatchdogVerdict(
                    true,
                    $"CPU reached {cpuTempC}°C (≥ {CpuAutoRevertThresholdC}°C watchdog limit) — fans reverted to OEM Auto.");
            }

            if (gpuTempC is >= GpuAutoRevertThresholdC)
            {
                return new WatchdogVerdict(
                    true,
                    $"GPU reached {gpuTempC}°C (≥ {GpuAutoRevertThresholdC}°C watchdog limit) — fans reverted to OEM Auto.");
            }

            if (cpuTempC.HasValue && cpuSampleMonoSeconds.HasValue)
            {
                if (!_lastCpuValidMono.HasValue || cpuSampleMonoSeconds.Value > _lastCpuValidMono.Value)
                {
                    _lastCpuValidMono = cpuSampleMonoSeconds.Value;
                }
            }

            if (gpuTempC.HasValue && gpuSampleMonoSeconds.HasValue)
            {
                if (!_lastGpuValidMono.HasValue || gpuSampleMonoSeconds.Value > _lastGpuValidMono.Value)
                {
                    _lastGpuValidMono = gpuSampleMonoSeconds.Value;
                }
            }

            bool cpuFresh = _lastCpuValidMono.HasValue && (nowMonoSeconds - _lastCpuValidMono.Value) < MaxMissingTelemetrySeconds;
            bool gpuFresh = _lastGpuValidMono.HasValue && (nowMonoSeconds - _lastGpuValidMono.Value) < MaxMissingTelemetrySeconds;

            if (!cpuFresh && !gpuFresh)
            {
                return new WatchdogVerdict(
                    true,
                    $"EC temperature telemetry unavailable for ≥ {MaxMissingTelemetrySeconds}s — fans reverted to OEM Auto.");
            }

            if (!cpuFresh)
            {
                return new WatchdogVerdict(
                    true,
                    $"EC CPU temperature sensor stale/unavailable for ≥ {MaxMissingTelemetrySeconds}s — fans reverted to OEM Auto.");
            }

            if (!gpuFresh)
            {
                return new WatchdogVerdict(
                    true,
                    $"EC GPU temperature sensor stale/unavailable for ≥ {MaxMissingTelemetrySeconds}s — fans reverted to OEM Auto.");
            }

            _lastValidTempUtc = nowUtc;
            return new WatchdogVerdict(false, null);
        }
    }
}
