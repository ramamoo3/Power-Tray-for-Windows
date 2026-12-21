using PowerTray.Core;

namespace PowerTray.Platform;

public enum RazerHidFailureKind
{
    None,
    Unavailable,
    ModeWriteFailed,
    ModeReadBackFailed,
    SetpointWriteFailed,
    SetpointReadBackFailed,
    Timeout,
    Disconnected,
    Cancelled,
}

public sealed record RazerHidWriteResult(
    bool Succeeded,
    RazerHidFailureKind FailureKind,
    byte? FailedZone,
    string ErrorMessage)
{
    public static RazerHidWriteResult Ok() => new(true, RazerHidFailureKind.None, null, string.Empty);

    public static RazerHidWriteResult Fail(RazerHidFailureKind kind, byte? zone, string message) =>
        new(false, kind, zone, message);
}

internal interface IRazerHidExchange
{
    bool IsAvailable { get; }
    RazerHidWriteResult WriteAudited(RazerAuditedWriteCommand command, byte[] args, byte? zone);
    bool TryQueryReadOnly(
        RazerReadOnlyCommand command,
        byte[] args,
        byte? zone,
        out byte[] replyArgs,
        out RazerHidFailureKind failureKind,
        out string error);
    void DelayMs(int ms);
}

/// <summary>
/// Shared, unit-testable transaction layer for Blade 16 (2023, PID 0x029F) fan mode and RPM writes.
///
/// Protocol note (verified against audited sqmagellan/razer-ctl hardware observations on 0x029F):
///   - Zone 2 setpoint read-back (0x0d81) retains the exact written RPM.
///   - Zone 1 setpoint register (0x0d81) can be raised upward by the EC itself when Zone 1 runs faster
///     than a low setpoint; therefore Zone 1 is verified as &gt;= requested RPM (catching cut-off or
///     overwritten writes below target) while Zone 2 must match == requested RPM.
///   - Setpoints are NEVER equated with actual tachometer RPM (0x0d88).
/// </summary>
internal static class RazerBlade16FanTransaction
{
    public static RazerHidWriteResult SetFanAuto(IRazerHidExchange exchange, RazerSafePerfPreset perfPreset)
    {
        if (!exchange.IsAvailable)
        {
            return RazerHidWriteResult.Fail(
                RazerHidFailureKind.Unavailable,
                null,
                "Razer Blade 16 (0x029F) HID control interface is unavailable.");
        }

        // A fault in one zone must not prevent releasing the other zone.
        RazerHidWriteResult? failure = null;
        foreach (byte zone in new byte[] { 1, 2 })
        {
            RazerHidWriteResult wr = exchange.WriteAudited(
                RazerAuditedWriteCommand.SetPerfAndFanMode,
                new byte[] { 0x01, zone, (byte)perfPreset, 0x00 },
                zone);
            if (!wr.Succeeded)
            {
                RazerHidFailureKind kind = wr.FailureKind == RazerHidFailureKind.None
                    ? RazerHidFailureKind.ModeWriteFailed
                    : wr.FailureKind;
                failure ??= RazerHidWriteResult.Fail(kind, zone, wr.ErrorMessage);
            }
        }

        return failure ?? ConfirmPerfAndFanMode(exchange, perfPreset.ToString(), "Auto");
    }

