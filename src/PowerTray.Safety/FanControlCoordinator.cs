using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Safety;

public enum FanControlState
{
    NoManualRequest,
    Applying,
    ManualConfirmed,
    ReturningToAuto,
    RecoveryPending,
    AutoConfirmed,
}

public enum FanRecoveryOwnership
{
    None,
    LocalLiveSession,
    MatchedPersistedObligation,
    ForeignOrMissingIdentity,
}

public sealed record FanControlStatus(
    FanControlState State,
    int? RequestedRpm,
    int? ConfirmedRpm,
    int? MeasuredFan1Rpm,
    int? MeasuredFan2Rpm,
    DateTimeOffset? LastFreshSampleUtc,
    string? Reason,
    string? LastError,
    DateTimeOffset? LastAutoAttemptUtc,
    DateTimeOffset? NextRetryUtc,
    int ConsecutiveAutoFailures)
{
    public bool CurveActive { get; init; }
    public FanRecoveryOwnership RecoveryOwnership { get; init; } = FanRecoveryOwnership.None;
    public bool IsQuarantinedForeignObligation =>
        State == FanControlState.RecoveryPending &&
        RecoveryOwnership == FanRecoveryOwnership.ForeignOrMissingIdentity;

    public bool NeedsSupervision => !IsQuarantinedForeignObligation && State is
        FanControlState.Applying or
        FanControlState.ManualConfirmed or
        FanControlState.ReturningToAuto or
        FanControlState.RecoveryPending;

    public bool NeedsRecoveryAction => State is
        FanControlState.ReturningToAuto or
        FanControlState.RecoveryPending;

    public bool BlocksManualRequests => State is
        FanControlState.Applying or
        FanControlState.ReturningToAuto or
        FanControlState.RecoveryPending;

    public string BadgeText => State switch
    {
        FanControlState.RecoveryPending when IsQuarantinedForeignObligation => "Foreign fan record quarantined",
        FanControlState.RecoveryPending => "Fan Auto unconfirmed — Retry",
        FanControlState.ReturningToAuto => "Returning fans to Auto…",
        FanControlState.Applying when RequestedRpm.HasValue => $"Applying {RequestedRpm.Value:N0} RPM…",
        FanControlState.Applying => "Applying manual fan…",
        FanControlState.ManualConfirmed when CurveActive => $"Dynamic {ConfirmedRpm:N0} RPM (watchdog)",
        FanControlState.ManualConfirmed when ConfirmedRpm.HasValue => $"Manual {ConfirmedRpm.Value:N0} RPM (watchdog)",
        FanControlState.ManualConfirmed => "Manual fan (watchdog)",
        FanControlState.AutoConfirmed => "Fans Auto confirmed",
        _ => "Auto (monitoring)",
    };
}

/// <summary>
/// Single authoritative state machine for Blade 16 manual fan control, watchdog supervision,
/// bounded Auto retry backoff, notification deduplication, and safe exit release.
///
/// Pure and WPF-free so every partial failure, stale sample, retry, sleep/resume,
/// and exit scenario can be deterministically verified in console tests.
/// </summary>
public sealed partial class FanControlCoordinator
{
    public static readonly int[] RetryBackoffSeconds = { 1, 2, 4, 8, 15 };

    private readonly SafeExecutor _executor;
    private readonly OemThermalWatchdog _watchdog;
    private readonly IClock _clock;
    private readonly IMonotonicClock _mono;
    private readonly object _stateLock = new();

    private FanControlState _state = FanControlState.NoManualRequest;
    private FanRecoveryOwnership _recoveryOwnership = FanRecoveryOwnership.None;
    private int? _requestedRpm;
    private int? _confirmedRpm;
    private int? _measuredFan1Rpm;
    private int? _measuredFan2Rpm;
    private DateTimeOffset? _lastFreshSampleUtc;
    private string? _reason;
    private string? _lastError;
    private DateTimeOffset? _lastAutoAttemptUtc;
    private DateTimeOffset? _nextRetryUtc;
    private double? _nextRetryMono;
    private int _consecutiveAutoFailures;
    private bool _autoInFlight;
    private bool _entryNotified;
    private bool _quiesced;
    private long _epoch;
    private long _releaseGeneration;

