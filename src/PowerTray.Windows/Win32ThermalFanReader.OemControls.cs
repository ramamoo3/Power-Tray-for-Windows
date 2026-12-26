using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

public sealed partial class Win32ThermalFanReader
{
    public RazerHidWriteResult LastFanWriteResult { get; private set; } = RazerHidWriteResult.Ok();

    public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error) =>
        SetFanAutoDetailed(perfPreset, out error) == OemWriteOutcome.VerifiedApplied;

    public OemWriteOutcome SetFanAutoDetailed(RazerSafePerfPreset perfPreset, out string error)
    {
        if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400)))
        {
            error = "Controller busy. Auto remains unconfirmed.";
            return OemWriteOutcome.RejectedBeforeWrite;
        }
        try
        {
            error = string.Empty;
            if (_disposed || !EnsureHidControlHandle())
            {
                LastFanWriteResult = RazerHidWriteResult.Fail(
                    RazerHidFailureKind.Unavailable,
                    null,
                    "Razer Blade 16 (0x029F) HID control interface is unavailable.");
                error = LastFanWriteResult.ErrorMessage;
                return OemWriteOutcome.RejectedBeforeWrite;
            }

            if (perfPreset == RazerSafePerfPreset.Performance && !HasFullPowerAdapter())
            {
                error = "Performance requires Windows AC power and a fresh full-power Razer main-adapter reading.";
                return OemWriteOutcome.RejectedBeforeWrite;
            }

            var adapter = new HidExchangeAdapter(this);
            RazerHidWriteResult result = RazerBlade16FanTransaction.SetFanAuto(adapter, perfPreset);
            LastFanWriteResult = result;
            if (!result.Succeeded)
            {
                CloseHidHandle();
                error = result.ErrorMessage;
                return adapter.AnyWriteDispatched
                    ? OemWriteOutcome.WriteSentUnconfirmed
                    : OemWriteOutcome.RejectedBeforeWrite;
            }

            InvalidateSnapshotCache();
            return OemWriteOutcome.VerifiedApplied;
        }
        finally { Monitor.Exit(_lock); }
    }

    public bool TrySetFanManualRpm(int rpm, out string error) =>
        WriteFanTarget(null, rpm, out error);

    public bool TryUpdateFanTarget(int previousRpm, int rpm, out string error) =>
        WriteFanTarget(previousRpm, rpm, out error);

    private bool WriteFanTarget(int? previousRpm, int rpm, out string error)
    {
        if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400)))
        {
            error = "Controller busy. Manual target was not sent.";
            return false;
        }
        try
        {
            error = string.Empty;
            if (_disposed || !EnsureHidControlHandle())
            {
                LastFanWriteResult = RazerHidWriteResult.Fail(
                    RazerHidFailureKind.Unavailable,
                    null,
                    "Razer Blade 16 (0x029F) HID control interface is unavailable.");
                error = LastFanWriteResult.ErrorMessage;
                return false;
            }

            RazerHidWriteResult result = RazerBlade16FanTransaction.SetFanManualRpm(new HidExchangeAdapter(this), rpm, previousRpm);
            LastFanWriteResult = result;
            if (!result.Succeeded)
            {
                CloseHidHandle();
                error = result.ErrorMessage;
                return false;
            }

            InvalidateSnapshotCache();
            return true;
        }
        finally { Monitor.Exit(_lock); }
    }

    private sealed class HidExchangeAdapter : IRazerHidExchange
    {
        private readonly Win32ThermalFanReader _owner;
        public bool AnyWriteDispatched { get; private set; }
        public HidExchangeAdapter(Win32ThermalFanReader owner) => _owner = owner;
        public bool IsAvailable => !_owner._disposed && _owner._hidHandle is { IsInvalid: false, IsClosed: false };

        public RazerHidWriteResult WriteAudited(RazerAuditedWriteCommand command, byte[] args, byte? zone)
        {
            bool ok = _owner.TrySendAuditedWrite(command, args, out string err, out bool dispatched);
            if (dispatched) AnyWriteDispatched = true;
            if (ok)
            {
                return RazerHidWriteResult.Ok();
            }

            RazerHidFailureKind kind = err.Contains("busy", StringComparison.OrdinalIgnoreCase)
                ? RazerHidFailureKind.Timeout
                : command == RazerAuditedWriteCommand.SetPerfAndFanMode
                    ? RazerHidFailureKind.ModeWriteFailed
                    : RazerHidFailureKind.SetpointWriteFailed;
            return RazerHidWriteResult.Fail(kind, zone, err);
        }

        public bool TryQueryReadOnly(
            RazerReadOnlyCommand command,
            byte[] args,
            byte? zone,
            out byte[] replyArgs,
            out RazerHidFailureKind failureKind,
            out string error)
        {
            if (_owner.TrySendReadOnlyQuery(command, args, out replyArgs))
            {
                failureKind = RazerHidFailureKind.None;
                error = string.Empty;
                return true;
            }

            failureKind = !IsAvailable
                ? RazerHidFailureKind.Disconnected
                : command == RazerReadOnlyCommand.GetPerfAndFanMode
                    ? RazerHidFailureKind.ModeReadBackFailed
                    : RazerHidFailureKind.SetpointReadBackFailed;
            error = $"EC read-back failed for 0x{(ushort)command:X4}" + (zone.HasValue ? $" (Zone {zone.Value})." : ".");
            return false;
        }

        public void DelayMs(int ms) => Thread.Sleep(ms);
    }

    // Mandatory interface members for legacy journal entries. Never issue device commands.
    public bool SupportsNonCoolingOemControls => false;

    private static bool Unsupported(out string error)
    {
        error = "This build only supports cooling and built-in fan presets.";
        return false;
    }
    public bool TrySetBatteryChargeLimit(int percent, out string error) => Unsupported(out error);
    public bool TrySetKeyboardBrightness(int percent, out string error) => Unsupported(out error);
    public bool TrySetLidLogoPower(bool enabled, out string error) => Unsupported(out error);
    public bool TryReadBatteryChargeLimit(out int percent) { percent = 0; return false; }
    public bool TryReadKeyboardBrightness(out int percent) { percent = 0; return false; }
    public bool TryReadLidLogoPower(out bool enabled) { enabled = false; return false; }

    internal Func<bool>? OnAcPower { get; init; }

    private bool HasFullPowerAdapter()
    {
        if (OnAcPower?.Invoke() != true ||
            !TrySendReadOnlyQuery(RazerReadOnlyCommand.GetPowerSource, new byte[] { 0, 0 }, out var reply))
            return false;
        var (kind, watts, _) = RazerEcProtocol.ParsePowerSourceDetailed(reply);
        return kind == "main" && watts >= 180;
    }

    public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode)
    {
        perfMode = null;
        fanMode = null;
        if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400))) return false;
        try
        {
            if (_disposed || !EnsureHidControlHandle()) return false;
            if (!TrySendReadOnlyQuery(RazerReadOnlyCommand.GetPerfAndFanMode, new byte[] { 0, 1, 0, 0 }, out byte[] args))
            {
                return false;
            }
            return RazerEcProtocol.TryParsePerfAndFanMode(args, expectedZone: 1, out perfMode, out fanMode);
        }
        finally { Monitor.Exit(_lock); }
    }

    public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
    {
        state = null;
        if (!Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400))) return false;
        try
        {
            if (_disposed || !EnsureHidControlHandle()) return false;
            if (!TrySendReadOnlyQuery(RazerReadOnlyCommand.GetPerfAndFanMode, new byte[] { 0, 1, 0, 0 }, out byte[] z1Args) ||
                !RazerEcProtocol.TryParsePerfAndFanMode(z1Args, expectedZone: 1, out string? z1Perf, out string? z1Fan))
            {
                return false;
            }

            if (!TrySendReadOnlyQuery(RazerReadOnlyCommand.GetPerfAndFanMode, new byte[] { 0, 2, 0, 0 }, out byte[] z2Args) ||
                !RazerEcProtocol.TryParsePerfAndFanMode(z2Args, expectedZone: 2, out string? z2Perf, out string? z2Fan))
            {
                return false;
            }

            state = new RazerDualZoneFanModeState(z1Perf, z1Fan, z2Perf, z2Fan);
            return true;
        }
        finally { Monitor.Exit(_lock); }
    }

    public bool TryConfirmBothZonesFanAuto() =>
        TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state) &&
        state is { BothZonesConfirmedAuto: true };

}
