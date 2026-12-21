using PowerTray.Core;

namespace PowerTray.Governor;

/// <summary>
/// Deterministic moving-average battery discharge detector with asymmetric hysteresis.
/// Escalates promptly on sustained drain while plugged in; de-escalates only after drain clearly subsides.
/// Clears state on battery transitions or clock regressions, and guards against overflow/missing rates.
/// </summary>
public sealed class DrainMonitor
{
    private readonly Queue<(DateTimeOffset TimestampUtc, double DischargeWatts)> _samples = new();
    private DateTimeOffset _lastSampleUtc = DateTimeOffset.MinValue;
    private int _currentStep;

    public void Reset()
    {
        _samples.Clear();
        _lastSampleUtc = DateTimeOffset.MinValue;
        _currentStep = 0;
    }

    public (double AverageDischargeWatts, bool HasSufficientWindow, int RecommendedConstraintStep) RecordAndEvaluate(
        DateTimeOffset nowUtc,
        BatterySnapshot battery,
        AppConfig config)
    {
        // Guard against backward clock jumps (e.g., NTP adjustment).
        if (_lastSampleUtc != DateTimeOffset.MinValue && nowUtc < _lastSampleUtc)
        {
            Reset();
        }
        _lastSampleUtc = nowUtc;

        // Clear AC-drain history whenever we are NOT confirmed on AC power (e.g., unplugged).
        if (!battery.IsOnAcPower.IsAvailable || !battery.IsOnAcPower.Value)
        {
            _samples.Clear();
            _currentStep = 0;
            return (0.0, false, 0);
        }

        TimeSpan configuredWindow = TimeSpan.FromSeconds(config.DrainAverageWindowSeconds);
        int cadence = Math.Max(config.ActivePollIntervalSeconds, Math.Max(config.BackgroundPollIntervalSeconds, config.IdlePollIntervalSeconds));
        TimeSpan slowCadenceWindow = TimeSpan.FromSeconds(Math.Max(config.DrainAverageWindowSeconds, cadence * 2 + 10));
        while (_samples.Count > 0)
        {
            TimeSpan age = nowUtc - _samples.Peek().TimestampUtc;
            TimeSpan effectiveLimit = _samples.Count > 2 ? configuredWindow : slowCadenceWindow;
            if (age <= effectiveLimit)
            {
                break;
            }
            _samples.Dequeue();
        }

        if (battery.IsRelativeUnits || !battery.SignedRateMw.IsAvailable)
        {
            return (0.0, false, _currentStep);
        }

        long rateMw = battery.SignedRateMw.Value;
        // Guard against long.MinValue overflow in Math.Abs.
        double dischargeWatts = rateMw < 0
            ? (rateMw == long.MinValue ? 1000.0 : Math.Abs(rateMw) / 1000.0)
            : 0.0;

        _samples.Enqueue((nowUtc, dischargeWatts));

        if (_samples.Count < 3)
        {
            return (dischargeWatts, false, _currentStep);
        }

        double avg = _samples.Average(s => s.DischargeWatts);
        TimeSpan span = nowUtc - _samples.Peek().TimestampUtc;
        bool hasWindow = span >= TimeSpan.FromSeconds(Math.Min(15, config.DrainAverageWindowSeconds * 0.6));

        if (!hasWindow)
        {
            return (avg, false, _currentStep);
        }

        // Asymmetric hysteresis thresholds prevent oscillation around 8W or 12W.
        double step1Up = config.DrainConstrainWatts;
        double step2Up = config.DrainConstrainWatts * 1.5;
        double step2Down = config.DrainConstrainWatts * 0.85;
        double step1Down = Math.Min(config.DrainInvestigateWatts, config.DrainConstrainWatts * 0.5);

        if (_currentStep == 0)
        {
            if (avg >= step2Up) _currentStep = 2;
            else if (avg >= step1Up) _currentStep = 1;
        }
        else if (_currentStep == 1)
        {
            if (avg >= step2Up) _currentStep = 2;
            else if (avg < step1Down) _currentStep = 0;
        }
        else // _currentStep == 2
        {
            if (avg < step1Down) _currentStep = 0;
            else if (avg < step2Down) _currentStep = 1;
        }

        return (avg, true, _currentStep);
    }
}

