using System.Text;

namespace PowerTray.Core;

public enum CableComparisonStage
{
    NotStarted,
    RunA1Settling,
    RunA1Capturing,
    WaitForCableB,
    RunBSettling,
    RunBCapturing,
    WaitForCableA2,
    RunA2Settling,
    RunA2Capturing,
    Completed,
    Interrupted,
    Cancelled,
}

public sealed record CableRunSample(
    DateTimeOffset TimestampUtc,
    long ConnectionGeneration,
    string? EcKind,
    int? EcClassWatts,
    byte? EcRawCode,
    double? SignedBatteryWatts,
    bool HasCapacityTrend,
    int? BatteryPercent,
    int? ChargeLimitPercent,
    string ProfileName,
    bool? DiscreteGpuAwake,
    bool? IsOnAcPower);

public sealed record CableRunSummary(
    string Label,
    bool Completed,
    bool Interrupted,
    string? InterruptReason,
    int ValidSampleCount,
    double DurationSeconds,
    Dictionary<string, int> ClassDistribution,
    int? DominantClassWatts,
    byte? DominantRawCode,
    int? StartBatteryPercent,
    int? EndBatteryPercent,
    double? MedianSignedBatteryWatts,
    bool HadCapacityTrend,
    int? ChargeLimitPercent,
    bool ProfileChanged,
    bool DiscreteGpuSeenAwake,
    double? ManualMeterContractWatts,
    double? ManualMeterLiveDrawWatts);

public sealed record CableComparisonReport(
    bool IsInconclusive,
    string Headline,
    string NextStep,
    bool MeterDiscrepancyFlagged,
    IReadOnlyList<string> Caveats,
    CableRunSummary RunA1,
    CableRunSummary RunB,
    CableRunSummary RunA2);

/// <summary>
/// Guided, read-only, in-memory A/B/A cable comparison session (Original A -> Known 5A B -> Original A).
/// Never changes power limits, charge caps, or firmware. Never counts cached timestamps as distinct samples.
/// </summary>
public sealed class CableComparisonSession
{
    public const int DefaultSettleSeconds = 15;
    public const int DefaultCaptureSeconds = 60;
    public const int MinimumFreshSamplesPerRun = 3;

    private readonly int _settleSeconds;
    private readonly int _captureSeconds;
    private readonly List<CableRunSample> _a1Samples = new();
    private readonly List<CableRunSample> _bSamples = new();
    private readonly List<CableRunSample> _a2Samples = new();
    private readonly HashSet<DateTimeOffset> _seenTimestamps = new();

    private DateTimeOffset _stageStartedUtc;
    private long _runConnectionGeneration;
    private bool _bReconnectObserved;
    private bool _a2ReconnectObserved;
    private bool _a1Interrupted;
    private bool _bInterrupted;
    private bool _a2Interrupted;
    private string? _a1InterruptReason;
    private string? _bInterruptReason;
    private string? _a2InterruptReason;

    private double? _a1MeterContractW;
    private double? _a1MeterLiveW;
    private double? _bMeterContractW;
    private double? _bMeterLiveW;
    private double? _a2MeterContractW;
    private double? _a2MeterLiveW;

    public CableComparisonStage Stage { get; private set; } = CableComparisonStage.NotStarted;
    public string ReadingSourceDescription { get; private set; } = "Power Tray EC class";
    public string ExpectedRatingLabel { get; private set; } = "100 W (20 V / 5 A)";
    public string OptionalChargerLabel { get; private set; } = "";
    public bool ChecklistConfirmed { get; private set; }

    public CableComparisonSession(int settleSeconds = DefaultSettleSeconds, int captureSeconds = DefaultCaptureSeconds)
    {
        _settleSeconds = Math.Max(0, settleSeconds);
        _captureSeconds = Math.Max(1, captureSeconds);
    }

