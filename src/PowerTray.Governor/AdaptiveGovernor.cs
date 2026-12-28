using PowerTray.Core;

namespace PowerTray.Governor;

/// <summary>Signed, time-weighted battery flow. Positive discharge in this class means energy leaving the pack.</summary>
public sealed class DrainMonitor
{
    private readonly Queue<(DateTimeOffset Time, double Drain)> _samples = new();
    private readonly Queue<(DateTimeOffset Time, double Drain, uint? Capacity)> _energy = new();
    private DateTimeOffset _lastChange;

    // A majority filter by itself misses a short workload recurring every few polls.
    // Integrate signed power across a full minute and require repeated loss in both
    // halves. Falling capacity independently covers meters stuck at zero.
    private double SustainedLoss(DateTimeOffset time, double drain, uint? capacity)
    {
        _energy.Enqueue((time, drain, capacity));
        // At 15 s idle polling, three bursts spaced three samples apart can span
        // more than 75 s. Retain nine intervals when sparse, bounded even after gaps.
        while (_energy.Count > 600 || (_energy.Count > 10 && (time - _energy.Peek().Time).TotalSeconds > 75) ||
            (time - _energy.Peek().Time).TotalSeconds > 180)
            _energy.Dequeue();
        var first = _energy.Peek();
        double duration = (time - first.Time).TotalSeconds;
        if (duration < 60) return 0;
        var prev = first;
        double integrated = 0;
        int drops = 0, deficits = 0;
        bool earlyDrop = false, lateDrop = false, earlyDrain = false, lateDrain = false;
        foreach (var point in _energy)
        {
            double dt = (point.Time - prev.Time).TotalSeconds;
            integrated += dt * (prev.Drain + point.Drain) / 2;
            bool early = (point.Time - first.Time).TotalSeconds <= duration / 2;
            if (point.Drain >= 1)
            {
                deficits++;
                earlyDrain |= early;
                lateDrain |= !early;
            }
            if (point.Capacity < prev.Capacity)
            {
                drops++;
                earlyDrop |= early;
                lateDrop |= !early;
            }
            prev = point;
        }
        double fromRates = deficits >= 3 && earlyDrain && lateDrain ? integrated / duration : 0;
        if (drops >= 3 && earlyDrop && lateDrop && first.Capacity is uint start && capacity is uint end)
            return Math.Max(fromRates, ((double)start - end) * 3.6 / duration);
        return fromRates;
    }
    private int _step;

    public void Reset()
    {
        _samples.Clear();
        _energy.Clear();
        _step = 0;
        _lastChange = DateTimeOffset.MinValue;
    }

