using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Safety;

/// <summary>
/// Single serialized, transactional entry point for all Level 1 and opt-in OEM changes and rollbacks.
/// Every change passes through SafeCore, acquires the cross-process journal coordinator,
/// persists RecoveryJournal atomically before mutating, applies the setting, and verifies read-back.
/// </summary>
public sealed partial class SafeExecutor
{
    private const string RestoreRetryInstruction =
        "Resolve the listed issue and run 'PowerTray.Cli restore' or click Retry in Power Tray.";

    private readonly SafeCore _safeCore;
    private readonly RecoveryJournal _journal;
    private readonly IPowerBackend _power;
    private readonly IDisplayBackend _display;
    private readonly IGpuPreferenceStore _gpuPrefs;
    private readonly ISystemInfoReader _sysInfo;
    private readonly IRazerOemControlBackend? _razerOem;
    private readonly object _txLock = new();
    private readonly object _fanEmergencyLock = new();
    private readonly object _fanDispatchLock = new();
    private long _fanGeneration;

    public SafeExecutor(
        SafeCore safeCore,
        RecoveryJournal journal,
        IPowerBackend power,
        IDisplayBackend display,
        IGpuPreferenceStore gpuPrefs,
        ISystemInfoReader sysInfo,
        IRazerOemControlBackend? razerOem = null)
    {
        _safeCore = safeCore;
        _journal = journal;
        _power = power;
        _display = display;
        _gpuPrefs = gpuPrefs;
        _sysInfo = sysInfo;
        _razerOem = razerOem;
    }

    public JournalReadResult InspectJournal() => _journal.ReadDetailed();

    public IReadOnlyList<string> DescribeRecordedChanges(RecoveryJournalData data)
    {
        var items = new List<string>();
        if (data.PowerTrayModifiedOemFanManual || data.PendingOemFanManual)
            items.Add("Manual fan speed (return to OEM Auto)");
        if (data.PowerTrayModifiedOemFan || data.PendingOemPerfPreset)
            items.Add($"OEM performance preset ({data.OriginalOemPerfMode ?? "original unknown"})");
        if (data.PowerTrayModifiedScheme || data.PendingScheme)
            items.Add($"Windows power scheme ({data.OriginalActiveSchemeName ?? "original scheme"})");
        if (data.PowerTrayModifiedOverlay || data.PendingOverlay)
            items.Add("Windows power mode overlays (AC/DC)");
        if (data.PowerTrayModifiedRefreshRate || data.PendingRefreshRate)
            items.Add(data.OriginalPrimaryRefreshHz.HasValue
                ? $"Display refresh rate ({data.OriginalPrimaryRefreshHz.Value} Hz)"
                : "Display refresh rate (original unknown)");
        if (data.OriginalGpuPreferenceRawValues.Count > 0 || data.PendingGpuPreferences)
            items.Add($"Per-app GPU preferences ({data.OriginalGpuPreferenceRawValues.Count} app(s))");
        if (data.PowerTrayModifiedBatteryLimit || data.PendingBatteryLimit)
            items.Add(data.OriginalBatteryChargeLimitPercent.HasValue
                ? $"Battery Care charge limit ({data.OriginalBatteryChargeLimitPercent.Value}%)"
                : "Battery Care charge limit (original unknown)");
        if (data.PowerTrayModifiedKeyboardBrightness || data.PendingKeyboardBrightness)
            items.Add(data.OriginalKeyboardBrightnessPercent.HasValue
                ? $"Keyboard backlight brightness ({data.OriginalKeyboardBrightnessPercent.Value}%)"
                : "Keyboard backlight brightness (original unknown)");
        if (data.PowerTrayModifiedLidLogo || data.PendingLidLogo)
            items.Add(data.OriginalLidLogoOn.HasValue
                ? $"Lid logo lighting ({(data.OriginalLidLogoOn.Value ? "On" : "Off")})"
                : "Lid logo lighting (original unknown)");
        if (data.HasLegacyAmbiguousPending)
            items.Add("Unresolved legacy pending transaction (manual reconciliation required)");
        return items;
    }