    public void Start(
        string readingSourceDescription,
        string expectedRatingLabel,
        string optionalChargerLabel,
        bool checklistConfirmed,
        DateTimeOffset nowUtc,
        long currentConnectionGeneration)
    {
        Reset();
        ReadingSourceDescription = string.IsNullOrWhiteSpace(readingSourceDescription) ? "Power Tray EC class" : readingSourceDescription.Trim();
        ExpectedRatingLabel = string.IsNullOrWhiteSpace(expectedRatingLabel) ? "100 W (20 V / 5 A)" : expectedRatingLabel.Trim();
        OptionalChargerLabel = optionalChargerLabel?.Trim() ?? string.Empty;
        ChecklistConfirmed = checklistConfirmed;
        _stageStartedUtc = nowUtc;
        _runConnectionGeneration = currentConnectionGeneration;
        Stage = _settleSeconds == 0 ? CableComparisonStage.RunA1Capturing : CableComparisonStage.RunA1Settling;
    }

    public void ConfirmReconnected(DateTimeOffset nowUtc, long currentConnectionGeneration)
    {
        bool generationChanged = currentConnectionGeneration != _runConnectionGeneration;
        _seenTimestamps.Clear();
        _stageStartedUtc = nowUtc;
        _runConnectionGeneration = currentConnectionGeneration;

        if (Stage == CableComparisonStage.WaitForCableB)
        {
            _bReconnectObserved = generationChanged;
            Stage = _settleSeconds == 0 ? CableComparisonStage.RunBCapturing : CableComparisonStage.RunBSettling;
        }
        else if (Stage == CableComparisonStage.WaitForCableA2)
        {
            _a2ReconnectObserved = generationChanged;
            Stage = _settleSeconds == 0 ? CableComparisonStage.RunA2Capturing : CableComparisonStage.RunA2Settling;
        }
    }

    public void SetManualMeterReadings(string runLabel, double? contractWatts, double? liveDrawWatts)
    {
        switch (runLabel.ToUpperInvariant())
        {
            case "A1":
                _a1MeterContractW = contractWatts;
                _a1MeterLiveW = liveDrawWatts;
                break;
            case "B":
                _bMeterContractW = contractWatts;
                _bMeterLiveW = liveDrawWatts;
                break;
            case "A2":
                _a2MeterContractW = contractWatts;
                _a2MeterLiveW = liveDrawWatts;
                break;
        }
    }

    public void MarkInterrupted(string reason)
    {
        switch (Stage)
        {
            case CableComparisonStage.RunA1Settling or CableComparisonStage.RunA1Capturing:
                _a1Interrupted = true;
                _a1InterruptReason = reason;
                Stage = CableComparisonStage.Interrupted;
                break;
            case CableComparisonStage.RunBSettling or CableComparisonStage.RunBCapturing:
                _bInterrupted = true;
                _bInterruptReason = reason;
                Stage = CableComparisonStage.Interrupted;
                break;
            case CableComparisonStage.RunA2Settling or CableComparisonStage.RunA2Capturing:
                _a2Interrupted = true;
                _a2InterruptReason = reason;
                Stage = CableComparisonStage.Interrupted;
                break;
        }
    }

    public void RecordSample(CableRunSample sample, DateTimeOffset nowUtc, bool systemSuspended = false)
    {
        if (Stage is CableComparisonStage.NotStarted or CableComparisonStage.Completed or CableComparisonStage.Interrupted or CableComparisonStage.Cancelled or
            CableComparisonStage.WaitForCableB or CableComparisonStage.WaitForCableA2)
        {
            return;
        }

        if (systemSuspended)
        {
            MarkInterrupted("System slept during capture.");
            return;
        }

        if (sample.IsOnAcPower == false || sample.ConnectionGeneration != _runConnectionGeneration)
        {
            MarkInterrupted("Power source changed during capture.");
            return;
        }

        double elapsed = (nowUtc - _stageStartedUtc).TotalSeconds;

        // Advance settling -> capturing
        if (Stage == CableComparisonStage.RunA1Settling && elapsed >= _settleSeconds)
        {
            Stage = CableComparisonStage.RunA1Capturing;
            _stageStartedUtc = nowUtc;
            elapsed = 0;
        }
        else if (Stage == CableComparisonStage.RunBSettling && elapsed >= _settleSeconds)
        {
            Stage = CableComparisonStage.RunBCapturing;
            _stageStartedUtc = nowUtc;
            elapsed = 0;
        }
        else if (Stage == CableComparisonStage.RunA2Settling && elapsed >= _settleSeconds)
        {
            Stage = CableComparisonStage.RunA2Capturing;
            _stageStartedUtc = nowUtc;
            elapsed = 0;
        }

        if (Stage is CableComparisonStage.RunA1Capturing or CableComparisonStage.RunBCapturing or CableComparisonStage.RunA2Capturing)
        {
            // Never count repeated cached timestamps as independent measurements!
            if (_seenTimestamps.Add(sample.TimestampUtc))
            {
                if (Stage == CableComparisonStage.RunA1Capturing) _a1Samples.Add(sample);
                else if (Stage == CableComparisonStage.RunBCapturing) _bSamples.Add(sample);
                else if (Stage == CableComparisonStage.RunA2Capturing) _a2Samples.Add(sample);
            }

            if (elapsed >= _captureSeconds)
            {
                Stage = Stage switch
                {
                    CableComparisonStage.RunA1Capturing => CableComparisonStage.WaitForCableB,
                    CableComparisonStage.RunBCapturing => CableComparisonStage.WaitForCableA2,
                    CableComparisonStage.RunA2Capturing => CableComparisonStage.Completed,
                    _ => Stage,
                };
            }
        }
    }

