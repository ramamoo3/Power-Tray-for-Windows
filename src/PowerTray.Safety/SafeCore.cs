using PowerTray.Core;

namespace PowerTray.Safety;

/// <summary>
/// Explicit static allowlist of operations SafeCore can ever approve.
/// There are NO entries for MSRs, voltages, undervolting, overclocking, BIOS/EC flashing,
/// kernel drivers, service disabling, or Device Manager GPU disabling.
/// Opt-in Razer Blade 16 (0x029F) HID operations are strictly bounded and default-deny.
/// </summary>
public enum SafeOperationId
{
    ReadTelemetry,
    CreateManagedPowerScheme,
    ApplyWindowsPowerSchemePolicy,
    ActivateManagedPowerScheme,
    ApplyWindowsPowerModeOverlay,
    RestoreOriginalPowerScheme,
    SetDisplayRefreshRate,
    RestoreOriginalDisplayRefreshRate,
    SetUserGpuPreferenceHkcu,
    RestoreUserGpuPreferenceHkcu,
    SetOemFanAuto,
    SetOemFanManualRpm,
    SetOemPerfPreset,
    SetOemBatteryChargeLimit,
    SetOemKeyboardBrightness,
    SetOemLidLogoPower,
    RestoreOemHardwareControls,
}

public sealed record SafeCoreDecision(
    bool Approved,
    SafeOperationId Operation,
    string Reason,
    string PolicyRule);

public sealed record SafeCoreContext(
    AccessLevel ConfiguredAccessLevel,
    bool FingerprintValid,
    bool TelemetryFresh,
    bool HasActivePowerConflict,
    bool JournalWritable,
    bool AllowRegistryGpuPreferences,
    bool AutoSwitchRefreshRate,
    bool IsExplicitUserAction,
    bool IsEmergencyRestore,
    PowerSourceKind PowerSource,
    bool AllowAuditedOemHidControls = false,
    bool VerifiedRazerBlade16Hid = false,
    bool FirmwareTempsFresh = false);

/// <summary>
/// Independent default-deny validation gate between the governor/UI and every Windows backend.
/// Even if the governor has a bug, SafeCore prevents out-of-policy or unapproved writes.
/// </summary>
public sealed class SafeCore
{
    private readonly List<string> _auditLog = new();
    private readonly object _lock = new();

    public IReadOnlyList<string> GetRecentAuditEntries(int maxCount = 50)
    {
        lock (_lock)
        {
            return _auditLog.TakeLast(maxCount).ToList();
        }
    }

    public SafeCoreDecision Validate(
        SafeOperationId operation,
        SafeCoreContext ctx,
        ProfilePolicy? policy = null,
        int? requestedRefreshHz = null,
        IReadOnlyList<DisplayModeInfo>? supportedModes = null,
        string? gpuPrefExePath = null,
        GpuPreferenceMode? gpuPrefMode = null,
        int? requestedFanRpm = null,
        RazerSafePerfPreset? requestedOemPerfPreset = null,
        int? requestedBatteryLimitPercent = null,
        int? requestedKeyboardBrightnessPercent = null,
        int? currentCpuTempC = null,
        int? currentGpuTempC = null)
    {
        SafeCoreDecision decision = EvaluateInternal(
            operation, ctx, policy, requestedRefreshHz, supportedModes, gpuPrefExePath, gpuPrefMode,
            requestedFanRpm, requestedOemPerfPreset, requestedBatteryLimitPercent,
            requestedKeyboardBrightnessPercent, currentCpuTempC, currentGpuTempC);
        RecordAudit(decision);
        return decision;
    }