    // Also invalidate UI actions queued before a watchdog or external Auto transition.
    public long ReleaseGeneration => Interlocked.Read(ref _releaseGeneration);

    private void EndControlLocked()
    {
        Interlocked.Increment(ref _releaseGeneration);
        _curve = null;
    }

    /// <summary>Fired ONCE when entering unconfirmed Auto recovery or on an emergency revert action.</summary>
    public event Action<string, string>? NotificationRequested;

    public FanControlCoordinator(
        SafeExecutor executor,
        OemThermalWatchdog watchdog,
        IClock clock,
        IMonotonicClock monotonicClock)
    {
        _executor = executor;
        _watchdog = watchdog;
        _clock = clock;
        _mono = monotonicClock;
    }

    public const int MaxSupervisedPollIntervalSeconds = 2;

    /// <summary>
    /// Computes the telemetry polling interval. While manual fan supervision or Auto recovery is active,
    /// polling is hard-capped at 2 seconds even when the screen is locked or the user is idle.
    /// </summary>
    public static int ComputeEffectivePollIntervalSeconds(
        bool supervisionActive,
        bool isUiVisible,
        bool isLockedOrIdle,
        int activePollSeconds,
        int backgroundPollSeconds,
        int idlePollSeconds)
    {
        if (supervisionActive)
        {
            return Math.Clamp(Math.Min(activePollSeconds, MaxSupervisedPollIntervalSeconds), 1, MaxSupervisedPollIntervalSeconds);
        }

        if (isUiVisible)
        {
            return Math.Max(1, activePollSeconds);
        }

        if (isLockedOrIdle)
        {
            return Math.Max(1, idlePollSeconds);
        }

        return Math.Max(1, backgroundPollSeconds);
    }

    public OemThermalWatchdog Watchdog => _watchdog;

    public FanControlStatus GetStatus()
    {
        lock (_stateLock)
        {
            return BuildStatusLocked();
        }
    }

    public bool IsSupervisionActive
    {
        get
        {
            lock (_stateLock)
            {
                return BuildStatusLocked().NeedsSupervision;
            }
        }
    }

    /// <summary>
    /// Seeds coordinator state from a persisted journal at startup without re-enabling manual RPM.
    /// Quarantines foreign or missing-identity records so automatic retry/watchdog/sleep/shutdown
    /// paths never dispatch hardware fan writes to a mismatched device (F01).
    /// </summary>
    public void SeedFromJournal(RecoveryJournalData journal)
    {
        bool deviceMatches = journal.HasFanSafetyObligation &&
            _executor.DoesPersistedFanObligationMatchCurrentDevice(journal);

        lock (_stateLock)
        {
            if (journal.HasFanSafetyObligation)
            {
                EndControlLocked();
                _state = FanControlState.RecoveryPending;
                _requestedRpm = journal.RequestedManualFanRpm;
                _confirmedRpm = null;
                _lastAutoAttemptUtc = journal.LastFanRecoveryAttemptUtc;

                if (deviceMatches)
                {
                    _recoveryOwnership = FanRecoveryOwnership.MatchedPersistedObligation;
                    _reason = journal.LastFanRecoveryReason ?? "Unresolved manual fan obligation from previous session.";
                    _lastError = journal.LastFanRecoveryError;
                    _nextRetryMono = _mono.ElapsedSeconds;
                    _nextRetryUtc = _clock.UtcNow;
                    _watchdog.EnsureSupervisionActive(_clock.UtcNow, _mono.ElapsedSeconds);
                }
                else
                {
                    QuarantineForeignObligationLocked(journal.LastFanRecoveryError);
                }
            }
        }
    }