/// <summary>
/// Deterministic, thread-safe, explainable policy governor.
/// Operates strictly on discrete Level 1 Windows policy tiers (no wattage stepping, no hardware hacks).
/// Callers must call MarkApplied(...) ONLY after SafeExecutor confirms a policy actually succeeded.
/// </summary>
public sealed class AdaptiveGovernor
{
    private readonly object _lock = new();
    private readonly DrainMonitor _drainMonitor = new();

    private DateTimeOffset _lastAppliedUtc = DateTimeOffset.MinValue;
    private ProfileId? _lastAppliedProfile;
    private int _lastAppliedConstraintStep;
    private PowerControlStrategy? _lastAppliedStrategy;

    private DateTimeOffset _aiActiveSinceUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _aiEndedUtc = DateTimeOffset.MinValue;
    private bool _aiConfirmed;

    private DateTimeOffset _heavyActiveSinceUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _heavyEndedUtc = DateTimeOffset.MinValue;
    private bool _heavyConfirmed;

    public void Reset()
    {
        lock (_lock)
        {
            _drainMonitor.Reset();
            _lastAppliedUtc = DateTimeOffset.MinValue;
            _lastAppliedProfile = null;
            _lastAppliedConstraintStep = 0;
            _lastAppliedStrategy = null;
            _aiActiveSinceUtc = DateTimeOffset.MinValue;
            _aiEndedUtc = DateTimeOffset.MinValue;
            _aiConfirmed = false;
            _heavyActiveSinceUtc = DateTimeOffset.MinValue;
            _heavyEndedUtc = DateTimeOffset.MinValue;
            _heavyConfirmed = false;
        }
    }

    /// <summary>
    /// Records that a policy was actually applied and verified by SafeExecutor.
    /// Keeping this separate from Evaluate() guarantees failed/skipped evaluations are always retried.
    /// </summary>
    public void MarkApplied(ProfileId profile, int constraintStep, DateTimeOffset appliedAtUtc, PowerControlStrategy? strategy = null)
    {
        lock (_lock)
        {
            _lastAppliedProfile = profile;
            _lastAppliedConstraintStep = Math.Max(0, constraintStep);
            _lastAppliedUtc = appliedAtUtc;
            _lastAppliedStrategy = strategy;
        }
    }

