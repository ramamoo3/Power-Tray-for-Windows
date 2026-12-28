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

                // Routine Auto button without an explicit preset or manual obligation must not clobber
                // an existing Auto preset (e.g. Silent -> Balanced) when both zones are already Auto (F04 / Probe 06).
                if (!perfPreset.HasValue && !hasFanObligation && !ctx.IsEmergencyRestore &&
                    _razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? currentDual) &&
                    currentDual is { BothZonesConfirmedAuto: true })
                {
                    return OperationResult.Ok(nameof(SafeOperationId.SetOemFanAuto),
                        $"Fans are already on OEM Auto ({currentDual.Zone1PerfMode}); current preset preserved.", verified: true);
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
        bool earlierManualPending;
        int? earlierRpm;
        string? originalPerfModeSnapshot;

        // Phase 1: Validate, capture baseline, and persist durable pre-write intent under _txLock,
        // then RELEASE _txLock BEFORE native HID I/O so stalled device writes never block bookkeeping (F05).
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

                originalPerfModeSnapshot = journalData.OriginalOemPerfMode;
                earlierManualPending = journalData.PendingOemFanManual;
                earlierRpm = journalData.RequestedManualFanRpm;

                // Persist a durable fan-specific recovery obligation BEFORE the first HID write.
                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingOemFanManual = true;
                journalData.RequestedManualFanRpm = rpm;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set bounded manual fan speed to {rpm:N0} RPM.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), $"Could not persist recovery journal before fan write: {saveErr}");
                }
            }
        }

        // Phase 2: Execute serialized device I/O under _fanDispatchLock ONLY (never holding _txLock — F05).
        bool writeOk;
        string writeErr;
        bool supersededBeforeWrite = false;
        try
        {
            lock (_fanDispatchLock)
            {
                if (generation != Interlocked.Read(ref _fanGeneration) || stillAuthorized?.Invoke() == false)
                {
                    supersededBeforeWrite = true;
                    writeOk = false;
                    writeErr = "Cooling request expired or was superseded by Auto.";
                }
                else
                {
                    writeOk = previousCurveRpm is int previous
                        ? _razerOem.TryUpdateFanTarget(previous, rpm, out writeErr)
                        : _razerOem.TrySetFanManualRpm(rpm, out writeErr);
                }
            }
        }
        catch (Exception ex)
        {
            writeOk = false;
            writeErr = $"Exception during manual fan write: {ex.Message}";
        }

        if (supersededBeforeWrite)
        {
            lock (_txLock)
            {
                if (TryBeginTx(out IDisposable? scope, out JournalReadResult reread, out _))
                {
                    using (scope)
                    {
                        if (reread.IsReadable)
                        {
                            reread.Data.PendingOemFanManual = earlierManualPending;
                            reread.Data.RequestedManualFanRpm = earlierRpm;
                            reread.Data.RefreshAggregatePendingFlag();
                            if (!reread.Data.HasPendingTransaction) reread.Data.PendingDescription = null;
                            _journal.TrySave(reread.Data, out _);
                        }
                    }
                }
            }
            return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), writeErr);
        }

        // Preserve original safe preset (Silent/Balanced) when rolling back a failed manual write (F04).
        RazerSafePerfPreset rollbackPreset = RazerSafePerfPreset.Balanced;
        if (RazerEcProtocol.TryMapSafePerfPreset(originalPerfModeSnapshot, out RazerSafePerfPreset mappedOrig) &&
            mappedOrig != RazerSafePerfPreset.Performance)
        {
            rollbackPreset = mappedOrig;
        }

        if (!writeOk)
        {
            bool reverted;
            string revertErr;
            lock (_fanDispatchLock)
            {
                Interlocked.Increment(ref _fanGeneration);
                reverted = _razerOem.TrySetFanAuto(rollbackPreset, out revertErr);
            }

            lock (_txLock)
            {
                if (TryBeginTx(out IDisposable? scope, out JournalReadResult reread, out _))
                {
                    using (scope)
                    {
                        if (reread.IsReadable)
                        {
                            RecoveryJournalData jd = reread.Data;
                            if (reverted)
                            {
                                jd.PendingOemFanManual = false;
                                jd.PowerTrayModifiedOemFanManual = false;
                                jd.RequestedManualFanRpm = null;
                                jd.LastFanRecoveryReason = null;
                                jd.LastFanRecoveryError = null;
                                bool presetMatchesOrig = string.IsNullOrWhiteSpace(jd.OriginalOemPerfMode) ||
                                    string.Equals(jd.OriginalOemPerfMode, rollbackPreset.ToString(), StringComparison.OrdinalIgnoreCase);
                                if (presetMatchesOrig)
                                {
                                    jd.PowerTrayModifiedOemFan = false;
                                    jd.LastConfirmedOemPerfPreset = null;
                                }
                                else
                                {
                                    // Preserve separate preset debt if emergency rollback had to use Balanced instead of original (F04).
                                    jd.PowerTrayModifiedOemFan = true;
                                    jd.LastConfirmedOemPerfPreset = rollbackPreset.ToString();
                                }
                                jd.RefreshAggregatePendingFlag();
                                if (!jd.HasPendingTransaction) jd.PendingDescription = null;
                                _journal.TrySave(jd, out _);
                            }
                            else
                            {
                                jd.LastFanRecoveryReason = "Manual fan write failed; automatic return to Auto could not be confirmed.";
                                jd.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;
                                jd.LastFanRecoveryError = revertErr;
                                _journal.TrySave(jd, out _);
                            }
                        }
                    }
                }
            }
            return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), writeErr, rolledBack: reverted);
        }

        // If an Auto release or revocation arrived while our manual write was in flight, immediately release back to Auto (F05)!
        if (generation != Interlocked.Read(ref _fanGeneration) || stillAuthorized?.Invoke() == false)
        {
            bool revertedLate;
            lock (_fanDispatchLock)
            {
                Interlocked.Increment(ref _fanGeneration);
                revertedLate = _razerOem.TrySetFanAuto(rollbackPreset, out _);
            }
            if (revertedLate)
            {
                lock (_txLock)
                {
                    if (TryBeginTx(out IDisposable? scope, out JournalReadResult reread, out _))
                    {
                        using (scope)
                        {
                            if (reread.IsReadable)
                            {
                                reread.Data.PendingOemFanManual = false;
                                reread.Data.PowerTrayModifiedOemFanManual = false;
                                reread.Data.RequestedManualFanRpm = null;
                                reread.Data.RefreshAggregatePendingFlag();
                                if (!reread.Data.HasPendingTransaction) reread.Data.PendingDescription = null;
                                _journal.TrySave(reread.Data, out _);
                            }
                        }
                    }
                }
            }
            return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm),
                "Manual fan write was superseded by Auto while in flight.", rolledBack: revertedLate);
        }

        // Phase 3: Commit verified manual state to journal under _txLock.
        string? commitErr = null;
        bool committed = false;
        lock (_txLock)
        {
            if (TryBeginTx(out IDisposable? scope, out JournalReadResult reread, out string lockErr))
            {
                using (scope)
                {
                    if (reread.IsReadable)
                    {
                        RecoveryJournalData jd = reread.Data;
                        jd.PowerTrayModifiedOemFan = true;
                        jd.PowerTrayModifiedOemFanManual = true;
                        jd.PendingOemFanManual = false;
                        jd.LastConfirmedOemPerfPreset = "Custom";
                        jd.RefreshAggregatePendingFlag();
                        if (!jd.HasPendingTransaction) jd.PendingDescription = null;
                        committed = _journal.TrySave(jd, out commitErr);
                    }
                    else
                    {
                        commitErr = FormatUnreadableJournalReason(reread);
                    }
                }
            }
            else
            {
                commitErr = lockErr;
            }
        }

        if (!committed)
        {
            bool reverted;
            lock (_fanDispatchLock)
            {
                Interlocked.Increment(ref _fanGeneration);
                reverted = _razerOem.TrySetFanAuto(rollbackPreset, out _);
            }
            return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm),
                $"Manual fan set but journal commit failed: {commitErr}", rolledBack: reverted);
        }

        return OperationResult.Ok(nameof(SafeOperationId.SetOemFanManualRpm), $"Manual fan speed set to {rpm:N0} RPM and verified (thermal watchdog active).");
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
                journalData.LastConfirmedOemPerfPreset = preset.ToString();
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
    /// Checks whether a persisted fan safety obligation positively matches the currently attached
    /// computer identity. Foreign or missing-identity records must be quarantined rather than
    /// automatically dispatched through the emergency retry path (F01).
    /// </summary>
    public bool DoesPersistedFanObligationMatchCurrentDevice(RecoveryJournalData journal)
    {
        if (journal is null || !journal.HasCapturedDeviceIdentity)
        {
            return false;
        }
        return journal.MatchesDevice(_sysInfo.ReadFingerprint());
    }

    /// <summary>
    /// Emergency safety fallback used by the thermal watchdog, sleep/resume hooks, exit, and opt-out paths.
    /// Runs on a dedicated _fanEmergencyLock (never blocked behind slow Windows scheme/display/registry
    /// transactions on _txLock) and always permits a live Auto revert on a verified device (F02).
    /// When requireMatchingJournalIdentity is true (inherited persisted obligation after restart),
    /// re-verifies device identity immediately before writing or clearing the journal (F01).
    /// NEVER clears unrelated resource pending flags or unrelated performance preset obligations.
    /// </summary>
    public OperationResult EmergencyRevertFanToAuto(
        string triggerReason,
        bool requireMatchingJournalIdentity = false,
        bool onlyIfActiveOrManual = false)
    {
        lock (_fanEmergencyLock)
        {
            Interlocked.Increment(ref _fanGeneration);
            var emergencyCtx = new SafeCoreContext(
                AccessLevel.Level0Monitoring, true, true, false, true, false, false, true, true, PowerSourceKind.Unknown);
            _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, emergencyCtx);

            // Only read the journal BEFORE dispatching hardware Auto when verifying inherited identity (F01)
            // or checking whether an idle Auto button click is a no-op (F04 / Probe 06).
            // Live emergency reverts must NEVER block behind a routine transaction holding the journal mutex (F02)!
            if (requireMatchingJournalIdentity)
            {
                JournalReadResult preRead = _journal.ReadDetailed();
                if (!preRead.IsReadable || !DoesPersistedFanObligationMatchCurrentDevice(preRead.Data))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                        "Recorded device identity does not match or is missing; refusing automatic fan writes to unverified hardware.");
                }
            }

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                    "The Blade fan controller is unavailable. Auto is unconfirmed. Check the device in Razer Synapse.");
            }

            // When called without an active local session or journal manual obligation (e.g. clicking Auto while
            // already in OEM Auto + Silent), preserve the current preset as a verified no-op with zero writes (F04 / Probe 06).
            if (onlyIfActiveOrManual)
            {
                bool hasJournalManualObligation = false;
                if (_journal.TryAcquireTransactionScope(TimeSpan.FromMilliseconds(350), out IDisposable? preScope, out _, out _))
                {
                    using (preScope)
                    {
                        JournalReadResult preRead = _journal.ReadDetailed();
                        hasJournalManualObligation = preRead.IsReadable && preRead.Data.HasFanSafetyObligation;
                    }
                }
                if (!hasJournalManualObligation)
                {
                    if (!Monitor.TryEnter(_fanDispatchLock, TimeSpan.FromMilliseconds(500)))
                        return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                            "Fan command still in progress. Auto remains pending.");
                    try
                    {
                        if (_razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? liveDual) &&
                            liveDual is { BothZonesConfirmedAuto: true })
                        {
                            return OperationResult.Ok(nameof(SafeOperationId.RestoreOemHardwareControls),
                                $"Fans are already on OEM Auto ({liveDual.Zone1PerfMode}); current preset preserved.", verified: true);
                        }
                    }
                    finally { Monitor.Exit(_fanDispatchLock); }
                }
            }

            // True emergency releases always command Balanced + Auto (higher cooling curve than Silent under >=82 C),
            // and preserve any separate OriginalOemPerfMode debt in the journal for later Restore (F04 / Slice A).
            const RazerSafePerfPreset targetPreset = RazerSafePerfPreset.Balanced;

            bool ok;
            string err;
            try
            {
                if (!Monitor.TryEnter(_fanDispatchLock, TimeSpan.FromMilliseconds(500)))
                    return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                        "Fan command still in progress. Auto remains pending.");
                try
                {
                    ok = _razerOem.TrySetFanAuto(targetPreset, out err);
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
                    // Never clear a foreign device's persisted fan obligation even after a live release (F01).
                    if (data.HasCapturedDeviceIdentity && !data.MatchesDevice(_sysInfo.ReadFingerprint()))
                    {
                        return OperationResult.Ok(nameof(SafeOperationId.RestoreOemHardwareControls),
                            $"{triggerReason} (Fans confirmed OEM Auto; preserved foreign device recovery record untouched.)", verified: true);
                    }
                    if (requireMatchingJournalIdentity && !data.HasCapturedDeviceIdentity)
                    {
                        return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                            "Recorded device identity is missing; preserved recovery journal untouched.");
                    }

                    data.PowerTrayModifiedOemFanManual = false;
                    data.PendingOemFanManual = false;
                    data.RequestedManualFanRpm = null;
                    data.LastFanRecoveryReason = null;
                    data.LastFanRecoveryError = null;
                    data.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;

                    // Only clear PowerTrayModifiedOemFan if targetPreset matched original (or original was never recorded).
                    if (string.Equals(data.OriginalOemPerfMode, targetPreset.ToString(), StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(data.OriginalOemPerfMode))
                    {
                        data.PowerTrayModifiedOemFan = false;
                        data.PendingOemPerfPreset = false;
                        data.LastConfirmedOemPerfPreset = null;
                    }
                    else
                    {
                        data.PowerTrayModifiedOemFan = true;
                        data.LastConfirmedOemPerfPreset = targetPreset.ToString();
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
        // Use bounded _txLock + journal lock waits so a stalled transaction never blocks recovery bookkeeping (F05).
        if (!Monitor.TryEnter(_txLock, TimeSpan.FromMilliseconds(500)))
        {
            error = "Another transaction is holding the recovery lock; obligation persistence deferred.";
            return false;
        }
        try
        {
            if (!_journal.TryAcquireTransactionScope(TimeSpan.FromMilliseconds(500), out IDisposable? scope, out error, out _))
            {
                return false;
            }

            using (scope)
            {
                JournalReadResult read = _journal.ReadDetailed();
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
        finally
        {
            Monitor.Exit(_txLock);
        }
    }

    /// <summary>
    /// Verifies BOTH Razer EC fan zones (Zone 1 &amp; Zone 2) read "Auto" with zero EC writes,
    /// then clears the manual-fan safety obligation from the recovery journal and reconciles preset
    /// ownership so yielding to an external controller (e.g. Razer Synapse selecting Auto + Silent)
    /// does not leave stale preset debt that later overwrites the external choice (F04 / Probe 21).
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

            bool dualOk = _razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? dualState);
            bool bothAuto = dualOk && dualState is { BothZonesConfirmedAuto: true };
            if (!bothAuto && !_razerOem.TryConfirmBothZonesFanAuto())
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

                // Reconcile preset ownership on external Auto handoff (F04 / Probe 21):
                // If an external controller set Auto (e.g. Synapse chose Silent) and Power Tray did not
                // have an active independent preset matching that live value, yield preset ownership so
                // a later Restore will not overwrite the user's new external preset back to Balanced.
                if (data.PowerTrayModifiedOemFan && !data.PendingOemPerfPreset)
                {
                    bool externalChoseNewPreset = dualState is null ||
                        string.Equals(data.LastConfirmedOemPerfPreset, "Custom", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(data.LastConfirmedOemPerfPreset) ||
                        !string.Equals(dualState.Zone1PerfMode, data.LastConfirmedOemPerfPreset, StringComparison.OrdinalIgnoreCase);
                    if (externalChoseNewPreset)
                    {
                        data.PowerTrayModifiedOemFan = false;
                        data.LastConfirmedOemPerfPreset = null;
                        data.OriginalOemPerfMode = null;
                    }
                }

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