    public static RazerHidWriteResult SetFanManualRpm(IRazerHidExchange exchange, int rpm, int? previousRpm = null)
    {
        if (rpm is < RazerEcProtocol.Blade16MinManualRpm or > RazerEcProtocol.Blade16MaxManualRpm ||
            rpm % RazerEcProtocol.Blade16RpmStep != 0)
        {
            return RazerHidWriteResult.Fail(
                RazerHidFailureKind.SetpointWriteFailed,
                null,
                $"Manual fan RPM must be {RazerEcProtocol.Blade16MinManualRpm}–{RazerEcProtocol.Blade16MaxManualRpm} RPM in {RazerEcProtocol.Blade16RpmStep} RPM steps.");
        }

        if (!exchange.IsAvailable)
        {
            return RazerHidWriteResult.Fail(
                RazerHidFailureKind.Unavailable,
                null,
                "Razer Blade 16 (0x029F) HID control interface is unavailable.");
        }

        if (previousRpm is null)
        {
            // Use Balanced (0) + Manual (1) — Custom (4) enforces a 3800 RPM floor on 0x029F.
            foreach (byte zone in new byte[] { 1, 2 })
            {
                RazerHidWriteResult modeWr = exchange.WriteAudited(
                    RazerAuditedWriteCommand.SetPerfAndFanMode,
                    new byte[] { 0x01, zone, (byte)RazerSafePerfPreset.Balanced, 0x01 },
                    zone);
                if (!modeWr.Succeeded)
                {
                    RazerHidFailureKind kind = modeWr.FailureKind == RazerHidFailureKind.None
                        ? RazerHidFailureKind.ModeWriteFailed
                        : modeWr.FailureKind;
                    return RazerHidWriteResult.Fail(kind, zone, modeWr.ErrorMessage);
                }
            }
        }

        RazerHidWriteResult modeCheck = ConfirmPerfAndFanMode(exchange, "Balanced", "Manual");
        if (!modeCheck.Succeeded)
        {
            return modeCheck;
        }

        // Dynamic updates only change setpoints. Zone 2 retains the exact last request.
        if (previousRpm.HasValue &&
            (!exchange.TryQueryReadOnly(RazerReadOnlyCommand.GetFanSetpoint, new byte[] { 0, 2, 0 }, 2,
                out var prior, out _, out _) ||
             !RazerEcProtocol.TryParseFanSetpointRpm(prior, 2, out int actual) || actual != previousRpm.Value))
        {
            return RazerHidWriteResult.Fail(RazerHidFailureKind.SetpointReadBackFailed, 2,
                "Previous fan target could not be verified. Yielding control.");
        }

        byte rpmWire = (byte)(rpm / RazerEcProtocol.Blade16RpmStep);
        foreach (byte zone in new byte[] { 1, 2 })
        {
            RazerHidWriteResult spWr = exchange.WriteAudited(
                RazerAuditedWriteCommand.SetFanManualRpm,
                new byte[] { 0x00, zone, rpmWire },
                zone);
            if (!spWr.Succeeded)
            {
                RazerHidFailureKind kind = spWr.FailureKind == RazerHidFailureKind.None
                    ? RazerHidFailureKind.SetpointWriteFailed
                    : spWr.FailureKind;
                return RazerHidWriteResult.Fail(kind, zone, spWr.ErrorMessage);
            }
        }

        // Verify BOTH zones independently via 0x0d81:
        // Zone 2 must match requested RPM exactly; Zone 1 must be >= requested RPM (EC may raise Zone 1 upward).
        string lastErr = string.Empty;
        byte? lastZone = null;
        RazerHidFailureKind lastKind = RazerHidFailureKind.SetpointReadBackFailed;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) exchange.DelayMs(200);

            if (!exchange.TryQueryReadOnly(RazerReadOnlyCommand.GetFanSetpoint, new byte[] { 0, 2, 0 }, zone: 2, out byte[] z2Args, out RazerHidFailureKind z2Kind, out string z2Err))
            {
                lastKind = z2Kind is RazerHidFailureKind.Timeout or RazerHidFailureKind.Disconnected or RazerHidFailureKind.Cancelled
                    ? z2Kind
                    : RazerHidFailureKind.SetpointReadBackFailed;
                lastZone = 2;
                lastErr = string.IsNullOrWhiteSpace(z2Err) ? "Zone 2 setpoint read-back failed." : z2Err;
                continue;
            }

            if (!RazerEcProtocol.TryParseFanSetpointRpm(z2Args, expectedZone: 2, out int z2Rpm) || z2Rpm != rpm)
            {
                lastKind = RazerHidFailureKind.SetpointReadBackFailed;
                lastZone = 2;
                lastErr = $"Zone 2 fan setpoint read-back did not confirm {rpm:N0} RPM.";
                continue;
            }