    private static SafeCoreDecision EvaluateInternal(
        SafeOperationId operation,
        SafeCoreContext ctx,
        ProfilePolicy? policy,
        int? requestedRefreshHz,
        IReadOnlyList<DisplayModeInfo>? supportedModes,
        string? gpuPrefExePath,
        GpuPreferenceMode? gpuPrefMode,
        int? requestedFanRpm,
        RazerSafePerfPreset? requestedOemPerfPreset,
        int? requestedBatteryLimitPercent,
        int? requestedKeyboardBrightnessPercent,
        int? currentCpuTempC,
        int? currentGpuTempC)
    {
        // Always allow read-only telemetry.
        if (operation == SafeOperationId.ReadTelemetry)
        {
            return new(true, operation, "Read-only monitoring is always permitted.", "Level0-Allow");
        }

        // Always allow emergency restore operations back toward original OEM/Windows state.
        if (ctx.IsEmergencyRestore && operation is
            SafeOperationId.RestoreOriginalPowerScheme or
            SafeOperationId.RestoreOriginalDisplayRefreshRate or
            SafeOperationId.RestoreUserGpuPreferenceHkcu or
            SafeOperationId.RestoreOemHardwareControls)
        {
            return new(true, operation, "Emergency restore to original user settings is permitted.", "Recovery-Allow");
        }

        // Default-deny anything outside Level 1 Windows Safe Control.
        if (ctx.ConfiguredAccessLevel != AccessLevel.Level1WindowsSafe)
        {
            return new(false, operation,
                $"Operation blocked because access level is {ctx.ConfiguredAccessLevel}. Enable Level 1 (Windows Safe Control) explicitly to permit safe Windows policy changes.",
                "AccessLevel-Deny");
        }

        if (!ctx.FingerprintValid)
        {
            return new(false, operation,
                "Hardware or BIOS fingerprint changed since last verification. Dropping to Level 0 read-only until reviewed.",
                "Fingerprint-Deny");
        }

        if (!ctx.JournalWritable)
        {
            return new(false, operation,
                "Recovery journal cannot be persisted. Refusing to apply persistent changes without a rollback record.",
                "Journal-Deny");
        }

        if (!ctx.IsExplicitUserAction && !ctx.TelemetryFresh)
        {
            return new(false, operation,
                "Automatic action blocked because required telemetry is stale or unavailable.",
                "StaleTelemetry-Deny");
        }

        return operation switch
        {
            SafeOperationId.CreateManagedPowerScheme => ValidatePowerSchemeActivation(operation, ctx),

            SafeOperationId.ApplyWindowsPowerSchemePolicy => ValidatePowerPolicy(operation, ctx, policy),
            SafeOperationId.ActivateManagedPowerScheme => ValidatePowerSchemeActivation(operation, ctx),
            SafeOperationId.ApplyWindowsPowerModeOverlay => ValidatePowerPolicy(operation, ctx, policy),
            SafeOperationId.RestoreOriginalPowerScheme =>
                new(true, operation, "Restoring original Windows power scheme.", "Recovery-Allow"),

            SafeOperationId.SetDisplayRefreshRate => ValidateRefreshRate(operation, ctx, requestedRefreshHz, supportedModes),
            SafeOperationId.RestoreOriginalDisplayRefreshRate =>
                new(true, operation, "Restoring original display refresh rate.", "Recovery-Allow"),

            SafeOperationId.SetUserGpuPreferenceHkcu => ValidateGpuPref(operation, ctx, gpuPrefExePath, gpuPrefMode),
            SafeOperationId.RestoreUserGpuPreferenceHkcu =>
                new(true, operation, "Restoring original HKCU GPU preference.", "Recovery-Allow"),

            SafeOperationId.SetOemFanAuto => ValidateOemGate(operation, ctx, "Returning fans to OEM Auto curve."),
            SafeOperationId.SetOemFanManualRpm => ValidateOemFanManualRpm(operation, ctx, requestedFanRpm, currentCpuTempC, currentGpuTempC),
            SafeOperationId.SetOemPerfPreset => ValidateOemPerfPreset(operation, ctx, requestedOemPerfPreset),
            SafeOperationId.SetOemBatteryChargeLimit => ValidateOemBatteryLimit(operation, ctx, requestedBatteryLimitPercent),
            SafeOperationId.SetOemKeyboardBrightness => ValidateOemKeyboardBrightness(operation, ctx, requestedKeyboardBrightnessPercent),
            SafeOperationId.SetOemLidLogoPower => ValidateOemGate(operation, ctx, "Setting lid logo power state."),
            SafeOperationId.RestoreOemHardwareControls =>
                new(true, operation, "Restoring original OEM hardware controls.", "Recovery-Allow"),

            _ => new(false, operation, "Operation is not on the SafeCore allowlist.", "Default-Deny"),
        };
    }