    public void Cancel()
    {
        Reset();
        Stage = CableComparisonStage.Cancelled;
    }

    public void Reset()
    {
        _a1Samples.Clear();
        _bSamples.Clear();
        _a2Samples.Clear();
        _seenTimestamps.Clear();
        _a1Interrupted = false;
        _bInterrupted = false;
        _a2Interrupted = false;
        _bReconnectObserved = false;
        _a2ReconnectObserved = false;
        _a1InterruptReason = null;
        _bInterruptReason = null;
        _a2InterruptReason = null;
        _a1MeterContractW = null;
        _a1MeterLiveW = null;
        _bMeterContractW = null;
        _bMeterLiveW = null;
        _a2MeterContractW = null;
        _a2MeterLiveW = null;
        Stage = CableComparisonStage.NotStarted;
    }

    public CableComparisonReport BuildReport()
    {
        var rA1 = Summarize("A1 (Original)", _a1Samples, !_a1Interrupted && _a1Samples.Count > 0, _a1Interrupted, _a1InterruptReason, _a1MeterContractW, _a1MeterLiveW);
        var rB = Summarize("B (Known 5 A)", _bSamples, !_bInterrupted && _bSamples.Count > 0, _bInterrupted, _bInterruptReason, _bMeterContractW, _bMeterLiveW);
        var rA2 = Summarize("A2 (Original recheck)", _a2Samples, !_a2Interrupted && _a2Samples.Count > 0, _a2Interrupted, _a2InterruptReason, _a2MeterContractW, _a2MeterLiveW);

        var caveats = new List<string>();
        bool inconclusive = false;
        bool meterDiscrepancy = false;

        if (!ChecklistConfirmed)
        {
            inconclusive = true;
            caveats.Add("Pre-test setup checklist was not confirmed before starting the comparison.");
        }
        if ((_bSamples.Count > 0 && !_bReconnectObserved) || (_a2Samples.Count > 0 && !_a2ReconnectObserved))
        {
            inconclusive = true;
            caveats.Add("No cable disconnect/reconnect (power connection generation change) was observed between runs.");
        }

        foreach (CableRunSummary r in new[] { rA1, rB, rA2 })
        {
            if (r.Interrupted)
            {
                inconclusive = true;
                caveats.Add($"{r.Label} was interrupted: {r.InterruptReason ?? "source change/sleep"}");
            }
            if (r.ValidSampleCount < MinimumFreshSamplesPerRun)
            {
                inconclusive = true;
                caveats.Add($"{r.Label} has fewer than {MinimumFreshSamplesPerRun} distinct fresh observations ({r.ValidSampleCount}).");
            }
            if (r.ProfileChanged)
            {
                inconclusive = true;
                caveats.Add($"{r.Label} saw a profile change during capture.");
            }
            if (r.ChargeLimitPercent is < 100 && r.EndBatteryPercent.HasValue && r.EndBatteryPercent.Value >= r.ChargeLimitPercent.Value - 2)
            {
                caveats.Add($"{r.Label} was near the {r.ChargeLimitPercent.Value}% charge cap (battery current naturally drops near cap).");
            }
            if (r.ManualMeterContractWatts is >= 90 && r.DominantClassWatts is <= 65)
            {
                meterDiscrepancy = true;
                string raw = r.DominantRawCode.HasValue ? $"0x{r.DominantRawCode.Value:X2}" : "n/a";
                caveats.Add($"{r.Label} meter reports {r.ManualMeterContractWatts:F0} W contract while EC reported {r.DominantClassWatts} W class (raw code {raw}) — possible mapping or stale-data discrepancy.");
            }
        }

        if (rA1.DiscreteGpuSeenAwake != rB.DiscreteGpuSeenAwake || rB.DiscreteGpuSeenAwake != rA2.DiscreteGpuSeenAwake)
        {
            caveats.Add("Discrete GPU wake state differed across runs; battery charge rates are not directly comparable.");
        }

        int? w1 = rA1.DominantClassWatts;
        int? wB = rB.DominantClassWatts;
        int? w2 = rA2.DominantClassWatts;

        string headline;
        string nextStep;

        if (meterDiscrepancy)
        {
            headline = "Possible EC mapping or stale-data discrepancy detected.";
            nextStep = "Export the redacted summary (includes raw 0x078c code) and compare against your inline meter's negotiated contract.";
        }
        else if (inconclusive || !w1.HasValue || !wB.HasValue || !w2.HasValue)
        {
            inconclusive = true;
            headline = "Comparison inconclusive.";
            nextStep = "Repeat all three runs with the same light workload, below the charge cap, without sleeping or switching profiles.";
        }
        else if (w1 == 60 && wB == 100 && w2 == 60)
        {
            headline = "The reported class changed with the cable. Check the original cable and connectors.";
            nextStep = "Replace or test the original cable with a reputable e-marked 5 A (100 W/240 W) cable.";
        }
        else if (w1 == 60 && wB == 60 && w2 == 60)
        {
            headline = "All three runs reported a 60 W class.";
            nextStep = "Test a different known-good dedicated charger next, then another documented charging port, one variable at a time.";
        }
        else if (w1 == wB && wB == w2)
        {
            headline = $"All three runs reported the same {w1} W class.";
            nextStep = "Only battery charge rate may have varied — Power Tray does not assign cable cause from battery rate alone.";
        }
        else
        {
            inconclusive = true;
            headline = $"Mixed EC classes observed ({w1} / {wB} / {w2} W).";
            nextStep = "Re-test one variable at a time (cable, dedicated charger port, laptop port).";
        }

        return new CableComparisonReport(inconclusive, headline, nextStep, meterDiscrepancy, caveats, rA1, rB, rA2);
    }

