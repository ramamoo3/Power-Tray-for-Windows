using PowerTray.Core;

namespace PowerTray.Governor;

// Independent of DrainMonitor. Only observed pack energy can corroborate a low-input warning.
public sealed record ChargeReport(string Status, string Evidence, string? Event = null,
    double? LossWatts = null, bool SampleLoad = false, bool Recovered = false)
{
    public static readonly ChargeReport Empty = new("Waiting for battery telemetry", "");
}

public sealed class ChargeDiagnostics
{
    public const double MaxHiddenSampleWindowSeconds = 90.0;

    private readonly Queue<(DateTimeOffset At, uint Energy)> _points = new();
    private (long Generation, bool Online)? _connection;
    private int? _lastKnownClass;
    private DateTimeOffset _lastDrop, _lastRise, _sampleUntil;
    private uint _initial, _previous;
    private string _state = "";
    private bool _losing;
    private bool _sampleEpisodeStarted;
    private bool _sampleEpisodeExhausted;
    public void Reset()
    {
        _points.Clear();
        _connection = null;
        _lastKnownClass = null;
        _state = "";
        _losing = false;
        _sampleEpisodeStarted = false;
        _sampleEpisodeExhausted = false;
        _sampleUntil = default;
        _lastRise = _lastDrop = default;
    }