    private void QuarantineForeignObligationLocked(string? lastError)
    {
        EndControlLocked();
        _state = FanControlState.RecoveryPending;
        _recoveryOwnership = FanRecoveryOwnership.ForeignOrMissingIdentity;
        _confirmedRpm = null;
        _reason = "Quarantined foreign or unverified fan recovery record. Auto is unconfirmed; verify both fan zones on the original Razer Blade 16.";
        _lastError = string.IsNullOrWhiteSpace(lastError)
            ? "Recorded device identity does not match or is missing; refusing automatic fan writes."
            : lastError;
        _nextRetryMono = null;
        _nextRetryUtc = null;
        _watchdog.ClearManualFan();
    }

    public void QuiesceNewManualWrites()
    {
        lock (_stateLock)
        {
            _quiesced = true;
            _epoch++;
        }
    }

    /// <summary>
    /// Clears shutdown quiesce ONLY when the user explicitly cancels exit to stay running in the tray.
    /// Does NOT clear RecoveryPending or unconfirmed manual fan supervision — manual RPM writes remain
    /// blocked until OEM Auto is confirmed.
    /// </summary>
    public void ResumeAfterCancelledShutdown()
    {
        lock (_stateLock)
        {
            _quiesced = false;
        }
    }

    public OperationResult RequestManualRpm(
        int rpm,
        SafeCoreContext ctx,
        int? cpuTempC,
        double? cpuSampleMonoSeconds,
        int? gpuTempC,
        double? gpuSampleMonoSeconds,
        bool ecSensorsEnabled,
        Func<bool>? sessionCurrent = null) =>
        ApplyTarget(rpm, ctx, cpuTempC, cpuSampleMonoSeconds, gpuTempC, gpuSampleMonoSeconds,
            ecSensorsEnabled, sessionCurrent, null, null);