    public static PowerSourceKind ClassifyPowerSource(
        BatterySnapshot battery,
        UserDeclaredAdapter declaredAdapter,
        bool sustainedAcDischarge,
        ThermalFanSnapshot? thermal = null,
        DateTimeOffset? nowUtc = null,
        TimeSpan? maxChargerAge = null)
    {
        if (!battery.IsOnAcPower.IsAvailable)
        {
            return PowerSourceKind.Unknown;
        }

        if (!battery.IsOnAcPower.Value)
        {
            return PowerSourceKind.Battery;
        }

        if (sustainedAcDischarge)
        {
            return PowerSourceKind.ExternalPowerInsufficient;
        }

        // Fresh EC observation takes precedence over a higher user adapter declaration:
        // a saved Oem330W preference must NEVER unlock full-power behavior when firmware reports
        // limited USB-C, an unmapped/unknown charger code, or a stale/expired EC reading (F10).
        if (thermal is not null)
        {
            DateTimeOffset referenceNow = nowUtc ?? battery.IsOnAcPower.TimestampUtc;
            TimeSpan effectiveMaxAge = maxChargerAge ?? TimeSpan.FromSeconds(45);
            bool hasFreshEcWatts = thermal.EcChargerWatts.IsAvailable &&
                thermal.EcChargerWatts.IsFresh(referenceNow, effectiveMaxAge);
            bool hasStaleEcWatts = thermal.EcChargerWatts.IsAvailable && !hasFreshEcWatts;

            if (hasFreshEcWatts)
            {
                int watts = thermal.EcChargerWatts.Value;
                if (string.Equals(thermal.EcChargerKind, "usb-c", StringComparison.OrdinalIgnoreCase) ||
                    watts <= 110)
                {
                    return PowerSourceKind.UsbPdLimited;
                }

                if (string.Equals(thermal.EcChargerKind, "unknown", StringComparison.OrdinalIgnoreCase))
                {
                    return PowerSourceKind.ExternalPowerUnknown;
                }

                if (string.Equals(thermal.EcChargerKind, "main", StringComparison.OrdinalIgnoreCase) &&
                    watts >= 180)
                {
                    // Allow a LOWER conservative user declaration to narrow down main adapter safely.
                    if (declaredAdapter is UserDeclaredAdapter.UsbPd100W or UserDeclaredAdapter.UsbPdLower)
                    {
                        return PowerSourceKind.UsbPdLimited;
                    }
                    return PowerSourceKind.OemFullPower;
                }
                // An observed lower or unrecognized rating takes precedence over a saved high-power hint.
                return declaredAdapter is UserDeclaredAdapter.UsbPd100W or UserDeclaredAdapter.UsbPdLower
                    ? PowerSourceKind.UsbPdLimited : PowerSourceKind.ExternalPowerUnknown;
            }
            else if (hasStaleEcWatts || string.Equals(thermal.EcChargerKind, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                // Stale or unmapped EC charger reading must NEVER unlock OemFullPower (F10).
                if (declaredAdapter is UserDeclaredAdapter.UsbPd100W or UserDeclaredAdapter.UsbPdLower)
                {
                    return PowerSourceKind.UsbPdLimited;
                }
                return PowerSourceKind.ExternalPowerUnknown;
            }
        }

        // Fallback when no EC charger reading is available (non-Razer PCs or read-only EC paused).
        if (declaredAdapter != UserDeclaredAdapter.AutoUnknown)
        {
            return declaredAdapter switch
            {
                UserDeclaredAdapter.UsbPd100W => PowerSourceKind.UsbPdLimited,
                UserDeclaredAdapter.UsbPdLower => PowerSourceKind.UsbPdLimited,
                UserDeclaredAdapter.Oem330W => PowerSourceKind.OemFullPower,
                _ => PowerSourceKind.ExternalPowerUnknown,
            };
        }

        return PowerSourceKind.ExternalPowerUnknown;
    }

    public GovernorDecision Evaluate(
        TelemetrySnapshot snapshot,
        AppConfig config,
        bool fingerprintValid,
        bool hasConflict,
        IReadOnlyList<string>? blockingConflictNames = null)
    {
        lock (_lock)
        {
            var reasons = new List<string>();
            var warnings = new List<string>();

            if (snapshot.SystemSuspended)
            {
                ProfileId holdProfile = _lastAppliedProfile ?? config.LimitedExternalProfile;
                return new GovernorDecision(
                    snapshot.CapturedAtUtc,
                    GovernorState.Suspended,
                    holdProfile,
                    ProfileCatalog.Get(holdProfile),
                    snapshot.DetectedPowerSource,
                    0,
                    false,
                    "System is sleeping — monitoring paused.",
                    new[] { "Modern Standby / sleep event received." },
                    warnings);
            }

            var (avgDrainW, hasDrainWindow, drainStep) = _drainMonitor.RecordAndEvaluate(snapshot.CapturedAtUtc, snapshot.Battery, config);
            TimeSpan chargerMaxAge = TimeSpan.FromSeconds(Math.Max(config.TelemetryStaleSeconds, (config.IdlePollIntervalSeconds * 2) + 15));
            PowerSourceKind source = ClassifyPowerSource(
                snapshot.Battery,
                config.DeclaredExternalAdapter,
                hasDrainWindow && drainStep > 0,
                snapshot.Thermal,
                snapshot.CapturedAtUtc,
                chargerMaxAge);

            reasons.Add(FormatSourceReason(source, config.DeclaredExternalAdapter, snapshot.Thermal));

            if (hasDrainWindow && drainStep > 0)
            {
                warnings.Add($"Battery is discharging at ~{avgDrainW:F1} W while plugged in. Applying conservative Windows efficiency policy (step {drainStep}).");
            }
            else if (hasDrainWindow && avgDrainW >= config.DrainInvestigateWatts)
            {
                warnings.Add($"Mild battery drain detected (~{avgDrainW:F1} W average) while plugged in. Watching closely.");
            }

            foreach (GpuAdapterInfo gpu in snapshot.Gpus.Where(g => g.IsDiscrete))
            {
                if (gpu.HasAttachedDisplay)
                {
                    warnings.Add($"External display is connected to {gpu.Name}, which prevents the dGPU from entering sleep.");
                }
                else if (gpu.PowerState == GpuPowerState.AwakeD0Active)
                {
                    string detail = gpu.UtilizationPercent.HasValue
                        ? $" ({gpu.UtilizationPercent.Value:F0}%{(gpu.DedicatedVramUsedMb.HasValue ? ", " + GpuActivityClassifier.FormatVramCompact(gpu.DedicatedVramUsedMb.Value, gpu.DedicatedVramTotalMb) : "")})"
                        : "";
                    reasons.Add($"{gpu.Name} is active (D0){detail}.");
                }
                else if (gpu.PowerState == GpuPowerState.AwakeD0Idle)
                {
                    if (snapshot.HasActiveAiWorkload || snapshot.HasActiveHeavyWorkload)
                    {
                        reasons.Add($"{gpu.Name} is awake (D0) while an AI or heavy workload is running.");
                    }
                    else if (!gpu.UtilizationPercent.HasValue)
                {
                    reasons.Add($"{gpu.Name} is awake. Compute activity is unconfirmed without live counters.");
                }
                else if (gpu.ActiveVramProcesses is { Count: > 0 })
                    {
                        warnings.Add($"{gpu.Name} is awake (D0) — held by {string.Join(", ", gpu.ActiveVramProcesses)}. Assign everyday apps to Power saving in GPU & Apps.");
                    }
                    else
                    {
                        warnings.Add($"{gpu.Name} is awake (D0) with no detected AI/3D workload. Set browsers/agents to Power saving in Windows Graphics Settings.");
                    }
                }
            }

            UpdateWorkloadHysteresis(snapshot.HasActiveAiWorkload, snapshot.CapturedAtUtc, ref _aiActiveSinceUtc, ref _aiEndedUtc, ref _aiConfirmed);
            UpdateWorkloadHysteresis(snapshot.HasActiveHeavyWorkload, snapshot.CapturedAtUtc, ref _heavyActiveSinceUtc, ref _heavyEndedUtc, ref _heavyConfirmed);

            // Level 0 read-only monitoring: explain what WOULD be chosen, never apply.
            if (config.AccessLevel != AccessLevel.Level1WindowsSafe)
            {
                ProfileId suggested = ResolveDesiredProfile(config, source, _aiConfirmed, _heavyConfirmed, out string pickReason);
                reasons.Insert(0, pickReason);
                return new GovernorDecision(
                    snapshot.CapturedAtUtc,
                    GovernorState.ReadOnly,
                    suggested,
                    ProfileCatalog.Get(suggested),
                    source,
                    drainStep,
                    false,
                    "Monitoring only (Level 0) — no Windows settings are being changed.",
                    reasons,
                    warnings);
            }

            if (!fingerprintValid)
            {
                warnings.Add("Hardware/BIOS fingerprint changed. Paused automatic changes until reviewed.");
                return new GovernorDecision(
                    snapshot.CapturedAtUtc,
                    GovernorState.ReadOnly,
                    ProfileId.Portable,
                    ProfileCatalog.Get(ProfileId.Portable),
                    source,
                    drainStep,
                    false,
                    "Paused — hardware fingerprint changed.",
                    reasons,
                    warnings);
            }

            if (hasConflict)
            {
                string who = blockingConflictNames is { Count: > 0 }
                    ? string.Join(", ", blockingConflictNames)
                    : "another power controller";
                warnings.Add($"Conflicting active controller detected ({who}). Close it to let Power Tray switch modes.");
                return new GovernorDecision(
                    snapshot.CapturedAtUtc,
                    GovernorState.ReadOnly,
                    ProfileId.Balanced,
                    ProfileCatalog.Get(ProfileId.Balanced),
                    source,
                    drainStep,
                    false,
                    $"Paused — {who} is running.",
                    reasons,
                    warnings);
            }

            bool batteryFresh = snapshot.Battery.IsOnAcPower.IsFresh(snapshot.CapturedAtUtc, TimeSpan.FromSeconds(config.TelemetryStaleSeconds));
            if (!batteryFresh && !config.ManualPinnedProfile.HasValue)
            {
                warnings.Add("Power-source telemetry is stale or unavailable; holding current settings safely.");
                ProfileId holdProfile = _lastAppliedProfile ?? config.UnknownExternalProfile;
                return new GovernorDecision(
                    snapshot.CapturedAtUtc,
                    GovernorState.ReadOnly,
                    holdProfile,
                    ProfileCatalog.Get(holdProfile),
                    source,
                    0,
                    false,
                    "Paused — waiting for fresh power telemetry.",
                    reasons,
                    warnings);
            }

            bool allowAutomaticChanges = config.AdaptiveEnabled || config.ManualPinnedProfile.HasValue;
            ProfileId targetProfile;
            string targetReason;

            if (config.ManualPinnedProfile.HasValue)
            {
                targetProfile = config.ManualPinnedProfile.Value;
                targetReason = $"User pinned {ProfileCatalog.Get(targetProfile).DisplayName} manually.";
            }
            else if (!config.AdaptiveEnabled)
            {
                targetProfile = _lastAppliedProfile ?? (source == PowerSourceKind.Battery ? config.BatteryProfile : config.UnknownExternalProfile);
                targetReason = _lastAppliedProfile.HasValue
                    ? "Adaptive switching is off; retaining your selected profile."
                    : "Adaptive switching is off; pick a mode or enable Adaptive to apply a policy.";
            }
            else
            {
                targetProfile = ResolveDesiredProfile(config, source, _aiConfirmed, _heavyConfirmed, out targetReason);
            }

            // Default-deny safety clamp: high-power policies ONLY permitted on confirmed OemFullPower.
            ProfilePolicy basePolicy = ProfileCatalog.Get(targetProfile);
            if (source == PowerSourceKind.Battery && !basePolicy.AllowOnBattery)
            {
                warnings.Add($"{basePolicy.DisplayName} is not allowed on battery; falling back to {ProfileCatalog.Get(config.BatteryProfile).DisplayName}.");
                targetProfile = config.BatteryProfile;
                basePolicy = ProfileCatalog.Get(targetProfile);
            }
            else if (source != PowerSourceKind.OemFullPower &&
                     source != PowerSourceKind.Battery &&
                     !basePolicy.AllowOnLimitedExternal)
            {
                warnings.Add($"{basePolicy.DisplayName} requires a confirmed full-power OEM AC adapter; keeping {ProfileCatalog.Get(config.LimitedExternalProfile).DisplayName}.");
                targetProfile = config.LimitedExternalProfile;
                basePolicy = ProfileCatalog.Get(targetProfile);
            }

            ProfilePolicy effective = drainStep > 0
                ? ProfileCatalog.ApplyDrainConstraint(basePolicy, drainStep)
                : basePolicy;

            reasons.Insert(0, targetReason);

            bool dwellElapsed = _lastAppliedProfile is null ||
                                (snapshot.CapturedAtUtc - _lastAppliedUtc) >= TimeSpan.FromSeconds(config.MinimumProfileDwellSeconds);

            // Mandatory power-source safety downgrades (e.g. Performance -> Portable when charger becomes limited/unknown
            // or unplugging to Battery) must NEVER be deferred by the 30 s dwell timer (F10).
            bool mandatorySafetyDowngrade = _lastAppliedProfile.HasValue &&
                IsPolicyDisallowedForSource(ProfileCatalog.Get(_lastAppliedProfile.Value), source);

            bool strategyChanged = _lastAppliedStrategy.HasValue && _lastAppliedStrategy.Value != config.PowerStrategy;
            bool urgentConstraint = drainStep > _lastAppliedConstraintStep || mandatorySafetyDowngrade || strategyChanged;
            bool changed = _lastAppliedProfile != targetProfile || drainStep != _lastAppliedConstraintStep || strategyChanged;
            bool shouldApply = allowAutomaticChanges && changed && (urgentConstraint || dwellElapsed || config.ManualPinnedProfile.HasValue);

            GovernorState state = drainStep > 0
                ? GovernorState.PowerConstrained
                : targetProfile switch
                {
                    ProfileId.Eco => GovernorState.Eco,
                    ProfileId.Portable => GovernorState.Portable,
                    ProfileId.Balanced => GovernorState.Balanced,
                    ProfileId.Compute => GovernorState.Compute,
                    ProfileId.Performance => GovernorState.Performance,
                    _ => GovernorState.Portable,
                };

            string headline = drainStep > 0
                ? $"{effective.DisplayName} (Constrained) — curbing CPU boost to reduce battery drain."
                : !allowAutomaticChanges && !_lastAppliedProfile.HasValue
                    ? $"Ready (suggested: {effective.DisplayName}) — pick a mode or enable Adaptive."
                    : $"{effective.DisplayName} active — {targetReason}";

            return new GovernorDecision(
                snapshot.CapturedAtUtc,
                state,
                targetProfile,
                effective,
                source,
                drainStep,
                shouldApply,
                headline,
                reasons,
                warnings);
        }
    }

    private static bool IsPolicyDisallowedForSource(ProfilePolicy policy, PowerSourceKind source)
    {
        if (source == PowerSourceKind.Battery && !policy.AllowOnBattery)
        {
            return true;
        }

        if (source != PowerSourceKind.OemFullPower &&
            source != PowerSourceKind.Battery &&
            !policy.AllowOnLimitedExternal)
        {
            return true;
        }

        if (source is PowerSourceKind.Unknown or PowerSourceKind.Transitioning &&
            (!policy.AllowOnBattery || !policy.AllowOnLimitedExternal))
        {
            return true;
        }

        return false;
    }

    private static void UpdateWorkloadHysteresis(
        bool isActiveNow,
        DateTimeOffset nowUtc,
        ref DateTimeOffset activeSinceUtc,
        ref DateTimeOffset endedUtc,
        ref bool confirmed)
    {
        if (isActiveNow)
        {
            endedUtc = DateTimeOffset.MinValue;
            if (activeSinceUtc == DateTimeOffset.MinValue)
            {
                activeSinceUtc = nowUtc;
            }
            if ((nowUtc - activeSinceUtc) >= TimeSpan.FromSeconds(5))
            {
                confirmed = true;
            }
        }
        else
        {
            activeSinceUtc = DateTimeOffset.MinValue;
            if (confirmed)
            {
                if (endedUtc == DateTimeOffset.MinValue)
                {
                    endedUtc = nowUtc;
                }
                if ((nowUtc - endedUtc) >= TimeSpan.FromSeconds(60))
                {
                    confirmed = false;
                }
            }
        }
    }

    private static ProfileId ResolveDesiredProfile(
        AppConfig config,
        PowerSourceKind source,
        bool aiConfirmed,
        bool heavyGraphicsConfirmed,
        out string reason)
    {
        if (source == PowerSourceKind.Battery)
        {
            reason = "Selected battery profile because the laptop is unplugged.";
            return config.BatteryProfile;
        }

        if (source == PowerSourceKind.ExternalPowerInsufficient)
        {
            reason = "Sustained battery drain detected while plugged in; applying Portable conservative policy.";
            return ProfileId.Portable;
        }

        if (source == PowerSourceKind.UsbPdLimited)
        {
            reason = "100W USB-C Power Delivery profile active to stay cool and minimize battery drain.";
            return config.LimitedExternalProfile;
        }

        if (source == PowerSourceKind.OemFullPower)
        {
            if (config.AutoDetectAiWorkloads && aiConfirmed)
            {
                reason = "Active AI compute workload confirmed on full OEM AC power.";
                return ProfileId.Compute;
            }

            if (config.AutoPerformanceForGames && heavyGraphicsConfirmed)
            {
                reason = "Active heavy graphics workload confirmed on full OEM AC power.";
                return ProfileId.Performance;
            }

            reason = "Full-power OEM AC adapter active with light/productivity workload.";
            return config.FullPowerProfile;
        }

        // Default-safe fallback for ExternalPowerUnknown, Unknown, and Transitioning.
        reason = $"Power source is {source}; applying conservative Portable policy.";
        return config.UnknownExternalProfile;
    }

    private static string FormatSourceReason(PowerSourceKind source, UserDeclaredAdapter declared, ThermalFanSnapshot thermal) => source switch
    {
        PowerSourceKind.Battery => "Running on battery power.",
        PowerSourceKind.UsbPdLimited => thermal.EcChargerWatts.IsAvailable
            ? $"Firmware reports {thermal.EcChargerWatts.Value} W USB-C class (conservative Portable policy)."
            : "Limited external USB-C adapter profile active to stay cool and minimize battery drain.",
        PowerSourceKind.OemFullPower => declared == UserDeclaredAdapter.AutoUnknown && thermal.EcChargerWatts.IsAvailable
            ? $"Firmware reports {thermal.EcChargerWatts.Value} W main adapter class."
            : "Full-power OEM AC adapter policy active.",
        PowerSourceKind.ExternalPowerInsufficient => "Connected external charger is unable to keep up with current draw.",
        PowerSourceKind.ExternalPowerUnknown => "Windows reports AC power, but charger rating could not be read. Treating conservatively.",
        PowerSourceKind.Transitioning => "Power source is transitioning; holding conservative limits.",
        _ => "Power source status is unavailable; holding conservative limits.",
    };
}
