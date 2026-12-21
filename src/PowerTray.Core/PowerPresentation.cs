namespace PowerTray.Core;

public enum BatteryFlowDirection
{
    Unavailable,
    Charging,
    Discharging,
    AtChargeLimit,
    NoNetChange,
    Uncertain,
}

public sealed record PowerEvidenceRow(
    string Label,
    string Value,
    string Detail);

/// <summary>
/// Tracks sustained mismatches between the user's expected adapter rating and the EC-reported
/// class across distinct fresh observations (>= 15s and >= 3 distinct timestamps).
/// Purely informational — never triggers notifications or changes power limits by itself.
/// </summary>
public sealed class PowerClassMismatchTracker
{
    public const int RequiredDistinctSamples = 3;
    public static readonly TimeSpan RequiredDuration = TimeSpan.FromSeconds(15);

    private readonly object _lock = new();
    private long _lastGeneration = -1;
    private DateTimeOffset? _firstMismatchUtc;
    private DateTimeOffset? _lastSampleUtc;
    private int _distinctCount;
    private string? _signature;

    public void Reset()
    {
        lock (_lock)
        {
            _lastGeneration = -1;
            _firstMismatchUtc = null;
            _lastSampleUtc = null;
            _distinctCount = 0;
            _signature = null;
        }
    }

    public bool RecordAndEvaluate(
        long connectionGeneration,
        DateTimeOffset sampleTimestampUtc,
        bool isMismatchNow,
        string? signature)
    {
        lock (_lock)
        {
            if (connectionGeneration != _lastGeneration || !isMismatchNow || string.IsNullOrWhiteSpace(signature))
            {
                _lastGeneration = connectionGeneration;
                _firstMismatchUtc = isMismatchNow ? sampleTimestampUtc : null;
                _lastSampleUtc = isMismatchNow ? sampleTimestampUtc : null;
                _distinctCount = isMismatchNow ? 1 : 0;
                _signature = isMismatchNow ? signature : null;
                return false;
            }

            if (!string.Equals(_signature, signature, StringComparison.Ordinal))
            {
                _signature = signature;
                _firstMismatchUtc = sampleTimestampUtc;
                _lastSampleUtc = sampleTimestampUtc;
                _distinctCount = 1;
                return false;
            }

            if (_lastSampleUtc.HasValue && sampleTimestampUtc > _lastSampleUtc.Value)
            {
                _lastSampleUtc = sampleTimestampUtc;
                _distinctCount++;
            }

            bool enoughTime = _firstMismatchUtc.HasValue &&
                              (sampleTimestampUtc - _firstMismatchUtc.Value) >= RequiredDuration;
            return _distinctCount >= RequiredDistinctSamples && enoughTime;
        }
    }
}

/// <summary>
/// Single shared, platform-neutral interpretation of power source, battery flow,
/// firmware EC class, expected adapter hints, staleness, and diagnostics ("Why this reading?").
/// Used identically across QuickFlyoutWindow, DashboardWindow, tray menu/tooltip, CLI, and exports.
/// </summary>
public sealed record PowerFlowBreakdown(
    string ConsumptionText,
    string InputText,
    string Tooltip);

public sealed record PowerPresentation(
    bool? IsOnAcPower,
    string SourceHeadline,
    string SourceDetail,
    string? EcKind,
    int? EcClassWatts,
    byte? EcRawCode,
    UserDeclaredAdapter ExpectedAdapter,
    BatteryFlowDirection FlowDirection,
    double? SignedBatteryWatts,
    string BatteryLabel,
    string BatteryRateText,
    int? BatteryPercent,
    int? ChargeLimitPercent,
    bool IsMismatchInformational,
    bool IsSustainedMismatch,
    bool IsStale,
    double? SampleAgeSeconds,
    string? FallbackReason,
    long ConnectionGeneration,
    double? PartialCpuPlusBatteryEstimateWatts,
    string? PartialEstimateNote,
    IReadOnlyList<PowerEvidenceRow> EvidenceRows,
    string RecommendedNextStep,
    string ConciseSourceBadge);