    /// <summary>
    /// Exports a redacted, allowlisted plain-text summary suitable for troubleshooting.
    /// Excludes serial numbers, device IDs, usernames, process paths, and free-form notes.
    /// </summary>
    public string ExportRedactedSummary(string appVersion, string? userName = null, string? machineName = null)
    {
        CableComparisonReport report = BuildReport();
        var sb = new StringBuilder();
        sb.AppendLine($"Power Tray Cable Comparison Summary (A/B/A) — v{appVersion}");
        sb.AppendLine($"Result: {(report.IsInconclusive ? "Inconclusive" : "Completed")} — {report.Headline}");
        sb.AppendLine($"Next step: {report.NextStep}");
        sb.AppendLine($"Original reading source: {ReadingSourceDescription}");
        sb.AppendLine($"Expected rating: {ExpectedRatingLabel}");
        sb.AppendLine($"Checklist confirmed: {ChecklistConfirmed}");
        sb.AppendLine("Note: Windows does NOT identify cables directly; EC 0x078c is a firmware category, not a PD contract.");
        sb.AppendLine();

        foreach (CableRunSummary r in new[] { report.RunA1, report.RunB, report.RunA2 })
        {
            string classes = r.ClassDistribution.Count > 0
                ? string.Join(", ", r.ClassDistribution.Select(kv => $"{kv.Key}:{kv.Value}"))
                : "none";
            string rawHex = r.DominantRawCode.HasValue ? $"0x{r.DominantRawCode.Value:X2}" : "n/a";
            string medW = r.MedianSignedBatteryWatts.HasValue ? $"{r.MedianSignedBatteryWatts.Value:F1} W" : "n/a";
            string batRange = (r.StartBatteryPercent.HasValue && r.EndBatteryPercent.HasValue)
                ? $"{r.StartBatteryPercent}% -> {r.EndBatteryPercent}%"
                : "n/a";
            string meterC = r.ManualMeterContractWatts.HasValue ? $"{r.ManualMeterContractWatts.Value:F0} W" : "(blank)";
            string meterL = r.ManualMeterLiveDrawWatts.HasValue ? $"{r.ManualMeterLiveDrawWatts.Value:F1} W" : "(blank)";

            sb.AppendLine($"[{r.Label}] samples={r.ValidSampleCount} duration={r.DurationSeconds:F0}s interrupted={r.Interrupted}");
            sb.AppendLine($"  EC classes: {classes} | raw={rawHex} | battery={batRange} | median_rate={medW} | trend={r.HadCapacityTrend}");
            sb.AppendLine($"  cap={(r.ChargeLimitPercent.HasValue ? r.ChargeLimitPercent + "%" : "n/a")} | profile_changed={r.ProfileChanged} | dgpu_awake={r.DiscreteGpuSeenAwake}");
            sb.AppendLine($"  manual_meter_contract={meterC} | manual_meter_live={meterL}");
        }

        if (report.Caveats.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Caveats:");
            foreach (string c in report.Caveats) sb.AppendLine($"  - {c}");
        }

        return DiagnosticsRedactor.RedactText(sb.ToString(), userName ?? "", machineName ?? "");
    }