    private static SafeCoreDecision ValidatePowerSchemeActivation(SafeOperationId op, SafeCoreContext ctx)
    {
        if (ctx.HasActivePowerConflict)
        {
            return new(false, op,
                "Another power controller (e.g., XTU, ThrottleStop, or active Synapse power daemon) was detected. Relinquishing control instead of fighting it.",
                "Conflict-Deny");
        }

        return new(true, op, "Safe activation of Power Tray-managed Windows power scheme.", "Level1-PowerScheme");
    }

    private static SafeCoreDecision ValidatePowerPolicy(SafeOperationId op, SafeCoreContext ctx, ProfilePolicy? policy)
    {
        if (ctx.HasActivePowerConflict)
        {
            return new(false, op,
                "Conflicting power-management software is actively running. Power Tray will not overwrite its settings.",
                "Conflict-Deny");
        }

        if (policy is null)
        {
            return new(false, op, "Missing policy payload.", "InvalidInput-Deny");
        }

        // Reject out-of-range values defensively even though WindowsPercent enforces bounds.
        if (policy.MinProcessorPercent.Value > policy.MaxProcessorPercent.Value)
        {
            return new(false, op, "Minimum processor state cannot exceed maximum processor state.", "Range-Deny");
        }

        if (!Enum.IsDefined(policy.BoostMode) || !Enum.IsDefined(policy.PcieAspm) || !Enum.IsDefined(policy.OverlayMode))
        {
            return new(false, op, "Policy contains an undefined Windows enum value.", "Range-Deny");
        }

        // Default-deny power-source restriction:
        // Policies requiring full power (!AllowOnLimitedExternal or !AllowOnBattery) are ONLY permitted
        // when PowerSource is explicitly OemFullPower AND power telemetry is fresh (even on explicit user requests — F17 / Probe 15).
        if (!ctx.TelemetryFresh && (!policy.AllowOnBattery || !policy.AllowOnLimitedExternal))
        {
            return new(false, op,
                $"{policy.DisplayName} requires fresh power-source telemetry to verify a full-power OEM adapter.",
                "StaleTelemetry-Deny");
        }

        if (ctx.PowerSource == PowerSourceKind.Battery && !policy.AllowOnBattery)
        {
            return new(false, op,
                $"{policy.DisplayName} is restricted on battery power to protect stability and prevent excessive drain.",
                "PowerSource-Deny");
        }

        if (ctx.PowerSource != PowerSourceKind.OemFullPower &&
            ctx.PowerSource != PowerSourceKind.Battery &&
            !policy.AllowOnLimitedExternal)
        {
            return new(false, op,
                $"{policy.DisplayName} requires a confirmed full-power OEM AC adapter (current source: {ctx.PowerSource}).",
                "PowerSource-Deny");
        }

        if (ctx.PowerSource is PowerSourceKind.Unknown or PowerSourceKind.Transitioning &&
            (!policy.AllowOnBattery || !policy.AllowOnLimitedExternal))
        {
            return new(false, op,
                $"{policy.DisplayName} is blocked while power source is {ctx.PowerSource}.",
                "PowerSource-Deny");
        }

        return new(true, op, $"Approved Level 1 Windows policy '{policy.DisplayName}' (EPP {policy.EppPercent}, Boost {policy.BoostMode}).", "Level1-PowerPolicy");
    }

    private static SafeCoreDecision ValidateRefreshRate(
        SafeOperationId op,
        SafeCoreContext ctx,
        int? requestedRefreshHz,
        IReadOnlyList<DisplayModeInfo>? supportedModes)
    {
        if (ctx.HasActivePowerConflict)
        {
            return new(false, op, "Conflicting power/display controller is actively running. Relinquishing refresh-rate writes.", "Conflict-Deny");
        }

        if (!ctx.IsExplicitUserAction && !ctx.AutoSwitchRefreshRate)
        {
            return new(false, op, "Automatic refresh-rate switching is turned off in Settings.", "UserPreference-Deny");
        }

        if (requestedRefreshHz is null or < 30 or > 480)
        {
            return new(false, op, "Requested refresh rate is missing or outside safe display bounds (30..480 Hz).", "Range-Deny");
        }

        if (supportedModes is null || supportedModes.Count == 0 || !supportedModes.Any(m => m.RefreshHz == requestedRefreshHz.Value))
        {
            return new(false, op, $"Requested refresh rate {requestedRefreshHz} Hz is not reported as supported by the primary display.", "Capability-Deny");
        }

        return new(true, op, $"Approved supported display refresh rate {requestedRefreshHz} Hz.", "Level1-Display");
    }

