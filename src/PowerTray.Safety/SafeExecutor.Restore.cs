using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Safety;

public sealed partial class SafeExecutor
{
    public bool TryMarkRetainedOnCleanExit(out string error)
    {
        lock (_txLock)
        {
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
                if (!data.HasAnyRecordedChanges || data.HasFanSafetyObligation || data.HasAnyPendingResource || data.HasLegacyAmbiguousPending)
                {
                    error = string.Empty;
                    return true;
                }

                data.RetainedOnCleanExit = true;
                return _journal.TrySave(data, out error);
            }
        }
    }

    /// <summary>
    /// One-time startup migration for users upgrading from v1.1–v1.3.1: retires legacy non-cooling
    /// OEM records (Battery Care charge limit, keyboard backlight, lid logo) when the active backend
    /// is cooling-only, returning an advisory with the exact recorded original values to verify in
    /// Razer Synapse. Active Windows or cooling obligations are preserved untouched.
    /// </summary>
    public bool TryRetireLegacyNonCoolingRecords(out string? advisory)
    {
        advisory = null;
        if (_razerOem is not { SupportsNonCoolingOemControls: false })
        {
            return false;
        }

        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out _))
            {
                return false;
            }

            using (scope)
            {
                if (read.Status != JournalReadStatus.Valid)
                {
                    return false;
                }

                RecoveryJournalData data = read.Data;
                bool hasBattery = data.PowerTrayModifiedBatteryLimit || data.PendingBatteryLimit;
                bool hasKeyboard = data.PowerTrayModifiedKeyboardBrightness || data.PendingKeyboardBrightness;
                bool hasLogo = data.PowerTrayModifiedLidLogo || data.PendingLidLogo;
                if (!hasBattery && !hasKeyboard && !hasLogo)
                {
                    return false;
                }

                RecoveryJournalData before = data.DeepCopy();
                var retired = new List<string>(3);
                var receiptItems = new List<LegacyRetiredSettingRecord>(3);
                if (hasBattery)
                {
                    string orig = data.OriginalBatteryChargeLimitPercent.HasValue
                        ? $"{data.OriginalBatteryChargeLimitPercent.Value}%"
                        : "unknown";
                    retired.Add($"Battery Care limit (original: {orig})");
                    receiptItems.Add(new LegacyRetiredSettingRecord("RestoreBatteryCare", "Battery Care limit", orig,
                        "Open Razer Synapse -> Battery Health Optimizer to verify or change your charge limit."));
                    data.PowerTrayModifiedBatteryLimit = false;
                    data.PendingBatteryLimit = false;
                    data.OriginalBatteryChargeLimitPercent = null;
                }
                if (hasKeyboard)
                {
                    string orig = data.OriginalKeyboardBrightnessPercent.HasValue
                        ? $"{data.OriginalKeyboardBrightnessPercent.Value}%"
                        : "unknown";
                    retired.Add($"Keyboard backlight (original: {orig})");
                    receiptItems.Add(new LegacyRetiredSettingRecord("RestoreKeyboardBrightness", "Keyboard backlight", orig,
                        "Open Razer Synapse -> Lighting to verify or adjust keyboard brightness."));
                    data.PowerTrayModifiedKeyboardBrightness = false;
                    data.PendingKeyboardBrightness = false;
                    data.OriginalKeyboardBrightnessPercent = null;
                }
                if (hasLogo)
                {
                    string orig = data.OriginalLidLogoOn.HasValue
                        ? (data.OriginalLidLogoOn.Value ? "On" : "Off")
                        : "unknown";
                    retired.Add($"Lid logo (original: {orig})");
                    receiptItems.Add(new LegacyRetiredSettingRecord("RestoreLidLogo", "Lid logo lighting", orig,
                        "Open Razer Synapse -> Lighting to verify or adjust lid logo lighting."));
                    data.PowerTrayModifiedLidLogo = false;
                    data.PendingLidLogo = false;
                    data.OriginalLidLogoOn = null;
                }

                // Persist a durable migration receipt BEFORE retiring legacy records from the recovery journal (F35).
                if (!_journal.TryWriteLegacyMigrationReceipt(receiptItems, data.DeviceIdentityKey, out _))
                {
                    RestoreDataSnapshot(data, before);
                    return false;
                }

                data.RefreshAggregatePendingFlag();
                if (!data.HasPendingTransaction)
                {
                    data.PendingDescription = null;
                }

                bool persisted = data.HasAnyUnresolvedObligation
                    ? _journal.TrySave(data, out _)
                    : _journal.TryClear(out _);

                if (!persisted)
                {
                    RestoreDataSnapshot(data, before);
                    return false;
                }

                advisory = $"Retired legacy v1.3 setting record(s): {string.Join(", ", retired)}. Verify these in Razer Synapse — Power Tray now manages cooling only.";
                return true;
            }
        }
    }

    public RestoreSummary RestoreAllDetailed(bool includeRoutineCleanup = true, bool forceOverwriteExternal = false)
    {
        lock (_txLock)
        {
            var results = new List<RestoreResourceResult>();
            if (!_journal.TryAcquireTransactionScope(RecoveryJournal.DefaultCrossProcessLockTimeout, out IDisposable? scope, out string lockErr, out _))
            {
                results.Add(new RestoreResourceResult("JournalLock", "Recovery journal lock", RestoreResourceOutcome.Deferred, lockErr, IsSafetyCritical: true, RetryHint: "Wait for the other Power Tray process to finish and retry."));
                return new RestoreSummary(JournalReadStatus.IoError, IsComplete: false, IsVerifiedNoOp: false, results, PendingCount: 1, FinalizationError: lockErr, RetryInstruction: RestoreRetryInstruction);
            }

            using (scope)
            {
                JournalReadResult read = _journal.ReadDetailed();
                if (!read.IsReadable)
                {
                    // Even when journal storage is unreadable/corrupt/missing-with-backup, check BOTH EC fan zones
                    // on a verified device and return fans to Auto if either zone reports Manual or backup flagged manual fans (F01, F03).
                    if (_razerOem is { IsVerifiedBlade16Available: true })
                    {
                        bool liveDualOk = _razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? liveDual);
                        bool backupMatchesDevice = read.Status == JournalReadStatus.MissingPrimaryWithBackup &&
                            read.Data.HasFanSafetyObligation &&
                            DoesPersistedFanObligationMatchCurrentDevice(read.Data);
                        bool needsLiveAuto = (liveDualOk && liveDual is not null && !liveDual.BothZonesConfirmedAuto) ||
                            (!liveDualOk && backupMatchesDevice);
                        if (needsLiveAuto)
                        {
                            bool autoOk = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out string autoErr);
                            results.Add(autoOk
                                ? new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed (live emergency)", RestoreResourceOutcome.Restored,
                                    "Returned both fan zones to OEM Auto (Balanced) despite unreadable recovery journal.", IsSafetyCritical: true)
                                : new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed (live emergency)", RestoreResourceOutcome.Failed,
                                    $"Device did not confirm both fan zones on Auto and emergency Auto failed: {autoErr}", IsSafetyCritical: true, RetryHint: "Retry fan Auto immediately."));
                        }
                    }

                    string reason = FormatUnreadableJournalReason(read);
                    results.Add(new RestoreResourceResult("RecoveryJournal", "Recovery journal", RestoreResourceOutcome.Failed, reason, IsSafetyCritical: true, RetryHint: "Inspect or recover the preserved journal file before retrying."));
                    return new RestoreSummary(read.Status, IsComplete: false, IsVerifiedNoOp: false, results, PendingCount: results.Count(r => !r.IsResolved), FinalizationError: read.ErrorMessage, RetryInstruction: RestoreRetryInstruction);
                }

                RecoveryJournalData data = read.Data;
                if (read.Status == JournalReadStatus.Missing || !data.HasAnyUnresolvedObligation)
                {
                    results.Add(new RestoreResourceResult("NoOp", "Recorded settings", RestoreResourceOutcome.AlreadyVerified,
                        "No recorded Power Tray changes remain; original settings are untouched."));
                    return new RestoreSummary(read.Status, IsComplete: true, IsVerifiedNoOp: true, results, PendingCount: 0);
                }

                var restoreCtx = new SafeCoreContext(
                    AccessLevel.Level0Monitoring, true, true, false, true, false, false, true, true, PowerSourceKind.Unknown);

                HardwareFingerprint currentFp = _sysInfo.ReadFingerprint();
                bool hasCapturedIdentity = data.HasCapturedDeviceIdentity;
                bool deviceMatches = hasCapturedIdentity && data.MatchesDevice(currentFp);
                // Require positive device identity match for routine restores too so missing-identity records
                // cannot mutate a different or unverified machine (F06 / Probe 23).
                bool blockDueToMismatch = !deviceMatches;
                string? finalizationError = null;

                // 1. FAN SAFETY OBLIGATION FIRST — independent of routine cleanup failures!
                bool hasManualFanObligation = data.PowerTrayModifiedOemFanManual || data.PendingOemFanManual;
                bool hasPerfPresetObligation = data.PowerTrayModifiedOemFan || data.PendingOemPerfPreset;

                if (hasManualFanObligation)
                {
                    _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
                    if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                    {
                        results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.Deferred,
                            "Blade controller unavailable. Fan Auto is unconfirmed. Reconnect the device and retry.", IsSafetyCritical: true, RetryHint: "Verify both fan zones externally. Preserve this recovery record."));
                    }
                    else if (!deviceMatches)
                    {
                        results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.Deferred,
                            "Recorded device identity does not match or is missing; refusing to send fan writes to unverified hardware.", IsSafetyCritical: true, RetryHint: "Run Restore on the original Razer Blade 16."));
                    }
                    else
                    {
                        bool hasMappedOriginalPreset = RazerEcProtocol.TryMapSafePerfPreset(data.OriginalOemPerfMode, out RazerSafePerfPreset mappedOrigPreset);
                        // Recover Auto first. An unavailable high-power preset must never block cooling.
                        bool deferPerformance = hasMappedOriginalPreset && mappedOrigPreset == RazerSafePerfPreset.Performance;
                        RazerSafePerfPreset targetPreset = hasMappedOriginalPreset && !deferPerformance ? mappedOrigPreset : RazerSafePerfPreset.Balanced;
                        if (deferPerformance) data.PowerTrayModifiedOemFan = true;
                        // Strictly verify BOTH fan zones (Zone 1 AND Zone 2) before clearing any fan safety obligation (F01).
                        bool readOk = _razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? dualState);
                        bool alreadyAuto = readOk && dualState is { BothZonesConfirmedAuto: true };
                        bool presetAlreadyMatches = !hasPerfPresetObligation ||
                            (hasMappedOriginalPreset && dualState is not null && dualState.BothZonesMatchPresetAndAuto(targetPreset));

                        RecoveryJournalData before = data.DeepCopy();
                        if (alreadyAuto && presetAlreadyMatches)
                        {
                            data.PowerTrayModifiedOemFanManual = false;
                            data.PendingOemFanManual = false;
                            data.RequestedManualFanRpm = null;
                            data.LastFanRecoveryReason = null;
                            data.LastFanRecoveryError = null;
                            if (hasPerfPresetObligation && hasMappedOriginalPreset && !deferPerformance)
                            {
                                data.PowerTrayModifiedOemFan = false;
                                data.PendingOemPerfPreset = false;
                            }
                            if (PersistProgressOrRollback(data, before, ref finalizationError))
                            {
                                results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.AlreadyVerified,
                                    "Fans verified already on OEM Auto.", IsSafetyCritical: true));
                            }
                            else
                            {
                                results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.Failed,
                                    $"Fans verified on OEM Auto, but saving progress failed: {finalizationError}", IsSafetyCritical: true));
                            }
                        }
                        else
                        {
                            bool ok = _razerOem.TrySetFanAuto(targetPreset, out string err);
                            if (ok)
                            {
                                data.PowerTrayModifiedOemFanManual = false;
                                data.PendingOemFanManual = false;
                                data.RequestedManualFanRpm = null;
                                data.LastFanRecoveryReason = null;
                                data.LastFanRecoveryError = null;
                                if (hasPerfPresetObligation && hasMappedOriginalPreset && !deferPerformance)
                                {
                                    data.PowerTrayModifiedOemFan = false;
                                    data.PendingOemPerfPreset = false;
                                }
                                if (PersistProgressOrRollback(data, before, ref finalizationError))
                                {
                                    results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.Restored,
                                        $"Restored fans to OEM Auto ({targetPreset}).", IsSafetyCritical: true));
                                }
                                else
                                {
                                    results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.Failed,
                                        $"Fans returned to OEM Auto ({targetPreset}), but saving progress failed: {finalizationError}", IsSafetyCritical: true));
                                }
                            }
                            else
                            {
                                data.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;
                                data.LastFanRecoveryError = err;
                                _journal.TrySave(data, out _);
                                results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.Failed,
                                    $"Could not restore OEM fan Auto: {err}", IsSafetyCritical: true, RetryHint: "Close competing Razer apps and retry Restore."));
                            }
                        }
                    }
                }

                // 2. OEM performance preset (independent if still set after manual fan handling).
                if (data.PowerTrayModifiedOemFan || data.PendingOemPerfPreset)
                {
                    _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
                    if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                    {
                        results.Add(new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.Deferred,
                            "Blade controller unavailable. The original preset is still recorded.", IsSafetyCritical: true));
                    }
                    else if (!deviceMatches)
                    {
                        results.Add(new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.Deferred,
                            "Recorded device identity does not match or is missing; refusing OEM preset write on unverified hardware.", IsSafetyCritical: true));
                    }
                    else if (!RazerEcProtocol.TryMapSafePerfPreset(data.OriginalOemPerfMode, out RazerSafePerfPreset origPreset))
                    {
                        results.Add(new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.MissingOriginal,
                            $"Original OEM performance preset ('{data.OriginalOemPerfMode ?? "missing"}') is unavailable or unsupported; cannot verify restoration.", IsSafetyCritical: true));
                    }
                    else
                    {
                        bool readOk = _razerOem.TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? dualState);
                        RecoveryJournalData before = data.DeepCopy();
                        if (readOk && dualState is not null && dualState.BothZonesMatchPresetAndAuto(origPreset))
                        {
                            data.PowerTrayModifiedOemFan = false;
                            data.PendingOemPerfPreset = false;
                            bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                            results.Add(saved
                                ? new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.AlreadyVerified,
                                    $"OEM Auto ({origPreset}) already active.", IsSafetyCritical: true)
                                : new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.Failed,
                                    $"OEM preset verified, but saving progress failed: {finalizationError}", IsSafetyCritical: true));
                        }
                        else if (_razerOem.TrySetFanAuto(origPreset, out string err))
                        {
                            data.PowerTrayModifiedOemFan = false;
                            data.PendingOemPerfPreset = false;
                            bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                            results.Add(saved
                                ? new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.Restored,
                                    $"Restored fans to OEM Auto ({origPreset}).", IsSafetyCritical: true)
                                : new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.Failed,
                                    $"Restored OEM preset, but saving progress failed: {finalizationError}", IsSafetyCritical: true));
                        }
                        else
                        {
                            results.Add(new RestoreResourceResult("RestoreOemFan", "OEM performance preset", RestoreResourceOutcome.Failed,
                                $"Could not restore OEM fan Auto ({origPreset}): {err}", IsSafetyCritical: true));
                        }
                    }
                }

                // 3. Routine Windows & OEM cleanup (each independent so a failure in one never stops the rest).
                if (includeRoutineCleanup)
                {
                    RestoreRoutineResources(data, restoreCtx, blockDueToMismatch, deviceMatches, forceOverwriteExternal, results, ref finalizationError);
                }

                // 4. Finalization: clear ONLY when every obligation is resolved AND no persistence error occurred.
                int remainingCount = results.Count(r => !r.IsResolved);
                bool hasAnyRemainingObligation = data.HasAnyUnresolvedObligation;

                if (includeRoutineCleanup && remainingCount == 0 && !hasAnyRemainingObligation && finalizationError is null)
                {
                    if (!_journal.TryClear(out string clearErr))
                    {
                        finalizationError = clearErr;
                        return new RestoreSummary(read.Status, IsComplete: false, IsVerifiedNoOp: false, results,
                            PendingCount: 1, FinalizationError: finalizationError, RetryInstruction: RestoreRetryInstruction);
                    }
                    return new RestoreSummary(read.Status, IsComplete: true, IsVerifiedNoOp: false, results, PendingCount: 0);
                }

                if (remainingCount > 0 || hasAnyRemainingObligation || finalizationError is not null)
                {
                    data.LastUnresolvedSummary = string.Join("; ", results.Where(r => !r.IsResolved).Select(r => $"{r.ResourceLabel}: {r.Outcome}"));
                    data.RefreshAggregatePendingFlag();
                    if (!_journal.TrySave(data, out string saveErr) && finalizationError is null)
                    {
                        finalizationError = saveErr;
                    }
                }

                int pendingCount = Math.Max(remainingCount, hasAnyRemainingObligation ? 1 : 0);
                bool isComplete = pendingCount == 0 && finalizationError is null && includeRoutineCleanup;
                return new RestoreSummary(
                    read.Status,
                    IsComplete: isComplete,
                    IsVerifiedNoOp: false,
                    results,
                    PendingCount: pendingCount,
                    FinalizationError: finalizationError,
                    RetryInstruction: isComplete ? null : RestoreRetryInstruction);
            }
        }
    }

    private void RestoreRoutineResources(
        RecoveryJournalData data,
        SafeCoreContext restoreCtx,
        bool blockDueToMismatch,
        bool deviceMatches,
        bool forceOverwriteExternal,
        List<RestoreResourceResult> results,
        ref string? finalizationError)
    {
        // Power scheme
        if (data.PowerTrayModifiedScheme || data.PendingScheme || data.PendingPlanBackup is not null)
        {
            _safeCore.Validate(SafeOperationId.RestoreOriginalPowerScheme, restoreCtx);
            if (blockDueToMismatch)
            {
                results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match or is missing; skipping power scheme restore."));
            }
            else if (!data.OriginalActiveSchemeGuid.HasValue)
            {
                results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.MissingOriginal,
                    "Original Windows power scheme GUID was not recorded."));
            }
            else if (!RepairManagedPlan(data))
            {
                results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Failed,
                    "The interrupted managed policy could not be repaired. Recovery remains pending."));
            }
            else
            {
                Guid origGuid = data.OriginalActiveSchemeGuid.Value;
                PowerPlanSettingsSnapshot? cur = _power.ReadActiveSchemeSettings();
                RecoveryJournalData before = data.DeepCopy();
                bool knownAppScheme =
                    (data.LastAppliedSchemeGuid.HasValue && cur is not null && cur.SchemeGuid == data.LastAppliedSchemeGuid.Value) ||
                    (data.ManagedSchemeGuid.HasValue && cur is not null && cur.SchemeGuid == data.ManagedSchemeGuid.Value);
                bool hasTrackedAppliedScheme = data.LastAppliedSchemeGuid.HasValue || data.ManagedSchemeGuid.HasValue;

                if (cur is null)
                {
                    results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Deferred,
                        "Could not read active Windows power scheme; leaving current scheme untouched."));
                }
                else if (cur.SchemeGuid == origGuid)
                {
                    data.PowerTrayModifiedScheme = false;
                    data.PendingScheme = false;
                    data.PendingPlanBackup = null;
                    data.LastAppliedSchemeGuid = null;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.AlreadyVerified,
                            $"Original Windows power scheme '{data.OriginalActiveSchemeName ?? origGuid.ToString()}' already active.")
                        : new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Failed,
                            $"Power scheme already active, but saving progress failed: {finalizationError}"));
                }
                else if (!forceOverwriteExternal && hasTrackedAppliedScheme && !knownAppScheme)
                {
                    // Preserve newer external user power-scheme selection instead of overwriting it during routine restore (F10 / Probe 07).
                    results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Deferred,
                        $"Active Windows power scheme ('{cur.SchemeName}') was changed externally; leaving it untouched.",
                        RetryHint: "Switch back or explicitly force-restore your original scheme if desired."));
                }
                else if (_power.TryActivateScheme(origGuid, out string err))
                {
                    // Verify active power scheme by read-back before clearing journal state (F08 / T16).
                    PowerPlanSettingsSnapshot? afterScheme = _power.ReadActiveSchemeSettings();
                    if (afterScheme is null || afterScheme.SchemeGuid != origGuid)
                    {
                        results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Failed,
                            $"Power scheme activation returned success, but active scheme read-back did not confirm '{data.OriginalActiveSchemeName ?? origGuid.ToString()}'."));
                    }
                    else
                    {
                        data.PowerTrayModifiedScheme = false;
                        data.PendingScheme = false;
                        data.PendingPlanBackup = null;
                        data.LastAppliedSchemeGuid = null;
                        bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                        results.Add(saved
                            ? new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Restored,
                                $"Restored original Windows power scheme '{data.OriginalActiveSchemeName ?? origGuid.ToString()}'.")
                            : new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Failed,
                                $"Restored power scheme, but saving progress failed: {finalizationError}"));
                    }
                }
                else
                {
                    results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Failed,
                        $"Could not restore original power scheme: {err}"));
                }
            }
        }

        // Power mode overlays
        if (data.PowerTrayModifiedOverlay || data.PendingOverlay)
        {
            _safeCore.Validate(SafeOperationId.RestoreOriginalPowerScheme, restoreCtx);
            if (blockDueToMismatch)
            {
                results.Add(new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match or is missing; skipping overlay restore."));
            }
            else if (!data.OriginalAcOverlay.HasValue || !data.OriginalDcOverlay.HasValue)
            {
                results.Add(new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.MissingOriginal,
                    "Original AC/DC Windows power mode overlays were not completely recorded."));
            }
            else
            {
                WindowsPowerModeOverlay ac = data.OriginalAcOverlay.Value;
                WindowsPowerModeOverlay dc = data.OriginalDcOverlay.Value;
                bool readOk = _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? curAc, out WindowsPowerModeOverlay? curDc);
                RecoveryJournalData before = data.DeepCopy();
                bool overlayExternallyChanged = readOk && curAc.HasValue && curDc.HasValue &&
                    data.LastAppliedAcOverlay.HasValue && data.LastAppliedDcOverlay.HasValue &&
                    ((curAc.Value != ac && curAc.Value != data.LastAppliedAcOverlay.Value) ||
                     (curDc.Value != dc && curDc.Value != data.LastAppliedDcOverlay.Value));

                if (!readOk || !curAc.HasValue || !curDc.HasValue)
                {
                    results.Add(new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Deferred,
                        "Could not read current Windows power mode overlays; leaving overlays untouched."));
                }
                else if (curAc == ac && curDc == dc)
                {
                    data.PowerTrayModifiedOverlay = false;
                    data.PendingOverlay = false;
                    data.LastAppliedAcOverlay = null;
                    data.LastAppliedDcOverlay = null;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.AlreadyVerified,
                            $"Windows power mode overlays already match originals (AC: {ac}, DC: {dc}).")
                        : new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Failed,
                            $"Overlays already match, but saving progress failed: {finalizationError}"));
                }
                else if (!forceOverwriteExternal && overlayExternallyChanged)
                {
                    results.Add(new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Deferred,
                        $"Windows power mode overlays were changed externally (live AC={curAc}, DC={curDc}); leaving them untouched."));
                }
                else if (_power.TrySetPowerModeOverlays(ac, dc, out string err))
                {
                    // Verify BOTH AC and DC overlays by read-back before clearing journal state (F08 / T16).
                    bool verifyOk = _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? afterAc, out WindowsPowerModeOverlay? afterDc);
                    if (!verifyOk || afterAc != ac || afterDc != dc)
                    {
                        results.Add(new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Failed,
                            $"Overlay restore returned success, but read-back did not confirm AC={ac}, DC={dc} (read AC={afterAc}, DC={afterDc})."));
                    }
                    else
                    {
                        data.PowerTrayModifiedOverlay = false;
                        data.PendingOverlay = false;
                        data.LastAppliedAcOverlay = null;
                        data.LastAppliedDcOverlay = null;
                        bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                        results.Add(saved
                            ? new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Restored,
                                $"Restored original Windows power mode overlays (AC: {ac}, DC: {dc}).")
                            : new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Failed,
                                $"Restored overlays, but saving progress failed: {finalizationError}"));
                    }
                }
                else
                {
                    results.Add(new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Failed,
                        $"Could not restore power mode overlays: {err}"));
                }
            }
        }

        // Display refresh rate
        if (data.PowerTrayModifiedRefreshRate || data.PendingRefreshRate || data.PendingDisplayRefreshHz.HasValue)
        {
            _safeCore.Validate(SafeOperationId.RestoreOriginalDisplayRefreshRate, restoreCtx);
            if (blockDueToMismatch)
            {
                results.Add(new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match or is missing; skipping refresh rate restore."));
            }
            else if (!data.OriginalPrimaryRefreshHz.HasValue)
            {
                results.Add(new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.MissingOriginal,
                    "Original primary display refresh rate was not recorded."));
            }
            else
            {
                int origHz = data.OriginalPrimaryRefreshHz.Value;
                DisplayModeInfo? cur = _display.GetPrimaryCurrentMode();
                bool displayIdentityMismatch = !MatchesPanel(data, cur);
                // Live Hz is app-owned if it matches last confirmed OR an interrupted pending target (F07 / Probe 02).
                bool matchesAppOwnedHz =
                    (!data.LastDisplayRefreshHz.HasValue && !data.PendingDisplayRefreshHz.HasValue) ||
                    (cur is not null && data.LastDisplayRefreshHz.HasValue && cur.RefreshHz == data.LastDisplayRefreshHz.Value) ||
                    (cur is not null && data.PendingDisplayRefreshHz.HasValue && cur.RefreshHz == data.PendingDisplayRefreshHz.Value);

                RecoveryJournalData before = data.DeepCopy();
                if (displayIdentityMismatch)
                {
                    // Primary monitor changed (e.g. docked external display) — do NOT apply laptop Hz to wrong display or falsely match (F08).
                    results.Add(new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Deferred,
                            $"Original display unavailable or changed. Deferring {origHz} Hz restore.",
                        RetryHint: "Switch back to the original primary display and run Restore."));
                }
                else if (cur is not null && cur.RefreshHz == origHz)
                {
                    data.PowerTrayModifiedRefreshRate = false;
                    data.PendingRefreshRate = false;
                    data.LastDisplayRefreshHz = null;
                    data.PendingDisplayRefreshHz = null;
                    data.OriginalDisplayTargetPath = null;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.AlreadyVerified,
                            $"Primary display already at {origHz} Hz.")
                        : new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Failed,
                            $"Display already at {origHz} Hz, but saving progress failed: {finalizationError}"));
                }
                else if (!forceOverwriteExternal && !matchesAppOwnedHz)
                {
                    results.Add(new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Deferred,
                        "Display refresh changed externally. Leaving it untouched."));
                }
                else if (_display.TrySetRefreshRateForTarget(cur!, origHz, out string err))
                {
                    // Verify refresh rate by read-back before clearing journal state (F08 / T16 / F18).
                    DisplayModeInfo? afterMode = _display.GetPrimaryCurrentMode();
                    if (!MatchesPanel(data, afterMode) || afterMode!.RefreshHz != origHz)
                    {
                        results.Add(new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Failed,
                            $"Refresh rate restore returned success, but read-back reported {afterMode?.RefreshHz.ToString() ?? "unavailable"} Hz instead of {origHz} Hz."));
                    }
                    else
                    {
                        data.PowerTrayModifiedRefreshRate = false;
                        data.PendingRefreshRate = false;
                        data.LastDisplayRefreshHz = null;
                        data.PendingDisplayRefreshHz = null;
                        data.OriginalDisplayTargetPath = null;
                        bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                        results.Add(saved
                            ? new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Restored,
                                $"Restored primary display refresh rate to {origHz} Hz.")
                            : new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Failed,
                                $"Restored refresh rate, but saving progress failed: {finalizationError}"));
                    }
                }
                else
                {
                    results.Add(new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Failed,
                        $"Could not restore display refresh rate: {err}"));
                }
            }
        }

        // GPU preferences
        foreach (KeyValuePair<string, string?> kv in data.OriginalGpuPreferenceRawValues.ToList())
        {
            _safeCore.Validate(SafeOperationId.RestoreUserGpuPreferenceHkcu, restoreCtx);
            string appName = Path.GetFileName(kv.Key);
            if (blockDueToMismatch)
            {
                results.Add(new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Deferred,
                    $"Recorded device identity does not match or is missing; skipping GPU preference restore for {appName}."));
                continue;
            }

            bool readPrefOk = _gpuPrefs.TryReadRawPreferenceValue(kv.Key, out string? curRaw, out string readPrefErr);
            bool matchesConfirmed = data.LastGpuPreferenceWrites.TryGetValue(kv.Key, out string? lastWritten) && curRaw == lastWritten;
            bool matchesPending = data.PendingGpuPreferenceWrites.TryGetValue(kv.Key, out string? pendWritten) && curRaw == pendWritten;
            if (!readPrefOk || (!forceOverwriteExternal && curRaw != kv.Value && !matchesConfirmed && !matchesPending))
            {
                results.Add(new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Deferred,
                    readPrefOk ? "Preference changed externally or ownership is unknown. Preserving it." : $"Cannot verify current preference. {readPrefErr}"));
                continue;
            }
            RecoveryJournalData before = data.DeepCopy();
            if (readPrefOk && string.Equals(curRaw, kv.Value, StringComparison.Ordinal))
            {
                data.OriginalGpuPreferenceRawValues.Remove(kv.Key);
                data.LastGpuPreferenceWrites.Remove(kv.Key);
                data.PendingGpuPreferenceWrites.Remove(kv.Key);
                data.PendingGpuPreferences = data.PendingGpuPreferenceWrites.Count > 0;
                bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                results.Add(saved
                    ? new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.AlreadyVerified,
                        $"Original GPU preference for {appName} already active.")
                    : new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Failed,
                        $"GPU preference already active for {appName}, but saving progress failed: {finalizationError}"));
            }
            else if (_gpuPrefs.TrySetRawPreferenceValue(kv.Key, kv.Value, out string err))
            {
                // Verify restored HKCU value by read-back before removing rollback record (F08 / T16).
                bool verifyPrefOk = _gpuPrefs.TryReadRawPreferenceValue(kv.Key, out string? afterRaw, out string verifyErr);
                if (!verifyPrefOk || !string.Equals(afterRaw, kv.Value, StringComparison.Ordinal))
                {
                    results.Add(new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Failed,
                        $"GPU preference restore for {appName} returned success, but read-back verification failed{(string.IsNullOrWhiteSpace(verifyErr) ? "." : $": {verifyErr}")}"));
                }
                else
                {
                    data.OriginalGpuPreferenceRawValues.Remove(kv.Key);
                    data.LastGpuPreferenceWrites.Remove(kv.Key);
                    data.PendingGpuPreferenceWrites.Remove(kv.Key);
                    data.PendingGpuPreferences = data.PendingGpuPreferenceWrites.Count > 0;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Restored,
                            $"Restored original GPU preference for {appName}.")
                        : new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Failed,
                            $"Restored GPU preference for {appName}, but saving progress failed: {finalizationError}"));
                }
            }
            else
            {
                results.Add(new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Failed,
                    $"Could not restore GPU preference for {appName}: {err}"));
            }
        }

        if (data.PendingGpuPreferences && data.OriginalGpuPreferenceRawValues.Count == 0)
        {
            results.Add(new RestoreResourceResult("RestoreGpuPreference", "GPU preferences", RestoreResourceOutcome.MissingOriginal,
                "GPU preference transaction was interrupted without a recorded original value."));
        }

        // OEM Battery Care charge limit
        if (data.PowerTrayModifiedBatteryLimit || data.PendingBatteryLimit)
        {
            _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
            if (_razerOem is { SupportsNonCoolingOemControls: false })
            {
                RecoveryJournalData before = data.DeepCopy();
                string origStr = data.OriginalBatteryChargeLimitPercent.HasValue
                    ? $"{data.OriginalBatteryChargeLimitPercent.Value}%"
                    : "unknown";
                string priorText = data.OriginalBatteryChargeLimitPercent.HasValue
                    ? $" (previous baseline: {origStr})"
                    : string.Empty;
                var receiptItem = new[]
                {
                    new LegacyRetiredSettingRecord("RestoreBatteryCare", "Battery Care limit", origStr,
                        "Open Razer Synapse -> Battery Health Optimizer to verify or change your charge limit."),
                };
                if (!_journal.TryWriteLegacyMigrationReceipt(receiptItem, data.DeviceIdentityKey, out string receiptErr))
                {
                    results.Add(new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Failed,
                        $"Could not persist legacy Battery Care migration receipt: {receiptErr}"));
                }
                else
                {
                    data.PowerTrayModifiedBatteryLimit = false;
                    data.PendingBatteryLimit = false;
                    data.OriginalBatteryChargeLimitPercent = null;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.RetiredUnsupported,
                            $"Retired legacy Battery Care record{priorText} to migration receipt; this build only manages cooling — verify your charge limit in Razer Synapse.")
                        : new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Failed,
                            $"Could not save retired legacy Battery Care record: {finalizationError}"));
                }
            }
            else if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                results.Add(new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Deferred,
                    "This setting is outside cooling control. Use the manufacturer’s software. Battery Care restore deferred."));
            }
            else if (!deviceMatches)
            {
                results.Add(new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match or is missing; refusing Battery Care write."));
            }
            else if (!data.OriginalBatteryChargeLimitPercent.HasValue)
            {
                results.Add(new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.MissingOriginal,
                    "Original Battery Care limit was not recorded."));
            }
            else
            {
                int origLimit = data.OriginalBatteryChargeLimitPercent.Value;
                bool readOk = _razerOem.TryReadBatteryChargeLimit(out int curLimit);
                RecoveryJournalData before = data.DeepCopy();
                if (readOk && curLimit == origLimit)
                {
                    data.PowerTrayModifiedBatteryLimit = false;
                    data.PendingBatteryLimit = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.AlreadyVerified,
                            $"Battery Care limit already at {origLimit}%.")
                        : new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Failed,
                            $"Battery Care already verified, but saving progress failed: {finalizationError}"));
                }
                else if (_razerOem.TrySetBatteryChargeLimit(origLimit, out string err))
                {
                    data.PowerTrayModifiedBatteryLimit = false;
                    data.PendingBatteryLimit = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Restored,
                            $"Restored original Battery Care limit ({origLimit}%).")
                        : new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Failed,
                            $"Restored Battery Care limit, but saving progress failed: {finalizationError}"));
                }
                else
                {
                    results.Add(new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Failed,
                        $"Could not restore Battery Care limit: {err}"));
                }
            }
        }

        // OEM Keyboard brightness
        if (data.PowerTrayModifiedKeyboardBrightness || data.PendingKeyboardBrightness)
        {
            _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
            if (_razerOem is { SupportsNonCoolingOemControls: false })
            {
                RecoveryJournalData before = data.DeepCopy();
                string origStr = data.OriginalKeyboardBrightnessPercent.HasValue
                    ? $"{data.OriginalKeyboardBrightnessPercent.Value}%"
                    : "unknown";
                string priorText = data.OriginalKeyboardBrightnessPercent.HasValue
                    ? $" (previous baseline: {origStr})"
                    : string.Empty;
                var receiptItem = new[]
                {
                    new LegacyRetiredSettingRecord("RestoreKeyboardBrightness", "Keyboard backlight", origStr,
                        "Open Razer Synapse -> Lighting to verify or adjust keyboard brightness."),
                };
                if (!_journal.TryWriteLegacyMigrationReceipt(receiptItem, data.DeviceIdentityKey, out string receiptErr))
                {
                    results.Add(new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Failed,
                        $"Could not persist legacy keyboard backlight migration receipt: {receiptErr}"));
                }
                else
                {
                    data.PowerTrayModifiedKeyboardBrightness = false;
                    data.PendingKeyboardBrightness = false;
                    data.OriginalKeyboardBrightnessPercent = null;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.RetiredUnsupported,
                            $"Retired legacy keyboard backlight record{priorText} to migration receipt; this build only manages cooling — verify lighting in Razer Synapse.")
                        : new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Failed,
                            $"Could not save retired legacy keyboard backlight record: {finalizationError}"));
                }
            }
            else if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                results.Add(new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Deferred,
                    "This setting is outside cooling control. Use the manufacturer’s software. keyboard backlight restore deferred."));
            }
            else if (!deviceMatches)
            {
                results.Add(new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match or is missing; refusing keyboard brightness write."));
            }
            else if (!data.OriginalKeyboardBrightnessPercent.HasValue)
            {
                results.Add(new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.MissingOriginal,
                    "Original keyboard backlight brightness was not recorded."));
            }
            else
            {
                int origBri = data.OriginalKeyboardBrightnessPercent.Value;
                bool readOk = _razerOem.TryReadKeyboardBrightness(out int curBri);
                RecoveryJournalData before = data.DeepCopy();
                if (readOk && curBri == origBri)
                {
                    data.PowerTrayModifiedKeyboardBrightness = false;
                    data.PendingKeyboardBrightness = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.AlreadyVerified,
                            $"Keyboard backlight brightness already at {origBri}%.")
                        : new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Failed,
                            $"Keyboard brightness already verified, but saving progress failed: {finalizationError}"));
                }
                else if (_razerOem.TrySetKeyboardBrightness(origBri, out string err))
                {
                    data.PowerTrayModifiedKeyboardBrightness = false;
                    data.PendingKeyboardBrightness = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Restored,
                            $"Restored keyboard backlight brightness to {origBri}%.")
                        : new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Failed,
                            $"Restored keyboard brightness, but saving progress failed: {finalizationError}"));
                }
                else
                {
                    results.Add(new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Failed,
                        $"Could not restore keyboard brightness: {err}"));
                }
            }
        }

        // OEM Lid logo
        if (data.PowerTrayModifiedLidLogo || data.PendingLidLogo)
        {
            _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
            if (_razerOem is { SupportsNonCoolingOemControls: false })
            {
                RecoveryJournalData before = data.DeepCopy();
                string origStr = data.OriginalLidLogoOn.HasValue
                    ? (data.OriginalLidLogoOn.Value ? "On" : "Off")
                    : "unknown";
                string priorText = data.OriginalLidLogoOn.HasValue
                    ? $" (previous baseline: {origStr})"
                    : string.Empty;
                var receiptItem = new[]
                {
                    new LegacyRetiredSettingRecord("RestoreLidLogo", "Lid logo lighting", origStr,
                        "Open Razer Synapse -> Lighting to verify or adjust lid logo lighting."),
                };
                if (!_journal.TryWriteLegacyMigrationReceipt(receiptItem, data.DeviceIdentityKey, out string receiptErr))
                {
                    results.Add(new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Failed,
                        $"Could not persist legacy lid logo migration receipt: {receiptErr}"));
                }
                else
                {
                    data.PowerTrayModifiedLidLogo = false;
                    data.PendingLidLogo = false;
                    data.OriginalLidLogoOn = null;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.RetiredUnsupported,
                            $"Retired legacy lid logo record{priorText} to migration receipt; this build only manages cooling — verify lighting in Razer Synapse.")
                        : new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Failed,
                            $"Could not save retired legacy lid logo record: {finalizationError}"));
                }
            }
            else if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                results.Add(new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Deferred,
                    "This setting is outside cooling control. Use the manufacturer’s software. lid logo restore deferred."));
            }
            else if (!deviceMatches)
            {
                results.Add(new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match or is missing; refusing lid logo write."));
            }
            else if (!data.OriginalLidLogoOn.HasValue)
            {
                results.Add(new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.MissingOriginal,
                    "Original lid logo state was not recorded."));
            }
            else
            {
                bool origLogo = data.OriginalLidLogoOn.Value;
                bool readOk = _razerOem.TryReadLidLogoPower(out bool curLogo);
                RecoveryJournalData before = data.DeepCopy();
                if (readOk && curLogo == origLogo)
                {
                    data.PowerTrayModifiedLidLogo = false;
                    data.PendingLidLogo = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.AlreadyVerified,
                            $"Lid logo lighting already {(origLogo ? "on" : "off")}.")
                        : new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Failed,
                            $"Lid logo already verified, but saving progress failed: {finalizationError}"));
                }
                else if (_razerOem.TrySetLidLogoPower(origLogo, out string err))
                {
                    data.PowerTrayModifiedLidLogo = false;
                    data.PendingLidLogo = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Restored,
                            $"Restored lid logo lighting ({(origLogo ? "on" : "off")}).")
                        : new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Failed,
                            $"Restored lid logo, but saving progress failed: {finalizationError}"));
                }
                else
                {
                    results.Add(new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Failed,
                        $"Could not restore lid logo lighting: {err}"));
                }
            }
        }

        // Legacy ambiguous pending record (never guess from free-form text!)
        if (data.HasLegacyAmbiguousPending)
        {
            results.Add(new RestoreResourceResult(
                "AmbiguousLegacyPending",
                "Legacy pending transaction",
                RestoreResourceOutcome.AmbiguousLegacy,
                "A legacy v1.1 journal recorded an interrupted transaction without resource-specific details. Review settings and reconcile explicitly.",
                IsSafetyCritical: true,
                RetryHint: "Verify fans are on OEM Auto and Windows power plan matches your expectation before resolving."));
        }
    }

    public IReadOnlyList<OperationResult> RestoreAll() => RestoreAllDetailed().ToOperationResults();

    private bool PersistProgressOrRollback(RecoveryJournalData data, RecoveryJournalData snapshotBefore, ref string? finalizationError)
    {
        data.RefreshAggregatePendingFlag();
        if (!data.HasPendingTransaction)
        {
            data.PendingDescription = null;
        }

        if (_journal.TrySave(data, out string err))
        {
            return true;
        }

        finalizationError = err;
        // Restore durable in-memory flags so we never silently drop an unpersisted obligation.
        RestoreDataSnapshot(data, snapshotBefore);
        return false;
    }

    private static void RestoreDataSnapshot(RecoveryJournalData target, RecoveryJournalData snapshot)
    {
        target.PowerTrayModifiedScheme = snapshot.PowerTrayModifiedScheme;
        target.PendingScheme = snapshot.PendingScheme;
        target.PendingPlanBackup = snapshot.PendingPlanBackup;
        target.PowerTrayModifiedOverlay = snapshot.PowerTrayModifiedOverlay;
        target.PendingOverlay = snapshot.PendingOverlay;
        target.PowerTrayModifiedRefreshRate = snapshot.PowerTrayModifiedRefreshRate;
        target.PendingRefreshRate = snapshot.PendingRefreshRate;
        target.PendingGpuPreferences = snapshot.PendingGpuPreferences;
        target.OriginalGpuPreferenceRawValues = new(snapshot.OriginalGpuPreferenceRawValues, StringComparer.OrdinalIgnoreCase);
        target.LastGpuPreferenceWrites = new(snapshot.LastGpuPreferenceWrites, StringComparer.OrdinalIgnoreCase);
        target.PendingGpuPreferenceWrites = new(snapshot.PendingGpuPreferenceWrites, StringComparer.OrdinalIgnoreCase);
        target.LastDisplayRefreshHz = snapshot.LastDisplayRefreshHz;
        target.PendingDisplayRefreshHz = snapshot.PendingDisplayRefreshHz;
        target.LastAppliedSchemeGuid = snapshot.LastAppliedSchemeGuid;
        target.LastAppliedAcOverlay = snapshot.LastAppliedAcOverlay;
        target.LastAppliedDcOverlay = snapshot.LastAppliedDcOverlay;
        target.LastConfirmedOemPerfPreset = snapshot.LastConfirmedOemPerfPreset;
        target.PowerTrayModifiedOemFan = snapshot.PowerTrayModifiedOemFan;
        target.PowerTrayModifiedOemFanManual = snapshot.PowerTrayModifiedOemFanManual;
        target.PendingOemFanManual = snapshot.PendingOemFanManual;
        target.PendingOemPerfPreset = snapshot.PendingOemPerfPreset;
        target.PowerTrayModifiedBatteryLimit = snapshot.PowerTrayModifiedBatteryLimit;
        target.PendingBatteryLimit = snapshot.PendingBatteryLimit;
        target.PowerTrayModifiedKeyboardBrightness = snapshot.PowerTrayModifiedKeyboardBrightness;
        target.PendingKeyboardBrightness = snapshot.PendingKeyboardBrightness;
        target.PowerTrayModifiedLidLogo = snapshot.PowerTrayModifiedLidLogo;
        target.PendingLidLogo = snapshot.PendingLidLogo;
        target.RequestedManualFanRpm = snapshot.RequestedManualFanRpm;
        target.LastFanRecoveryReason = snapshot.LastFanRecoveryReason;
        target.LastFanRecoveryError = snapshot.LastFanRecoveryError;
        target.HasLegacyAmbiguousPending = snapshot.HasLegacyAmbiguousPending;
        target.HasPendingTransaction = snapshot.HasPendingTransaction;
        target.PendingDescription = snapshot.PendingDescription;
    }

}