    private static CableRunSummary Summarize(
        string label,
        List<CableRunSample> samples,
        bool completed,
        bool interrupted,
        string? interruptReason,
        double? meterContractW,
        double? meterLiveW)
    {
        var dist = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var wattsCounts = new Dictionary<int, int>();
        var rawCounts = new Dictionary<byte, int>();

        foreach (CableRunSample s in samples)
        {
            string key = s.EcClassWatts.HasValue ? $"{s.EcKind ?? "unknown"} {s.EcClassWatts.Value}W" : (s.EcKind ?? "unknown");
            dist[key] = dist.GetValueOrDefault(key) + 1;
            if (s.EcClassWatts.HasValue) wattsCounts[s.EcClassWatts.Value] = wattsCounts.GetValueOrDefault(s.EcClassWatts.Value) + 1;
            if (s.EcRawCode.HasValue) rawCounts[s.EcRawCode.Value] = rawCounts.GetValueOrDefault(s.EcRawCode.Value) + 1;
        }

        // Require a strict winner (reject ties) and count ONLY distinct fresh observations with a known EC class (F19 / Probe 17).
        int knownClassCount = 0;
        foreach (int c in wattsCounts.Values) knownClassCount += c;
        int? domW = null;
        if (wattsCounts.Count > 0)
        {
            var ordered = wattsCounts.OrderByDescending(kv => kv.Value).ToList();
            if (ordered.Count == 1 || ordered[0].Value > ordered[1].Value)
            {
                domW = ordered[0].Key;
            }
        }
        byte? domRaw = rawCounts.Count > 0 ? rawCounts.OrderByDescending(kv => kv.Value).First().Key : null;
        double duration = samples.Count >= 2 ? (samples[^1].TimestampUtc - samples[0].TimestampUtc).TotalSeconds : 0;

        var rates = samples.Where(s => s.SignedBatteryWatts.HasValue).Select(s => s.SignedBatteryWatts!.Value).OrderBy(v => v).ToList();
        double? medianW = rates.Count == 0
            ? null
            : rates.Count % 2 == 1
                ? rates[rates.Count / 2]
                : (rates[(rates.Count / 2) - 1] + rates[rates.Count / 2]) / 2.0;

        int? startPct = samples.FirstOrDefault(s => s.BatteryPercent.HasValue)?.BatteryPercent;
        int? endPct = samples.LastOrDefault(s => s.BatteryPercent.HasValue)?.BatteryPercent;
        int? cap = samples.LastOrDefault(s => s.ChargeLimitPercent.HasValue)?.ChargeLimitPercent;
        bool profileChanged = samples.Select(s => s.ProfileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        bool dgpuAwake = samples.Any(s => s.DiscreteGpuAwake == true);
        bool hadTrend = samples.Any(s => s.HasCapacityTrend);

        return new CableRunSummary(
            label, completed, interrupted, interruptReason,
            knownClassCount, Math.Max(0, duration), dist, domW, domRaw,
            startPct, endPct, medianW, hadTrend, cap, profileChanged, dgpuAwake,
            meterContractW, meterLiveW);
    }
}
