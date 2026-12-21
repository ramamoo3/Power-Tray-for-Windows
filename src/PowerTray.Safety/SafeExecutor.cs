using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Safety;

/// <summary>
/// Single serialized, transactional entry point for all Level 1 and opt-in OEM changes and rollbacks.
/// Every change passes through SafeCore, acquires the cross-process journal coordinator,
/// persists RecoveryJournal atomically before mutating, applies the setting, and verifies read-back.
/// </summary>
public sealed class SafeExecutor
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
        int? preferredHighRefreshHz = null)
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
                if (journalData.HasLegacyAmbiguousPending || journalData.PendingOemFanManual)
                {
                    return OperationResult.Rejected(op.ToString(), "Unresolved recovery obligation exists; run Restore before applying new profile changes.");
                }

                CaptureDeviceIdentityIfMissing(journalData);
                ProfilePolicy dcPolicy = ProfileCatalog.ResolveDcPolicy(policy, liveCtx.PowerSource == PowerSourceKind.Battery);

                if (strategy == PowerControlStrategy.DuplicatedScheme)
                {
                    OperationResult? schemeResult = ApplyViaDuplicatedScheme(policy, dcPolicy, op, liveCtx, journalData);
                    if (schemeResult is not null)
                    {
                        return schemeResult;
                    }
                }
                else
                {
                    OperationResult? overlayResult = ApplyViaBalancedOverlay(policy, dcPolicy, op, liveCtx, journalData);
                    if (overlayResult is not null)
                    {
                        return overlayResult;
                    }
                }

                string message = $"{policy.DisplayName} applied and verified via {strategy}.";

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
                            message += $" Display unchanged ({hzResult.Message}).";
                        }
                    }
                    else
                    {
                        // Balanced / Compute / Performance: restore preferred high refresh rate if previously lowered.
                        int? targetHighHz = preferredHighRefreshHz
                            ?? (journalData.PowerTrayModifiedRefreshRate ? journalData.OriginalPrimaryRefreshHz : null);
                        if (targetHighHz.HasValue)
                        {
                            DisplayModeInfo? beforeMode = _display.GetPrimaryCurrentMode();
                            if (beforeMode is null || beforeMode.RefreshHz != targetHighHz.Value)
                            {
                                OperationResult hzResult = SetRefreshRateCore(targetHighHz.Value, liveCtx);
                                message += hzResult.Succeeded
                                    ? $" Display restored to {targetHighHz.Value} Hz."
                                    : $" Display unchanged ({hzResult.Message}).";
                            }
                        }
                    }
                }

                return OperationResult.Ok(op.ToString(), message, verified: true);
            }
        }
    }

    private OperationResult? ApplyViaDuplicatedScheme(
        ProfilePolicy policy,
        ProfilePolicy dcPolicy,
        SafeOperationId op,
        SafeCoreContext liveCtx,
        RecoveryJournalData journalData)
    {
        if (journalData.OriginalActiveSchemeGuid is null)
        {
            PowerPlanSettingsSnapshot? active = _power.ReadActiveSchemeSettings();
            if (active is null)
            {
                return OperationResult.Failed(op.ToString(), "Could not read current Windows power scheme; aborted safely.");
            }

            if (!string.Equals(active.SchemeName, ProfileCatalog.ManagedSchemeName, StringComparison.OrdinalIgnoreCase))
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
        if (!_power.TryGetOrCreateManagedScheme(baseGuid, out Guid managedGuid, out string dupErr))
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Failed(op.ToString(), $"Could not create Power Tray scheme: {dupErr}");
        }

        journalData.ManagedSchemeGuid = managedGuid;
        if (!_journal.TrySave(journalData, out string midErr))
        {
            return OperationResult.Failed(op.ToString(), $"Could not persist managed scheme ID before apply: {midErr}");
        }

        if (!_power.TryApplyPolicyToScheme(managedGuid, policy, out string applyErr, dcPolicy))
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Failed(op.ToString(), $"Failed to write policy values: {applyErr}");
        }

        SafeCoreDecision actCheck = _safeCore.Validate(SafeOperationId.ActivateManagedPowerScheme, liveCtx);
        if (!actCheck.Approved)
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Rejected(nameof(SafeOperationId.ActivateManagedPowerScheme), actCheck.Reason);
        }

        if (!_power.TryActivateScheme(managedGuid, out string actErr))
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingScheme = false);
            return OperationResult.Failed(op.ToString(), $"Failed to activate Power Tray scheme: {actErr}");
        }

        if (!_power.VerifyPolicyApplied(managedGuid, policy, out string verifyDetails, dcPolicy))
        {
            Guid restoreGuid = journalData.OriginalActiveSchemeGuid ?? WindowsPowerGuids.BalancedScheme;
            bool rolledBack = _power.TryActivateScheme(restoreGuid, out _);
            if (rolledBack)
            {
                journalData.PowerTrayModifiedScheme = false;
                journalData.PendingScheme = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
            }
            return OperationResult.Failed(op.ToString(), $"Read-back verification failed: {verifyDetails}", rolledBack);
        }

        journalData.PowerTrayModifiedScheme = true;
        journalData.PendingScheme = false;
        journalData.PendingDescription = null;
        if (!_journal.TrySave(journalData, out string commitErr))
        {
            return OperationResult.Failed(op.ToString(), $"Profile applied but recovery journal commit failed: {commitErr}");
        }
        return null;
    }

    private OperationResult? ApplyViaBalancedOverlay(
        ProfilePolicy policy,
        ProfilePolicy dcPolicy,
        SafeOperationId op,
        SafeCoreContext liveCtx,
        RecoveryJournalData journalData)
    {
        PowerPlanSettingsSnapshot? active = _power.ReadActiveSchemeSettings();
        if (journalData.OriginalActiveSchemeGuid is null && active is not null)
        {
            if (!string.Equals(active.SchemeName, ProfileCatalog.ManagedSchemeName, StringComparison.OrdinalIgnoreCase))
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
        if (!readOverlaysOk && (!journalData.OriginalAcOverlay.HasValue || !journalData.OriginalDcOverlay.HasValue))
        {
            return OperationResult.Failed(op.ToString(), "Could not read original Windows power mode overlays; aborted safely without inventing defaults.");
        }

        if (readOverlaysOk)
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
                ClearPendingFlagAndSave(journalData, d => { d.PendingOverlay = false; d.PendingScheme = false; });
                return OperationResult.Failed(op.ToString(), $"Could not activate Balanced base scheme for overlay: {balErr}");
            }

            journalData.PowerTrayModifiedScheme = journalData.OriginalActiveSchemeGuid != WindowsPowerGuids.BalancedScheme;
            journalData.PendingScheme = false;
        }

        if (!_power.TrySetPowerModeOverlays(policy.OverlayMode, dcPolicy.OverlayMode, out string overlayErr))
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingOverlay = false);
            return OperationResult.Failed(op.ToString(), $"Could not set Windows power mode overlay: {overlayErr}");
        }

        bool readOk = _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? verifyAc, out WindowsPowerModeOverlay? verifyDc);
        if (!readOk || verifyAc != policy.OverlayMode || verifyDc != dcPolicy.OverlayMode)
        {
            bool rolledBack = false;
            WindowsPowerModeOverlay? rbAc = prevAc ?? journalData.OriginalAcOverlay;
            WindowsPowerModeOverlay? rbDc = prevDc ?? journalData.OriginalDcOverlay;
            if (rbAc.HasValue && rbDc.HasValue)
            {
                rolledBack = _power.TrySetPowerModeOverlays(rbAc.Value, rbDc.Value, out _);
            }
            if (rolledBack)
            {
                journalData.PendingOverlay = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
            }
            return OperationResult.Failed(
                op.ToString(),
                $"Overlay read-back mismatch (expected AC={policy.OverlayMode}, DC={dcPolicy.OverlayMode}; read AC={verifyAc}, DC={verifyDc}).",
                rolledBack);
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
        journalData.OriginalPrimaryRefreshHz ??= current.RefreshHz;
        journalData.OperationId = Guid.NewGuid().ToString("N");
        journalData.PendingRefreshRate = true;
        journalData.RetainedOnCleanExit = false;
        journalData.PendingDescription = $"Change display refresh rate to {refreshHz} Hz.";
        if (!_journal.TrySave(journalData, out string saveErr))
        {
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), $"Could not persist recovery journal: {saveErr}");
        }

        if (!_display.TrySetRefreshRate(refreshHz, out string setErr))
        {
            ClearPendingFlagAndSave(journalData, d => d.PendingRefreshRate = false);
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), setErr);
        }

        DisplayModeInfo? verify = _display.GetPrimaryCurrentMode();
        if (verify is null || verify.RefreshHz != refreshHz)
        {
            bool rolledBack = _display.TrySetRefreshRate(current.RefreshHz, out _);
            if (rolledBack)
            {
                journalData.PendingRefreshRate = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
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

                string? priorRaw = _gpuPrefs.ReadRawPreferenceValue(executablePath);
                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.OriginalGpuPreferenceRawValues.ContainsKey(executablePath))
                {
                    journalData.OriginalGpuPreferenceRawValues[executablePath] = priorRaw;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingGpuPreferences = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Update HKCU GPU preference for {Path.GetFileName(executablePath)}.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), $"Could not persist recovery journal: {saveErr}");
                }

                bool ok = _gpuPrefs.TrySetPreference(executablePath, mode, out string err);
                if (!ok)
                {
                    ClearPendingFlagAndSave(journalData, d => d.PendingGpuPreferences = false);
                    return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), err);
                }

                GpuPreferenceMode verify = _gpuPrefs.ReadPreference(executablePath);
                if (verify != mode)
                {
                    bool rolledBack = _gpuPrefs.TrySetRawPreferenceValue(executablePath, priorRaw, out _);
                    if (rolledBack)
                    {
                        journalData.PendingGpuPreferences = false;
                        journalData.PendingDescription = null;
                        _journal.TrySave(journalData, out _);
                    }
                    return OperationResult.Failed(
                        nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                        "Registry read-back did not match requested GPU preference.",
                        rolledBack);
                }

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
                // Returning fans to OEM Auto is safety-restoring; still validate opt-in via SafeCore for explicit user button.
                var emergencyCtx = ctx with { IsEmergencyRestore = true };
                _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, emergencyCtx);

                if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }

                RecoveryJournalData? journalData = read.IsReadable ? read.Data : null;
                RazerSafePerfPreset targetPreset = perfPreset
                    ?? (journalData is not null && RazerEcProtocol.TryMapSafePerfPreset(journalData.OriginalOemPerfMode, out RazerSafePerfPreset orig)
                        ? orig
                        : RazerSafePerfPreset.Balanced);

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

                bool origMatched = perfPreset.HasValue
                    ? string.Equals(journalData.OriginalOemPerfMode, perfPreset.Value.ToString(), StringComparison.OrdinalIgnoreCase)
                    : RazerEcProtocol.TryMapSafePerfPreset(journalData.OriginalOemPerfMode, out _);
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

    public OperationResult SetOemFanManualRpm(int rpm, SafeCoreContext ctx, int? currentCpuTempC, int? currentGpuTempC)
    {
        lock (_txLock)
        {
            if (!TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string txErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), txErr);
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
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
                }

                RecoveryJournalData journalData = read.Data;
                if (journalData.HasLegacyAmbiguousPending)
                {
                    return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "Resolve legacy pending journal entry before starting manual fan control.");
                }

                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedOemFan && !journalData.PowerTrayModifiedOemFanManual &&
                    _razerOem.TryReadPerfAndFanMode(out string? origPerf, out _))
                {
                    journalData.OriginalOemPerfMode ??= origPerf;
                }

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

                bool writeOk;
                string writeErr;
                try
                {
                    writeOk = _razerOem.TrySetFanManualRpm(rpm, out writeErr);
                }
                catch (Exception ex)
                {
                    writeOk = false;
                    writeErr = $"Exception during manual fan write: {ex.Message}";
                }

                if (!writeOk)
                {
                    // Immediately attempt verified Auto on any partial/failed manual write.
                    bool reverted = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out string revertErr);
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
                    bool reverted = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out _);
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
                if (!journalData.PowerTrayModifiedOemFan && _razerOem.TryReadPerfAndFanMode(out string? origPerf, out _))
                {
                    journalData.OriginalOemPerfMode ??= origPerf;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingOemPerfPreset = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Apply OEM chassis preset {preset} (Auto fan).";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), $"Could not persist recovery journal: {saveErr}");
                }

                if (!_razerOem.TrySetFanAuto(preset, out string err))
                {
                    ClearPendingFlagAndSave(journalData, d => d.PendingOemPerfPreset = false);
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

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedBatteryLimit && _razerOem.TryReadBatteryChargeLimit(out int priorPct))
                {
                    journalData.OriginalBatteryChargeLimitPercent ??= priorPct;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingBatteryLimit = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set Battery Care charge limit to {percent}%.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), $"Could not persist recovery journal: {saveErr}");
                }

                if (!_razerOem.TrySetBatteryChargeLimit(percent, out string err))
                {
                    ClearPendingFlagAndSave(journalData, d => d.PendingBatteryLimit = false);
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

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedKeyboardBrightness && _razerOem.TryReadKeyboardBrightness(out int priorPct))
                {
                    journalData.OriginalKeyboardBrightnessPercent ??= priorPct;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingKeyboardBrightness = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set keyboard backlight brightness to {percent}%.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), $"Could not persist recovery journal: {saveErr}");
                }

                if (!_razerOem.TrySetKeyboardBrightness(percent, out string err))
                {
                    ClearPendingFlagAndSave(journalData, d => d.PendingKeyboardBrightness = false);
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

                RecoveryJournalData journalData = read.Data;
                CaptureDeviceIdentityIfMissing(journalData);
                if (!journalData.PowerTrayModifiedLidLogo && _razerOem.TryReadLidLogoPower(out bool priorOn))
                {
                    journalData.OriginalLidLogoOn ??= priorOn;
                }

                journalData.OperationId = Guid.NewGuid().ToString("N");
                journalData.PendingLidLogo = true;
                journalData.RetainedOnCleanExit = false;
                journalData.PendingDescription = $"Set lid logo lighting {(enabled ? "on" : "off")}.";
                if (!_journal.TrySave(journalData, out string saveErr))
                {
                    return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), $"Could not persist recovery journal: {saveErr}");
                }

                if (!_razerOem.TrySetLidLogoPower(enabled, out string err))
                {
                    ClearPendingFlagAndSave(journalData, d => d.PendingLidLogo = false);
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
    /// Always permits a live Auto revert attempt on a verified device even when opt-in is off or journal storage fails.
    /// NEVER clears unrelated resource pending flags or unrelated performance preset obligations.
    /// </summary>
    public OperationResult EmergencyRevertFanToAuto(string triggerReason)
    {
        lock (_txLock)
        {
            var emergencyCtx = new SafeCoreContext(
                AccessLevel.Level0Monitoring, true, true, false, true, false, false, true, true, PowerSourceKind.Unknown);
            _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, emergencyCtx);

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                RecordFanFailureBestEffort(triggerReason, "Verified Razer Blade 16 HID backend unavailable for emergency Auto revert.");
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls), "Verified Razer Blade 16 HID backend unavailable for emergency Auto revert.");
            }

            bool ok;
            string err;
            try
            {
                ok = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out err);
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
            if (_journal.TryAcquireTransactionScope(RecoveryJournal.DefaultCrossProcessLockTimeout, out IDisposable? scope, out string lockErr, out _))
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

    public RestoreSummary RestoreAllDetailed(bool includeRoutineCleanup = true)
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
                    // Even when journal storage is unreadable/corrupt, still attempt live Auto on a verified device if it reports Manual.
                    if (_razerOem is { IsVerifiedBlade16Available: true } &&
                        _razerOem.TryReadPerfAndFanMode(out _, out string? liveFanMode) &&
                        string.Equals(liveFanMode, "Manual", StringComparison.OrdinalIgnoreCase))
                    {
                        bool autoOk = _razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out string autoErr);
                        results.Add(autoOk
                            ? new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed (live emergency)", RestoreResourceOutcome.Restored,
                                "Returned fans to OEM Auto (Balanced) despite unreadable recovery journal.", IsSafetyCritical: true)
                            : new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed (live emergency)", RestoreResourceOutcome.Failed,
                                $"Device reports Manual fan mode and emergency Auto failed: {autoErr}", IsSafetyCritical: true, RetryHint: "Retry fan Auto immediately."));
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
                bool blockDueToMismatch = hasCapturedIdentity && !deviceMatches;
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
                            "Verified Razer Blade 16 (0x029F) HID backend is unavailable; manual fan recovery obligation retained.", IsSafetyCritical: true, RetryHint: "Reconnect or enable device access and retry."));
                    }
                    else if (!deviceMatches)
                    {
                        results.Add(new RestoreResourceResult("RestoreOemFanManual", "Manual fan speed", RestoreResourceOutcome.Deferred,
                            "Recorded device identity does not match or is missing; refusing to send fan writes to unverified hardware.", IsSafetyCritical: true, RetryHint: "Run Restore on the original Razer Blade 16."));
                    }
                    else
                    {
                        bool hasMappedOriginalPreset = RazerEcProtocol.TryMapSafePerfPreset(data.OriginalOemPerfMode, out RazerSafePerfPreset mappedOrigPreset);
                        RazerSafePerfPreset targetPreset = hasMappedOriginalPreset ? mappedOrigPreset : RazerSafePerfPreset.Balanced;
                        bool readOk = _razerOem.TryReadPerfAndFanMode(out string? livePerf, out string? liveFan);
                        bool alreadyAuto = readOk && string.Equals(liveFan, "Auto", StringComparison.OrdinalIgnoreCase);
                        bool presetAlreadyMatches = !hasPerfPresetObligation ||
                            (hasMappedOriginalPreset && string.Equals(livePerf, targetPreset.ToString(), StringComparison.OrdinalIgnoreCase));

                        RecoveryJournalData before = data.DeepCopy();
                        if (alreadyAuto && presetAlreadyMatches)
                        {
                            data.PowerTrayModifiedOemFanManual = false;
                            data.PendingOemFanManual = false;
                            data.RequestedManualFanRpm = null;
                            data.LastFanRecoveryReason = null;
                            data.LastFanRecoveryError = null;
                            if (hasPerfPresetObligation && hasMappedOriginalPreset)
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
                                if (hasPerfPresetObligation && hasMappedOriginalPreset)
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
                            "Verified Razer Blade 16 (0x029F) HID backend is unavailable; OEM preset obligation retained.", IsSafetyCritical: true));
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
                        bool readOk = _razerOem.TryReadPerfAndFanMode(out string? livePerf, out string? liveFan);
                        RecoveryJournalData before = data.DeepCopy();
                        if (readOk && string.Equals(liveFan, "Auto", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(livePerf, origPreset.ToString(), StringComparison.OrdinalIgnoreCase))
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
                    RestoreRoutineResources(data, restoreCtx, blockDueToMismatch, deviceMatches, results, ref finalizationError);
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
        List<RestoreResourceResult> results,
        ref string? finalizationError)
    {
        // Power scheme
        if (data.PowerTrayModifiedScheme || data.PendingScheme)
        {
            _safeCore.Validate(SafeOperationId.RestoreOriginalPowerScheme, restoreCtx);
            if (blockDueToMismatch)
            {
                results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match current computer; skipping power scheme restore."));
            }
            else if (!data.OriginalActiveSchemeGuid.HasValue)
            {
                results.Add(new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.MissingOriginal,
                    "Original Windows power scheme GUID was not recorded."));
            }
            else
            {
                Guid origGuid = data.OriginalActiveSchemeGuid.Value;
                PowerPlanSettingsSnapshot? cur = _power.ReadActiveSchemeSettings();
                RecoveryJournalData before = data.DeepCopy();
                if (cur is not null && cur.SchemeGuid == origGuid)
                {
                    data.PowerTrayModifiedScheme = false;
                    data.PendingScheme = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.AlreadyVerified,
                            $"Original Windows power scheme '{data.OriginalActiveSchemeName ?? origGuid.ToString()}' already active.")
                        : new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Failed,
                            $"Power scheme already active, but saving progress failed: {finalizationError}"));
                }
                else if (_power.TryActivateScheme(origGuid, out string err))
                {
                    data.PowerTrayModifiedScheme = false;
                    data.PendingScheme = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Restored,
                            $"Restored original Windows power scheme '{data.OriginalActiveSchemeName ?? origGuid.ToString()}'.")
                        : new RestoreResourceResult("RestorePowerScheme", "Windows power scheme", RestoreResourceOutcome.Failed,
                            $"Restored power scheme, but saving progress failed: {finalizationError}"));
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
                    "Recorded device identity does not match current computer; skipping overlay restore."));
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
                if (readOk && curAc == ac && curDc == dc)
                {
                    data.PowerTrayModifiedOverlay = false;
                    data.PendingOverlay = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.AlreadyVerified,
                            $"Windows power mode overlays already match originals (AC: {ac}, DC: {dc}).")
                        : new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Failed,
                            $"Overlays already match, but saving progress failed: {finalizationError}"));
                }
                else if (_power.TrySetPowerModeOverlays(ac, dc, out string err))
                {
                    data.PowerTrayModifiedOverlay = false;
                    data.PendingOverlay = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Restored,
                            $"Restored original Windows power mode overlays (AC: {ac}, DC: {dc}).")
                        : new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Failed,
                            $"Restored overlays, but saving progress failed: {finalizationError}"));
                }
                else
                {
                    results.Add(new RestoreResourceResult("RestorePowerModeOverlay", "Windows power mode overlays", RestoreResourceOutcome.Failed,
                        $"Could not restore power mode overlays: {err}"));
                }
            }
        }

        // Display refresh rate
        if (data.PowerTrayModifiedRefreshRate || data.PendingRefreshRate)
        {
            _safeCore.Validate(SafeOperationId.RestoreOriginalDisplayRefreshRate, restoreCtx);
            if (blockDueToMismatch)
            {
                results.Add(new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Deferred,
                    "Recorded device identity does not match current computer; skipping refresh rate restore."));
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
                RecoveryJournalData before = data.DeepCopy();
                if (cur is not null && cur.RefreshHz == origHz)
                {
                    data.PowerTrayModifiedRefreshRate = false;
                    data.PendingRefreshRate = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.AlreadyVerified,
                            $"Primary display already at {origHz} Hz.")
                        : new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Failed,
                            $"Display already at {origHz} Hz, but saving progress failed: {finalizationError}"));
                }
                else if (_display.TrySetRefreshRate(origHz, out string err))
                {
                    data.PowerTrayModifiedRefreshRate = false;
                    data.PendingRefreshRate = false;
                    bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                    results.Add(saved
                        ? new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Restored,
                            $"Restored primary display refresh rate to {origHz} Hz.")
                        : new RestoreResourceResult("RestoreRefreshRate", "Display refresh rate", RestoreResourceOutcome.Failed,
                            $"Restored refresh rate, but saving progress failed: {finalizationError}"));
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
                    $"Recorded device identity does not match current computer; skipping GPU preference restore for {appName}."));
                continue;
            }

            string? curRaw = _gpuPrefs.ReadRawPreferenceValue(kv.Key);
            RecoveryJournalData before = data.DeepCopy();
            if (string.Equals(curRaw, kv.Value, StringComparison.Ordinal))
            {
                data.OriginalGpuPreferenceRawValues.Remove(kv.Key);
                if (data.OriginalGpuPreferenceRawValues.Count == 0) data.PendingGpuPreferences = false;
                bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                results.Add(saved
                    ? new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.AlreadyVerified,
                        $"Original GPU preference for {appName} already active.")
                    : new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Failed,
                        $"GPU preference already active for {appName}, but saving progress failed: {finalizationError}"));
            }
            else if (_gpuPrefs.TrySetRawPreferenceValue(kv.Key, kv.Value, out string err))
            {
                data.OriginalGpuPreferenceRawValues.Remove(kv.Key);
                if (data.OriginalGpuPreferenceRawValues.Count == 0) data.PendingGpuPreferences = false;
                bool saved = PersistProgressOrRollback(data, before, ref finalizationError);
                results.Add(saved
                    ? new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Restored,
                        $"Restored original GPU preference for {appName}.")
                    : new RestoreResourceResult("RestoreGpuPreference", $"GPU preference ({appName})", RestoreResourceOutcome.Failed,
                        $"Restored GPU preference for {appName}, but saving progress failed: {finalizationError}"));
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
            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                results.Add(new RestoreResourceResult("RestoreBatteryCare", "Battery Care limit", RestoreResourceOutcome.Deferred,
                    "Verified Razer Blade 16 (0x029F) HID backend is unavailable; Battery Care restore deferred."));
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
            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                results.Add(new RestoreResourceResult("RestoreKeyboardBrightness", "Keyboard backlight", RestoreResourceOutcome.Deferred,
                    "Verified Razer Blade 16 (0x029F) HID backend is unavailable; keyboard backlight restore deferred."));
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
            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                results.Add(new RestoreResourceResult("RestoreLidLogo", "Lid logo lighting", RestoreResourceOutcome.Deferred,
                    "Verified Razer Blade 16 (0x029F) HID backend is unavailable; lid logo restore deferred."));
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
        target.PowerTrayModifiedOverlay = snapshot.PowerTrayModifiedOverlay;
        target.PendingOverlay = snapshot.PendingOverlay;
        target.PowerTrayModifiedRefreshRate = snapshot.PowerTrayModifiedRefreshRate;
        target.PendingRefreshRate = snapshot.PendingRefreshRate;
        target.PendingGpuPreferences = snapshot.PendingGpuPreferences;
        target.OriginalGpuPreferenceRawValues = new(snapshot.OriginalGpuPreferenceRawValues, StringComparer.OrdinalIgnoreCase);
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

    private bool TryBeginTx(out IDisposable? scope, out JournalReadResult read, out string error)
    {
        if (!_journal.TryAcquireTransactionScope(RecoveryJournal.DefaultCrossProcessLockTimeout, out scope, out error, out _))
        {
            read = new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(), error);
            return false;
        }

        read = _journal.ReadDetailed();
        error = string.Empty;
        return true;
    }

    private void CaptureDeviceIdentityIfMissing(RecoveryJournalData data)
    {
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