    public (double AverageDischargeWatts, bool HasSufficientWindow, int RecommendedConstraintStep) RecordAndEvaluate(
        DateTimeOffset nowUtc, BatterySnapshot battery, AppConfig config)
    {
        var freshness = TimeSpan.FromSeconds(config.TelemetryStaleSeconds);
        if (battery.IsOnAcPower is { IsAvailable: true, Value: false })
        {
            Reset();
            return (0, false, 0);
        }

        var rate = battery.SignedRateMw;
        if (!battery.IsOnAcPower.IsFresh(nowUtc, freshness) || !battery.IsBatteryPresent ||
            battery.IsRelativeUnits || !rate.IsFresh(nowUtc, freshness))
        {
            // A missing rate is neither recovery nor additional evidence of discharge.
            _samples.Clear();
            _energy.Clear();
            return (0, false, _step);
        }

        int cadence = Math.Max(config.ActivePollIntervalSeconds,
            Math.Max(config.BackgroundPollIntervalSeconds, config.IdlePollIntervalSeconds));
        var time = rate.TimestampUtc;
        if (_samples.Count > 0)
        {
            var previous = _samples.Last().Time;
            if (time == previous) return (0, false, _step);
            if (time < previous) Reset();
            else if ((time - previous).TotalSeconds > Math.Max(config.DrainAverageWindowSeconds, 2 * cadence + 5))
            {
                _samples.Clear();
                _energy.Clear();
            }
        }

        if (battery.DirectionUncertain) return (0, false, _step);
        double drain = -(double)rate.Value / 1000;
        double sustained = SustainedLoss(time, drain,
            battery.CurrentCapacityMwh.IsFresh(nowUtc, freshness) ? battery.CurrentCapacityMwh.Value : null);
        _samples.Enqueue((time, drain));
        // Keep three observations even at 15 s idle cadence with scheduling jitter.
        while (_samples.Count > 3 && ((time - _samples.Peek().Time).TotalSeconds > config.DrainAverageWindowSeconds ||
            _samples.Count > 600)) _samples.Dequeue();

        double span = (time - _samples.Peek().Time).TotalSeconds;
        if (_samples.Count < 3 || span < Math.Min(15, config.DrainAverageWindowSeconds * 0.6))
            return (0, false, _step);

        double total = 0;
        var last = _samples.Peek();
        foreach (var sample in _samples)
        {
            total += (sample.Time - last.Time).TotalSeconds * (last.Drain + sample.Drain) / 2;
            last = sample;
        }

        double mean = total / span;
        // Default entry bands: 2, 3.5, 5 and 10 W. A single large spike cannot advance a band.
        double scale = config.DrainConstrainWatts / 8.0;
        double[] up = { 0, 2 * scale, 3.5 * scale, 5 * scale, 10 * scale };
        double[] down = { 0, 1 * scale, 2.5 * scale, 4 * scale, 8 * scale };
        int requested = 4;
        while (requested > 0 && (mean < up[requested] ||
            _samples.Count(s => s.Drain >= up[requested]) * 2 <= _samples.Count))
            requested--;

        // Severe sustained drain immediately disables boost. Otherwise adjust one band at a time.
        // Neutral recovery must remain available once a sustained load ends.
        if (sustained >= up[1] && (mean > 0 || _samples.All(s => s.Drain == 0) &&
            battery.CurrentCapacityMwh.IsAvailable && _energy.Any(p => p.Time >= _samples.Peek().Time &&
                p.Capacity > battery.CurrentCapacityMwh.Value)))
        {
            mean = Math.Max(mean, sustained);
            while (requested < 4 && sustained >= up[requested + 1]) requested++;
        }
        if ((battery.IsCritical || battery.ChargePercent is { IsAvailable: true, Value: <= 5 }) &&
            mean >= 1 && _samples.Count(s => s.Drain >= 1) * 2 > _samples.Count)
            requested = 4;

        int next = _step;
        if (requested == 4) next = 4;
        else if ((time - _lastChange).TotalSeconds >= 15)
        {
            if (requested > _step) next++;
            else if (_step > 0 && mean < down[_step] &&
                _samples.Count(s => s.Drain < down[_step]) * 2 > _samples.Count) next--;
        }
        if (next != _step)
        {
            _step = next;
            _lastChange = time;
        }
        return (mean, true, _step);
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
    private readonly ChargeDiagnostics _charge = new();
    private volatile ChargeReport _charging = ChargeReport.Empty;
    public ChargeReport Charging => _charging;
    private readonly DrainMonitor _drainMonitor = new();

    private DateTimeOffset _lastAppliedUtc = DateTimeOffset.MinValue;
    private ProfileId? _lastAppliedProfile;
    private int _lastAppliedConstraintStep;
    private (long Generation, PowerSourceKind Source)? _connection;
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
            _charge.Reset();
            _charging = ChargeReport.Empty;
            _drainMonitor.Reset();
            _lastAppliedUtc = DateTimeOffset.MinValue;
            _connection = null;
            _lastAppliedProfile = null;
            _lastAppliedDcProfile = null;
            _lastAppliedConstraintStep = 0;
            _lastAppliedStrategy = null;
            _lastEvaluatedOnBattery = false;
            _aiActiveSinceUtc = DateTimeOffset.MinValue;
            _aiEndedUtc = DateTimeOffset.MinValue;
            _aiConfirmed = false;
            _heavyActiveSinceUtc = DateTimeOffset.MinValue;
            _heavyEndedUtc = DateTimeOffset.MinValue;
            _heavyConfirmed = false;
        }
    }

    private ProfileId? _lastAppliedDcProfile;
    private bool _lastEvaluatedOnBattery;

    /// <summary>
    /// Records that a policy was actually applied and verified by SafeExecutor.
    /// Keeping this separate from Evaluate() guarantees failed/skipped evaluations are always retried.
    /// Captures the effective DC slot policy so AC &lt;-&gt; Battery transitions detect DC policy changes (F13 / Probe 08).
    /// </summary>
    public void MarkApplied(
        ProfileId profile,
        int constraintStep,
        DateTimeOffset appliedAtUtc,
        PowerControlStrategy? strategy = null,
        ProfileId? appliedDcProfile = null)
    {
        lock (_lock)
        {
            _lastAppliedProfile = profile;
            _lastAppliedConstraintStep = Math.Max(0, constraintStep);
            _lastAppliedUtc = appliedAtUtc;
            _lastAppliedStrategy = strategy;
            ProfilePolicy eff = constraintStep > 0
                ? ProfileCatalog.ApplyDrainConstraint(ProfileCatalog.Get(profile), constraintStep)
                : ProfileCatalog.Get(profile);
            _lastAppliedDcProfile = appliedDcProfile ?? ProfileCatalog.ResolveDcPolicy(eff, _lastEvaluatedOnBattery).Id;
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

            if (declaredAdapter == UserDeclaredAdapter.UsbPdLower) return PowerSourceKind.UsbPdLowPower;
            if (hasFreshEcWatts)
            {
                int watts = thermal.EcChargerWatts.Value;
                if (watts is > 0 and <= 65)
                    return PowerSourceKind.UsbPdLowPower;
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
                    if (declaredAdapter == UserDeclaredAdapter.UsbPd100W)
                    {
                        return PowerSourceKind.UsbPdLimited;
                    }
                    return PowerSourceKind.OemFullPower;
                }
                // An observed lower or unrecognized rating takes precedence over a saved high-power hint.
                return declaredAdapter == UserDeclaredAdapter.UsbPd100W
                    ? PowerSourceKind.UsbPdLimited : PowerSourceKind.ExternalPowerUnknown;
            }
            else if (hasStaleEcWatts || string.Equals(thermal.EcChargerKind, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                // Stale or unmapped EC charger reading must NEVER unlock OemFullPower (F10).
                if (declaredAdapter == UserDeclaredAdapter.UsbPd100W)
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
                UserDeclaredAdapter.UsbPdLower => PowerSourceKind.UsbPdLowPower,
                UserDeclaredAdapter.Oem330W => PowerSourceKind.ExternalPowerUnknown,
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
            _charging = _charge.Observe(snapshot, config);
            var reasons = new List<string>();
            var warnings = new List<string>();

            if (snapshot.SystemSuspended)
            {
                _drainMonitor.Reset();
                _connection = null;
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

            TimeSpan chargerMaxAge = TimeSpan.FromSeconds(Math.Max(config.TelemetryStaleSeconds, (config.IdlePollIntervalSeconds * 2) + 15));
            PowerSourceKind source = ClassifyPowerSource(
                snapshot.Battery,
                config.DeclaredExternalAdapter,
                false,
                snapshot.Thermal,
                snapshot.CapturedAtUtc,
                chargerMaxAge);

            bool connectionGenChanged = _connection.HasValue && _connection.Value.Generation != snapshot.ConnectionGeneration;
            bool newConnection = _connection != (snapshot.ConnectionGeneration, source);
            // Reset drain history whenever the physical connection generation changes (unplug/replug) so
            // old step-4 restrictions never leak onto a fresh USB-C PD connection of the same class (F15 / Probe 09),
            // while still preserving history across transient status noise / unknown EC on the SAME connection.
            if (connectionGenChanged || source is PowerSourceKind.Battery or PowerSourceKind.OemFullPower or PowerSourceKind.UsbPdLowPower)
            {
                _drainMonitor.Reset();
                _connection = (snapshot.ConnectionGeneration, source);
            }
            else if (source == PowerSourceKind.UsbPdLimited)
            {
                _connection = (snapshot.ConnectionGeneration, source);
            }
            var (avgDrainW, hasDrainWindow, drainStep) =
                source is PowerSourceKind.UsbPdLimited or PowerSourceKind.ExternalPowerUnknown or PowerSourceKind.Unknown
                    ? _drainMonitor.RecordAndEvaluate(snapshot.CapturedAtUtc, snapshot.Battery, config)
                    : (0.0, false, 0);

            reasons.Add(FormatSourceReason(source, config.DeclaredExternalAdapter, snapshot.Thermal));
            if (hasDrainWindow)
                reasons.Add($"Recent net battery flow: {-avgDrainW:+0.0;-0.0;0.0} W.");
            if (drainStep > 0)
            {
                warnings.Add(hasDrainWindow && avgDrainW > 0
                    ? $"Recent average drain {avgDrainW:F1} W on AC. Efficiency step {drainStep}/4."
                    : $"Efficiency step {drainStep}/4. Waiting for sustained recovery.");
            }
            else if (hasDrainWindow && avgDrainW >= config.DrainInvestigateWatts)
                warnings.Add($"Watching battery drain of {avgDrainW:F1} W on AC.");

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
                    else
                    {
                        if (gpu.ActiveVramProcesses is { Count: > 0 })
                            reasons.Add($"Reported GPU memory allocations: {string.Join(", ", gpu.ActiveVramProcesses)}.");
                        reasons.Add(gpu.UtilizationPercent.HasValue
                            ? $"{gpu.Name} is awake (D0) at low activity."
                            : $"{gpu.Name} is awake (D0). Live utilization unavailable.");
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
                targetReason = $"Running on battery. Using {targetProfile}.";
                basePolicy = ProfileCatalog.Get(targetProfile);
            }
            else if (source != PowerSourceKind.OemFullPower &&
                     source != PowerSourceKind.Battery &&
                     !basePolicy.AllowOnLimitedExternal)
            {
                warnings.Add($"{basePolicy.DisplayName} requires a confirmed full-power OEM AC adapter; using the limited-power fallback.");
                targetProfile = source == PowerSourceKind.UsbPdLowPower ? ProfileId.Eco : config.LimitedExternalProfile;
                targetReason = $"Limited power. Using {targetProfile} until full OEM power returns.";
                basePolicy = ProfileCatalog.Get(targetProfile);
            }

            if (targetProfile == ProfileId.Eco) drainStep = 0;
            ProfilePolicy effective = drainStep > 0
                ? ProfileCatalog.ApplyDrainConstraint(basePolicy, drainStep)
                : basePolicy;

            bool onBatteryNow = source == PowerSourceKind.Battery;
            _lastEvaluatedOnBattery = onBatteryNow;
            ProfilePolicy desiredDcPolicy = ProfileCatalog.ResolveDcPolicy(effective, onBatteryNow);

            reasons.Insert(0, targetReason);

            bool dwellElapsed = _lastAppliedProfile is null ||
                                (snapshot.CapturedAtUtc - _lastAppliedUtc) >= TimeSpan.FromSeconds(config.MinimumProfileDwellSeconds);

            // Mandatory power-source safety downgrades (e.g. Performance -> Portable when charger becomes limited/unknown
            // or unplugging to Battery) must NEVER be deferred by the 30 s dwell timer (F10).
            bool mandatorySafetyDowngrade = _lastAppliedProfile.HasValue &&
                IsPolicyDisallowedForSource(ProfileCatalog.Get(_lastAppliedProfile.Value), source);

            bool strategyChanged = _lastAppliedStrategy.HasValue && _lastAppliedStrategy.Value != config.PowerStrategy;
            // Detect DC slot policy transitions (e.g. pinned Balanced AC [DC=Portable] -> Battery [DC=Balanced]) (F13 / Probe 08).
            bool dcPolicyChanged = _lastAppliedDcProfile.HasValue && _lastAppliedDcProfile.Value != desiredDcPolicy.Id;
            bool sameProfileDcChanged = _lastAppliedProfile == targetProfile && dcPolicyChanged;
            bool sourceTransition = newConnection && source is (PowerSourceKind.UsbPdLowPower
                or PowerSourceKind.UsbPdLimited or PowerSourceKind.OemFullPower);

            // BalancedWithOverlay only applies AC/DC overlay modes and cannot tune CPU boost steps 1..4 individually (F13).
            bool effectiveStepChanged = config.PowerStrategy == PowerControlStrategy.BalancedWithOverlay
                ? (_lastAppliedProfile.HasValue &&
                   ProfileCatalog.ApplyDrainConstraint(ProfileCatalog.Get(_lastAppliedProfile.Value), _lastAppliedConstraintStep).OverlayMode != effective.OverlayMode)
                : drainStep != _lastAppliedConstraintStep;

            bool urgentConstraint = effectiveStepChanged || sourceTransition ||
                mandatorySafetyDowngrade || strategyChanged || sameProfileDcChanged;
            bool changed = _lastAppliedProfile != targetProfile || effectiveStepChanged || strategyChanged || dcPolicyChanged;
            bool shouldApply = allowAutomaticChanges && changed && (urgentConstraint || dwellElapsed || config.ManualPinnedProfile.HasValue);

            GovernorState state = drainStep > 0
                ? GovernorState.PowerConstrained
                : targetProfile switch
                {
                    ProfileId.Eco => GovernorState.Eco,
                    ProfileId.Portable => GovernorState.Portable,
                    ProfileId.Balanced => GovernorState.Balanced,
                    ProfileId.Performance => GovernorState.Performance,
                    _ => GovernorState.Portable,
                };

            bool verified = !changed && _lastAppliedProfile.HasValue;
            string? supplyWarning = null;
            if ((Charging.LossWatts != null || snapshot.Battery.IsCritical) &&
                verified && drainStep == 4 && hasDrainWindow && avgDrainW >= 1 &&
                config.PowerStrategy == PowerControlStrategy.DuplicatedScheme &&
                snapshot.CapturedAtUtc - _lastAppliedUtc >= TimeSpan.FromSeconds(config.DrainAverageWindowSeconds))
            {
                double? cpuPkgW = snapshot.CpuPower.PackageWatts.IsAvailable ? snapshot.CpuPower.PackageWatts.Value : null;
                GpuAdapterInfo? discreteGpu = snapshot.Gpus.FirstOrDefault(g => g.IsDiscrete);
                bool dgpuAwake = discreteGpu is not null &&
                    discreteGpu.PowerState != GpuPowerState.SleepingD3 &&
                    discreteGpu.PowerState != GpuPowerState.Unknown;
                double? dgpuW = discreteGpu switch
                {
                    null => 0.0,
                    { PowerState: GpuPowerState.SleepingD3 } => 0.0,
                    { PowerWatts: double pw } => pw,
                    _ => null,
                };

                if (source == PowerSourceKind.UsbPdLimited &&
                    avgDrainW >= 20.0 && Charging.LossWatts is double measured && measured >= 20 &&
                    snapshot.Thermal.EcChargerWatts.IsFresh(snapshot.CapturedAtUtc, chargerMaxAge) &&
                    snapshot.Thermal.EcChargerWatts.Value == 100 &&
                    snapshot.CpuPower.PackageWatts.IsFresh(snapshot.CapturedAtUtc, TimeSpan.FromSeconds(config.TelemetryStaleSeconds)) &&
                    cpuPkgW is double cw &&
                    dgpuW is double gw &&
                    cw >= 0 && gw >= 0 && (cw + gw) <= 30.0)
                {
                    string awakeNote = dgpuAwake ? " (dGPU awake)" : string.Empty;
                    supplyWarning =
                        $"Possible USB-C PD low-input latch: losing {measured:F1} W. CPU + dGPU sample {cw + gw:F1} W{awakeNote}. Try the other USB-C port, sleep ~60 s and wake, or unplug the wall charger for 15 s. Input power is unmeasured.";
                }
                else
                {
                    string awakeNote = dgpuAwake ? " Discrete GPU is awake." : string.Empty;
                    supplyWarning =
                        $"Recent drain {avgDrainW:F1} W on AC with boost disabled.{awakeNote} Check USB-C power delivery or use the OEM supply.";
                }
            }
            if (supplyWarning is not null) warnings.Insert(0, supplyWarning);
            string headline = supplyWarning ?? (!verified
                ? $"{effective.DisplayName} {(allowAutomaticChanges ? "pending verification" : "suggested")}." +
                    (_lastAppliedProfile.HasValue ? $" Last verified: {_lastAppliedProfile}." : "")
                : drainStep > 0
                    ? $"{effective.DisplayName} verified · step {drainStep}/4 · target boost policy {effective.BoostPolicyPercent}."
                    : $"{effective.DisplayName} active — {targetReason}");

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
                warnings)
            {
                VerifiedProfile = _lastAppliedProfile,
                TargetVerified = verified,
                SupplyWarning = supplyWarning
            };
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

        if (source == PowerSourceKind.UsbPdLowPower)
        {
            reason = "Low-power USB-C supply. Eco disables CPU boost.";
            return ProfileId.Eco;
        }

        if (source == PowerSourceKind.UsbPdLimited)
        {
            reason = "USB-C productivity with adaptive battery protection.";
            return config.LimitedExternalProfile;
        }

        if (source == PowerSourceKind.OemFullPower)
        {
            if (config.AutoDetectAiWorkloads && aiConfirmed)
            {
                reason = "Active AI compute workload confirmed on full OEM AC power.";
                return ProfileId.Performance;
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
        PowerSourceKind.UsbPdLowPower => declared == UserDeclaredAdapter.UsbPdLower
            ? "Low-power USB-C selected."
            : $"Firmware reports {thermal.EcChargerWatts.Value} W USB-C class.",
        PowerSourceKind.UsbPdLimited => thermal.EcChargerWatts.IsAvailable && thermal.EcChargerKind == "usb-c"
            ? $"Firmware reports {thermal.EcChargerWatts.Value} W USB-C class."
            : "Limited external USB-C supply detected.",
        PowerSourceKind.OemFullPower => declared == UserDeclaredAdapter.AutoUnknown && thermal.EcChargerWatts.IsAvailable
            ? $"Firmware reports {thermal.EcChargerWatts.Value} W main adapter class."
            : "Full-power OEM adapter confirmed.",
        PowerSourceKind.ExternalPowerInsufficient => "Connected external charger is unable to keep up with current draw.",
        PowerSourceKind.ExternalPowerUnknown => "Windows reports AC power, but charger rating could not be read. Treating conservatively.",
        PowerSourceKind.Transitioning => "Power source is transitioning; holding conservative limits.",
        _ => "Power source status is unavailable; holding conservative limits.",
    };
}