    public OperationResult ApplyProfile(
        ProfilePolicy policy,
        PowerControlStrategy strategy,
        SafeCoreContext ctx,
        bool alsoApplyPreferredRefreshRate,
        int? preferredHighRefreshHz = null,
        Guid? knownManagedSchemeGuid = null)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(strategy.ToString(), txErr);
            }

            using (scope)
            {
                bool journalOk = ctx.JournalWritable && read.IsReadable && _journal.CanWrite();
                SafeCoreContext liveCtx = ctx with { JournalWritable = journalOk };

                SafeOperationId op = strategy == PowerControlStrategy.DuplicatedScheme
                    ? SafeOperationId.ApplyWindowsPowerSchemePolicy
                    : SafeOperationId.ApplyWindowsPowerModeOverlay;

                SafeCoreDecision approval = _safeCore.Validate(op, liveCtx, policy: policy);
                if (!approval.Approved)
                {
                    return OperationResult.Rejected(op.ToString(), approval.Reason);
                }

                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(op.ToString(), FormatUnreadableJournalReason(read));
                }

                RecoveryJournalData journalData = read.Data;
                if (journalData.PendingScheme || journalData.PendingPlanBackup != null || journalData.HasLegacyAmbiguousPending || journalData.PendingOemFanManual)
                {
                    return OperationResult.Rejected(op.ToString(), "Unresolved recovery obligation exists; run Restore before applying new profile changes.");
                }

                CaptureDeviceIdentityIfMissing(journalData);
                ProfilePolicy dcPolicy = ProfileCatalog.ResolveDcPolicy(policy, liveCtx.PowerSource == PowerSourceKind.Battery);
                Guid? ownedSchemeGuid = journalData.ManagedSchemeGuid ?? knownManagedSchemeGuid;

                if (strategy == PowerControlStrategy.DuplicatedScheme)
                {
                    OperationResult? schemeResult = ApplyViaDuplicatedScheme(policy, dcPolicy, op, liveCtx, journalData, ownedSchemeGuid);
                    if (schemeResult is not null)
                    {
                        return schemeResult;
                    }
                }
                else
                {
                    OperationResult? overlayResult = ApplyViaBalancedOverlay(policy, dcPolicy, op, liveCtx, journalData, ownedSchemeGuid);
                    if (overlayResult is not null)
                    {
                        return overlayResult;
                    }
                }

                string message = $"{policy.DisplayName} power settings verified via {strategy}.";
                bool allComponentsVerified = true;

                if (alsoApplyPreferredRefreshRate)
                {
                    if (policy.PreferredRefreshHz.HasValue)
                    {
                        int targetHz = policy.PreferredRefreshHz.Value;
                        DisplayModeInfo? beforeMode = _display.GetPrimaryCurrentMode();
                        OperationResult hzResult = SetRefreshRateCore(targetHz, liveCtx);
                        if (hzResult.Succeeded)
                        {
                            if (beforeMode is null || beforeMode.RefreshHz != targetHz)
                            {
                                message += $" Display set to {targetHz} Hz.";
                            }
                        }
                        else
                        {
                            // Do NOT report blanket verified=true when a requested profile component failed (F16).
                            allComponentsVerified = false;
                            message += $" Display unchanged ({hzResult.Message}).";
                        }
                    }
                    else
                    {
                        // Balanced / Performance: restore preferred high refresh rate if previously lowered.
                        int? targetHighHz = preferredHighRefreshHz
                            ?? (journalData.PowerTrayModifiedRefreshRate ? journalData.OriginalPrimaryRefreshHz : null);
                        if (targetHighHz.HasValue)
                        {
                            DisplayModeInfo? beforeMode = _display.GetPrimaryCurrentMode();
                            if (beforeMode is null || beforeMode.RefreshHz != targetHighHz.Value)
                            {
                                OperationResult hzResult = SetRefreshRateCore(targetHighHz.Value, liveCtx);
                                if (hzResult.Succeeded)
                                {
                                    message += $" Display restored to {targetHighHz.Value} Hz.";
                                }
                                else
                                {
                                    allComponentsVerified = false;
                                    message += $" Display unchanged ({hzResult.Message}).";
                                }
                            }
                        }
                    }
                }

                return OperationResult.Ok(op.ToString(), message, verified: allComponentsVerified);
            }
        }
    }

    private OperationResult? ApplyViaDuplicatedScheme(
        ProfilePolicy policy,
        ProfilePolicy dcPolicy,
        SafeOperationId op,
        SafeCoreContext liveCtx,
        RecoveryJournalData journalData,
        Guid? ownedSchemeGuid)
    {
        if (journalData.OriginalActiveSchemeGuid is null)
        {
            PowerPlanSettingsSnapshot? active = _power.ReadActiveSchemeSettings();
            if (active is null)
            {
                return OperationResult.Failed(op.ToString(), "Could not read current Windows power scheme; aborted safely.");
            }

            // Identify Power Tray ownership strictly by persisted created GUID — NEVER by friendly name (F06).
            // Never invent Balanced when an already-active managed plan lacks a captured original (F11).
            bool activeIsOwnedManaged = ownedSchemeGuid.HasValue && active.SchemeGuid == ownedSchemeGuid.Value;
            if (activeIsOwnedManaged)
            {
                return OperationResult.Failed(op.ToString(),
                    "Power Tray's managed scheme is already active with no recorded original Windows power scheme. Switch to your preferred Windows scheme first.");
            }
            journalData.OriginalActiveSchemeGuid = active.SchemeGuid;
            journalData.OriginalActiveSchemeName = active.SchemeName;
        }

        journalData.OperationId = Guid.NewGuid().ToString("N");
        journalData.PendingScheme = true;
        journalData.RetainedOnCleanExit = false;
        journalData.PendingDescription = $"Apply {policy.DisplayName} via duplicated Windows scheme.";
        if (!_journal.TrySave(journalData, out string saveErr))
        {
            return OperationResult.Failed(op.ToString(), $"Could not write recovery journal: {saveErr}");
        }

        SafeCoreDecision dupCheck = _safeCore.Validate(SafeOperationId.CreateManagedPowerScheme, liveCtx);
        if (!dupCheck.Approved)
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Rejected(nameof(SafeOperationId.CreateManagedPowerScheme), dupCheck.Reason);
        }

        Guid baseGuid = journalData.OriginalActiveSchemeGuid ?? WindowsPowerGuids.BalancedScheme;
        bool createdOrFound = _power.TryGetOrCreateManagedScheme(baseGuid, out Guid managedGuid, out string dupErr, knownManagedSchemeGuid: ownedSchemeGuid);
        // Persist newly created managedSchemeGuid IMMEDIATELY so even a naming or capability failure never leaks an untracked orphan scheme (F11 / Probe 13).
        if (managedGuid != Guid.Empty && managedGuid != baseGuid && managedGuid != WindowsPowerGuids.BalancedScheme)
        {
            journalData.ManagedSchemeGuid = managedGuid;
        }
        if (!createdOrFound)
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Failed(op.ToString(), $"Could not create Power Tray scheme: {dupErr}");
        }

        var activeBefore = _power.ReadActiveSchemeSettings();
        var backup = ManagedPlanBackup.Capture(_power.ReadSchemeSettings(managedGuid));
        if (activeBefore is null || backup is null || backup.Scheme != managedGuid ||
            managedGuid == baseGuid || !backup.Ac.Valid || !backup.Dc.Valid)
        {
            // Keep ManagedSchemeGuid persisted in journal so subsequent attempts reuse this single tracked scheme instead of duplicating (F11 / Probe 13).
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Failed(op.ToString(),
                "Incomplete or unsupported Windows power settings. No policy values were written.");
        }

        // Idempotence guard (F14 / Probe 20): if our managed scheme is ALREADY active and ALREADY verified
        // to match both AC and DC policies, skip redundant Windows power writes!
        if (activeBefore.SchemeGuid == managedGuid &&
            journalData.PowerTrayModifiedScheme &&
            _power.VerifyPolicyApplied(managedGuid, policy, out _, dcPolicy))
        {
            ClearPendingFlagAndSave(journalData, d => { d.PendingScheme = false; d.LastAppliedSchemeGuid = managedGuid; });
            return null;
        }
        bool previouslyModified = journalData.PowerTrayModifiedScheme;
        journalData.PendingPlanBackup = backup;
        journalData.ManagedSchemeGuid = managedGuid;
        if (!_journal.TrySave(journalData, out string midErr))
        {
            return OperationResult.Failed(op.ToString(), $"Could not persist managed scheme ID before apply: {midErr}");
        }

        OperationResult RollBack(string failure)
        {
            journalData.PendingPlanBackup = backup;
            journalData.PendingScheme = true;
            journalData.PowerTrayModifiedScheme = previouslyModified;
            bool restored = false;
            try
            {
                bool repaired = RepairManagedPlan(journalData);
                // If the active plan cannot be repaired, fail back to the original.
                Guid target = repaired ? activeBefore.SchemeGuid : baseGuid;
                bool activated = _power.TryActivateScheme(target, out _) &&
                    _power.ReadActiveSchemeSettings()?.SchemeGuid == target;
                restored = repaired && activated &&
                    ManagedPlanBackup.Capture(_power.ReadSchemeSettings(managedGuid)) == backup;
            }
            catch (Exception ex) { failure += $" Rollback failed: {ex.Message}"; }
            if (restored)
            {
                journalData.PendingPlanBackup = null;
                journalData.PendingScheme = false;
                journalData.PendingDescription = null;
                restored = _journal.TrySave(journalData, out _);
            }
            // Until a verified rollback is committed, the durable pre-write journal
            // retains the original plan and the exact managed values for Restore.
            return OperationResult.Failed(op.ToString(), failure + (restored
                ? " Previous settings restored." : " Recovery pending. Run Restore."), restored);
        }

        try
        {
            if (!_power.TryApplyPolicyToScheme(managedGuid, policy, out string applyErr, dcPolicy))
                return RollBack($"Failed to write policy values: {applyErr}");

            SafeCoreDecision actCheck = _safeCore.Validate(SafeOperationId.ActivateManagedPowerScheme, liveCtx);
            if (!actCheck.Approved) return RollBack(actCheck.Reason);
            if (!_power.TryActivateScheme(managedGuid, out string actErr))
                return RollBack($"Failed to activate Power Tray scheme: {actErr}");
            if (!_power.VerifyPolicyApplied(managedGuid, policy, out string verifyDetails, dcPolicy))
                return RollBack($"Read-back verification failed: {verifyDetails}");

            journalData.PendingPlanBackup = null;
            journalData.PowerTrayModifiedScheme = true;
            journalData.LastAppliedSchemeGuid = managedGuid;
            journalData.PendingScheme = false;
            journalData.PendingDescription = null;
            if (!_journal.TrySave(journalData, out string commitErr))
                return RollBack($"Recovery journal commit failed: {commitErr}");
            return null;
        }
        catch (Exception ex) { return RollBack($"Policy update failed: {ex.Message}"); }
    }

    private bool RepairManagedPlan(RecoveryJournalData data)
    {
        var old = data.PendingPlanBackup;
        if (old is null) return true;
        if (!data.PendingScheme || old.Scheme != data.ManagedSchemeGuid ||
            old.Scheme == data.OriginalActiveSchemeGuid || old.Scheme == Guid.Empty ||
            old.Scheme == WindowsPowerGuids.BalancedScheme || old.Ac?.Valid != true || old.Dc?.Valid != true)
            return false;
        if (ManagedPlanBackup.Capture(_power.ReadSchemeSettings(old.Scheme)) == old) return true;
        return _power.TryApplyPolicyToScheme(old.Scheme, old.Ac.AsPolicy(), out _, old.Dc.AsPolicy()) &&
            ManagedPlanBackup.Capture(_power.ReadSchemeSettings(old.Scheme)) == old;
    }

    private OperationResult? ApplyViaBalancedOverlay(
        ProfilePolicy policy,
        ProfilePolicy dcPolicy,
        SafeOperationId op,
        SafeCoreContext liveCtx,
        RecoveryJournalData journalData,
        Guid? ownedSchemeGuid)
    {
        PowerPlanSettingsSnapshot? active = _power.ReadActiveSchemeSettings();
        if (active is null)
        {
            return OperationResult.Failed(op.ToString(), "Cannot verify the current power scheme and both AC and DC overlays. No changes made.");
        }

        if (journalData.OriginalActiveSchemeGuid is null)
        {
            bool activeIsOwnedManaged = ownedSchemeGuid.HasValue && active.SchemeGuid == ownedSchemeGuid.Value;
            if (activeIsOwnedManaged)
            {
                return OperationResult.Failed(op.ToString(),
                    "Power Tray's managed scheme is already active with no recorded original Windows power scheme. Switch to your preferred Windows scheme first.");
            }
            journalData.OriginalActiveSchemeGuid = active.SchemeGuid;
            journalData.OriginalActiveSchemeName = active.SchemeName;
        }

        WindowsPowerModeOverlay? prevAc = null;
        WindowsPowerModeOverlay? prevDc = null;
        bool readOverlaysOk = _power.TryReadPowerModeOverlays(out prevAc, out prevDc);
        // Require BOTH AC and DC original overlays before modifying either (F07 / T04).
        if (!readOverlaysOk || !prevAc.HasValue || !prevDc.HasValue)
        {
            return OperationResult.Failed(op.ToString(), "Cannot verify the current power scheme and both AC and DC overlays. No changes made.");
        }

        // Idempotence guard (F14): if Balanced base scheme and both AC/DC overlays ALREADY match, skip redundant writes!
        if (active.SchemeGuid == WindowsPowerGuids.BalancedScheme &&
            prevAc == policy.OverlayMode &&
            prevDc == dcPolicy.OverlayMode &&
            journalData.PowerTrayModifiedOverlay)
        {
            return null;
        }

        journalData.OriginalAcOverlay ??= prevAc;
        journalData.OriginalDcOverlay ??= prevDc;

        // Capture immediately preceding active state & flags for point-in-time failure rollback (F09 / Probe 14).
        Guid priorActiveGuid = active.SchemeGuid;
        bool priorModifiedScheme = journalData.PowerTrayModifiedScheme;
        bool priorModifiedOverlay = journalData.PowerTrayModifiedOverlay;
        Guid? priorLastSchemeGuid = journalData.LastAppliedSchemeGuid;
        WindowsPowerModeOverlay? priorLastAcOverlay = journalData.LastAppliedAcOverlay;
        WindowsPowerModeOverlay? priorLastDcOverlay = journalData.LastAppliedDcOverlay;

        bool needsSchemeSwitch = priorActiveGuid != WindowsPowerGuids.BalancedScheme;
        journalData.OperationId = Guid.NewGuid().ToString("N");
        journalData.PendingOverlay = true;
        if (needsSchemeSwitch)
        {
            journalData.PendingScheme = true;
        }
        journalData.RetainedOnCleanExit = false;
        journalData.PendingDescription = $"Apply {policy.DisplayName} via Windows Balanced + Power Mode overlay.";
        if (!_journal.TrySave(journalData, out string saveErr))
        {
            return OperationResult.Failed(op.ToString(), $"Could not write recovery journal: {saveErr}");
        }

        bool switchedSchemeToBalanced = false;
        OperationResult RollBackOverlay(string failureMessage, bool overlaysWereTouched)
        {
            bool overlayRolledBack = !overlaysWereTouched;
            if (!overlaysWereTouched)
            {
                journalData.PendingOverlay = false;
            }
            else if (_power.TrySetPowerModeOverlays(prevAc.Value, prevDc.Value, out _) &&
                _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? curAc, out WindowsPowerModeOverlay? curDc) &&
                curAc == prevAc.Value && curDc == prevDc.Value)
            {
                overlayRolledBack = true;
                journalData.PendingOverlay = false;
                journalData.PowerTrayModifiedOverlay = priorModifiedOverlay;
                journalData.LastAppliedAcOverlay = priorLastAcOverlay;
                journalData.LastAppliedDcOverlay = priorLastDcOverlay;
            }

            // Roll back to the IMMEDIATELY PRECEDING active scheme (e.g. previously applied managed plan),
            // NOT the long-term OriginalActiveSchemeGuid, while preserving OriginalActiveSchemeGuid for Restore (F09 / Probe 14).
            bool schemeRolledBack = !switchedSchemeToBalanced;
            if (switchedSchemeToBalanced)
            {
                if (_power.TryActivateScheme(priorActiveGuid, out _) &&
                    _power.ReadActiveSchemeSettings()?.SchemeGuid == priorActiveGuid)
                {
                    schemeRolledBack = true;
                    journalData.PowerTrayModifiedScheme = priorModifiedScheme;
                    journalData.LastAppliedSchemeGuid = priorLastSchemeGuid;
                    journalData.PendingScheme = false;
                }
            }
            else if (needsSchemeSwitch)
            {
                PowerPlanSettingsSnapshot? curScheme = _power.ReadActiveSchemeSettings();
                if (curScheme is not null && curScheme.SchemeGuid == priorActiveGuid)
                {
                    journalData.PendingScheme = false;
                }
            }

            journalData.RefreshAggregatePendingFlag();
            if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
            bool journalSaved = _journal.TrySave(journalData, out _);
            return OperationResult.Failed(
                op.ToString(),
                failureMessage,
                rolledBack: overlayRolledBack && schemeRolledBack && journalSaved);
        }

        if (needsSchemeSwitch)
        {
            SafeCoreDecision actCheck = _safeCore.Validate(SafeOperationId.ActivateManagedPowerScheme, liveCtx);
            if (!actCheck.Approved)
            {
                ClearPendingFlagAndSave(journalData, d => { d.PendingOverlay = false; d.PendingScheme = false; });
                return OperationResult.Rejected(nameof(SafeOperationId.ActivateManagedPowerScheme), actCheck.Reason);
            }

            if (!_power.TryActivateScheme(WindowsPowerGuids.BalancedScheme, out string balErr))
            {
                return RollBackOverlay($"Could not activate Balanced base scheme for overlay: {balErr}", overlaysWereTouched: false);
            }

            // Verify Balanced scheme actually became active BEFORE writing any overlays (F08 / Probe 01).
            PowerPlanSettingsSnapshot? afterSwitch = _power.ReadActiveSchemeSettings();
            if (afterSwitch is null || afterSwitch.SchemeGuid != WindowsPowerGuids.BalancedScheme)
            {
                return RollBackOverlay(
                    $"Balanced base scheme activation did not take effect (live active scheme: '{afterSwitch?.SchemeName ?? "unavailable"}'). No overlays were written.",
                    overlaysWereTouched: false);
            }

            switchedSchemeToBalanced = true;
            journalData.PowerTrayModifiedScheme = journalData.OriginalActiveSchemeGuid != WindowsPowerGuids.BalancedScheme;
            journalData.LastAppliedSchemeGuid = WindowsPowerGuids.BalancedScheme;
            journalData.PendingScheme = false;
            if (!_journal.TrySave(journalData, out string midSaveErr))
            {
                return RollBackOverlay($"Could not persist Balanced scheme transition before setting overlays: {midSaveErr}", overlaysWereTouched: false);
            }
        }

        if (!_power.TrySetPowerModeOverlays(policy.OverlayMode, dcPolicy.OverlayMode, out string overlayErr))
        {
            return RollBackOverlay($"Could not set Windows power mode overlay: {overlayErr}", overlaysWereTouched: true);
        }

        // Final verification MUST confirm BOTH overlays AND the active Balanced base scheme (F08 / Probe 01).
        bool readOk = _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? verifyAc, out WindowsPowerModeOverlay? verifyDc);
        PowerPlanSettingsSnapshot? finalScheme = _power.ReadActiveSchemeSettings();
        bool schemeStillBalanced = finalScheme is not null && finalScheme.SchemeGuid == WindowsPowerGuids.BalancedScheme;
        if (!readOk || verifyAc != policy.OverlayMode || verifyDc != dcPolicy.OverlayMode || !schemeStillBalanced)
        {
            string detail = !schemeStillBalanced
                ? $"Base scheme drifted away from Balanced (live: '{finalScheme?.SchemeName ?? "unavailable"}')."
                : $"Overlay read-back mismatch (expected AC={policy.OverlayMode}, DC={dcPolicy.OverlayMode}; read AC={verifyAc}, DC={verifyDc}).";
            return RollBackOverlay(detail, overlaysWereTouched: true);
        }

        journalData.PowerTrayModifiedOverlay = true;
        journalData.LastAppliedSchemeGuid = WindowsPowerGuids.BalancedScheme;
        journalData.LastAppliedAcOverlay = policy.OverlayMode;
        journalData.LastAppliedDcOverlay = dcPolicy.OverlayMode;
        journalData.PendingOverlay = false;
        journalData.PendingDescription = null;
        if (!_journal.TrySave(journalData, out string commitErr))
        {
            return RollBackOverlay($"Power mode overlay applied but journal commit failed: {commitErr}", overlaysWereTouched: true);
        }
        return null;
    }

    public OperationResult SetRefreshRate(int refreshHz, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), txErr);
            }

            using (scope)
            {
                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetDisplayRefreshRate), FormatUnreadableJournalReason(read));
                }
                return SetRefreshRateCore(refreshHz, ctx);
            }
        }
    }

    private OperationResult SetRefreshRateCore(int refreshHz, SafeCoreContext ctx)
    {
        IReadOnlyList<DisplayModeInfo> supported = _display.GetPrimaryAvailableModes();
        JournalReadResult read = _journal.ReadDetailed();
        SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };

        SafeCoreDecision decision = _safeCore.Validate(
            SafeOperationId.SetDisplayRefreshRate,
            liveCtx,
            requestedRefreshHz: refreshHz,
            supportedModes: supported);

        if (!decision.Approved)
        {
            return OperationResult.Rejected(nameof(SafeOperationId.SetDisplayRefreshRate), decision.Reason);
        }

        if (!read.IsReadable)
        {
            return OperationResult.Rejected(nameof(SafeOperationId.SetDisplayRefreshRate), FormatUnreadableJournalReason(read));
        }

        DisplayModeInfo? current = _display.GetPrimaryCurrentMode();
        if (current is null)
        {
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), "Could not read primary display mode.");
        }

        if (current.RefreshHz == refreshHz)
        {
            return OperationResult.Ok(nameof(SafeOperationId.SetDisplayRefreshRate), $"Primary display is already at {refreshHz} Hz.", verified: true);
        }

        if (!_display.TryValidateRefreshRate(refreshHz, out string testErr))
        {
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), $"Display mode pre-check failed: {testErr}");
        }

        RecoveryJournalData journalData = read.Data;
        CaptureDeviceIdentityIfMissing(journalData);
        if ((journalData.PowerTrayModifiedRefreshRate || journalData.PendingRefreshRate) &&
            (!MatchesPanel(journalData, current) ||
            (journalData.LastDisplayRefreshHz is int lastHz && current.RefreshHz != lastHz &&
             current.RefreshHz != journalData.OriginalPrimaryRefreshHz &&
             current.RefreshHz != journalData.PendingDisplayRefreshHz)))
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), "Display or refresh setting changed externally. Reconcile the original display first.");
        if (!journalData.PowerTrayModifiedRefreshRate && !journalData.PendingRefreshRate)
        {
            journalData.OriginalPrimaryRefreshHz = current.RefreshHz;
            journalData.OriginalDisplayDeviceName = current.DeviceName;
            journalData.OriginalDisplayTargetPath = current.MonitorDevicePath;
            journalData.OriginalDisplayWidth = current.Width;
            journalData.OriginalDisplayHeight = current.Height;
        }
        // Record pending intent separately from confirmed LastDisplayRefreshHz so a failed second edit
        // never clobbers confirmed ownership of the first change (F07 / Probe 02).
        journalData.PendingDisplayRefreshHz = refreshHz;
        journalData.OperationId = Guid.NewGuid().ToString("N");
        journalData.PendingRefreshRate = true;
        journalData.RetainedOnCleanExit = false;
        journalData.PendingDescription = $"Change display refresh rate to {refreshHz} Hz.";
        if (!_journal.TrySave(journalData, out string saveErr))
        {
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), $"Could not persist recovery journal: {saveErr}");
        }

        if (!MatchesPanel(journalData, _display.GetPrimaryCurrentMode()))
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), "Display target changed before apply.");
        if (!_display.TrySetRefreshRateForTarget(current, refreshHz, out string setErr))
        {
            // Re-read live display mode: if it is still unchanged on the prior confirmed value, clear pending intent
            // while preserving LastDisplayRefreshHz so Restore can cleanly revert the first change (F07 / Probe 02).
            DisplayModeInfo? afterFail = _display.GetPrimaryCurrentMode();
            bool stillUnchanged = MatchesPanel(journalData, afterFail) && afterFail!.RefreshHz == current.RefreshHz;
            if (stillUnchanged)
            {
                ClearPendingFlagAndSave(journalData, d => { d.PendingRefreshRate = false; d.PendingDisplayRefreshHz = null; });
            }
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), setErr, rolledBack: stillUnchanged);
        }

        DisplayModeInfo? verify = _display.GetPrimaryCurrentMode();
        if (!MatchesPanel(journalData, verify) || verify!.RefreshHz != refreshHz)
        {
            // Never compensate against an unidentified target or an intervening external change.
            bool rolledBack = MatchesPanel(journalData, verify) && verify!.RefreshHz == current.RefreshHz;
            if (rolledBack)
            {
                ClearPendingFlagAndSave(journalData, d => { d.PendingRefreshRate = false; d.PendingDisplayRefreshHz = null; });
            }
            return OperationResult.Failed(
                nameof(SafeOperationId.SetDisplayRefreshRate),
                $"Refresh rate read-back did not match {refreshHz} Hz.",
                rolledBack);
        }

        journalData.LastDisplayRefreshHz = refreshHz;
        journalData.PendingDisplayRefreshHz = null;
        journalData.PowerTrayModifiedRefreshRate = true;
        journalData.PendingRefreshRate = false;
        journalData.PendingDescription = null;
        if (!_journal.TrySave(journalData, out string commitErr))
        {
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), $"Display changed but journal commit failed: {commitErr}");
        }

        return OperationResult.Ok(nameof(SafeOperationId.SetDisplayRefreshRate), $"Display refresh rate set to {refreshHz} Hz and verified.");
    }

    public OperationResult SetGpuPreference(string executablePath, GpuPreferenceMode mode, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), txErr);
            }

            using (scope)
            {
                SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                SafeCoreDecision decision = _safeCore.Validate(
                    SafeOperationId.SetUserGpuPreferenceHkcu,
                    liveCtx,
                    gpuPrefExePath: executablePath,
                    gpuPrefMode: mode);

                if (!decision.Approved)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), decision.Reason);
                }

                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), FormatUnreadableJournalReason(read));
                }

                if (!_gpuPrefs.TryReadRawPreferenceValue(executablePath, out string? priorRaw, out string readErr))
                {
                    return OperationResult.Failed(
                        nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                        $"Could not read original HKCU GPU preference baseline for {Path.GetFileName(executablePath)}: {readErr}");
                }

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                bool alreadyTracked = journalData.OriginalGpuPreferenceRawValues.TryGetValue(executablePath, out string? original);
                if (alreadyTracked)
                {
                    bool matchesConfirmed = journalData.LastGpuPreferenceWrites.TryGetValue(executablePath, out string? owned) && priorRaw == owned;
                    bool matchesPending = journalData.PendingGpuPreferenceWrites.TryGetValue(executablePath, out string? pendOwned) && priorRaw == pendOwned;
                    if (priorRaw != original && !matchesConfirmed && !matchesPending)
                        return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), "GPU preference changed outside Power Tray. Resolve it first.");
                }
                else
                {
                    journalData.OriginalGpuPreferenceRawValues[executablePath] = priorRaw;
                }

                var tokens = (priorRaw ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(t => !t.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase));
                string expected = string.Join(";", tokens.Prepend($"GpuPreference={(int)mode}")) + ";";

                // Persist pending write intent separately from confirmed LastGpuPreferenceWrites so a failed
                // second edit never clobbers confirmed ownership of the first change (F07 / Probe 03).
                journalData.PendingGpuPreferenceWrites[executablePath] = expected;
                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingGpuPreferences = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Update HKCU GPU preference for {Path.GetFileName(executablePath)}.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), $"Could not persist recovery journal: {saveErr}");
                }

                if (!_gpuPrefs.TryReadRawPreferenceValue(executablePath, out var liveRaw, out _) || liveRaw != priorRaw)
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), "Registry value changed before apply.");
                if (!_gpuPrefs.TrySetPreference(executablePath, mode, out string err))
                {
                    bool unchanged = _gpuPrefs.TryReadRawPreferenceValue(executablePath, out string? afterFail, out _) && afterFail == priorRaw;
                    if (unchanged)
                    {
                        journalData.PendingGpuPreferenceWrites.Remove(executablePath);
                        if (!alreadyTracked && !journalData.LastGpuPreferenceWrites.ContainsKey(executablePath))
                        {
                            journalData.OriginalGpuPreferenceRawValues.Remove(executablePath);
                        }
                        journalData.PendingGpuPreferences = journalData.PendingGpuPreferenceWrites.Count > 0;
                        journalData.RefreshAggregatePendingFlag();
                        if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                        _journal.TrySave(journalData, out _);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), err, rolledBack: unchanged);
                }
                if (!_gpuPrefs.TryReadRawPreferenceValue(executablePath, out var actual, out _) || actual != expected)
                {
                    bool unchanged = _gpuPrefs.TryReadRawPreferenceValue(executablePath, out string? afterCheck, out _) && afterCheck == priorRaw;
                    if (unchanged)
                    {
                        journalData.PendingGpuPreferenceWrites.Remove(executablePath);
                        if (!alreadyTracked && !journalData.LastGpuPreferenceWrites.ContainsKey(executablePath))
                        {
                            journalData.OriginalGpuPreferenceRawValues.Remove(executablePath);
                        }
                        journalData.PendingGpuPreferences = journalData.PendingGpuPreferenceWrites.Count > 0;
                        journalData.RefreshAggregatePendingFlag();
                        if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                        _journal.TrySave(journalData, out _);
                    }
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), "GPU preference read-back failed. Original remains recorded.", rolledBack: unchanged);
                }

                journalData.LastGpuPreferenceWrites[executablePath] = expected;
                journalData.PendingGpuPreferenceWrites.Remove(executablePath);
                // Derive aggregate PendingGpuPreferences from remaining pending entries so success on B never clears A (F07).
                journalData.PendingGpuPreferences = journalData.PendingGpuPreferenceWrites.Count > 0;
                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
                if (!_journal.TrySave(journalData, out string commitErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), $"GPU preference saved but journal commit failed: {commitErr}");
                }

                return OperationResult.Ok(
                    nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                    $"Saved GPU preference '{mode}' for {Path.GetFileName(executablePath)}. Restart that app for Windows to apply it.");
            }
        }
    }

    public OperationResult OptimizeRecommendedIntegratedGpuApps(
        IReadOnlyList<GpuPreferenceEntry> knownEntries,
        SafeCoreContext ctx)
    {
        var candidates = knownEntries
            .Where(e => e.IsRecommendedIntegrated && e.ExistsOnDisk && e.Mode != GpuPreferenceMode.PowerSavingIntegrated)
            .ToList();

        if (candidates.Count == 0)
        {
            return OperationResult.Ok(
                nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                "All detected everyday Win32 apps are already set to Power saving (integrated GPU).",
                verified: true);
        }

        // Crash-safe batched journal transaction (F34 / Probe 30):
        // Persist ALL baselines + pending intents in ONE pre-write flush, apply & verify each entry,
        // and commit ALL verified entries in ONE post-batch flush (O(1) flushes instead of 4N flushes).
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), txErr);
            }

            using (scope)
            {
                if (!read.IsReadable)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), FormatUnreadableJournalReason(read));
                }

                SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && read.IsReadable && _journal.CanWrite() };
                var updatedNames = new List<string>();
                var failures = new List<string>();
                var toApply = new List<(GpuPreferenceEntry Entry, string? PriorRaw, string ExpectedRaw, bool AddedOriginal)>();
                OperationResult? firstSafeCoreRejection = null;

                RecoveryJournalData journalData = read.Data;

                foreach (GpuPreferenceEntry entry in candidates)
                {
                    SafeCoreDecision decision = _safeCore.Validate(
                        SafeOperationId.SetUserGpuPreferenceHkcu,
                        liveCtx,
                        gpuPrefExePath: entry.ExecutablePath,
                        gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated);

                    if (!decision.Approved)
                    {
                        firstSafeCoreRejection ??= OperationResult.Rejected(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), decision.Reason);
                        failures.Add($"{entry.DisplayName}: {decision.Reason}");
                        continue;
                    }

                    if (!_gpuPrefs.TryReadRawPreferenceValue(entry.ExecutablePath, out string? priorRaw, out string readErr))
                    {
                        failures.Add($"{entry.DisplayName}: Could not read current HKCU GPU preference ({readErr}).");
                        continue;
                    }

                    string expected = BuildExpectedGpuPrefRaw(priorRaw, GpuPreferenceMode.PowerSavingIntegrated);
                    if (string.Equals(priorRaw, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        // Already matches target value — skip redundant registry and journal write.
                        continue;
                    }

                    bool addedOrig = false;
                    if (!journalData.OriginalGpuPreferenceRawValues.ContainsKey(entry.ExecutablePath))
                    {
                        journalData.OriginalGpuPreferenceRawValues[entry.ExecutablePath] = priorRaw;
                        addedOrig = true;
                    }
                    journalData.PendingGpuPreferenceWrites[entry.ExecutablePath] = expected;
                    toApply.Add((entry, priorRaw, expected, addedOrig));
                }

                if (toApply.Count == 0)
                {
                    if (failures.Count == 0)
                    {
                        return OperationResult.Ok(
                            nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                            "All detected everyday Win32 apps are already set to Power saving (integrated GPU).",
                            verified: true);
                    }
                    if (firstSafeCoreRejection is not null && failures.Count == candidates.Count)
                    {
                        return firstSafeCoreRejection;
                    }
                    return OperationResult.Failed(
                        nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                        "Could not update everyday app GPU preferences: " + string.Join("; ", failures));
                }

                CaptureDeviceIdentityIfMissing(journalData);
                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingGpuPreferences = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Batch GPU preference PowerSavingIntegrated for {toApply.Count} app(s).";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(
                        nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                        $"Could not persist batch recovery journal before GPU preference writes: {saveErr}");
                }

                foreach (var (entry, priorRaw, expected, addedOrig) in toApply)
                {
                    if (!_gpuPrefs.TrySetPreference(entry.ExecutablePath, GpuPreferenceMode.PowerSavingIntegrated, out string setErr))
                    {
                        bool liveOk = _gpuPrefs.TryReadRawPreferenceValue(entry.ExecutablePath, out string? afterFail, out _);
                        if (liveOk && string.Equals(afterFail, priorRaw, StringComparison.Ordinal))
                        {
                            journalData.PendingGpuPreferenceWrites.Remove(entry.ExecutablePath);
                            if (addedOrig && !journalData.LastGpuPreferenceWrites.ContainsKey(entry.ExecutablePath))
                            {
                                journalData.OriginalGpuPreferenceRawValues.Remove(entry.ExecutablePath);
                            }
                        }
                        failures.Add($"{entry.DisplayName}: {setErr}");
                        continue;
                    }

                    bool verifyReadOk = _gpuPrefs.TryReadRawPreferenceValue(entry.ExecutablePath, out string? readBack, out _);
                    if (!verifyReadOk || !string.Equals(readBack, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        if (verifyReadOk && string.Equals(readBack, priorRaw, StringComparison.Ordinal))
                        {
                            journalData.PendingGpuPreferenceWrites.Remove(entry.ExecutablePath);
                            if (addedOrig && !journalData.LastGpuPreferenceWrites.ContainsKey(entry.ExecutablePath))
                            {
                                journalData.OriginalGpuPreferenceRawValues.Remove(entry.ExecutablePath);
                            }
                        }
                        failures.Add($"{entry.DisplayName}: GPU preference read-back failed. Original remains recorded.");
                        continue;
                    }

                    journalData.LastGpuPreferenceWrites[entry.ExecutablePath] = expected;
                    journalData.PendingGpuPreferenceWrites.Remove(entry.ExecutablePath);
                    updatedNames.Add(entry.DisplayName);
                }

                journalData.PendingGpuPreferences = journalData.PendingGpuPreferenceWrites.Count > 0;
                journalData.RefreshAggregatePendingFlag();
                if (!journalData.HasPendingTransaction)
                {
                    journalData.PendingDescription = null;
                }

                if (!_journal.TrySave(journalData, out string commitErr))
                {
                    return OperationResult.Failed(
                        nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                        $"Batch GPU preferences written ({updatedNames.Count}), but journal commit failed: {commitErr}");
                }

                if (updatedNames.Count == 0)
                {
                    return OperationResult.Failed(
                        nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                        "Could not update everyday app GPU preferences: " + string.Join("; ", failures));
                }

                string summary = $"Assigned {updatedNames.Count} everyday app(s) ({string.Join(", ", updatedNames)}) to Power saving (integrated GPU). Restart those apps for Windows to apply.";
                if (failures.Count > 0)
                {
                    summary += $" Skipped {failures.Count}: {string.Join("; ", failures)}";
                }
                // Only report verified=true when EVERY selected candidate succeeded without skips or failures (F27 / Probe 29).
                return OperationResult.Ok(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), summary, verified: failures.Count == 0);
            }
        }
    }

    private static string BuildExpectedGpuPrefRaw(string? priorRaw, GpuPreferenceMode mode)
    {
        List<string> preserved = string.IsNullOrWhiteSpace(priorRaw)
            ? new List<string>()
            : priorRaw
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => !p.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase))
                .ToList();
        preserved.Insert(0, $"GpuPreference={(int)mode}");
        return string.Join(";", preserved) + ";";
    }

    private bool TryFinalizeOrSaveAfterClear(RecoveryJournalData data, out string error)
    {
        if (!data.HasAnyUnresolvedObligation)
        {
            return _journal.TryClear(out error);
        }

        return _journal.TrySave(data, out error);
    }

    private void ClearPendingFlagAndSave(RecoveryJournalData data, Action<RecoveryJournalData> clearFlag)
    {
        clearFlag(data);
        data.RefreshAggregatePendingFlag();
        if (!data.HasPendingTransaction)
        {
            data.PendingDescription = null;
        }
        _journal.TrySave(data, out _);
    }

    private void RecordFanFailureBestEffort(string triggerReason, string err)
    {
        if (!_journal.TryAcquireTransactionScope(RecoveryJournal.DefaultCrossProcessLockTimeout, out IDisposable? scope, out _, out _))
        {
            return;
        }

        using (scope)
        {
            JournalReadResult read = _journal.ReadDetailed();
            if (!read.IsReadable) return;
            RecoveryJournalData data = read.Data;
            CaptureDeviceIdentityIfMissing(data);
            data.PendingOemFanManual = true;
            data.LastFanRecoveryReason = triggerReason;
            data.LastFanRecoveryAttemptUtc = DateTimeOffset.UtcNow;
            data.LastFanRecoveryError = err;
            data.RefreshAggregatePendingFlag();
            _journal.TrySave(data, out _);
        }
    }

    private static bool MatchesPanel(RecoveryJournalData data, DisplayModeInfo? mode) =>
        mode is not null && !string.IsNullOrWhiteSpace(data.OriginalDisplayDeviceName) &&
        string.Equals(mode.DeviceName, data.OriginalDisplayDeviceName, StringComparison.OrdinalIgnoreCase) &&
        data.OriginalDisplayWidth == mode.Width &&
        data.OriginalDisplayHeight == mode.Height &&
        (string.IsNullOrWhiteSpace(data.OriginalDisplayTargetPath) ||
         string.Equals(mode.MonitorDevicePath, data.OriginalDisplayTargetPath, StringComparison.OrdinalIgnoreCase));

    private bool TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string error)
    {
        if (!_journal.TryAcquireTransactionScope(RecoveryJournal.DefaultCrossProcessLockTimeout, out scope, out error, out _))
        {
            read = new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(), error);
            return false;
        }

        read = _journal.ReadDetailed();
        try
        {
            if (read.IsReadable && read.Data.HasAnyUnresolvedObligation &&
                (!read.Data.HasCapturedDeviceIdentity || !read.Data.MatchesDevice(_sysInfo.ReadFingerprint())))
            {
                error = "Unresolved settings belong to a different or unknown device context. Reconcile recovery before making new changes.";
                scope?.Dispose();
                scope = null;
                return false;
            }
        }
        catch
        {
            scope?.Dispose();
            throw;
        }
        error = string.Empty;
        return true;
    }

    private void CaptureDeviceIdentityIfMissing(RecoveryJournalData data)
    {
        // When a journal has zero unresolved obligations (fresh or finalized-clean), refresh identity
        // so an OS/BIOS update approved by the user never locks out future Restore calls (F05).
        if (!data.HasAnyUnresolvedObligation)
        {
            data.HardwareFingerprint = _sysInfo.ReadFingerprint();
            data.DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(data.HardwareFingerprint);
            return;
        }

        if (data.HardwareFingerprint is null)
        {
            data.HardwareFingerprint = _sysInfo.ReadFingerprint();
        }
        if (string.IsNullOrWhiteSpace(data.DeviceIdentityKey) && data.HardwareFingerprint is not null)
        {
            data.DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(data.HardwareFingerprint);
        }
    }

    private static string FormatUnreadableJournalReason(JournalReadResult read) =>
        read.ErrorMessage ?? $"Recovery journal is unreadable ({read.Status}); file preserved untouched.";
}
