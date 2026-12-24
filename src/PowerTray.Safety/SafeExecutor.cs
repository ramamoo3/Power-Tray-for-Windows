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
            bool activeIsOwnedManaged = ownedSchemeGuid.HasValue && active.SchemeGuid == ownedSchemeGuid.Value;
            if (!activeIsOwnedManaged)
            {
                journalData.OriginalActiveSchemeGuid = active.SchemeGuid;
                journalData.OriginalActiveSchemeName = active.SchemeName;
            }
            else
            {
                journalData.OriginalActiveSchemeGuid = WindowsPowerGuids.BalancedScheme;
                journalData.OriginalActiveSchemeName = "Balanced";
            }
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
        if (!_power.TryGetOrCreateManagedScheme(baseGuid, out Guid managedGuid, out string dupErr, knownManagedSchemeGuid: ownedSchemeGuid))
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Failed(op.ToString(), $"Could not create Power Tray scheme: {dupErr}");
        }

        var activeBefore = _power.ReadActiveSchemeSettings();
        var backup = ManagedPlanBackup.Capture(_power.ReadSchemeSettings(managedGuid));
        if (activeBefore is null || backup is null || backup.Scheme != managedGuid ||
            managedGuid == baseGuid || !backup.Ac.Valid || !backup.Dc.Valid)
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Failed(op.ToString(),
                "Incomplete or unsupported Windows power settings. No policy values were written.");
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
        if (journalData.OriginalActiveSchemeGuid is null && active is not null)
        {
            bool activeIsOwnedManaged = ownedSchemeGuid.HasValue && active.SchemeGuid == ownedSchemeGuid.Value;
            if (!activeIsOwnedManaged)
            {
                journalData.OriginalActiveSchemeGuid = active.SchemeGuid;
                journalData.OriginalActiveSchemeName = active.SchemeName;
            }
            else
            {
                journalData.OriginalActiveSchemeGuid = WindowsPowerGuids.BalancedScheme;
                journalData.OriginalActiveSchemeName = "Balanced";
            }
        }

        WindowsPowerModeOverlay? prevAc = null;
        WindowsPowerModeOverlay? prevDc = null;
        bool readOverlaysOk = _power.TryReadPowerModeOverlays(out prevAc, out prevDc);
        // Require BOTH AC and DC original overlays before modifying either (F07 / T04).
        bool hasCompleteRead = readOverlaysOk && prevAc.HasValue && prevDc.HasValue;
        if (!hasCompleteRead || active is null)
        {
            return OperationResult.Failed(op.ToString(), "Cannot verify the current power scheme and both AC and DC overlays. No changes made.");
        }

        if (hasCompleteRead)
        {
            journalData.OriginalAcOverlay ??= prevAc;
            journalData.OriginalDcOverlay ??= prevDc;
        }

        bool needsSchemeSwitch = active is not null && active.SchemeGuid != WindowsPowerGuids.BalancedScheme;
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
                return OperationResult.Failed(op.ToString(), $"Could not activate Balanced base scheme for overlay: {balErr}");
            }

            switchedSchemeToBalanced = true;
            journalData.PowerTrayModifiedScheme = journalData.OriginalActiveSchemeGuid != WindowsPowerGuids.BalancedScheme;
            journalData.PendingScheme = false;
            _journal.TrySave(journalData, out _);
        }

        if (!_power.TrySetPowerModeOverlays(policy.OverlayMode, dcPolicy.OverlayMode, out string overlayErr))
        {
            // AC write may have succeeded before DC failed (F07): attempt verified rollback;
            // ONLY clear PendingOverlay if rollback read-back confirms original AC & DC overlays!
            bool overlayRolledBack = false;
            WindowsPowerModeOverlay? rbAc = prevAc ?? journalData.OriginalAcOverlay;
            WindowsPowerModeOverlay? rbDc = prevDc ?? journalData.OriginalDcOverlay;
            if (rbAc.HasValue && rbDc.HasValue &&
                _power.TrySetPowerModeOverlays(rbAc.Value, rbDc.Value, out _) &&
                _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? curAc, out WindowsPowerModeOverlay? curDc) &&
                curAc == rbAc.Value && curDc == rbDc.Value)
            {
                overlayRolledBack = true;
                journalData.PendingOverlay = false;
            }

            bool schemeRolledBack = !switchedSchemeToBalanced;
            if (switchedSchemeToBalanced && journalData.OriginalActiveSchemeGuid.HasValue)
            {
                Guid origGuid = journalData.OriginalActiveSchemeGuid.Value;
                if (_power.TryActivateScheme(origGuid, out _) &&
                    _power.ReadActiveSchemeSettings()?.SchemeGuid == origGuid)
                {
                    schemeRolledBack = true;
                    journalData.PowerTrayModifiedScheme = false;
                    journalData.PendingScheme = false;
                }
            }

            journalData.RefreshAggregatePendingFlag();
            if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(
                op.ToString(),
                $"Could not set Windows power mode overlay: {overlayErr}",
                rolledBack: overlayRolledBack && schemeRolledBack);
        }

        bool readOk = _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? verifyAc, out WindowsPowerModeOverlay? verifyDc);
        if (!readOk || verifyAc != policy.OverlayMode || verifyDc != dcPolicy.OverlayMode)
        {
            bool overlayRolledBack = false;
            WindowsPowerModeOverlay? rbAc = prevAc ?? journalData.OriginalAcOverlay;
            WindowsPowerModeOverlay? rbDc = prevDc ?? journalData.OriginalDcOverlay;
            if (rbAc.HasValue && rbDc.HasValue &&
                _power.TrySetPowerModeOverlays(rbAc.Value, rbDc.Value, out _) &&
                _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? curAc, out WindowsPowerModeOverlay? curDc) &&
                curAc == rbAc.Value && curDc == rbDc.Value)
            {
                overlayRolledBack = true;
                journalData.PendingOverlay = false;
            }

            bool schemeRolledBack = !switchedSchemeToBalanced;
            if (switchedSchemeToBalanced && journalData.OriginalActiveSchemeGuid.HasValue)
            {
                Guid origGuid = journalData.OriginalActiveSchemeGuid.Value;
                if (_power.TryActivateScheme(origGuid, out _) &&
                    _power.ReadActiveSchemeSettings()?.SchemeGuid == origGuid)
                {
                    schemeRolledBack = true;
                    journalData.PowerTrayModifiedScheme = false;
                    journalData.PendingScheme = false;
                }
            }

            journalData.RefreshAggregatePendingFlag();
            if (!journalData.HasPendingTransaction) journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(
                op.ToString(),
                $"Overlay read-back mismatch (expected AC={policy.OverlayMode}, DC={dcPolicy.OverlayMode}; read AC={verifyAc}, DC={verifyDc}).",
                rolledBack: overlayRolledBack && schemeRolledBack);
        }

        journalData.PowerTrayModifiedOverlay = true;
        journalData.PendingOverlay = false;
        journalData.PendingDescription = null;
        if (!_journal.TrySave(journalData, out string commitErr))
        {
            return OperationResult.Failed(op.ToString(), $"Power mode overlay applied but journal commit failed: {commitErr}");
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
            (journalData.LastDisplayRefreshHz is int lastHz && current.RefreshHz != lastHz && current.RefreshHz != journalData.OriginalPrimaryRefreshHz)))
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), "Display or refresh setting changed externally. Reconcile the original display first.");
        if (!journalData.PowerTrayModifiedRefreshRate && !journalData.PendingRefreshRate)
        {
            journalData.OriginalPrimaryRefreshHz = current.RefreshHz;
            journalData.OriginalDisplayDeviceName = current.DeviceName;
            journalData.OriginalDisplayWidth = current.Width;
            journalData.OriginalDisplayHeight = current.Height;
        }
        journalData.LastDisplayRefreshHz = refreshHz;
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
        if (!_display.TrySetRefreshRate(refreshHz, out string setErr))
        {
            // A failed Windows call may have changed the device. Preserve intent until readback.
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), setErr);
        }

        DisplayModeInfo? verify = _display.GetPrimaryCurrentMode();
        if (!MatchesPanel(journalData, verify) || verify!.RefreshHz != refreshHz)
        {
            // Never compensate against an unidentified target or an intervening external change.
            bool rolledBack = MatchesPanel(journalData, verify) && verify!.RefreshHz == current.RefreshHz;
            if (rolledBack)
            {
                journalData.LastDisplayRefreshHz = current.RefreshHz;
                ClearPendingFlagAndSave(journalData, d => d.PendingRefreshRate = false);
            }
            return OperationResult.Failed(
                nameof(SafeOperationId.SetDisplayRefreshRate),
                $"Refresh rate read-back did not match {refreshHz} Hz.",
                rolledBack);
        }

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
                if (journalData.OriginalGpuPreferenceRawValues.TryGetValue(executablePath, out var original))
                {
                    if (priorRaw != original && (!journalData.LastGpuPreferenceWrites.TryGetValue(executablePath, out var owned) || priorRaw != owned))
                        return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), "GPU preference changed outside Power Tray. Resolve it first.");
                }
                else journalData.OriginalGpuPreferenceRawValues[executablePath] = priorRaw;

                var tokens = (priorRaw ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(t => !t.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase));
                string expected = string.Join(";", tokens.Prepend($"GpuPreference={(int)mode}")) + ";";
                journalData.LastGpuPreferenceWrites[executablePath] = expected;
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
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), err);
                if (!_gpuPrefs.TryReadRawPreferenceValue(executablePath, out var actual, out _) || actual != expected)
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), "GPU preference read-back failed. Original remains recorded.");

                journalData.PendingGpuPreferences = false;
                journalData.PendingDescription = null;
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

        var updatedNames = new List<string>();
        var failures = new List<string>();

        foreach (GpuPreferenceEntry entry in candidates)
        {
            OperationResult r = SetGpuPreference(entry.ExecutablePath, GpuPreferenceMode.PowerSavingIntegrated, ctx);
            if (r.WasRejectedBySafeCore && updatedNames.Count == 0)
            {
                return r;
            }

            if (r.Succeeded)
            {
                updatedNames.Add(entry.DisplayName);
            }
            else
            {
                failures.Add($"{entry.DisplayName}: {r.Message}");
            }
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
        return OperationResult.Ok(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), summary, verified: true);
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
        data.OriginalDisplayWidth == mode.Width && data.OriginalDisplayHeight == mode.Height;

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