public static class PowerPresentationBuilder
{
    public static PowerPresentation Build(
        TelemetrySnapshot snap,
        AppConfig config,
        GovernorDecision? decision = null,
        DateTimeOffset? nowUtc = null,
        PowerClassMismatchTracker? mismatchTracker = null,
        bool ecSensorsEnabled = true)
    {
        DateTimeOffset referenceUtc = nowUtc ?? snap.CapturedAtUtc;
        BatterySnapshot bat = snap.Battery;
        ThermalFanSnapshot th = snap.Thermal;

        bool? onAc = bat.IsOnAcPower.IsAvailable ? bat.IsOnAcPower.Value : null;
        double? acAgeSec = bat.IsOnAcPower.IsAvailable
            ? Math.Max(0, (referenceUtc - bat.IsOnAcPower.TimestampUtc).TotalSeconds)
            : null;
        double? rateAgeSec = bat.SignedRateMw.IsAvailable
            ? Math.Max(0, (referenceUtc - bat.SignedRateMw.TimestampUtc).TotalSeconds)
            : null;
        double? ecAgeSec = th.EcChargerWatts.IsAvailable
            ? Math.Max(0, (referenceUtc - th.EcChargerWatts.TimestampUtc).TotalSeconds)
            : null;
        double? maxAge = acAgeSec ?? rateAgeSec;
        bool isStale = maxAge.HasValue && maxAge.Value > config.TelemetryStaleSeconds;

        string? ecKind = th.EcChargerKind;
        int? ecWatts = th.EcChargerWatts.IsAvailable ? th.EcChargerWatts.Value : null;
        byte? ecRaw = th.EcChargerRawCode;
        int? chargeCap = th.EcBatteryChargeLimitPercent is { IsAvailable: true } capM ? capM.Value : null;
        int? batPct = bat.ChargePercent.IsAvailable ? bat.ChargePercent.Value : null;

        // 1. Source headline (FIXED label: never swaps meaning with battery rate!)
        string sourceHeadline;
        string conciseBadge;
        if (onAc == false)
        {
            sourceHeadline = "On battery";
            conciseBadge = "Battery";
        }
        else if (onAc == true)
        {
            if (string.Equals(ecKind, "usb-c", StringComparison.OrdinalIgnoreCase))
            {
                sourceHeadline = "USB-C connected";
                conciseBadge = ecWatts.HasValue ? $"USB-C ({ecWatts.Value} W class)" : "USB-C";
            }
            else if (string.Equals(ecKind, "main", StringComparison.OrdinalIgnoreCase))
            {
                sourceHeadline = "AC adapter connected";
                conciseBadge = ecWatts.HasValue ? $"AC ({ecWatts.Value} W class)" : "AC";
            }
            else
            {
                sourceHeadline = "External power connected";
                conciseBadge = "AC (class unknown)";
            }
        }
        else
        {
            sourceHeadline = "Power source unknown";
            conciseBadge = "Source unknown";
        }

        // 2. Expected vs EC class mismatch (informational only; never proves cable identity or contract!)
        int? expectedWatts = config.DeclaredExternalAdapter switch
        {
            UserDeclaredAdapter.Oem330W => 330,
            UserDeclaredAdapter.UsbPd100W => 100,
            UserDeclaredAdapter.UsbPdLower => 60,
            _ => null,
        };

        bool isMismatch = onAc == true &&
                          expectedWatts.HasValue &&
                          ecWatts.HasValue &&
                          ((config.DeclaredExternalAdapter == UserDeclaredAdapter.UsbPd100W && ecWatts.Value <= 65) ||
                           (config.DeclaredExternalAdapter == UserDeclaredAdapter.Oem330W &&
                            (string.Equals(ecKind, "usb-c", StringComparison.OrdinalIgnoreCase) || ecWatts.Value < 180)));

        string? mismatchSig = isMismatch ? $"{config.DeclaredExternalAdapter}:{ecKind}:{ecWatts}:{ecRaw}" : null;
        DateTimeOffset ecStamp = th.EcChargerWatts.IsAvailable ? th.EcChargerWatts.TimestampUtc : snap.CapturedAtUtc;
        bool isSustainedMismatch = mismatchTracker is not null
            ? mismatchTracker.RecordAndEvaluate(snap.ConnectionGeneration, ecStamp, isMismatch, mismatchSig)
            : false;

        // 3. Secondary EC source detail (never claims decoded PD contract or measured input!)
        string? fallbackReason = null;
        string sourceDetail;
        if (onAc == false)
        {
            sourceDetail = "No external charger connected";
        }
        else if (!ecSensorsEnabled)
        {
            sourceDetail = "Firmware class unavailable (EC sensors paused)";
            fallbackReason = "Read-only EC sensors are turned off in Settings.";
        }
        else if (isMismatch && expectedWatts.HasValue && ecWatts.HasValue)
        {
            sourceDetail = $"Expected {expectedWatts.Value} W · Firmware reports {ecWatts.Value} W class";
            if (isSustainedMismatch)
            {
                sourceDetail += " (sustained)";
            }
        }
        else if (ecWatts.HasValue)
        {
            sourceDetail = $"Firmware reports {ecWatts.Value} W class" + (ecRaw.HasValue ? $" (0x{ecRaw.Value:X2})" : "");
        }
        else if (ecRaw.HasValue && string.Equals(ecKind, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            sourceDetail = $"Unrecognized firmware code 0x{ecRaw.Value:X2}";
            fallbackReason = "EC returned an unmapped charger table code; treating conservatively.";
        }
        else
        {
            sourceDetail = "Firmware class unavailable";
            fallbackReason = "No readable EC charger category available on this device.";
        }

        // 4. Battery flow direction (FIXED separate row — NEVER mixed with charger input!)
        BatteryFlowDirection flow;
        string batteryLabel;
        string batteryRateText;
        double? signedW = bat.SignedRateMw.IsAvailable ? Math.Round(bat.SignedRateMw.Value / 1000.0, 2) : null;

        bool questionablePositiveOnLimitedAc =
            onAc == true &&
            !bat.HasCapacityTrend &&
            ecWatts is <= 65 &&
            bat.SignedRateMw is { IsAvailable: true, Value: > 10_000 };

        double deadbandW = onAc == true ? 0.2 : 0.05;
        if (isStale)
        {
            flow = BatteryFlowDirection.Unavailable;
            batteryLabel = "Battery reading stale";
            batteryRateText = "—";
        }
        else if (!bat.SignedRateMw.IsAvailable || bat.IsRelativeUnits)
        {
            flow = BatteryFlowDirection.Unavailable;
            batteryLabel = bat.IsRelativeUnits ? "Battery rate (relative units)" : "Battery rate unavailable";
            batteryRateText = "—";
        }
        else if (questionablePositiveOnLimitedAc)
        {
            flow = BatteryFlowDirection.Uncertain;
            batteryLabel = "Direction uncertain";
            batteryRateText = "—";
        }
        else if (signedW!.Value > deadbandW)
        {
            flow = BatteryFlowDirection.Charging;
            batteryLabel = "Battery charging";
            batteryRateText = $"+{signedW.Value:F1} W";
        }
        else if (signedW.Value < -deadbandW)
        {
            flow = BatteryFlowDirection.Discharging;
            batteryLabel = onAc == true ? "Battery draining on AC" : "Battery discharging";
            batteryRateText = $"{signedW.Value:F1} W";
        }
        else
        {
            bool corroboratedAtLimit =
                onAc == true &&
                chargeCap.HasValue &&
                chargeCap.Value < 100 &&
                batPct.HasValue &&
                batPct.Value >= chargeCap.Value - 2 &&
                bat.HasCapacityTrend;

            if (corroboratedAtLimit)
            {
                flow = BatteryFlowDirection.AtChargeLimit;
                batteryLabel = $"At charge limit ({chargeCap!.Value}%)";
            }
            else
            {
                flow = BatteryFlowDirection.NoNetChange;
                batteryLabel = "No net change";
            }
            batteryRateText = "0.0 W";
        }

        // 5. Partial estimate strictly for diagnostics (NEVER primary "W in" or "verified min")
        double? cpuPkgW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;
        double? partialEst = null;
        string? partialNote = null;
        if (onAc == true && !isStale && cpuPkgW.HasValue && flow != BatteryFlowDirection.Uncertain && flow != BatteryFlowDirection.Discharging)
        {
            partialEst = CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(cpuPkgW.Value, signedW, onAc);
            if (partialEst.HasValue)
            {
                string cpuAgeText = $"{Math.Max(0, (referenceUtc - snap.CpuPower.PackageWatts.TimestampUtc).TotalSeconds):F0}s";
                string batAgeText = rateAgeSec.HasValue ? $"{rateAgeSec.Value:F0}s" : "n/a";
                partialNote = $"Partial estimate from CPU and battery (CPU age {cpuAgeText}, battery age {batAgeText}; excludes display, RAM, SSD, fans, dGPU, and conversion losses — NOT measured wall input).";
            }
        }

        // 6. Evidence rows for "Why this reading?"
        var rows = new List<PowerEvidenceRow>
        {
            new("Windows AC state", onAc.HasValue ? (onAc.Value ? "Online (AC)" : "Offline (Battery)") : "Unavailable",
                acAgeSec.HasValue ? $"{bat.IsOnAcPower.Source} · {acAgeSec.Value:F0}s old" : "Unavailable"),
            new("EC charger class (0x078c)",
                ecWatts.HasValue ? $"{ecKind} {ecWatts.Value} W class" : (ecRaw.HasValue ? $"{ecKind} (unmapped)" : "Unavailable"),
                ecRaw.HasValue
                    ? $"Raw code 0x{ecRaw.Value:X2} · firmware category, not PD contract"
                    : (ecSensorsEnabled ? "No readable EC response" : "Read-only EC sensors disabled")),
            new("Active PD contract (V × A)", "Unavailable",
                "Windows does not expose negotiated USB-PD voltage/current here; use a USB-C inline meter to confirm."),
            new("Measured wall input", "Unavailable",
                "No external meter connected."),
            new("Battery net flow",
                batteryRateText == "—" ? batteryLabel : $"{batteryRateText} ({batteryLabel})",
                bat.HasCapacityTrend ? "Direction checked with mWh capacity trend" : "Single-sample reading (waiting for mWh trend)"),
            new("Expected adapter (user hint)",
                FormatExpectedAdapterLabel(config.DeclaredExternalAdapter),
                "Saved preference only; cannot override fresh limited USB-C EC evidence."),
            new("Battery Care limit",
                chargeCap.HasValue ? (chargeCap.Value == 100 ? "Off (100%)" : $"{chargeCap.Value}% cap") : "Unavailable",
                "0x0792 read-only firmware setting"),
        };

        if (partialEst.HasValue && partialNote is not null)
        {
            rows.Add(new PowerEvidenceRow("Partial estimate from CPU and battery", $"{partialEst.Value:F1} W", partialNote));
        }

        if (decision is not null)
        {
            rows.Add(new PowerEvidenceRow("Governor classification", decision.ClassifiedSource.ToString(), decision.Headline));
        }

        string nextStep = BuildNextStep(onAc, ecWatts, isMismatch, isSustainedMismatch, flow, ecSensorsEnabled, isStale);

        return new PowerPresentation(
            IsOnAcPower: onAc,
            SourceHeadline: sourceHeadline,
            SourceDetail: sourceDetail,
            EcKind: ecKind,
            EcClassWatts: ecWatts,
            EcRawCode: ecRaw,
            ExpectedAdapter: config.DeclaredExternalAdapter,
            FlowDirection: flow,
            SignedBatteryWatts: signedW,
            BatteryLabel: batteryLabel,
            BatteryRateText: batteryRateText,
            BatteryPercent: batPct,
            ChargeLimitPercent: chargeCap,
            IsMismatchInformational: isMismatch,
            IsSustainedMismatch: isSustainedMismatch,
            IsStale: isStale,
            SampleAgeSeconds: maxAge,
            FallbackReason: fallbackReason,
            ConnectionGeneration: snap.ConnectionGeneration,
            PartialCpuPlusBatteryEstimateWatts: partialEst,
            PartialEstimateNote: partialNote,
            EvidenceRows: rows,
            RecommendedNextStep: nextStep,
            ConciseSourceBadge: conciseBadge);
    }

    public static PowerFlowBreakdown BuildFlowBreakdown(PowerPresentation pp, TelemetrySnapshot snap)
    {
        double? cpuW = snap.CpuPower.PackageWatts.IsAvailable ? snap.CpuPower.PackageWatts.Value : null;
        GpuAdapterInfo? dgpu = snap.Gpus.FirstOrDefault(g => g.IsDiscrete);
        double? gpuW = dgpu switch
        {
            null => null,
            { PowerWatts: double pw } => pw,
            { PowerState: GpuPowerState.SleepingD3 } => 0.0,
            _ => null,
        };

        double? measuredComputeW = (cpuW.HasValue || gpuW.HasValue)
            ? (cpuW ?? 0.0) + (gpuW ?? 0.0)
            : null;

        string tooltip =
            "Use = measured RAPL CPU package" + (gpuW.HasValue ? " + D0-only NVML dGPU" : "") +
            " (or battery discharge when unplugged). In = Use + battery charge rate on AC.\n" +
            "Excludes display, RAM, SSD, fans, and adapter conversion losses — actual wall draw on AC is higher than the ≥ lower bound.";

        string useText;
        string inText;

        if (pp.IsOnAcPower == false)
        {
            inText = "In: 0.0 W";
            if (pp.SignedBatteryWatts.HasValue && !pp.IsStale)
            {
                useText = $"Use: {Math.Abs(pp.SignedBatteryWatts.Value):F1} W";
            }
            else if (measuredComputeW.HasValue)
            {
                useText = $"Use: ≥{measuredComputeW.Value:F1} W";
            }
            else
            {
                useText = "Use: —";
            }
        }
        else if (pp.IsOnAcPower == true)
        {
            if (pp.IsStale || pp.FlowDirection == BatteryFlowDirection.Uncertain)
            {
                useText = measuredComputeW.HasValue ? $"Use: ≥{measuredComputeW.Value:F1} W" : "Use: —";
                inText = "In: —";
            }
            else if (pp.FlowDirection == BatteryFlowDirection.Discharging && pp.SignedBatteryWatts.HasValue)
            {
                double minUse = Math.Max(measuredComputeW ?? 0.0, Math.Abs(pp.SignedBatteryWatts.Value));
                useText = minUse > 0 ? $"Use: ≥{minUse:F1} W" : "Use: —";
                inText = pp.EcClassWatts.HasValue ? $"In: <Use ({pp.EcClassWatts.Value}W class)" : "In: <Use";
            }
            else
            {
                double batIn = Math.Max(0.0, pp.SignedBatteryWatts ?? 0.0);
                if (measuredComputeW.HasValue)
                {
                    double comp = Math.Round(measuredComputeW.Value, 1);
                    double minIn = Math.Round(comp + batIn, 1);
                    useText = $"Use: ≥{comp:F1} W";
                    inText = $"In: ≥{minIn:F1} W";
                }
                else if (batIn > 0.2)
                {
                    useText = "Use: —";
                    inText = $"In: ≥{batIn:F1} W";
                }
                else
                {
                    useText = "Use: —";
                    inText = pp.EcClassWatts.HasValue ? $"In: {pp.EcClassWatts.Value}W class" : "In: AC online";
                }
            }
        }
        else
        {
            useText = measuredComputeW.HasValue ? $"Use: ≥{measuredComputeW.Value:F1} W" : "Use: —";
            inText = "In: —";
        }

        return new PowerFlowBreakdown(useText, inText, tooltip);
    }

    public static string FormatExpectedAdapterLabel(UserDeclaredAdapter adapter) => adapter switch
    {
        UserDeclaredAdapter.AutoUnknown => "Auto detect",
        UserDeclaredAdapter.UsbPd100W => "100 W USB-C",
        UserDeclaredAdapter.UsbPdLower => "Under 100 W USB-C",
        UserDeclaredAdapter.Oem330W => "Full-power OEM adapter",
        _ => adapter.ToString(),
    };

    private static string BuildNextStep(
        bool? onAc,
        int? ecWatts,
        bool isMismatch,
        bool isSustainedMismatch,
        BatteryFlowDirection flow,
        bool ecSensorsEnabled,
        bool isStale)
    {
        if (isStale)
        {
            return "Wait for fresh telemetry before making power or cable conclusions.";
        }
        if (flow == BatteryFlowDirection.Discharging && onAc == true)
        {
            return "System demand exceeds charger delivery. Switch to Portable/Eco or connect the 330 W adapter for heavy GPU loads.";
        }
        if (isSustainedMismatch || (isMismatch && ecWatts is <= 65))
        {
            return "Run Compare cables (A/B/A) with a known 5 A (100 W/240 W) cable on a dedicated 20 V/5 A port, one variable at a time.";
        }
        if (flow == BatteryFlowDirection.Uncertain)
        {
            return "Keep plugged in for a few seconds so physical mWh capacity change confirms direction.";
        }
        if (!ecSensorsEnabled && onAc == true)
        {
            return "Enable read-only EC sensors in Settings if you want to inspect the 0x078c charger category.";
        }
        if (ecWatts is <= 65 && onAc == true)
        {
            return "A 60 W class alone does not identify a bad cable. Check charger port rating, then run Compare cables (A/B/A).";
        }
        return "No action needed. Firmware class, battery flow, and active PD contract are separate measurements.";
    }
}