            if (!exchange.TryQueryReadOnly(RazerReadOnlyCommand.GetFanSetpoint, new byte[] { 0, 1, 0 }, zone: 1, out byte[] z1Args, out RazerHidFailureKind z1Kind, out string z1Err))
            {
                lastKind = z1Kind is RazerHidFailureKind.Timeout or RazerHidFailureKind.Disconnected or RazerHidFailureKind.Cancelled
                    ? z1Kind
                    : RazerHidFailureKind.SetpointReadBackFailed;
                lastZone = 1;
                lastErr = string.IsNullOrWhiteSpace(z1Err) ? "Zone 1 setpoint read-back failed." : z1Err;
                continue;
            }

            if (!RazerEcProtocol.TryParseFanSetpointRpm(z1Args, expectedZone: 1, out int z1Rpm) || z1Rpm < rpm)
            {
                lastKind = RazerHidFailureKind.SetpointReadBackFailed;
                lastZone = 1;
                lastErr = $"Zone 1 fan setpoint read-back was below intended {rpm:N0} RPM.";
                continue;
            }

            return previousRpm.HasValue
                ? ConfirmPerfAndFanMode(exchange, "Balanced", "Manual")
                : RazerHidWriteResult.Ok();
        }

        return RazerHidWriteResult.Fail(lastKind, lastZone, lastErr);
    }

    private static RazerHidWriteResult ConfirmPerfAndFanMode(
        IRazerHidExchange exchange,
        string expectedPerf,
        string expectedFan)
    {
        RazerHidFailureKind lastKind = RazerHidFailureKind.ModeReadBackFailed;
        byte? lastZone = null;
        string lastErr = $"EC did not confirm {expectedPerf} + {expectedFan} mode on read-back.";

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) exchange.DelayMs(200);

            if (!exchange.TryQueryReadOnly(RazerReadOnlyCommand.GetPerfAndFanMode, new byte[] { 0, 1, 0, 0 }, zone: 1, out byte[] z1, out RazerHidFailureKind k1, out string e1))
            {
                lastKind = k1 is RazerHidFailureKind.Timeout or RazerHidFailureKind.Disconnected or RazerHidFailureKind.Cancelled
                    ? k1
                    : RazerHidFailureKind.ModeReadBackFailed;
                lastZone = 1;
                lastErr = string.IsNullOrWhiteSpace(e1) ? lastErr : e1;
                continue;
            }

            if (!exchange.TryQueryReadOnly(RazerReadOnlyCommand.GetPerfAndFanMode, new byte[] { 0, 2, 0, 0 }, zone: 2, out byte[] z2, out RazerHidFailureKind k2, out string e2))
            {
                lastKind = k2 is RazerHidFailureKind.Timeout or RazerHidFailureKind.Disconnected or RazerHidFailureKind.Cancelled
                    ? k2
                    : RazerHidFailureKind.ModeReadBackFailed;
                lastZone = 2;
                lastErr = string.IsNullOrWhiteSpace(e2) ? lastErr : e2;
                continue;
            }

            bool z1Valid = RazerEcProtocol.TryParsePerfAndFanMode(z1, expectedZone: 1, out string? p1, out string? f1);
            bool z2Valid = RazerEcProtocol.TryParsePerfAndFanMode(z2, expectedZone: 2, out string? p2, out string? f2);
            if (z1Valid &&
                z2Valid &&
                string.Equals(p1, expectedPerf, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p2, expectedPerf, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(f1, expectedFan, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(f2, expectedFan, StringComparison.OrdinalIgnoreCase))
            {
                return RazerHidWriteResult.Ok();
            }

            lastKind = RazerHidFailureKind.ModeReadBackFailed;
            lastZone = !z1Valid ? (byte)1 : !z2Valid ? (byte)2 : null;
            lastErr = $"EC read-back mismatch (expected {expectedPerf}/{expectedFan}; read Z1={(z1Valid ? $"{p1 ?? "?"}/{f1 ?? "?"}" : "invalid-zone")}, Z2={(z2Valid ? $"{p2 ?? "?"}/{f2 ?? "?"}" : "invalid-zone")}).";
        }

        return RazerHidWriteResult.Fail(lastKind, lastZone, lastErr);
    }
}
