namespace PowerTray.Safety;

public readonly record struct WatchdogVerdict(bool MustRevertToAuto, string? Reason);

/// <summary>
/// Mandatory safety watchdog for manual fan speed mode on Razer Blade 16 (2023, PID 0x029F).
/// Because manual fan mode does not auto-ramp under load on this firmware, the watchdog immediately
/// forces fans back to OEM Auto whenever CPU/GPU temperatures reach safety limits, EC sensors are
/// disabled, or temperature telemetry becomes stale/unavailable.
/// </summary>
public sealed class OemThermalWatchdog
{
    public const int CpuAutoRevertThresholdC = 82;
    public const int GpuAutoRevertThresholdC = 78;
    public const int MaxMissingTelemetrySeconds = 10;

    private readonly object _lock = new();
    private int? _activeManualFanRpm;
    private DateTimeOffset? _lastValidTempUtc;

    public int? ActiveManualFanRpm
    {
        get
        {
            lock (_lock)
            {
                return _activeManualFanRpm;
            }
        }
    }

    public DateTimeOffset? LastValidTempUtc
    {
        get
        {
            lock (_lock)
            {
                return _lastValidTempUtc;
            }
        }
    }

    public void SetManualFan(int rpm, DateTimeOffset nowUtc)
    {
        lock (_lock)
        {
            _activeManualFanRpm = rpm;
            _lastValidTempUtc = nowUtc;
        }
    }

    public void ClearManualFan()
    {
        lock (_lock)
        {
            _activeManualFanRpm = null;
            _lastValidTempUtc = null;
        }
    }

    public WatchdogVerdict Evaluate(DateTimeOffset nowUtc, int? cpuTempC, int? gpuTempC, bool ecSensorsEnabled)
    {
        lock (_lock)
        {
            if (!_activeManualFanRpm.HasValue)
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

            if (!cpuTempC.HasValue && !gpuTempC.HasValue)
            {
                if (!_lastValidTempUtc.HasValue ||
                    (nowUtc - _lastValidTempUtc.Value) >= TimeSpan.FromSeconds(MaxMissingTelemetrySeconds))
                {
                    return new WatchdogVerdict(
                        true,
                        $"EC temperature telemetry unavailable for ≥ {MaxMissingTelemetrySeconds}s — fans reverted to OEM Auto.");
                }

                return new WatchdogVerdict(false, null);
            }

            _lastValidTempUtc = nowUtc;
            return new WatchdogVerdict(false, null);
        }
    }
}
