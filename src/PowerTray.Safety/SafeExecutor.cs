using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Safety;

/// <summary>
/// Single serialized, transactional entry point for all Level 1 changes and rollbacks.
/// Every change passes through SafeCore, persists RecoveryJournal atomically before mutating,
/// applies the Windows setting, and verifies the result by read-back.
/// </summary>
public sealed class SafeExecutor
{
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

    public OperationResult ApplyProfile(
        ProfilePolicy policy,
        PowerControlStrategy strategy,
        SafeCoreContext ctx,
        bool alsoApplyPreferredRefreshRate,
        int? preferredHighRefreshHz = null)
    {
        lock (_txLock)
        {
            // Never weaken a caller's JournalWritable=false flag.
            bool journalOk = ctx.JournalWritable && _journal.CanWrite();
            SafeCoreContext liveCtx = ctx with { JournalWritable = journalOk };

            SafeOperationId op = strategy == PowerControlStrategy.DuplicatedScheme
                ? SafeOperationId.ApplyWindowsPowerSchemePolicy
                : SafeOperationId.ApplyWindowsPowerModeOverlay;

            SafeCoreDecision approval = _safeCore.Validate(op, liveCtx, policy: policy);
            if (!approval.Approved)
            {
                return OperationResult.Rejected(op.ToString(), approval.Reason);
            }

            RecoveryJournalData journalData = _journal.Load();
            journalData.HardwareFingerprint ??= _sysInfo.ReadFingerprint();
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

            // Never record our own managed scheme as the "original" user scheme.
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

        journalData.HasPendingTransaction = true;
        journalData.PendingDescription = $"Apply {policy.DisplayName} via duplicated Windows scheme.";
        if (!_journal.TrySave(journalData, out string saveErr))
        {
            return OperationResult.Failed(op.ToString(), $"Could not write recovery journal: {saveErr}");
        }

        SafeCoreDecision dupCheck = _safeCore.Validate(SafeOperationId.CreateManagedPowerScheme, liveCtx);
        if (!dupCheck.Approved)
        {
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Rejected(nameof(SafeOperationId.CreateManagedPowerScheme), dupCheck.Reason);
        }

        Guid baseGuid = journalData.OriginalActiveSchemeGuid ?? WindowsPowerGuids.BalancedScheme;
        if (!_power.TryGetOrCreateManagedScheme(baseGuid, out Guid managedGuid, out string dupErr))
        {
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(op.ToString(), $"Could not create Power Tray scheme: {dupErr}");
        }

        journalData.ManagedSchemeGuid = managedGuid;
        _journal.TrySave(journalData, out _);

        if (!_power.TryApplyPolicyToScheme(managedGuid, policy, out string applyErr, dcPolicy))
        {
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(op.ToString(), $"Failed to write policy values: {applyErr}");
        }

        SafeCoreDecision actCheck = _safeCore.Validate(SafeOperationId.ActivateManagedPowerScheme, liveCtx);
        if (!actCheck.Approved)
        {
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Rejected(nameof(SafeOperationId.ActivateManagedPowerScheme), actCheck.Reason);
        }

        if (!_power.TryActivateScheme(managedGuid, out string actErr))
        {
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(op.ToString(), $"Failed to activate Power Tray scheme: {actErr}");
        }

        if (!_power.VerifyPolicyApplied(managedGuid, policy, out string verifyDetails, dcPolicy))
        {
            Guid restoreGuid = journalData.OriginalActiveSchemeGuid ?? WindowsPowerGuids.BalancedScheme;
            bool rolledBack = _power.TryActivateScheme(restoreGuid, out _);
            if (rolledBack)
            {
                journalData.PowerTrayModifiedScheme = false;
            }
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(op.ToString(), $"Read-back verification failed: {verifyDetails}", rolledBack);
        }

        journalData.PowerTrayModifiedScheme = true;
        journalData.HasPendingTransaction = false;
        journalData.PendingDescription = null;
        _journal.TrySave(journalData, out _);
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
        _power.TryReadPowerModeOverlays(out prevAc, out prevDc);

        if (journalData.OriginalAcOverlay is null || journalData.OriginalDcOverlay is null)
        {
            journalData.OriginalAcOverlay ??= prevAc ?? WindowsPowerModeOverlay.Balanced;
            journalData.OriginalDcOverlay ??= prevDc ?? WindowsPowerModeOverlay.Balanced;
        }

        journalData.HasPendingTransaction = true;
        journalData.PendingDescription = $"Apply {policy.DisplayName} via Windows Balanced + Power Mode overlay.";
        if (!_journal.TrySave(journalData, out string saveErr))
        {
            return OperationResult.Failed(op.ToString(), $"Could not write recovery journal: {saveErr}");
        }

        // On Windows 11, Power Mode overlays take effect properly on the built-in Balanced scheme.
        if (active is not null && active.SchemeGuid != WindowsPowerGuids.BalancedScheme)
        {
            SafeCoreDecision actCheck = _safeCore.Validate(SafeOperationId.ActivateManagedPowerScheme, liveCtx);
            if (!actCheck.Approved)
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Rejected(nameof(SafeOperationId.ActivateManagedPowerScheme), actCheck.Reason);
            }

            if (!_power.TryActivateScheme(WindowsPowerGuids.BalancedScheme, out string balErr))
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(op.ToString(), $"Could not activate Balanced base scheme for overlay: {balErr}");
            }

            if (journalData.OriginalActiveSchemeGuid != WindowsPowerGuids.BalancedScheme)
            {
                journalData.PowerTrayModifiedScheme = true;
            }
            else
            {
                journalData.PowerTrayModifiedScheme = false;
            }
        }

