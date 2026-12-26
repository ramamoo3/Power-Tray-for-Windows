using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Safety;

public sealed partial class SafeExecutor
{
    public OperationResult SetOemFanAuto(SafeCoreContext ctx, RazerSafePerfPreset? perfPreset = null)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto), txErr);
            }

            using (scope)
            {
                RecoveryJournalData? journalData = read.IsReadable ? read.Data : null;
                bool hasFanObligation = journalData is { HasFanSafetyObligation: true };

                // Explicit caller-chosen OEM presets must ALWAYS pass normal SafeCore preset policy validation (F14);
                // emergency Auto bypass is strictly reserved for safety-restoring return to Auto without an arbitrary preset.
                if (perfPreset.HasValue)
                {
                    SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                    SafeCoreDecision presetDecision = _safeCore.Validate(
                        SafeOperationId.SetOemPerfPreset,
                        liveCtx,
                        requestedOemPerfPreset: perfPreset.Value);
                    if (!presetDecision.Approved)
                    {
                        return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanAuto), presetDecision.Reason);
                    }
                }
                else if (ctx.IsEmergencyRestore || hasFanObligation)
                {
                    var emergencyCtx = ctx with { IsEmergencyRestore = true };
                    SafeCoreDecision restoreDecision = _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, emergencyCtx);
                    if (!restoreDecision.Approved)
                    {
                        return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanAuto), restoreDecision.Reason);
                    }
                }
                else
                {
                    SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                    SafeCoreDecision autoDecision = _safeCore.Validate(SafeOperationId.SetOemFanAuto, liveCtx);
                    if (!autoDecision.Approved)
                    {
                        return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanAuto), autoDecision.Reason);
                    }
                }

                if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }

                RazerSafePerfPreset targetPreset;
                if (perfPreset.HasValue)
                {
                    targetPreset = perfPreset.Value;
                }
                else if (journalData is not null && RazerEcProtocol.TryMapSafePerfPreset(journalData.OriginalOemPerfMode, out RazerSafePerfPreset orig))
                {
                    targetPreset = orig == RazerSafePerfPreset.Performance && ctx.PowerSource != PowerSourceKind.OemFullPower
                        ? RazerSafePerfPreset.Balanced
                        : orig;
                }
                else
                {
                    targetPreset = RazerSafePerfPreset.Balanced;
                }

                if (!_razerOem.TrySetFanAuto(targetPreset, out string err))
                {
                    if (journalData is not null && journalData.HasFanSafetyObligation)
                    {
                        journalData.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;
                        journalData.LastFanRecoveryError = err;
                        _journal.TrySave(journalData, out _);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto), err);
                }

                if (journalData is null)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto),
                        $"Fans returned to OEM Auto ({targetPreset}), but recovery journal is unreadable ({read.Status}): {read.ErrorMessage}");
                }

                journalData.PowerTrayModifiedOemFanManual = false;
                journalData.PendingOemFanManual = false;
                journalData.RequestedManualFanRpm = null;
                journalData.LastFanRecoveryReason = null;
                journalData.LastFanRecoveryError = null;
                journalData.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;

                bool origMatched = RazerEcProtocol.TryMapSafePerfPreset(journalData.OriginalOemPerfMode, out var original) &&
                    original == targetPreset;
                if (!origMatched && !string.IsNullOrWhiteSpace(journalData.OriginalOemPerfMode))
                    journalData.PowerTrayModifiedOemFan = true;
                if (origMatched || string.IsNullOrWhiteSpace(journalData.OriginalOemPerfMode))
                {
                    journalData.PowerTrayModifiedOemFan = false;
                    journalData.PendingOemPerfPreset = false;
                }

                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction)
                {
                    journalData.PendingDescription = null;
                }

                if (!TryFinalizeOrSaveAfterClear(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto),
                        $"Fans confirmed OEM Auto ({targetPreset}), but journal update failed: {saveErr}");
                }

                return OperationResult.Ok(nameof(SafeOperationId.SetOemFanAuto), $"Fans returned to OEM Auto ({targetPreset}).");
            }
        }
    }

    public OperationResult SetOemFanManualRpm(int rpm, SafeCoreContext ctx, int? currentCpuTempC, int? currentGpuTempC,
        Func<bool>? stillAuthorized = null, int? previousCurveRpm = null)
    {
        long generation = Interlocked.Read(ref _fanGeneration);
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), txErr);
            }

            using (scope)
            {
                SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                SafeCoreDecision decision = _safeCore.Validate(
                    SafeOperationId.SetOemFanManualRpm,
                    liveCtx,
                    requestedFanRpm: rpm,
                    currentCpuTempC: currentCpuTempC,
                    currentGpuTempC: currentGpuTempC);
                if (!decision.Approved)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), decision.Reason);
                }

                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), FormatUnreadableJournalReason(read));
                }

                if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }

                RecoveryJournalData journalData = read.Data;
                if (journalData.HasLegacyAmbiguousPending)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "Resolve legacy pending journal entry before starting manual fan control.");
                }

                if (previousCurveRpm.HasValue && (!journalData.PowerTrayModifiedOemFanManual ||
                    journalData.PendingOemFanManual || journalData.RequestedManualFanRpm != previousCurveRpm))
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm),
                        "The recovery journal no longer matches the active fan curve.");
                }

                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedOemFan && !journalData.PowerTrayModifiedOemFanManual &&
                    string.IsNullOrWhiteSpace(journalData.OriginalOemPerfMode))
                {
                    if (!_razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? baseline) ||
                        baseline is null ||
                        !RazerEcProtocol.TryMapSafePerfPreset(baseline.Zone1PerfMode, out var first) ||
                        !RazerEcProtocol.TryMapSafePerfPreset(baseline.Zone2PerfMode, out var second) || first != second)
                    {
                        return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm),
                            "Could not read original dual-zone OEM fan/performance baseline; refusing manual fan write without a rollback record.");
                    }
                    journalData.OriginalOemPerfMode = baseline.Zone1PerfMode;
                }

                // Persist a durable fan-specific recovery obligation BEFORE the first HID write.
                journalData.OperationId = Guid.NewGuid().ToString("N");
                bool earlierManualPending = journalData.PendingOemFanManual;
                int? earlierRpm = journalData.RequestedManualFanRpm;
                journalData.PendingOemFanManual = true;
                journalData.RequestedManualFanRpm = rpm;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set bounded manual fan speed to {rpm:N0} RPM.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), $"Could not persist recovery journal before fan write: {saveErr}");
                }

                bool writeOk;
                string writeErr;
                try
                {
                    lock (_fanDispatchLock)
                    {
                        if (generation != Interlocked.Read(ref _fanGeneration) || stillAuthorized?.Invoke() == false)
                        {
                            journalData.PendingOemFanManual = earlierManualPending;
                            journalData.RequestedManualFanRpm = earlierRpm;
                            journalData.RefreshAggregatePendingFlag();
                            if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                            _journal.TrySave(journalData, out _);
                            return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "Cooling request expired or was superseded by Auto.");
                        }
                        writeOk = previousCurveRpm is int previous
                            ? _razerOem.TryUpdateFanTarget(previous, rpm, out writeErr)
                            : _razerOem.TrySetFanManualRpm(rpm, out writeErr);
                    }
                }
                catch (Exception ex)
                {
                    writeOk = false;
                    writeErr = $"Exception during manual fan write: {ex.Message}";
                }

                if (!writeOk)
                {
                    // Immediately attempt verified Auto on any partial/failed manual write,
                    // serialized through _fanDispatchLock so rollback never races EmergencyRevertFanToAuto.
                    bool reverted;
                    string revertErr;
                    lock (_fanDispatchLock)
                    {
                        Interlocked.Increment(ref _fanGeneration);
                        reverted = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out revertErr);
                    }
                    if (reverted)
                    {
                        journalData.PendingOemFanManual = false;
                        journalData.PowerTrayModifiedOemFanManual = false;
                        journalData.RequestedManualFanRpm = null;
                        journalData.LastFanRecoveryReason = null;
                        journalData.LastFanRecoveryError = null;
                        if (string.Equals(journalData.OriginalOemPerfMode, "Balanced", StringComparison.OrdinalIgnoreCase) ||
                            string.IsNullOrWhiteSpace(journalData.OriginalOemPerfMode))
                        {
                            journalData.PowerTrayModifiedOemFan = false;
                        }
                        journalData.RefreshAggregatePendingFlag();
                        if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                        _journal.TrySave(journalData, out _);
                    }
                    else
                    {
                        journalData.LastFanRecoveryReason = "Manual fan write failed; automatic return to Auto could not be confirmed.";
                        journalData.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;
                        journalData.LastFanRecoveryError = revertErr;
                        _journal.TrySave(journalData, out _);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), writeErr, rolledBack: reverted);
                }

                journalData.PowerTrayModifiedOemFan = true;
                journalData.PowerTrayModifiedOemFanManual = true;
                journalData.PendingOemFanManual = false;
                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                if (!_journal.TrySave(journalData, out string commitErr))
                {
                    // Journal commit failed after a live manual write -> attempt immediate Auto revert.
                    bool reverted;
                    lock (_fanDispatchLock)
                    {
                        Interlocked.Increment(ref _fanGeneration);
                        reverted = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out _);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm),
                        $"Manual fan set but journal commit failed: {commitErr}", rolledBack: reverted);
                }

                return OperationResult.Ok(nameof(SafeOperationId.SetOemFanManualRpm), $"Manual fan speed set to {rpm:N0} RPM and verified (thermal watchdog active).");
            }
        }
    }

    public OperationResult SetOemPerfPreset(RazerSafePerfPreset preset, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), txErr);
            }

            using (scope)
            {
                SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                SafeCoreDecision decision = _safeCore.Validate(
                    SafeOperationId.SetOemPerfPreset,
                    liveCtx,
                    requestedOemPerfPreset: preset);
                if (!decision.Approved)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemPerfPreset), decision.Reason);
                }

                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemPerfPreset), FormatUnreadableJournalReason(read));
                }

                if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedOemFan && string.IsNullOrWhiteSpace(journalData.OriginalOemPerfMode))
                {
                    if (!_razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? baseline) ||
                        baseline is null ||
                        !RazerEcProtocol.TryMapSafePerfPreset(baseline.Zone1PerfMode, out var first) ||
                        !RazerEcProtocol.TryMapSafePerfPreset(baseline.Zone2PerfMode, out var second) || first != second)
                    {
                        return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset),
                            "Could not read original OEM performance preset baseline; refusing write without a restorable record.");
                    }
                    journalData.OriginalOemPerfMode = baseline.Zone1PerfMode;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                bool previouslyPending = journalData.PendingOemPerfPreset;
                journalData.PendingOemPerfPreset = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Apply OEM chassis preset {preset} (Auto fan).";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), $"Could not persist recovery journal: {saveErr}");
                }

                OemWriteOutcome outcome = _razerOem.SetFanAutoDetailed(preset, out string err);
                if (outcome != OemWriteOutcome.VerifiedApplied)
                {
                    if (outcome == OemWriteOutcome.RejectedBeforeWrite)
                    {
                        if (!previouslyPending) ClearPendingFlagAndSave(journalData, d => d.PendingOemPerfPreset = false);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), err);
                }

                // Verified OEM Auto curve is now active; clear manual fan obligation separately from perf preset.
                journalData.PowerTrayModifiedOemFan = true;
                journalData.PendingOemPerfPreset = false;
                journalData.PowerTrayModifiedOemFanManual = false;
                journalData.PendingOemFanManual = false;
                journalData.RequestedManualFanRpm = null;
                journalData.LastFanRecoveryReason = null;
                journalData.LastFanRecoveryError = null;
                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                if (!_journal.TrySave(journalData, out string commitErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), $"OEM preset applied but journal commit failed: {commitErr}");
                }

                return OperationResult.Ok(nameof(SafeOperationId.SetOemPerfPreset), $"OEM preset set to {preset} (Auto fan curve active) and verified.");
            }
        }
    }

    public OperationResult SetOemBatteryChargeLimit(int percent, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), txErr);
            }

            using (scope)
            {
                SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                SafeCoreDecision decision = _safeCore.Validate(
                    SafeOperationId.SetOemBatteryChargeLimit,
                    liveCtx,
                    requestedBatteryLimitPercent: percent);
                if (!decision.Approved)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemBatteryChargeLimit), decision.Reason);
                }

                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemBatteryChargeLimit), FormatUnreadableJournalReason(read));
                }

                if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }
                if (!_razerOem.SupportsNonCoolingOemControls)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), "This build only supports cooling and built-in fan presets.");
                }

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedBatteryLimit && !journalData.OriginalBatteryChargeLimitPercent.HasValue)
                {
                    if (!_razerOem.TryReadBatteryChargeLimit(out int priorPct))
                    {
                        return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit),
                            "Could not read original Battery Care charge limit baseline; refusing write without a restorable record.");
                    }
                    journalData.OriginalBatteryChargeLimitPercent = priorPct;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                bool previouslyPending = journalData.PendingBatteryLimit;
                journalData.PendingBatteryLimit = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set Battery Care charge limit to {percent}%.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), $"Could not persist recovery journal: {saveErr}");
                }

                OemWriteOutcome outcome = _razerOem.SetBatteryChargeLimitDetailed(percent, out string err);
                if (outcome != OemWriteOutcome.VerifiedApplied)
                {
                    // Preserve PendingBatteryLimit when bytes may have been sent to firmware so Restore can recover (F04).
                    if (outcome == OemWriteOutcome.RejectedBeforeWrite)
                    {
                        if (!previouslyPending) ClearPendingFlagAndSave(journalData, d => d.PendingBatteryLimit = false);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), err);
                }

                journalData.PowerTrayModifiedBatteryLimit = true;
                journalData.PendingBatteryLimit = false;
                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                if (!_journal.TrySave(journalData, out string commitErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), $"Battery Care limit set but journal commit failed: {commitErr}");
                }

                string label = percent == 100 ? "Battery Care limit turned off (100%)." : $"Battery Care charge limit set to {percent}% and verified.";
                return OperationResult.Ok(nameof(SafeOperationId.SetOemBatteryChargeLimit), label);
            }
        }
    }

    public OperationResult SetOemKeyboardBrightness(int percent, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), txErr);
            }

            using (scope)
            {
                SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                SafeCoreDecision decision = _safeCore.Validate(
                    SafeOperationId.SetOemKeyboardBrightness,
                    liveCtx,
                    requestedKeyboardBrightnessPercent: percent);
                if (!decision.Approved)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemKeyboardBrightness), decision.Reason);
                }

                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemKeyboardBrightness), FormatUnreadableJournalReason(read));
                }

                if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }
                if (!_razerOem.SupportsNonCoolingOemControls)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), "This build only supports cooling and built-in fan presets.");
                }

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedKeyboardBrightness && !journalData.OriginalKeyboardBrightnessPercent.HasValue)
                {
                    if (!_razerOem.TryReadKeyboardBrightness(out int priorPct))
                    {
                        return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness),
                            "Could not read original keyboard backlight baseline; refusing write without a restorable record.");
                    }
                    journalData.OriginalKeyboardBrightnessPercent = priorPct;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                bool previouslyPending = journalData.PendingKeyboardBrightness;
                journalData.PendingKeyboardBrightness = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set keyboard backlight brightness to {percent}%.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), $"Could not persist recovery journal: {saveErr}");
                }

                OemWriteOutcome outcome = _razerOem.SetKeyboardBrightnessDetailed(percent, out string err);
                if (outcome != OemWriteOutcome.VerifiedApplied)
                {
                    if (outcome == OemWriteOutcome.RejectedBeforeWrite)
                    {
                        if (!previouslyPending) ClearPendingFlagAndSave(journalData, d => d.PendingKeyboardBrightness = false);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), err);
                }

                journalData.PowerTrayModifiedKeyboardBrightness = true;
                journalData.PendingKeyboardBrightness = false;
                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                if (!_journal.TrySave(journalData, out string commitErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), $"Keyboard brightness set but journal commit failed: {commitErr}");
                }

                return OperationResult.Ok(nameof(SafeOperationId.SetOemKeyboardBrightness), $"Keyboard backlight set to {percent}% and verified.");
            }
        }
    }

    public OperationResult SetOemLidLogoPower(bool enabled, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), txErr);
            }

            using (scope)
            {
                SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                SafeCoreDecision decision = _safeCore.Validate(SafeOperationId.SetOemLidLogoPower, liveCtx);
                if (!decision.Approved)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemLidLogoPower), decision.Reason);
                }

                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemLidLogoPower), FormatUnreadableJournalReason(read));
                }

                if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }
                if (!_razerOem.SupportsNonCoolingOemControls)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), "This build only supports cooling and built-in fan presets.");
                }

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedLidLogo && !journalData.OriginalLidLogoOn.HasValue)
                {
                    if (!_razerOem.TryReadLidLogoPower(out bool priorOn))
                    {
                        return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower),
                            "Could not read original lid logo lighting baseline; refusing write without a restorable record.");
                    }
                    journalData.OriginalLidLogoOn = priorOn;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                bool previouslyPending = journalData.PendingLidLogo;
                journalData.PendingLidLogo = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set lid logo lighting {(enabled ? "on" : "off")}.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), $"Could not persist recovery journal: {saveErr}");
                }

                OemWriteOutcome outcome = _razerOem.SetLidLogoPowerDetailed(enabled, out string err);
                if (outcome != OemWriteOutcome.VerifiedApplied)
                {
                    if (outcome == OemWriteOutcome.RejectedBeforeWrite)
                    {
                        if (!previouslyPending) ClearPendingFlagAndSave(journalData, d => d.PendingLidLogo = false);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), err);
                }

                journalData.PowerTrayModifiedLidLogo = true;
                journalData.PendingLidLogo = false;
                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                if (!_journal.TrySave(journalData, out string commitErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), $"Lid logo updated but journal commit failed: {commitErr}");
                }

                return OperationResult.Ok(nameof(SafeOperationId.SetOemLidLogoPower), $"Lid logo turned {(enabled ? "on" : "off")} and verified.");
            }
        }
    }

    /// <summary>
    /// Emergency safety fallback used by the thermal watchdog, sleep/resume hooks, exit, and opt-out paths.
    /// Runs on a dedicated _fanEmergencyLock (never blocked behind slow Windows scheme/display/registry
    /// transactions on _txLock) and always permits a live Auto revert on a verified device (F02).
    /// NEVER clears unrelated resource pending flags or unrelated performance preset obligations.
    /// </summary>
    public OperationResult EmergencyRevertFanToAuto(string triggerReason)
    {
        lock (_fanEmergencyLock)
        {
            Interlocked.Increment(ref _fanGeneration);
            var emergencyCtx = new SafeCoreContext(
                AccessLevel.Level0Monitoring, true, true, false, true, false, false, true, true, PowerSourceKind.Unknown);
            _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, emergencyCtx);

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                    "The Blade fan controller is unavailable. Auto is unconfirmed. Check the device in Razer Synapse.");
            }

            bool ok;
            string err;
            try
            {
                if (!Monitor.TryEnter(_fanDispatchLock, TimeSpan.FromMilliseconds(500)))
                    return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                        "Fan command still in progress. Auto remains pending.");
                try
                {
                    ok = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out err);
                }
                finally { Monitor.Exit(_fanDispatchLock); }
            }
            catch (Exception ex)
            {
                ok = false;
                err = ex.Message;
            }

            if (!ok)
            {
                RecordFanFailureBestEffort(triggerReason, err);
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls), $"Emergency fan Auto revert failed: {err}");
            }

            // Update journal ONLY for the manual fan safety obligation; never wipe unrelated flags!
            // Use a short lock timeout (750 ms) after hardware Auto succeeds so emergency revert never stalls behind another transaction (F02).
            if (_journal.TryAcquireTransactionScope(TimeSpan.FromMilliseconds(750), out IDisposable? scope, out string lockErr, out _))
            {
                using (scope)
                {
                    JournalReadResult read = _journal.ReadDetailed();
                    if (!read.IsReadable)
                    {
                        return OperationResult.Ok(nameof(SafeOperationId.RestoreOemHardwareControls),
                            $"{triggerReason} (Fans confirmed OEM Auto; note: recovery journal could not be updated: {read.ErrorMessage})", verified: true);
                    }

                    RecoveryJournalData data = read.Data;
                    data.PowerTrayModifiedOemFanManual = false;
                    data.PendingOemFanManual = false;
                    data.RequestedManualFanRpm = null;
                    data.LastFanRecoveryReason = null;
                    data.LastFanRecoveryError = null;
                    data.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;

                    // Only clear PowerTrayModifiedOemFan if original preset was Balanced (or never recorded).
                    if (string.Equals(data.OriginalOemPerfMode, "Balanced", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(data.OriginalOemPerfMode))
                    {
                        data.PowerTrayModifiedOemFan = false;
                        data.PendingOemPerfPreset = false;
                    }

                    data.RefreshAggregatePendingFlag();
                    if (!data.HasPendingTransaction)
                    {
                        data.PendingDescription = null;
                    }

                    if (!TryFinalizeOrSaveAfterClear(data, out string saveErr))
                    {
                        return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                            $"Fans confirmed OEM Auto, but recovery journal update failed: {saveErr}");
                    }
                }
            }
            else
            {
                return OperationResult.Ok(nameof(SafeOperationId.RestoreOemHardwareControls),
                    $"{triggerReason} (Fans confirmed OEM Auto; journal update deferred: {lockErr})", verified: true);
            }

            return OperationResult.Ok(nameof(SafeOperationId.RestoreOemHardwareControls), triggerReason, verified: true);
        }
    }

    public bool TryPersistFanRecoveryObligation(string reason, int? requestedRpm, string? lastError, out string error)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out error))
            {
                return false;
            }

            using (scope)
            {
                if (!read.IsReadable)
                {
                    error = FormatUnreadableJournalReason(read);
                    return false;
                }

                RecoveryJournalData data = read.Data;
                CaptureDeviceIdentityIfMissing(data);
                data.PendingOemFanManual = true;
                if (requestedRpm.HasValue) data.RequestedManualFanRpm = requestedRpm;
                data.LastFanRecoveryReason = reason;
                data.LastFanRecoveryError = lastError;
                data.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;
                data.RetainedOnCleanExit = false;
                data.RefreshAggregatePendingFlag();
                return _journal.TrySave(data, out error);
            }
        }
    }

    /// <summary>
    /// Verifies BOTH Razer EC fan zones (Zone 1 &amp; Zone 2) read "Auto" with zero EC writes,
    /// then clears the manual-fan safety obligation from the recovery journal so yielding to
    /// an external controller (e.g. Razer Synapse) never leaves an orphaned recovery obligation.
    /// </summary>
    public bool TryClearVerifiedExternalFanAutoObligation(out string error)
    {
        lock (_txLock)
        {
            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                error = "Verified Razer Blade 16 HID backend is unavailable.";
                return false;
            }

            if (!_razerOem.TryConfirmBothZonesFanAuto())
            {
                error = "Both EC fan zones (Zone 1 and Zone 2) did not confirm Auto.";
                return false;
            }

            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out error))
            {
                return false;
            }

            using (scope)
            {
                if (read.Status == JournalReadStatus.Missing)
                {
                    error = string.Empty;
                    return true;
                }
                if (!read.IsReadable)
                {
                    error = FormatUnreadableJournalReason(read);
                    return false;
                }

                RecoveryJournalData data = read.Data;
                data.PowerTrayModifiedOemFanManual = false;
                data.PendingOemFanManual = false;
                data.RequestedManualFanRpm = null;
                data.LastFanRecoveryReason = null;
                data.LastFanRecoveryError = null;
                data.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;
                data.RefreshAggregatePendingFlag();
                if (!data.HasPendingTransaction)
                {
                    data.PendingDescription = null;
                }
                return TryFinalizeOrSaveAfterClear(data, out error);
            }
        }
    }
}