    public ChargeReport Observe(TelemetrySnapshot s, AppConfig config)
    {
        var b = s.Battery;
        var now = s.CapturedAtUtc;
        var freshness = TimeSpan.FromSeconds(config.TelemetryStaleSeconds);
        if (s.SystemSuspended || !b.IsBatteryPresent || b.IsRelativeUnits ||
            !b.IsOnAcPower.IsFresh(now, freshness) || !b.CurrentCapacityMwh.IsFresh(now, freshness))
        {
            Reset();
            return ChargeReport.Empty;
        }
        bool ac = b.IsOnAcPower.Value;
        var ec = s.Thermal.EcChargerWatts;
        int? watts = ac && ec.IsFresh(now, TimeSpan.FromSeconds(Math.Max(45, config.TelemetryStaleSeconds)))
            ? ec.Value : null;
        // Preserve continuity across transient EC HID misses (e.g. 100 W -> null -> 100 W);
        // only reset on a real disconnect/reconnect or a contradictory non-null charger class change.
        bool contradictoryClass = ac && watts.HasValue && _lastKnownClass.HasValue && watts.Value != _lastKnownClass.Value;
        int? effectiveClass = ac ? (watts ?? _lastKnownClass) : null;
        string source = !ac ? "On battery" : effectiveClass is int w ? $"AC · {w} W class" : "AC · class unknown";
        var key = (s.ConnectionGeneration, ac);
        uint cap = b.CurrentCapacityMwh.Value;
        double maxGapSeconds = Math.Max(45.0, config.IdlePollIntervalSeconds * 3.0);
        DateTimeOffset lastPointAt = _points.Count > 0 ? _points.Last().At : default;
        bool restart = _connection != key || contradictoryClass || _points.Count == 0 ||
            now < lastPointAt || (now - lastPointAt).TotalSeconds > maxGapSeconds;
        if (restart)
        {
            Reset();
            _connection = key;
            _lastKnownClass = ac ? watts : null;
            _sampleUntil = default;
            _initial = _previous = cap;
            lastPointAt = now;
        }
        else if (ac && watts.HasValue)
        {
            _lastKnownClass = watts.Value;
        }

        double lastStepSec = _points.Count > 0 ? Math.Max(0, (now - lastPointAt).TotalSeconds) : 0;
        if (cap < _previous) _lastDrop = now;
        if (cap > _previous) _lastRise = now;
        _previous = cap;
        if (_points.Count == 0 || now > lastPointAt) _points.Enqueue((now, cap));
        double windowMaxSec = Math.Max(75.0, config.IdlePollIntervalSeconds * 5.0);
        while (_points.Count > 128 || (now - _points.Peek().At).TotalSeconds > windowMaxSec) _points.Dequeue();
        var first = _points.Peek();
        double span = (now - first.At).TotalSeconds;
        double dropMwh = first.Energy - (double)cap;
        double loss = span > 0 ? dropMwh * 3.6 / span : 0;
        var mid = _points.Last(p => (now - p.At).TotalSeconds >= span / 2);

        // Adapt drop freshness to observed poll cadence (15 s on active 3-5 s polls; ~20 s on 15 s idle polls).
        double dropWindowSec = lastStepSec >= 12.0 ? Math.Max(15.0, lastStepSec + 5.0) : 15.0;
        bool falling = _lastDrop > _lastRise && (now - _lastDrop).TotalSeconds < dropWindowSec;

        // Ignore 15 mWh LSB relaxation ticks while parked neutrally at a charge cap (e.g. 80% Battery Care),
        // while still catching stuck-at-0-mW fuel gauges on real drain (>= 3 W).
        bool neutralAtCap = b.SignedRateMw.IsAvailable && !b.IsDischarging && b.SignedRateMw.Value >= -500;
        bool realDrainRate = loss >= 2.0 && dropMwh >= 80.0 && (!neutralAtCap || loss >= 3.0);
        bool deficit = span >= 60 && falling && first.Energy > mid.Energy && mid.Energy > cap && realDrainRate;
        bool stable = span >= 30 && (now - _lastDrop).TotalSeconds >= 30;
        string state = "Checking flow";
        if (!ac) state = "Disconnected";
        else if (deficit)
        {
            if (!_sampleEpisodeStarted)
            {
                _sampleEpisodeStarted = true;
                _sampleUntil = now.AddSeconds(60);
            }
            state = "Sustained loss";
            _losing = true;
        }
        else if (stable)
        {
            state = (now - _lastRise).TotalSeconds < 30 ? "Gaining charge" : "Capacity flat";
            if (_losing) state = "Recovery · " + state;
            _losing = false;
            _sampleEpisodeStarted = false;
            _sampleEpisodeExhausted = false;
            _sampleUntil = default;
        }
        else if (_losing && !falling) state = "Checking recovery";
        else if (falling)
        {
            // Avoid logging noisy "Capacity falling" transitions for a single 15 mWh LSB tick when resting at cap.
            bool meaningfulFall = !neutralAtCap || dropMwh >= 45.0 || (_initial - (double)cap) >= 45.0;
            if (meaningfulFall)
            {
                state = "Capacity falling";
                if (_initial - (double)cap >= 100 && (!neutralAtCap || loss >= 3.0))
                {
                    if (!_sampleEpisodeStarted)
                    {
                        _sampleEpisodeStarted = true;
                        _sampleUntil = now.AddSeconds(MaxHiddenSampleWindowSeconds);
                    }
                    _losing = true;
                }
            }
            else
            {
                state = string.IsNullOrEmpty(_state) ? "Checking flow" : _state;
            }
        }
        // Keep the recovery annotation in history, without logging a duplicate on the next poll.
        string plain = state.Replace("Recovery · ", "");
        string delta = $"{(cap - (double)_initial) / 1000:+0.000;-0.000;0.000} Wh";
        string? entry = restart || plain != _state
            ? $"{source} · {state} · {cap / 1000.0:F3} Wh ({delta})" : null;
        _state = plain;
        string trend = span < 15 ? "Sampling" : $"{-loss:+0.0;-0.0;0.0} W over {span:F0} s";
        // Strictly cap background hidden load sampling per loss episode so a continuing deficit can NEVER
        // hold SampleLoad=true indefinitely (F16 / Probe 10). Once expired, stays off until recovery or new connection.
        if (_sampleEpisodeStarted && now >= _sampleUntil)
        {
            _sampleEpisodeExhausted = true;
        }
        bool shouldSampleLoad = ac && effectiveClass == 100 &&
            _sampleEpisodeStarted && !_sampleEpisodeExhausted &&
            (_losing || deficit) && now < _sampleUntil;
        return new($"{source} · {state}",
            $"Battery {trend} · {delta} since baseline · Input watts unmeasured",
            entry, deficit ? loss : null, shouldSampleLoad, stable);
    }
}
