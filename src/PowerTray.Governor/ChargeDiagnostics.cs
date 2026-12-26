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
    private readonly Queue<(DateTimeOffset At, uint Energy)> _points = new();
    private (long Generation, bool Online, int? Class)? _connection;
    private DateTimeOffset _lastDrop, _lastRise, _sampleUntil;
    private uint _initial, _previous;
    private string _state = "";
    private bool _losing;
    public void Reset()
    {
        _points.Clear();
        _connection = null;
        _state = "";
        _losing = false;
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
        string source = !ac ? "On battery" : watts is int w ? $"AC · {w} W class" : "AC · class unknown";
        var key = (s.ConnectionGeneration, ac, watts);
        uint cap = b.CurrentCapacityMwh.Value;
        bool restart = _connection != key || now < _points.Last().At ||
            (now - _points.Last().At).TotalSeconds > 45;
        if (restart)
        {
            Reset();
            _connection = key;
            _sampleUntil = now.AddSeconds(120);
            _initial = _previous = cap;
        }
        if (cap < _previous) _lastDrop = now;
        if (cap > _previous) _lastRise = now;
        _previous = cap;
        if (_points.Count == 0 || now > _points.Last().At) _points.Enqueue((now, cap));
        while (_points.Count > 128 || (now - _points.Peek().At).TotalSeconds > 75) _points.Dequeue();
        var first = _points.Peek();
        double span = (now - first.At).TotalSeconds;
        double loss = span > 0 ? (first.Energy - (double)cap) * 3.6 / span : 0;
        var mid = _points.Last(p => (now - p.At).TotalSeconds >= span / 2);
        bool falling = _lastDrop > _lastRise && (now - _lastDrop).TotalSeconds < 15;
        bool deficit = span >= 60 && falling && first.Energy > mid.Energy && mid.Energy > cap && loss >= 1;
        bool stable = span >= 30 && (now - _lastDrop).TotalSeconds >= 30;
        string state = "Checking flow";
        if (!ac) state = "Disconnected";
        else if (deficit)
        {
            if (!_losing) _sampleUntil = now.AddSeconds(60);
            state = "Sustained loss";
            _losing = true;
        }
        else if (stable)
        {
            state = (now - _lastRise).TotalSeconds < 30 ? "Gaining charge" : "Capacity flat";
            if (_losing) state = "Recovery · " + state;
            _losing = false;
        }
        else if (_losing && !falling) state = "Checking recovery";
        else if (falling)
        {
            state = "Capacity falling";
            if (_initial - (double)cap >= 100) _losing = true;
        }
        // Keep the recovery annotation in history, without logging a duplicate on the next poll.
        string plain = state.Replace("Recovery · ", "");
        string delta = $"{(cap - (double)_initial) / 1000:+0.000;-0.000;0.000} Wh";
        string? entry = restart || plain != _state
            ? $"{source} · {state} · {cap / 1000.0:F3} Wh ({delta})" : null;
        _state = plain;
        string trend = span < 15 ? "Sampling" : $"{-loss:+0.0;-0.0;0.0} W over {span:F0} s";
        return new($"{source} · {state}",
            $"Battery {trend} · {delta} since baseline · Input watts unmeasured",
            entry, deficit ? loss : null, watts == 100 && now < _sampleUntil, stable);
    }
}