    private static SafeCoreDecision ValidateGpuPref(
        SafeOperationId op,
        SafeCoreContext ctx,
        string? exePath,
        GpuPreferenceMode? mode)
    {
        if (ctx.HasActivePowerConflict)
        {
            return new(false, op, "Conflicting power controller is actively running. Relinquishing GPU preference writes.", "Conflict-Deny");
        }

        if (!ctx.AllowRegistryGpuPreferences)
        {
            return new(false, op, "Opt-in HKCU GPU preference editing is disabled. Use 'Open Windows Graphics Settings' instead or enable it in Settings.", "UserPreference-Deny");
        }

        if (!IsSafeLocalExePath(exePath))
        {
            return new(false, op, "GPU preference target must be a canonical local drive .exe path (no UNC, traversal, or control characters).", "InvalidInput-Deny");
        }

        if (mode is null || !Enum.IsDefined(mode.Value))
        {
            return new(false, op, "Invalid GPU preference mode.", "Range-Deny");
        }

        return new(true, op, $"Approved reversible HKCU GPU preference ({mode}) for {DiagnosticsRedactor.SanitizeExecutablePathForExport(exePath)}.", "Level1-GpuPref");
    }

    private static SafeCoreDecision ValidateOemGate(SafeOperationId op, SafeCoreContext ctx, string allowMessage)
    {
        if (!ctx.AllowAuditedOemHidControls)
        {
            return new(false, op,
                "Audited Razer Blade HID controls are disabled by default. Enable them explicitly in Settings.",
                "OemOptIn-Deny");
        }

        if (!ctx.VerifiedRazerBlade16Hid)
        {
            return new(false, op,
                "Verified Razer Blade 16 (2023, PID 0x029F) HID control interface was not detected.",
                "OemHardware-Deny");
        }

        return new(true, op, allowMessage, "OemHid-Allow");
    }

    private static SafeCoreDecision ValidateOemFanManualRpm(
        SafeOperationId op,
        SafeCoreContext ctx,
        int? requestedFanRpm,
        int? currentCpuTempC,
        int? currentGpuTempC)
    {
        SafeCoreDecision gate = ValidateOemGate(op, ctx, "Validated manual fan RPM request.");
        if (!gate.Approved)
        {
            return gate;
        }

        if (ctx.HasActivePowerConflict)
        {
            return new(false, op,
                "Conflicting OEM/power controller detected. Relinquishing manual fan writes instead of fighting it.",
                "Conflict-Deny");
        }

        if (!ctx.FirmwareTempsFresh)
        {
            return new(false, op,
                "Manual fan speed requires fresh firmware-reported CPU and GPU temperature telemetry so the thermal watchdog can protect the laptop.",
                "StaleTelemetry-Deny");
        }

        if (!currentCpuTempC.HasValue || !currentGpuTempC.HasValue)
        {
            return new(false, op,
                "Manual fan speed requires live firmware-reported CPU and GPU temperature readings (null/missing temperature rejected).",
                "StaleTelemetry-Deny");
        }

        if (requestedFanRpm is null ||
            requestedFanRpm.Value < RazerEcProtocol.Blade16MinManualRpm ||
            requestedFanRpm.Value > RazerEcProtocol.Blade16MaxManualRpm ||
            requestedFanRpm.Value % RazerEcProtocol.Blade16RpmStep != 0)
        {
            return new(false, op,
                $"Manual fan RPM must be {RazerEcProtocol.Blade16MinManualRpm}–{RazerEcProtocol.Blade16MaxManualRpm} RPM in {RazerEcProtocol.Blade16RpmStep} RPM steps (only Auto can stop fans).",
                "Range-Deny");
        }

        if (currentCpuTempC is >= OemThermalWatchdog.CpuAutoRevertThresholdC)
        {
            return new(false, op,
                $"Manual fan blocked because CPU temperature is {currentCpuTempC}°C (≥ {OemThermalWatchdog.CpuAutoRevertThresholdC}°C watchdog limit). Keep fans on Auto.",
                "ThermalSafety-Deny");
        }

        if (currentGpuTempC is >= OemThermalWatchdog.GpuAutoRevertThresholdC)
        {
            return new(false, op,
                $"Manual fan blocked because GPU temperature is {currentGpuTempC}°C (≥ {OemThermalWatchdog.GpuAutoRevertThresholdC}°C watchdog limit). Keep fans on Auto.",
                "ThermalSafety-Deny");
        }

        return new(true, op, $"Approved bounded manual fan target {requestedFanRpm.Value:N0} RPM (watchdog active).", "OemHid-Allow");
    }