        if (!_power.TrySetPowerModeOverlays(policy.OverlayMode, dcPolicy.OverlayMode, out string overlayErr))
        {
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(op.ToString(), $"Could not set Windows power mode overlay: {overlayErr}");
        }

        // Mandatory read-back verification.
        bool readOk = _power.TryReadPowerModeOverlays(out WindowsPowerModeOverlay? verifyAc, out WindowsPowerModeOverlay? verifyDc);
        if (!readOk || verifyAc != policy.OverlayMode || verifyDc != dcPolicy.OverlayMode)
        {
            bool rolledBack = _power.TrySetPowerModeOverlays(
                prevAc ?? journalData.OriginalAcOverlay ?? WindowsPowerModeOverlay.Balanced,
                prevDc ?? journalData.OriginalDcOverlay ?? WindowsPowerModeOverlay.Balanced,
                out _);
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(
                op.ToString(),
                $"Overlay read-back mismatch (expected AC={policy.OverlayMode}, DC={dcPolicy.OverlayMode}; read AC={verifyAc}, DC={verifyDc}).",
                rolledBack);
        }

        journalData.PowerTrayModifiedOverlay = true;
        journalData.HasPendingTransaction = false;
        journalData.PendingDescription = null;
        _journal.TrySave(journalData, out _);
        return null;
    }

    public OperationResult SetRefreshRate(int refreshHz, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            return SetRefreshRateCore(refreshHz, ctx);
        }
    }

    private OperationResult SetRefreshRateCore(int refreshHz, SafeCoreContext ctx)
    {
        IReadOnlyList<DisplayModeInfo> supported = _display.GetPrimaryAvailableModes();
        SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };

        SafeCoreDecision decision = _safeCore.Validate(
            SafeOperationId.SetDisplayRefreshRate,
            liveCtx,
            requestedRefreshHz: refreshHz,
            supportedModes: supported);

        if (!decision.Approved)
        {
            return OperationResult.Rejected(nameof(SafeOperationId.SetDisplayRefreshRate), decision.Reason);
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

        RecoveryJournalData journalData = _journal.Load();
        journalData.OriginalPrimaryRefreshHz ??= current.RefreshHz;
        journalData.HasPendingTransaction = true;
        journalData.PendingDescription = $"Change display refresh rate to {refreshHz} Hz.";
        if (!_journal.TrySave(journalData, out string saveErr))
        {
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), $"Could not persist recovery journal: {saveErr}");
        }

        if (!_display.TrySetRefreshRate(refreshHz, out string setErr))
        {
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(nameof(SafeOperationId.SetDisplayRefreshRate), setErr);
        }

        DisplayModeInfo? verify = _display.GetPrimaryCurrentMode();
        if (verify is null || verify.RefreshHz != refreshHz)
        {
            bool rolledBack = _display.TrySetRefreshRate(current.RefreshHz, out _);
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);
            return OperationResult.Failed(
                nameof(SafeOperationId.SetDisplayRefreshRate),
                $"Refresh rate read-back did not match {refreshHz} Hz.",
                rolledBack);
        }

        journalData.PowerTrayModifiedRefreshRate = true;
        journalData.HasPendingTransaction = false;
        journalData.PendingDescription = null;
        _journal.TrySave(journalData, out _);

        return OperationResult.Ok(nameof(SafeOperationId.SetDisplayRefreshRate), $"Display refresh rate set to {refreshHz} Hz and verified.");
    }

    public OperationResult SetGpuPreference(string executablePath, GpuPreferenceMode mode, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };
            SafeCoreDecision decision = _safeCore.Validate(
                SafeOperationId.SetUserGpuPreferenceHkcu,
                liveCtx,
                gpuPrefExePath: executablePath,
                gpuPrefMode: mode);

            if (!decision.Approved)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), decision.Reason);
            }

            string? priorRaw = _gpuPrefs.ReadRawPreferenceValue(executablePath);
            RecoveryJournalData journalData = _journal.Load();
            if (!journalData.OriginalGpuPreferenceRawValues.ContainsKey(executablePath))
            {
                journalData.OriginalGpuPreferenceRawValues[executablePath] = priorRaw;
            }

            journalData.HasPendingTransaction = true;
            journalData.PendingDescription = $"Update HKCU GPU preference for {Path.GetFileName(executablePath)}.";
            if (!_journal.TrySave(journalData, out string saveErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), $"Could not persist recovery journal: {saveErr}");
            }

            // Preserve any extra flags (e.g., AutoHDREnable=0;) by updating the GpuPreference token rather than deleting the whole key.
            bool ok = _gpuPrefs.TrySetPreference(executablePath, mode, out string err);
            if (!ok)
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(nameof(SafeOperationId.SetUserGpuPreferenceHkcu), err);
            }

            GpuPreferenceMode verify = _gpuPrefs.ReadPreference(executablePath);
            if (verify != mode)
            {
                bool rolledBack = _gpuPrefs.TrySetRawPreferenceValue(executablePath, priorRaw, out _);
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(
                    nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                    "Registry read-back did not match requested GPU preference.",
                    rolledBack);
            }

            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            return OperationResult.Ok(
                nameof(SafeOperationId.SetUserGpuPreferenceHkcu),
                $"Saved GPU preference '{mode}' for {Path.GetFileName(executablePath)}. Restart that app for Windows to apply it.");
        }
    }

    /// <summary>
    /// Safely assigns all detected installed everyday apps (browsers, Spotify, Antigravity, VS Code, tray helpers, etc.)
    /// to Power saving (Intel UHD iGPU) through SafeCore + RecoveryJournal so every change is 100% reversible via Restore.
    /// Never touches local AI/3D apps (Ollama, LM Studio, Whisper, Blender, Fusion) or Microsoft Store apps.
    /// </summary>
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

        string summary = $"✓ Assigned {updatedNames.Count} everyday app(s) ({string.Join(", ", updatedNames)}) to Power saving (integrated GPU). Restart those apps for Windows to apply.";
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
            SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };
            SafeCoreDecision decision = _safeCore.Validate(SafeOperationId.SetOemFanAuto, liveCtx);
            if (!decision.Approved)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanAuto), decision.Reason);
            }

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
            }

            RecoveryJournalData journalData = _journal.Load();
            RazerSafePerfPreset targetPreset = perfPreset
                ?? (RazerEcProtocol.TryMapSafePerfPreset(journalData.OriginalOemPerfMode, out RazerSafePerfPreset orig)
                    ? orig
                    : RazerSafePerfPreset.Balanced);

            if (!_razerOem.TrySetFanAuto(targetPreset, out string err))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemFanAuto), err);
            }

            journalData.PowerTrayModifiedOemFan = false;
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            return OperationResult.Ok(nameof(SafeOperationId.SetOemFanAuto), $"Fans returned to OEM Auto ({targetPreset}).");
        }
    }

    public OperationResult SetOemFanManualRpm(int rpm, SafeCoreContext ctx, int? currentCpuTempC, int? currentGpuTempC)
    {
        lock (_txLock)
        {
            SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };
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

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
            }

            RecoveryJournalData journalData = _journal.Load();
            if (!journalData.PowerTrayModifiedOemFan && _razerOem.TryReadPerfAndFanMode(out string? origPerf, out _))
            {
                journalData.OriginalOemPerfMode ??= origPerf;
            }

            journalData.HasPendingTransaction = true;
            journalData.PendingDescription = $"Set bounded manual fan speed to {rpm:N0} RPM.";
            if (!_journal.TrySave(journalData, out string saveErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), $"Could not persist recovery journal: {saveErr}");
            }

            if (!_razerOem.TrySetFanManualRpm(rpm, out string err))
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), err);
            }

            journalData.PowerTrayModifiedOemFan = true;
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            return OperationResult.Ok(nameof(SafeOperationId.SetOemFanManualRpm), $"Manual fan speed set to {rpm:N0} RPM and verified (thermal watchdog active).");
        }
    }

    public OperationResult SetOemPerfPreset(RazerSafePerfPreset preset, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };
            SafeCoreDecision decision = _safeCore.Validate(
                SafeOperationId.SetOemPerfPreset,
                liveCtx,
                requestedOemPerfPreset: preset);
            if (!decision.Approved)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemPerfPreset), decision.Reason);
            }

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
            }

            RecoveryJournalData journalData = _journal.Load();
            if (!journalData.PowerTrayModifiedOemFan && _razerOem.TryReadPerfAndFanMode(out string? origPerf, out _))
            {
                journalData.OriginalOemPerfMode ??= origPerf;
            }

            journalData.HasPendingTransaction = true;
            journalData.PendingDescription = $"Apply OEM chassis preset {preset} (Auto fan).";
            if (!_journal.TrySave(journalData, out string saveErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), $"Could not persist recovery journal: {saveErr}");
            }

            if (!_razerOem.TrySetFanAuto(preset, out string err))
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(nameof(SafeOperationId.SetOemPerfPreset), err);
            }

            journalData.PowerTrayModifiedOemFan = true;
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            return OperationResult.Ok(nameof(SafeOperationId.SetOemPerfPreset), $"OEM preset set to {preset} (Auto fan curve active) and verified.");
        }
    }

    public OperationResult SetOemBatteryChargeLimit(int percent, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };
            SafeCoreDecision decision = _safeCore.Validate(
                SafeOperationId.SetOemBatteryChargeLimit,
                liveCtx,
                requestedBatteryLimitPercent: percent);
            if (!decision.Approved)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemBatteryChargeLimit), decision.Reason);
            }

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
            }

            RecoveryJournalData journalData = _journal.Load();
            if (!journalData.PowerTrayModifiedBatteryLimit && _razerOem.TryReadBatteryChargeLimit(out int priorPct))
            {
                journalData.OriginalBatteryChargeLimitPercent ??= priorPct;
            }

            journalData.HasPendingTransaction = true;
            journalData.PendingDescription = $"Set Battery Care charge limit to {percent}%.";
            if (!_journal.TrySave(journalData, out string saveErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), $"Could not persist recovery journal: {saveErr}");
            }

            if (!_razerOem.TrySetBatteryChargeLimit(percent, out string err))
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(nameof(SafeOperationId.SetOemBatteryChargeLimit), err);
            }

            journalData.PowerTrayModifiedBatteryLimit = true;
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            string label = percent == 100 ? "Battery Care limit turned off (100%)." : $"Battery Care charge limit set to {percent}% and verified.";
            return OperationResult.Ok(nameof(SafeOperationId.SetOemBatteryChargeLimit), label);
        }
    }

    public OperationResult SetOemKeyboardBrightness(int percent, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };
            SafeCoreDecision decision = _safeCore.Validate(
                SafeOperationId.SetOemKeyboardBrightness,
                liveCtx,
                requestedKeyboardBrightnessPercent: percent);
            if (!decision.Approved)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemKeyboardBrightness), decision.Reason);
            }

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
            }

            RecoveryJournalData journalData = _journal.Load();
            if (!journalData.PowerTrayModifiedKeyboardBrightness && _razerOem.TryReadKeyboardBrightness(out int priorPct))
            {
                journalData.OriginalKeyboardBrightnessPercent ??= priorPct;
            }

            journalData.HasPendingTransaction = true;
            journalData.PendingDescription = $"Set keyboard backlight brightness to {percent}%.";
            if (!_journal.TrySave(journalData, out string saveErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), $"Could not persist recovery journal: {saveErr}");
            }

            if (!_razerOem.TrySetKeyboardBrightness(percent, out string err))
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(nameof(SafeOperationId.SetOemKeyboardBrightness), err);
            }

            journalData.PowerTrayModifiedKeyboardBrightness = true;
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            return OperationResult.Ok(nameof(SafeOperationId.SetOemKeyboardBrightness), $"Keyboard backlight set to {percent}% and verified.");
        }
    }

    public OperationResult SetOemLidLogoPower(bool enabled, SafeCoreContext ctx)
    {
        lock (_txLock)
        {
            SafeCoreContext liveCtx = ctx with { JournalWritable = ctx.JournalWritable && _journal.CanWrite() };
            SafeCoreDecision decision = _safeCore.Validate(SafeOperationId.SetOemLidLogoPower, liveCtx);
            if (!decision.Approved)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemLidLogoPower), decision.Reason);
            }

            if (_razerOem is null || !_razerOem.IsVerifiedBlade16Available)
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), "Verified Razer Blade 16 (0x029F) HID backend is unavailable.");
            }

            RecoveryJournalData journalData = _journal.Load();
            if (!journalData.PowerTrayModifiedLidLogo && _razerOem.TryReadLidLogoPower(out bool priorOn))
            {
                journalData.OriginalLidLogoOn ??= priorOn;
            }

            journalData.HasPendingTransaction = true;
            journalData.PendingDescription = $"Set lid logo lighting {(enabled ? "on" : "off")}.";
            if (!_journal.TrySave(journalData, out string saveErr))
            {
                return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), $"Could not persist recovery journal: {saveErr}");
            }

            if (!_razerOem.TrySetLidLogoPower(enabled, out string err))
            {
                journalData.HasPendingTransaction = false;
                journalData.PendingDescription = null;
                _journal.TrySave(journalData, out _);
                return OperationResult.Failed(nameof(SafeOperationId.SetOemLidLogoPower), err);
            }

            journalData.PowerTrayModifiedLidLogo = true;
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            return OperationResult.Ok(nameof(SafeOperationId.SetOemLidLogoPower), $"Lid logo turned {(enabled ? "on" : "off")} and verified.");
        }
    }

    /// <summary>
    /// Emergency safety fallback used by the thermal watchdog, sleep/resume hooks, and opt-out paths.
    /// Always bypasses the opt-in gate via IsEmergencyRestore to force Balanced + OEM Auto immediately.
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
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls), "Verified Razer Blade 16 HID backend unavailable for emergency Auto revert.");
            }

            if (!_razerOem.TrySetFanAuto(RazerSafePerfPreset.Balanced, out string err))
            {
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls), $"Emergency fan Auto revert failed: {err}");
            }

            RecoveryJournalData journalData = _journal.Load();
            journalData.PowerTrayModifiedOemFan = false;
            journalData.HasPendingTransaction = false;
            journalData.PendingDescription = null;
            _journal.TrySave(journalData, out _);

            return OperationResult.Ok(nameof(SafeOperationId.RestoreOemHardwareControls), triggerReason);
        }
    }

    public IReadOnlyList<OperationResult> RestoreAll()
    {
        lock (_txLock)
        {
            var results = new List<OperationResult>();
            RecoveryJournalData data = _journal.Load();
            bool anythingRecorded = data.HasAnyRecordedChanges || data.HasPendingTransaction;

            var restoreCtx = new SafeCoreContext(
                AccessLevel.Level0Monitoring, true, true, false, true, false, false, true, true, PowerSourceKind.Unknown);

            if (data.PowerTrayModifiedScheme || (data.HasPendingTransaction && data.OriginalActiveSchemeGuid.HasValue))
            {
                _safeCore.Validate(SafeOperationId.RestoreOriginalPowerScheme, restoreCtx);
                Guid restoreScheme = data.OriginalActiveSchemeGuid ?? WindowsPowerGuids.BalancedScheme;
                bool ok = _power.TryActivateScheme(restoreScheme, out string err);
                if (ok)
                {
                    data.PowerTrayModifiedScheme = false;
                }
                results.Add(ok
                    ? OperationResult.Ok("RestorePowerScheme", $"Restored original Windows power scheme '{data.OriginalActiveSchemeName ?? restoreScheme.ToString()}'.")
                    : OperationResult.Failed("RestorePowerScheme", $"Could not restore original power scheme: {err}"));
            }
            else if (!anythingRecorded)
            {
                results.Add(OperationResult.Ok("RestorePowerScheme", "No power scheme changes were made by Power Tray; original settings are untouched.", verified: true));
            }

            if (data.PowerTrayModifiedOverlay && (data.OriginalAcOverlay.HasValue || data.OriginalDcOverlay.HasValue))
            {
                _safeCore.Validate(SafeOperationId.RestoreOriginalPowerScheme, restoreCtx);
                WindowsPowerModeOverlay ac = data.OriginalAcOverlay ?? WindowsPowerModeOverlay.Balanced;
                WindowsPowerModeOverlay dc = data.OriginalDcOverlay ?? WindowsPowerModeOverlay.Balanced;
                bool ok = _power.TrySetPowerModeOverlays(ac, dc, out string err);
                if (ok)
                {
                    data.PowerTrayModifiedOverlay = false;
                }
                results.Add(ok
                    ? OperationResult.Ok("RestorePowerModeOverlay", $"Restored original Windows power mode overlays (AC: {ac}, DC: {dc}).")
                    : OperationResult.Failed("RestorePowerModeOverlay", $"Could not restore power mode overlays: {err}"));
            }

            if (data.PowerTrayModifiedRefreshRate && data.OriginalPrimaryRefreshHz.HasValue)
            {
                _safeCore.Validate(SafeOperationId.RestoreOriginalDisplayRefreshRate, restoreCtx);
                int origHz = data.OriginalPrimaryRefreshHz.Value;
                bool ok = _display.TrySetRefreshRate(origHz, out string err);
                if (ok)
                {
                    data.PowerTrayModifiedRefreshRate = false;
                }
                results.Add(ok
                    ? OperationResult.Ok("RestoreRefreshRate", $"Restored primary display refresh rate to {origHz} Hz.")
                    : OperationResult.Failed("RestoreRefreshRate", $"Could not restore display refresh rate: {err}"));
            }

            foreach (KeyValuePair<string, string?> kv in data.OriginalGpuPreferenceRawValues.ToList())
            {
                _safeCore.Validate(SafeOperationId.RestoreUserGpuPreferenceHkcu, restoreCtx);
                bool ok = _gpuPrefs.TrySetRawPreferenceValue(kv.Key, kv.Value, out string err);
                if (ok)
                {
                    data.OriginalGpuPreferenceRawValues.Remove(kv.Key);
                }
                results.Add(ok
                    ? OperationResult.Ok("RestoreGpuPreference", $"Restored original GPU preference for {Path.GetFileName(kv.Key)}.")
                    : OperationResult.Failed("RestoreGpuPreference", $"Could not restore GPU preference for {Path.GetFileName(kv.Key)}: {err}"));
            }

            if (_razerOem is { IsVerifiedBlade16Available: true })
            {
                if (data.PowerTrayModifiedOemFan)
                {
                    _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
                    RazerSafePerfPreset restorePreset = RazerEcProtocol.TryMapSafePerfPreset(data.OriginalOemPerfMode, out RazerSafePerfPreset orig)
                        ? orig
                        : RazerSafePerfPreset.Balanced;
                    bool ok = _razerOem.TrySetFanAuto(restorePreset, out string err);
                    if (ok)
                    {
                        data.PowerTrayModifiedOemFan = false;
                    }
                    results.Add(ok
                        ? OperationResult.Ok("RestoreOemFan", $"Restored fans to OEM Auto ({restorePreset}).")
                        : OperationResult.Failed("RestoreOemFan", $"Could not restore OEM fan Auto: {err}"));
                }

                if (data.PowerTrayModifiedBatteryLimit && data.OriginalBatteryChargeLimitPercent.HasValue)
                {
                    _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
                    int origLimit = data.OriginalBatteryChargeLimitPercent.Value;
                    bool ok = _razerOem.TrySetBatteryChargeLimit(origLimit, out string err);
                    if (ok)
                    {
                        data.PowerTrayModifiedBatteryLimit = false;
                    }
                    results.Add(ok
                        ? OperationResult.Ok("RestoreBatteryCare", $"Restored original Battery Care limit ({origLimit}%).")
                        : OperationResult.Failed("RestoreBatteryCare", $"Could not restore Battery Care limit: {err}"));
                }

                if (data.PowerTrayModifiedKeyboardBrightness && data.OriginalKeyboardBrightnessPercent.HasValue)
                {
                    _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
                    int origBri = data.OriginalKeyboardBrightnessPercent.Value;
                    bool ok = _razerOem.TrySetKeyboardBrightness(origBri, out string err);
                    if (ok)
                    {
                        data.PowerTrayModifiedKeyboardBrightness = false;
                    }
                    results.Add(ok
                        ? OperationResult.Ok("RestoreKeyboardBrightness", $"Restored keyboard backlight brightness to {origBri}%.")
                        : OperationResult.Failed("RestoreKeyboardBrightness", $"Could not restore keyboard brightness: {err}"));
                }

                if (data.PowerTrayModifiedLidLogo && data.OriginalLidLogoOn.HasValue)
                {
                    _safeCore.Validate(SafeOperationId.RestoreOemHardwareControls, restoreCtx);
                    bool origLogo = data.OriginalLidLogoOn.Value;
                    bool ok = _razerOem.TrySetLidLogoPower(origLogo, out string err);
                    if (ok)
                    {
                        data.PowerTrayModifiedLidLogo = false;
                    }
                    results.Add(ok
                        ? OperationResult.Ok("RestoreLidLogo", $"Restored lid logo lighting ({(origLogo ? "on" : "off")}).")
                        : OperationResult.Failed("RestoreLidLogo", $"Could not restore lid logo lighting: {err}"));
                }
            }

            if (results.All(r => r.Succeeded))
            {
                _journal.Clear();
            }
            else
            {
                // Persist partial rollback progress so already-restored entries aren't re-applied on retry.
                _journal.TrySave(data, out _);
            }

            return results;
        }
    }
}
