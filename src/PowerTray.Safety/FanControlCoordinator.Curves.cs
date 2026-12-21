using PowerTray.Core;

namespace PowerTray.Safety;

public sealed partial class FanControlCoordinator
{
    private const double CurveTimeoutSeconds = 6;
    private const double MinWriteInterval = 2;
    private const double LowerDemandDelay = 6;
    private const int MaxDownStepRpm = 300;

    // Access under _stateLock. Never persist control ownership across Auto or restart.
    private CurveSession? _curve;

    private sealed class CurveSession(FanCurves curves, double sampledAt, Func<bool> current)
    {
        public FanCurves Curves { get; } = curves;
        public Func<bool> Current { get; } = current;
        public double LastSample { get; set; } = sampledAt;
        public double LastWrite { get; set; }
        public double? LowerSince { get; set; }
    }

    private bool IsRecentCurveSample(double sampledAt) => _mono.ElapsedSeconds - sampledAt is >= 0 and < 3;

    public OperationResult StartCurve(FanCurves curves, SafeCoreContext ctx, int? cpuC, int? gpuC,
        double sampledAt, Func<bool> current)
    {
        if (!ctx.IsExplicitUserAction || !IsRecentCurveSample(sampledAt) || curves.TargetRpm(cpuC, gpuC) is not int rpm)
            return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm),
                curves.ValidationError() ?? "Starting a curve needs fresh EC readings below 82 °C CPU and 78 °C GPU.");
        return ApplyTarget(rpm, ctx, cpuC, sampledAt, gpuC, sampledAt, true, current,
            new CurveSession(curves, sampledAt, current), null);
    }

    // The telemetry worker drives this method. The independent watchdog never waits on
    // context collection, disk writes or the worker to detect a stalled control loop.
    public OperationResult? UpdateCurve(int? cpuC, int? gpuC, double sampledAt,
        bool manualModesVerified, int? observedRpm, bool conflict, Func<SafeCoreContext> getContext)
    {
        CurveSession session;
        int previous;
        int next;
        string? release = null;
        lock (_stateLock)
        {
            if (_curve is null || _state != FanControlState.ManualConfirmed || !_confirmedRpm.HasValue)
                return null;

            session = _curve;
            previous = _confirmedRpm.Value;
            double now = _mono.ElapsedSeconds;
            int? demand = session.Curves.TargetRpm(cpuC, gpuC);
            next = demand ?? previous;
            if (!session.Current() || conflict)
                release = "Fan control permission changed or another controller is active.";
            else if (!manualModesVerified || observedRpm != previous)
                release = "The active fan mode or previous target could not be verified.";
            else if (!demand.HasValue || !IsRecentCurveSample(sampledAt) || now - session.LastSample >= CurveTimeoutSeconds)
                release = "EC temperatures are unavailable, stale or at the watchdog limit.";
            else
            {
                if (sampledAt <= session.LastSample) return null;
                session.LastSample = sampledAt;
                if (next < previous)
                {
                    session.LowerSince ??= now;
                    if (now - session.LowerSince.Value < LowerDemandDelay) return null;
                    next = Math.Max(next, previous - MaxDownStepRpm);
                }
                else session.LowerSince = null;

                if (next == previous || now - session.LastWrite < MinWriteInterval) return null;
            }
        }

        if (release != null) return RequestAutoRevert($"{release} Returning to Razer Auto.");

        try
        {
            var ctx = getContext() with { IsExplicitUserAction = false, IsEmergencyRestore = false };
            var result = ApplyTarget(next, ctx, cpuC, sampledAt, gpuC, sampledAt, true, session.Current, session, previous);
            if (result.Succeeded || result.RolledBack || GetStatus().NeedsRecoveryAction) return result;
            release = result.Message;
        }
        catch (Exception ex)
        {
            release = $"Curve update failed ({ex.GetType().Name}).";
        }
        lock (_stateLock)
        {
            // Recovery may already be pending, or Auto may have superseded our request.
            if (_curve != session || _state != FanControlState.ManualConfirmed) return null;
        }
        return RequestAutoRevert($"{release} Returning to Razer Auto.");
    }
}