    private static SafeCoreDecision ValidateOemPerfPreset(
        SafeOperationId op,
        SafeCoreContext ctx,
        RazerSafePerfPreset? preset)
    {
        SafeCoreDecision gate = ValidateOemGate(op, ctx, "Validated OEM performance preset.");
        if (!gate.Approved)
        {
            return gate;
        }

        if (ctx.HasActivePowerConflict)
        {
            return new(false, op,
                "Conflicting power/OEM controller detected. Relinquishing OEM preset write.",
                "Conflict-Deny");
        }

        if (preset is null || !Enum.IsDefined(preset.Value))
        {
            return new(false, op, "OEM preset is not on the safe allowlist (Silent, Balanced, Performance).", "Range-Deny");
        }

        if (preset.Value == RazerSafePerfPreset.Performance && ctx.PowerSource != PowerSourceKind.OemFullPower)
        {
            return new(false, op,
                $"OEM Performance preset requires a confirmed full-power adapter (current source: {ctx.PowerSource}).",
                "PowerSource-Deny");
        }

        return new(true, op, $"Approved safe OEM preset '{preset.Value}' (with Auto fan curve).", "OemHid-Allow");
    }

    private static SafeCoreDecision ValidateOemBatteryLimit(
        SafeOperationId op,
        SafeCoreContext ctx,
        int? percent)
    {
        SafeCoreDecision gate = ValidateOemGate(op, ctx, "Validated Battery Care charge limit.");
        if (!gate.Approved)
        {
            return gate;
        }

        if (percent is null or < RazerEcProtocol.BatteryCareMinPercent or > RazerEcProtocol.BatteryCareMaxPercent)
        {
            return new(false, op,
                $"Battery charge limit must be between {RazerEcProtocol.BatteryCareMinPercent}% and {RazerEcProtocol.BatteryCareMaxPercent}%.",
                "Range-Deny");
        }

        return new(true, op,
            percent.Value == 100
                ? "Approved disabling Battery Care charge limit (100%)."
                : $"Approved Battery Care charge limit {percent.Value}%.",
            "OemHid-Allow");
    }

    private static SafeCoreDecision ValidateOemKeyboardBrightness(
        SafeOperationId op,
        SafeCoreContext ctx,
        int? percent)
    {
        SafeCoreDecision gate = ValidateOemGate(op, ctx, "Validated keyboard backlight brightness.");
        if (!gate.Approved)
        {
            return gate;
        }

        if (percent is null or < 0 or > 100)
        {
            return new(false, op, "Keyboard brightness must be between 0% and 100%.", "Range-Deny");
        }

        return new(true, op, $"Approved keyboard backlight brightness {percent.Value}%.", "OemHid-Allow");
    }

    private static bool IsSafeLocalExePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) ||
            exePath.Length < 7 ||
            exePath.Length > 32767 ||
            !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Reject UNC paths (\\server\...), device paths (\\?\...), relative traversal, semicolons, or control chars.
        if (exePath.StartsWith(@"\\", StringComparison.Ordinal) ||
            exePath.Contains("..", StringComparison.Ordinal) ||
            exePath.Contains(';') ||
            exePath.Any(char.IsControl))
        {
            return false;
        }

        if (!char.IsLetter(exePath[0]) || exePath[1] != ':' || exePath[2] != '\\')
        {
            return false;
        }

        try
        {
            string full = Path.GetFullPath(exePath);
            return string.Equals(full, exePath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void RecordAudit(SafeCoreDecision decision)
    {
        if (decision.Operation == SafeOperationId.ReadTelemetry && decision.Approved)
        {
            return;
        }

        lock (_lock)
        {
            string entry = $"[{DateTimeOffset.UtcNow:HH:mm:ss}] {(decision.Approved ? "ALLOW" : "DENY ")} {decision.Operation} ({decision.PolicyRule}): {decision.Reason}";
            _auditLog.Add(entry);
            if (_auditLog.Count > 200)
            {
                _auditLog.RemoveAt(0);
            }
        }
    }
}