    private OperationResult ApplyTarget(
        int rpm, SafeCoreContext ctx, int? cpuTempC, double? cpuSampleMonoSeconds,
        int? gpuTempC, double? gpuSampleMonoSeconds, bool ecSensorsEnabled,
        Func<bool>? sessionCurrent, CurveSession? curve, int? previousCurveRpm)
    {
        long myEpoch;
        int? previousConfirmedRpm;
        FanControlState previousState;

        lock (_stateLock)
        {
            if (previousCurveRpm.HasValue && (_curve != curve || _state != FanControlState.ManualConfirmed ||
                _confirmedRpm != previousCurveRpm))
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "The curve session has ended.");

            if (_quiesced || sessionCurrent?.Invoke() == false)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "Fan controller is shutting down; new manual requests are blocked.");
            }

            if (_state is FanControlState.RecoveryPending or FanControlState.ReturningToAuto)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "Fan Auto recovery is pending; confirm Return to Auto before setting manual speed.");
            }

            if (_state == FanControlState.Applying)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "A manual fan request is already in progress.");
            }

            if (!ecSensorsEnabled)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "EC temperature sensors must be enabled for manual fan speed control.");
            }

            double nowMono = _mono.ElapsedSeconds;
            bool cpuFresh = cpuTempC.HasValue && cpuSampleMonoSeconds.HasValue && (nowMono - cpuSampleMonoSeconds.Value) < OemThermalWatchdog.MaxMissingTelemetrySeconds;
            bool gpuFresh = gpuTempC.HasValue && gpuSampleMonoSeconds.HasValue && (nowMono - gpuSampleMonoSeconds.Value) < OemThermalWatchdog.MaxMissingTelemetrySeconds;
            if (!cpuFresh || !gpuFresh)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemFanManualRpm), "Fresh firmware-reported CPU and GPU temperature samples are required before applying manual fan speed.");
            }

            previousState = _state;
            previousConfirmedRpm = _confirmedRpm;
            _state = FanControlState.Applying;
            _recoveryOwnership = FanRecoveryOwnership.LocalLiveSession;
            _requestedRpm = rpm;
            _reason = $"Applying {rpm:N0} RPM.";
            _lastError = null;
            _watchdog.EnsureSupervisionActive(_clock.UtcNow, nowMono);
            myEpoch = ++_epoch;
        }

        // Execute outside _stateLock so retries / queries never stall UI reads or sleep under lock.
        OperationResult res;
        try
        {
            // An invalidated request must never reach the device after an Auto command.
            bool Authorized()
            {
                lock (_stateLock)
                    return _epoch == myEpoch && !_quiesced && _state == FanControlState.Applying &&
                        (sessionCurrent?.Invoke() ?? true) &&
                        (curve == null || IsRecentCurveSample(curve.LastSample)) &&
                        _mono.ElapsedSeconds - cpuSampleMonoSeconds!.Value < OemThermalWatchdog.MaxMissingTelemetrySeconds &&
                        _mono.ElapsedSeconds - gpuSampleMonoSeconds!.Value < OemThermalWatchdog.MaxMissingTelemetrySeconds;
            }
            res = _executor.SetOemFanManualRpm(rpm, ctx, cpuTempC, gpuTempC, Authorized, previousCurveRpm);
        }
        catch (Exception ex)
        {
            res = OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), $"Exception applying manual fan RPM: {ex.Message}");
        }

        bool staleCompletion;
        (string Reason, int? Rpm, string? LastError)? pendingPersist = null;
        OperationResult? finalResult = null;
        lock (_stateLock)
        {
            staleCompletion = _epoch != myEpoch || _quiesced;
            if (!staleCompletion)
            {
                if (res.Succeeded)
                {
                    _curve = curve;
                    if (_curve != null) _curve.LastWrite = _mono.ElapsedSeconds;
                    _state = FanControlState.ManualConfirmed;
                    _confirmedRpm = rpm;
                    _requestedRpm = rpm;
                    _reason = $"{(curve == null ? "Manual" : "Dynamic")} {rpm:N0} RPM confirmed (watchdog active).";
                    _lastError = null;
                    _consecutiveAutoFailures = 0;
                    _entryNotified = false;
                    _nextRetryMono = null;
                    _nextRetryUtc = null;
                    _watchdog.SetManualFan(rpm, _clock.UtcNow, Math.Min(cpuSampleMonoSeconds!.Value, gpuSampleMonoSeconds!.Value));
                    return res;
                }

                // Rejected before any write (SafeCore/journal check failed prior to sending commands).
                if (res.WasRejectedBySafeCore)
                {
                    _state = previousState;
                    _confirmedRpm = previousConfirmedRpm;
                    if (previousState is not FanControlState.ManualConfirmed)
                    {
                        _recoveryOwnership = FanRecoveryOwnership.None;
                        _watchdog.ClearManualFan();
                    }
                    _reason = res.Message;
                    return res;
                }

                // Pre-write persistence failure sends zero manual writes -> restore prior supervision cleanly.
                if (res.Message.Contains("Could not persist recovery journal before fan write", StringComparison.OrdinalIgnoreCase))
                {
                    _state = previousState;
                    _confirmedRpm = previousConfirmedRpm;
                    if (previousState is not FanControlState.ManualConfirmed)
                    {
                        _recoveryOwnership = FanRecoveryOwnership.None;
                        _watchdog.ClearManualFan();
                    }
                    _lastError = res.Message;
                    _reason = res.Message;
                    return res;
                }

                // Failed after a possible write: if SafeExecutor confirmed Auto rollback, settle in AutoConfirmed
                // while still returning Failed for the caller's manual request!
                if (res.RolledBack)
                {
                    EndControlLocked();
                    _state = FanControlState.AutoConfirmed;
                    _recoveryOwnership = FanRecoveryOwnership.None;
                    _confirmedRpm = null;
                    _requestedRpm = null;
                    _reason = $"Manual request failed; rolled back to OEM Auto. ({res.Message})";
                    _lastError = res.Message;
                    _consecutiveAutoFailures = 0;
                    _nextRetryMono = null;
                    _nextRetryUtc = null;
                    _watchdog.ClearManualFan();
                    return res;
                }

                // Unconfirmed after possible write -> enter RecoveryPending with immediate backoff retry!
                string pendReason = $"Manual fan write failed without confirmed Auto ({res.Message}).";
                EnterRecoveryPendingLocked(reason: pendReason, lastError: res.Message);
                pendingPersist = (pendReason, _requestedRpm, res.Message);
                finalResult = res;
            }
        }

        if (pendingPersist.HasValue)
        {
            // Persist recovery obligation OUTSIDE _stateLock so stalled journal/tx locks never block status or cancellation (F05).
            _executor.TryPersistFanRecoveryObligation(pendingPersist.Value.Reason, pendingPersist.Value.Rpm, pendingPersist.Value.LastError, out _);
            return finalResult!;
        }

        // Stale async completion arrived after an emergency revert or quiesce: never overwrite newer state!
        return OperationResult.Failed(nameof(SafeOperationId.SetOemFanManualRpm), "Manual fan request was superseded by a safety transition.");
    }

    /// <summary>
    /// Single unified Auto revert handler used by user Return to Auto, Retry, watchdog,
    /// sleep/resume, opt-out, sensor disable, safe OEM preset transition, and exit.
    /// </summary>
    public OperationResult RequestAutoRevert(
        string triggerReason,
        RazerSafePerfPreset? targetPreset = null,
        bool isEmergency = true,
        SafeCoreContext? userCtx = null)
    {
        bool shouldNotifyEntry = false;
        bool shouldNotifyResolved = false;
        string? notifyTitle = null;
        string? notifyBody = null;

        bool requireMatchingJournalIdentity;
        bool onlyIfActiveOrManual;
        lock (_stateLock)
        {
            if (_state == FanControlState.RecoveryPending &&
                _recoveryOwnership == FanRecoveryOwnership.ForeignOrMissingIdentity)
            {
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls),
                    "Quarantined foreign or unverified fan recovery record; refusing to send fan writes to mismatched hardware. Verify both fan zones on the original Razer Blade 16.");
            }

            if (_autoInFlight)
            {
                return OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls), "An Auto revert attempt is already in progress.");
            }

            bool hasActiveOrPersistedSession = _state is FanControlState.Applying or FanControlState.ManualConfirmed or FanControlState.RecoveryPending ||
                _recoveryOwnership != FanRecoveryOwnership.None;
            onlyIfActiveOrManual = !hasActiveOrPersistedSession;
            requireMatchingJournalIdentity = _recoveryOwnership == FanRecoveryOwnership.MatchedPersistedObligation;
            _autoInFlight = true;
            _epoch++; // Invalidate any older in-flight manual apply completion.
            EndControlLocked();
            _state = FanControlState.ReturningToAuto;
            _reason = triggerReason;
            _watchdog.EnsureSupervisionActive(_clock.UtcNow, _mono.ElapsedSeconds);
        }

        OperationResult res;
        try
        {
            res = isEmergency || userCtx is null
                ? _executor.EmergencyRevertFanToAuto(triggerReason, requireMatchingJournalIdentity, onlyIfActiveOrManual)
                : _executor.SetOemFanAuto(userCtx, targetPreset);
        }
        catch (Exception ex)
        {
            res = OperationResult.Failed(nameof(SafeOperationId.RestoreOemHardwareControls), $"Exception during fan Auto revert: {ex.Message}");
        }

        (string Reason, int? Rpm, string? LastError)? pendingPersist = null;
        lock (_stateLock)
        {
            _autoInFlight = false;
            _lastAutoAttemptUtc = _clock.UtcNow;

            if (res.Succeeded && res.WasVerifiedByReadBack)
            {
                bool wasPendingRecovery = _entryNotified || _consecutiveAutoFailures > 0;
                EndControlLocked();
                _state = FanControlState.AutoConfirmed;
                _recoveryOwnership = FanRecoveryOwnership.None;
                _confirmedRpm = null;
                _requestedRpm = null;
                _lastError = null;
                _reason = triggerReason;
                _consecutiveAutoFailures = 0;
                _nextRetryMono = null;
                _nextRetryUtc = null;
                _watchdog.ClearManualFan();

                if (wasPendingRecovery)
                {
                    _entryNotified = false;
                    shouldNotifyResolved = true;
                    notifyTitle = "Fans Returned to OEM Auto";
                    notifyBody = "Confirmed by EC read-back.";
                }
            }
            else if (res.Succeeded)
            {
                // Treat unverified success defensively — never show green confirmed Auto without read-back!
                string errText = "Auto command completed without read-back confirmation.";
                shouldNotifyEntry = EnterRecoveryPendingLocked(triggerReason, errText);
                pendingPersist = (triggerReason, _requestedRpm, errText);
                notifyTitle = "Fan Auto Unconfirmed — Retry";
                notifyBody = _lastError ?? triggerReason;
            }
            else
            {
                if (requireMatchingJournalIdentity &&
                    res.Message.Contains("device identity does not match", StringComparison.OrdinalIgnoreCase))
                {
                    QuarantineForeignObligationLocked(res.Message);
                }
                else
                {
                    shouldNotifyEntry = EnterRecoveryPendingLocked(triggerReason, res.Message);
                    pendingPersist = (triggerReason, _requestedRpm, res.Message);
                    notifyTitle = "Fan Auto Unconfirmed — Retry";
                    notifyBody = $"{res.Message}";
                }
            }
        }

        if (pendingPersist.HasValue)
        {
            // Persist recovery obligation OUTSIDE _stateLock so stalled journal/tx locks never block status or cancellation (F05).
            _executor.TryPersistFanRecoveryObligation(pendingPersist.Value.Reason, pendingPersist.Value.Rpm, pendingPersist.Value.LastError, out _);
        }

        if (shouldNotifyEntry && notifyTitle is not null && notifyBody is not null)
        {
            NotificationRequested?.Invoke(notifyTitle, notifyBody);
        }
        else if (shouldNotifyResolved && notifyTitle is not null && notifyBody is not null)
        {
            NotificationRequested?.Invoke(notifyTitle, notifyBody);
        }

        return res;
    }

    /// <summary>
    /// Updates state after an explicit safe OEM performance preset switch (e.g. Silent/Balanced/Performance)
    /// that uses verified OEM Auto curve. Never discards an unconfirmed Auto failure.
    /// </summary>
    public OperationResult ApplySafePerfPreset(RazerSafePerfPreset preset, SafeCoreContext ctx)
    {
        lock (_stateLock)
        {
            if (_quiesced)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemPerfPreset), "Fan controller is shutting down.");
            }
            if (_autoInFlight || _state is FanControlState.Applying or FanControlState.RecoveryPending)
            {
                return OperationResult.Rejected(nameof(SafeOperationId.SetOemPerfPreset), "An Auto revert attempt is in progress.");
            }
            _epoch++;
        }

        OperationResult res = _executor.SetOemPerfPreset(preset, ctx);
        lock (_stateLock)
        {
            if (res.Succeeded)
            {
                EndControlLocked();
                _state = FanControlState.AutoConfirmed;
                _recoveryOwnership = FanRecoveryOwnership.None;
                _confirmedRpm = null;
                _requestedRpm = null;
                _lastError = null;
                _reason = $"OEM preset {preset} active (Auto fan curve confirmed).";
                _consecutiveAutoFailures = 0;
                _entryNotified = false;
                _nextRetryMono = null;
                _nextRetryUtc = null;
                _watchdog.ClearManualFan();
            }
            else if (_state is FanControlState.ManualConfirmed or FanControlState.RecoveryPending)
            {
                // Failed preset change does NOT release manual fan supervision!
                _lastError = res.Message;
            }
        }
        return res;
    }

    /// <summary>
    /// Synchronizes coordinator state after a global RestoreAllDetailed() run.
    /// </summary>
    public void SyncAfterRestore(RecoveryJournalData journalAfterRestore, bool fanWasVerifiedAuto)
    {
        bool shouldNotifyResolved = false;
        bool deviceMatches = journalAfterRestore.HasFanSafetyObligation &&
            _executor.DoesPersistedFanObligationMatchCurrentDevice(journalAfterRestore);
        (string Reason, int? Rpm, string? LastError)? persistAfterSync = null;
        lock (_stateLock)
        {
            if (!journalAfterRestore.HasFanSafetyObligation && fanWasVerifiedAuto)
            {
                bool wasPending = _entryNotified || _consecutiveAutoFailures > 0;
                EndControlLocked();
                _state = FanControlState.AutoConfirmed;
                _recoveryOwnership = FanRecoveryOwnership.None;
                _confirmedRpm = null;
                _requestedRpm = null;
                _lastError = null;
                _consecutiveAutoFailures = 0;
                _nextRetryMono = null;
                _nextRetryUtc = null;
                _watchdog.ClearManualFan();
                if (wasPending)
                {
                    _entryNotified = false;
                    shouldNotifyResolved = true;
                }
            }
            else if (journalAfterRestore.HasFanSafetyObligation)
            {
                if (!deviceMatches && _recoveryOwnership != FanRecoveryOwnership.LocalLiveSession)
                {
                    QuarantineForeignObligationLocked(journalAfterRestore.LastFanRecoveryError);
                }
                else
                {
                    if (_recoveryOwnership == FanRecoveryOwnership.None)
                    {
                        _recoveryOwnership = FanRecoveryOwnership.MatchedPersistedObligation;
                    }
                    string r = journalAfterRestore.LastFanRecoveryReason ?? "Fan Auto recovery remains pending.";
                    string e = journalAfterRestore.LastFanRecoveryError ?? "Restore did not confirm OEM Auto.";
                    EnterRecoveryPendingLocked(r, e);
                    persistAfterSync = (r, _requestedRpm, e);
                }
            }
        }

        if (persistAfterSync.HasValue)
        {
            _executor.TryPersistFanRecoveryObligation(persistAfterSync.Value.Reason, persistAfterSync.Value.Rpm, persistAfterSync.Value.LastError, out _);
        }

        if (shouldNotifyResolved)
        {
            NotificationRequested?.Invoke("Fans Returned to OEM Auto", "Confirmed by EC read-back.");
        }
    }

    /// <summary>
    /// Processes a telemetry tick regardless of UI visibility or governor state.
    /// Evaluates watchdog safety limits/staleness and drives bounded Auto retries.
    /// </summary>
    public OperationResult? EvaluateTelemetryTick(
        int? measuredFan1Rpm,
        int? measuredFan2Rpm,
        int? cpuTempC,
        double? cpuSampleMonoSeconds,
        int? gpuTempC,
        double? gpuSampleMonoSeconds,
        bool ecSensorsEnabled,
        DateTimeOffset nowUtc,
        bool updateFanTach = true)
    {
        string? autoTrigger = null;
        double nowMono = _mono.ElapsedSeconds;

        lock (_stateLock)
        {
            if (updateFanTach)
            {
                _measuredFan1Rpm = measuredFan1Rpm;
                _measuredFan2Rpm = measuredFan2Rpm;
            }
            if ((cpuTempC.HasValue && cpuSampleMonoSeconds.HasValue) || (gpuTempC.HasValue && gpuSampleMonoSeconds.HasValue))
            {
                _lastFreshSampleUtc = nowUtc;
            }

            if (_state == FanControlState.RecoveryPending &&
                _recoveryOwnership != FanRecoveryOwnership.ForeignOrMissingIdentity &&
                !_autoInFlight &&
                _nextRetryMono.HasValue &&
                nowMono >= _nextRetryMono.Value)
            {
                autoTrigger = _reason ?? "Retrying unconfirmed return to OEM Auto.";
            }
            else if (_state is FanControlState.ManualConfirmed or FanControlState.Applying)
            {
                WatchdogVerdict verdict = _watchdog.EvaluateMonotonic(
                    nowMono, nowUtc, cpuTempC, cpuSampleMonoSeconds, gpuTempC, gpuSampleMonoSeconds, ecSensorsEnabled);
                if (verdict.MustRevertToAuto)
                {
                    autoTrigger = verdict.Reason ?? "Thermal watchdog safety revert.";
                }
                else if (_curve != null && nowMono - _curve.LastSample >= CurveTimeoutSeconds)
                {
                    autoTrigger = "Curve updates stalled. Returning both fan zones to Razer Auto.";
                }
            }
        }

        if (autoTrigger is not null)
        {
            return RequestAutoRevert(autoTrigger, targetPreset: RazerSafePerfPreset.Balanced, isEmergency: true);
        }

        return null;
    }

    public OperationResult? HandleSuspend()
    {
        bool needsRevert;
        lock (_stateLock)
        {
            _watchdog.InvalidateSamples();
            needsRevert = BuildStatusLocked().NeedsSupervision;
        }
        return needsRevert
            ? RequestAutoRevert("System sleep safety revert — fans returned to OEM Auto.", RazerSafePerfPreset.Balanced, isEmergency: true)
            : null;
    }

    public OperationResult? HandleResume()
    {
        bool needsRevert;
        lock (_stateLock)
        {
            _watchdog.InvalidateSamples();
            needsRevert = BuildStatusLocked().NeedsSupervision;
            if (needsRevert && _state == FanControlState.RecoveryPending)
            {
                _nextRetryMono = _mono.ElapsedSeconds;
                _nextRetryUtc = _clock.UtcNow;
            }
        }
        return needsRevert
            ? RequestAutoRevert("System resume safety revert — fans returned to OEM Auto.", RazerSafePerfPreset.Balanced, isEmergency: true)
            : null;
    }

    public void NotifyDeviceReconnected()
    {
        lock (_stateLock)
        {
            if (_state == FanControlState.RecoveryPending &&
                _recoveryOwnership != FanRecoveryOwnership.ForeignOrMissingIdentity)
            {
                _nextRetryMono = _mono.ElapsedSeconds;
                _nextRetryUtc = _clock.UtcNow;
                _consecutiveAutoFailures = 0;
            }
        }
    }

    /// <summary>
    /// Yields manual fan supervision cleanly ONLY after verifying BOTH EC fan zones report Auto
    /// and clearing the manual-fan obligation in the recovery journal. Performs zero EC writes.
    /// </summary>
    public bool HandleExternalAutoOverride(string reason)
    {
        long myEpoch;
        lock (_stateLock)
        {
            if (_state != FanControlState.ManualConfirmed)
            {
                return false;
            }
            myEpoch = _epoch;
        }

        if (!_executor.TryClearVerifiedExternalFanAutoObligation(out _))
        {
            return false;
        }

        lock (_stateLock)
        {
            if (_epoch != myEpoch || _state != FanControlState.ManualConfirmed)
            {
                return false;
            }

            _epoch++;
            EndControlLocked();
            _state = FanControlState.AutoConfirmed;
            _recoveryOwnership = FanRecoveryOwnership.None;
            _confirmedRpm = null;
            _requestedRpm = null;
            _lastError = null;
            _reason = reason;
            _consecutiveAutoFailures = 0;
            _entryNotified = false;
            _nextRetryMono = null;
            _nextRetryUtc = null;
            _watchdog.ClearManualFan();
            return true;
        }
    }

    private bool EnterRecoveryPendingLocked(string reason, string lastError)
    {
        int idx = Math.Min(_consecutiveAutoFailures, RetryBackoffSeconds.Length - 1);
        int delaySec = RetryBackoffSeconds[idx];
        _consecutiveAutoFailures++;
        EndControlLocked();
        _state = FanControlState.RecoveryPending;
        _confirmedRpm = null;
        _reason = reason;
        _lastError = lastError;
        _lastAutoAttemptUtc = _clock.UtcNow;
        _nextRetryMono = _mono.ElapsedSeconds + delaySec;
        _nextRetryUtc = _clock.UtcNow.AddSeconds(delaySec);
        _watchdog.EnsureSupervisionActive(_clock.UtcNow, _mono.ElapsedSeconds);

        // Note: persistence is performed OUTSIDE _stateLock by callers so stalled I/O never blocks GetStatus/CancelShutdown (F05).
        if (!_entryNotified)
        {
            _entryNotified = true;
            return true;
        }
        return false;
    }

    private FanControlStatus BuildStatusLocked() => new(
        _state,
        _requestedRpm,
        _confirmedRpm,
        _measuredFan1Rpm,
        _measuredFan2Rpm,
        _lastFreshSampleUtc,
        _reason,
        _lastError,
        _lastAutoAttemptUtc,
        _nextRetryUtc,
        _consecutiveAutoFailures)
    {
        CurveActive = _curve != null,
        RecoveryOwnership = _recoveryOwnership,
    };
}
