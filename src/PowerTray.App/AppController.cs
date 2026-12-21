using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using PowerTray.Core;
using PowerTray.Platform;
using PowerTray.Safety;
using PowerTray.Windows;

namespace PowerTray.App;

/// <summary>
/// Central application controller mediating UI, off-UI-thread background polling,
/// S0ix sleep/resume, debounced power-source transitions, SafeCore validation, and tray updates.
/// All Win32 / HID / PDH / process work runs on a single serialized background worker — NEVER on the WPF UI thread.
/// </summary>
internal sealed class AppController : IDisposable
{
    private readonly WindowsPlatformHost _host = new();
    private readonly DiagnosticLogger _logger = new();
    private readonly StopwatchMonotonicClock _monoClock = new();
    private readonly FanControlCoordinator _fanCoordinator;
    private readonly ReleaseUpdateService _updater = new();
    private readonly object _workLock = new();
    private readonly object _thermalSampleLock = new();
    private readonly object _cacheLock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _wakeSignal = new(false);
    private readonly AutoResetEvent _watchdogSignal = new(false);
    private readonly System.Threading.Timer _statusChangeDebounceTimer;
    private readonly Thread _workerThread;
    private readonly Thread _watchdogThread;

    private DateTimeOffset _lastConflictCheckUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPollErrorLogUtc = DateTimeOffset.MinValue;
    private int _consecutivePollErrors;
    private DateTimeOffset _lastWatchdogErrorLogUtc = DateTimeOffset.MinValue;
    private int _consecutiveWatchdogErrors;
    private int _shutdownInFlight;
    private int _updateCheckInFlight;
    private int _updateApplyInFlight;
    private DateTimeOffset _lastUpdateCheckUtc = DateTimeOffset.MinValue;
    private UpdateCheckResult? _latestUpdate;
    private string? _updateStatusMessage;
    private bool _isCheckingForUpdates;
    private bool _isApplyingUpdate;
    private DateTimeOffset? _lastCpuCapturedUtc;
    private double? _lastCpuSampleMono;
    private DateTimeOffset? _lastGpuCapturedUtc;
    private double? _lastGpuSampleMono;
    private RecoveryJournalData _cachedJournal = new();
    private JournalReadStatus _cachedJournalStatus = JournalReadStatus.Missing;
    private string? _lastBannerMessage;
    private bool _lastBannerIsSuccess;
    private volatile bool _isSuspended;
    private volatile bool _isSessionLocked;
    private volatile bool _isUiVisible;
    private volatile bool _disposed;
    private int _pendingWakeMode; // 0 = scheduled (evaluate), 1 = UI-only refresh, 2 = urgent evaluate
    private long _inventoryVersion = 1;

    public AppConfig Config { get; private set; }
    public SystemInventory Inventory { get; private set; }
    public TelemetrySnapshot Snapshot { get; private set; }
    public GovernorDecision Decision { get; private set; }
    public IReadOnlyList<CapabilityEntry> Capabilities { get; private set; }
    public RecoveryJournalData CachedJournal
    {
        get { lock (_cacheLock) { return _cachedJournal; } }
        private set { lock (_cacheLock) { _cachedJournal = value; } }
    }
    public JournalReadStatus CachedJournalStatus
    {
        get { lock (_cacheLock) { return _cachedJournalStatus; } }
        private set { lock (_cacheLock) { _cachedJournalStatus = value; } }
    }
    public RestoreSummary? LastRestoreSummary { get; private set; }
    public CrashGuardState CachedCrashGuard { get; private set; }
    public TelemetryHistoryBuffer History { get; } = new(capacity: 90);
    public long InventoryVersion => Interlocked.Read(ref _inventoryVersion);
    public bool FingerprintValid { get; private set; }
    public bool HasActiveConflict { get; private set; }
    public bool HasRazerOemCoexistenceWarning { get; private set; }
    public IReadOnlyList<string> BlockingConflictNames { get; private set; } = Array.Empty<string>();
    public string? LastBannerMessage
    {
        get { lock (_cacheLock) { return _lastBannerMessage; } }
    }
    public bool LastBannerIsSuccess
    {
        get { lock (_cacheLock) { return _lastBannerIsSuccess; } }
    }
    public UpdateCheckResult? LatestUpdate
    {
        get { lock (_cacheLock) { return _latestUpdate; } }
    }
    public bool IsCheckingForUpdates
    {
        get { lock (_cacheLock) { return _isCheckingForUpdates; } }
    }
    public bool IsApplyingUpdate
    {
        get { lock (_cacheLock) { return _isApplyingUpdate; } }
    }
    public string? UpdateStatusMessage
    {
        get { lock (_cacheLock) { return _updateStatusMessage; } }
    }
    public bool CrashSafeModeTriggered { get; }

    public event Action? StateUpdated;
    public event Action<string, string>? NotificationRequested;
    public event Action? ThemePreferenceChanged;

    public bool IsVerifiedBlade16Hid => _host.ThermalFans.IsVerifiedBlade16Available || Snapshot.Thermal.IsVerifiedBlade16Hid;
    public int? ActiveManualFanRpm => _fanCoordinator.GetStatus().ConfirmedRpm;
    public FanControlStatus FanStatus => _fanCoordinator.GetStatus();
    public bool HasPendingFanRecovery => _fanCoordinator.GetStatus().NeedsRecoveryAction || CachedJournal.HasFanSafetyObligation;

    public IReadOnlyList<string> GetRecordedChangeDescriptions() =>
        _host.Executor.DescribeRecordedChanges(CachedJournal);

    public PowerPresentation GetPowerPresentation() =>
        PowerPresentationBuilder.Build(
            Snapshot,
            Config,
            Decision,
            _host.Clock.UtcNow,
            _host.MismatchTracker,
            Config.EnableReadOnlyEcSensors);

    public TrayViewState BuildTrayViewState()
    {
        PowerPresentation power = GetPowerPresentation();
        FanControlStatus fs = _fanCoordinator.GetStatus();
        var fanView = new FanSummaryForView(
            NeedsSupervision: fs.NeedsSupervision,
            NeedsRecoveryAction: fs.NeedsRecoveryAction,
            IsManualConfirmed: fs.State == FanControlState.ManualConfirmed,
            IsAutoConfirmed: fs.State == FanControlState.AutoConfirmed,
            BlocksManualRequests: fs.BlocksManualRequests,
            RequestedRpm: fs.RequestedRpm,
            ConfirmedRpm: fs.ConfirmedRpm,
            MeasuredFan1Rpm: fs.MeasuredFan1Rpm,
            MeasuredFan2Rpm: fs.MeasuredFan2Rpm,
            BadgeText: fs.BadgeText,
            Reason: fs.Reason,
            LastError: fs.LastError,
            LastAutoAttemptUtc: fs.LastAutoAttemptUtc,
            NextRetryUtc: fs.NextRetryUtc);

        IReadOnlyList<string> recorded = _host.Executor.DescribeRecordedChanges(CachedJournal);
        bool hasPending = CachedJournal.HasAnyPendingResource || CachedJournal.HasLegacyAmbiguousPending || CachedJournal.HasFanSafetyObligation;

        return TrayViewStateBuilder.Build(
            Snapshot,
            Config,
            Decision,
            power,
            fanView,
            CachedJournalStatus,
            recorded.Count,
            hasPending,
            HasActiveConflict,
            IsVerifiedBlade16Hid);
    }

    internal static bool ReadStartWithWindowsRegistry()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            return key?.GetValue("PowerTray") is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    private void SetBanner(string? message, bool isSuccess = false)
    {
        lock (_cacheLock)
        {
            _lastBannerMessage = message;
            _lastBannerIsSuccess = isSuccess && !string.IsNullOrWhiteSpace(message);
        }
    }

    private void UpdateCachedJournal(JournalReadResult read)
    {
        lock (_cacheLock)
        {
            _cachedJournalStatus = read.Status;
            _cachedJournal = read.Data;
        }
    }

    private void SignalWatchdog()
    {
        try { _watchdogSignal.Set(); } catch { }
    }

    private void RunSafely(string category, Action lockedWork) =>
        Task.Run(() => RunSafelyCore(category, lockedWork));

    private void RunSafelyCore(string category, Action lockedWork)
    {
        try
        {
            lock (_workLock)
            {
                if (_disposed) return;
                lockedWork();
            }
        }
        catch (Exception ex)
        {
            _logger.Log($"{category}_ERROR", $"Unhandled error: {ex.GetType().Name}: {ex.Message}", Config.PersistDiagnosticLogs);
            SetBanner($"{category} action failed: {ex.Message}", isSuccess: false);
            StateUpdated?.Invoke();
        }
    }

    public AppController()
    {
        _fanCoordinator = new FanControlCoordinator(_host.Executor, _host.ThermalWatchdog, _host.Clock, _monoClock);
        _fanCoordinator.NotificationRequested += (title, body) =>
        {
            if (Config?.NotifyOnChange == true || title.Contains("Unconfirmed", StringComparison.OrdinalIgnoreCase))
            {
                NotificationRequested?.Invoke(title, body);
            }
        };

        CachedCrashGuard = _host.CrashGuard.MarkSessionStart();
        CrashSafeModeTriggered = CachedCrashGuard.SafeModeTriggered;

        var (loaded, warning) = _host.ConfigStore.Load();
        Config = loaded;
        // Sync Settings toggle with real HKCU Run key (Inno Setup can create it during installation).
        Config.StartWithWindows = ReadStartWithWindowsRegistry();
        if (warning is not null)
        {
            SetBanner(warning, isSuccess: false);
        }

        if (CrashSafeModeTriggered)
        {
            Config.AccessLevel = AccessLevel.Level0Monitoring;
            Config.AdaptiveEnabled = false;
            SetBanner("Safe recovery triggered after repeated unexpected exits. Power Tray started in Level 0 Read-Only mode.", isSuccess: false);
        }

        JournalReadResult journalRead = _host.Journal.ReadDetailed();
        CachedJournalStatus = journalRead.Status;
        CachedJournal = journalRead.Data;
        Inventory = _host.CollectInventory();
        FingerprintValid = Config.AccessLevel == AccessLevel.Level1WindowsSafe
            ? _host.FingerprintCache.VerifyOrInitialize(Inventory.Fingerprint).MatchesOrInitialized
            : _host.FingerprintCache.VerifyReadOnly(Inventory.Fingerprint).Valid;
        BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(Inventory.Conflicts);
        HasActiveConflict = BlockingConflictNames.Count > 0;
        HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(Inventory.Conflicts);
        _lastConflictCheckUtc = _host.Clock.UtcNow;

        // Reconcile interrupted/safety obligations BEFORE automation or new OEM writes,
        // without undoing intentional routine preferences saved on a clean exit.
        if (!journalRead.IsReadable)
        {
            Config.AdaptiveEnabled = false;
            SetBanner($"Recovery journal unreadable ({journalRead.Status}). Modifying actions paused; monitoring remains active.", isSuccess: false);
        }
        else if (journalRead.Data.HasFanSafetyObligation || journalRead.Data.HasAnyPendingResource || journalRead.Data.HasLegacyAmbiguousPending ||
                 (journalRead.LockAbandoned && journalRead.Data.HasAnyRecordedChanges && !journalRead.Data.RetainedOnCleanExit))
        {
            bool fanOnly = journalRead.Data.RetainedOnCleanExit;
            RestoreSummary startupRestore = _host.Executor.RestoreAllDetailed(includeRoutineCleanup: !fanOnly);
            LastRestoreSummary = startupRestore;
            JournalReadResult afterRead = _host.Journal.ReadDetailed();
            CachedJournalStatus = afterRead.Status;
            CachedJournal = afterRead.Data;
            if (!startupRestore.IsComplete)
            {
                Config.AdaptiveEnabled = false;
                _fanCoordinator.SeedFromJournal(afterRead.Data);
                SetBanner($"Recovery pending ({startupRestore.PendingCount} item(s)). Click Restore to retry.", isSuccess: false);
            }
            else if (!startupRestore.IsVerifiedNoOp)
            {
                _fanCoordinator.SyncAfterRestore(afterRead.Data, fanWasVerifiedAuto: startupRestore.Resources.Any(r => r.ResourceId == "RestoreOemFanManual" && r.IsResolved));
                SetBanner("Recovered interrupted settings from previous session.", isSuccess: true);
            }
        }

        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        History.Add(Snapshot);
        Decision = _host.Governor.Evaluate(Snapshot, Config, FingerprintValid, HasActiveConflict, BlockingConflictNames);
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        _logger.Log("STARTUP",
            $"Power Tray v{AppVersionInfo.Current} started | Access={Config.AccessLevel} | Strategy={Config.PowerStrategy} | FingerprintValid={FingerprintValid} | CrashSafeMode={CrashSafeModeTriggered}",
            Config.PersistDiagnosticLogs);

        // Coalesce bursts of 3-5 rapid Windows USB-C PD negotiation events into a single clean evaluation.
        _statusChangeDebounceTimer = new System.Threading.Timer(
            _ => RequestBackgroundWake(evaluateAndApply: true),
            null,
            Timeout.Infinite,
            Timeout.Infinite);

        _workerThread = new Thread(BackgroundPollLoop)
        {
            Name = "PowerTray.TelemetryWorker",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        _workerThread.Start();

        _watchdogThread = new Thread(ThermalWatchdogLoop)
        {
            Name = "PowerTray.ThermalWatchdog",
            IsBackground = true,
            Priority = ThreadPriority.Normal,
        };
        _watchdogThread.Start();
    }

    public WindowsPlatformHost Host => _host;

    private int ComputePollIntervalSeconds()
    {
        bool isLockedOrIdle = _isSessionLocked || _host.SystemInfo.ReadUserIdleTime() >= TimeSpan.FromSeconds(60);
        return FanControlCoordinator.ComputeEffectivePollIntervalSeconds(
            supervisionActive: _fanCoordinator.IsSupervisionActive,
            isUiVisible: _isUiVisible,
            isLockedOrIdle: isLockedOrIdle,
            activePollSeconds: Config.ActivePollIntervalSeconds,
            backgroundPollSeconds: Config.BackgroundPollIntervalSeconds,
            idlePollSeconds: Config.IdlePollIntervalSeconds);
    }

    private void RequestBackgroundWake(bool evaluateAndApply)
    {
        if (_disposed || _isSuspended)
        {
            return;
        }

        int desired = evaluateAndApply ? 2 : 1;
        // Preserve higher-priority evaluate request if one is already pending.
        int prev;
        do
        {
            prev = Volatile.Read(ref _pendingWakeMode);
            if (prev >= desired) break;
        }
        while (Interlocked.CompareExchange(ref _pendingWakeMode, desired, prev) != prev);

        try { _wakeSignal.Set(); } catch { }
    }

    private void BackgroundPollLoop()
    {
        while (!_cts.IsCancellationRequested && !_disposed)
        {
            int intervalSec = ComputePollIntervalSeconds();
            bool signaled = false;
            try
            {
                signaled = _wakeSignal.WaitOne(TimeSpan.FromSeconds(intervalSec));
            }
            catch
            {
                break;
            }

            if (_cts.IsCancellationRequested || _disposed || _isSuspended)
            {
                continue;
            }

            int mode = Interlocked.Exchange(ref _pendingWakeMode, 0);
            bool evaluateAndApply = !signaled || mode != 1;

            try
            {
                lock (_workLock)
                {
                    if (!_disposed && !_isSuspended)
                    {
                        RefreshTickLocked(evaluateAndApply);
                        _consecutivePollErrors = 0;
                    }
                }
            }
            catch (Exception ex)
            {
                int count = Interlocked.Increment(ref _consecutivePollErrors);
                DateTimeOffset now = _host.Clock.UtcNow;
                if (count == 1 || (now - _lastPollErrorLogUtc) >= TimeSpan.FromSeconds(30))
                {
                    _lastPollErrorLogUtc = now;
                    _logger.Log("POLL_ERROR", $"Background poll failed (#{count}): {ex.GetType().Name}: {ex.Message}", Config.PersistDiagnosticLogs);
                }
                if (count >= 3)
                {
                    SetBanner($"Background telemetry error ({count}x): {ex.Message}", isSuccess: false);
                    StateUpdated?.Invoke();
                }
            }
        }
    }

    /// <summary>
    /// Dedicated thermal watchdog loop isolated from _workLock and slow UI/WMI/PDH polling.
    /// Reads only lightweight 0x0d85 firmware temperatures (never ACPI fallback) at 1 s cadence
    /// while manual fan control or Auto recovery is active.
    /// </summary>
    private void ThermalWatchdogLoop()
    {
        while (!_cts.IsCancellationRequested && !_disposed)
        {
            bool supervised = _fanCoordinator.IsSupervisionActive;
            int waitSec = supervised ? 1 : 5;
            try
            {
                _watchdogSignal.WaitOne(TimeSpan.FromSeconds(waitSec));
            }
            catch
            {
                break;
            }

            if (_cts.IsCancellationRequested || _disposed || _isSuspended)
            {
                continue;
            }

            if (!_fanCoordinator.IsSupervisionActive)
            {
                continue;
            }

            try
            {
                bool ecEnabled = Config.EnableReadOnlyEcSensors;
                ThermalFanSnapshot wdSnap = _host.ThermalFans.ReadWatchdogTemperaturesOnly(ecEnabled);
                UpdateMonotonicThermalTimestamps(wdSnap);
                var (cpuC, cpuMono, gpuC, gpuMono) = CaptureFirmwareTempsForWatchdog(wdSnap);

                OperationResult? fanTickRes = _fanCoordinator.EvaluateTelemetryTick(
                    measuredFan1Rpm: null,
                    measuredFan2Rpm: null,
                    cpuTempC: cpuC,
                    cpuSampleMonoSeconds: cpuMono,
                    gpuTempC: gpuC,
                    gpuSampleMonoSeconds: gpuMono,
                    ecSensorsEnabled: ecEnabled,
                    nowUtc: _host.Clock.UtcNow,
                    updateFanTach: false);

                if (fanTickRes is not null)
                {
                    UpdateCachedJournal(_host.Journal.ReadDetailed());
                    _logger.Log("THERMAL_WATCHDOG", $"{fanTickRes.Message} (ok={fanTickRes.Succeeded})", Config.PersistDiagnosticLogs);
                    SetBanner(fanTickRes.Succeeded ? fanTickRes.Message : $"Fan Auto unconfirmed — Retry: {fanTickRes.Message}", isSuccess: false);
                    StateUpdated?.Invoke();
                }

                Interlocked.Exchange(ref _consecutiveWatchdogErrors, 0);
            }
            catch (Exception ex)
            {
                int count = Interlocked.Increment(ref _consecutiveWatchdogErrors);
                DateTimeOffset now = _host.Clock.UtcNow;
                if (count == 1 || (now - _lastWatchdogErrorLogUtc) >= TimeSpan.FromSeconds(30))
                {
                    _lastWatchdogErrorLogUtc = now;
                    _logger.Log("WATCHDOG_ERROR", $"Thermal watchdog loop error (#{count}): {ex.GetType().Name}: {ex.Message}", Config.PersistDiagnosticLogs);
                }
                if (count >= 2)
                {
                    try
                    {
                        OperationResult revertRes = _fanCoordinator.RequestAutoRevert(
                            $"Thermal watchdog error ({ex.GetType().Name}) — returning fans to OEM Auto.",
                            RazerSafePerfPreset.Balanced,
                            isEmergency: true);
                        UpdateCachedJournal(_host.Journal.ReadDetailed());
                        SetBanner(revertRes.Succeeded ? revertRes.Message : $"Fan Auto unconfirmed — Retry: {revertRes.Message}", isSuccess: false);
                        StateUpdated?.Invoke();
                    }
                    catch (Exception revertEx)
                    {
                        _logger.Log("WATCHDOG_ERROR", $"Emergency revert after watchdog error failed: {revertEx.GetType().Name}: {revertEx.Message}", Config.PersistDiagnosticLogs);
                    }
                }
            }
        }
    }

    public void SetUiVisible(bool visible)
    {
        _isUiVisible = visible;
        if (!visible)
        {
            _host.Gpu.ReleaseLivePollingHandles();
        }
        else if (!_isSuspended)
        {
            // Immediately fetch full live telemetry off the UI thread so graphs/sensors wake smoothly.
            RequestBackgroundWake(evaluateAndApply: false);
        }
    }

    public void HandleSessionSwitch(SessionSwitchReason reason)
    {
        if (reason == SessionSwitchReason.SessionLock)
        {
            _isSessionLocked = true;
        }
        else if (reason == SessionSwitchReason.SessionUnlock)
        {
            _isSessionLocked = false;
            RequestBackgroundWake(evaluateAndApply: true);
        }
    }

    public void HandleDisplaySettingsChanged()
    {
        _host.HandleDisplaySettingsChanged();
        if (_isUiVisible && !_isSuspended)
        {
            RequestBackgroundWake(evaluateAndApply: false);
        }
    }

    public void HandlePowerModeChanged(PowerModes mode)
    {
        if (mode == PowerModes.Suspend)
        {
            _isSuspended = true;
            _statusChangeDebounceTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _logger.Log("POWER", "System entering Modern Standby / Suspend — closing EC HID handle.", Config.PersistDiagnosticLogs);
            Task.Run(() => RunSafelyCore("POWER", () =>
            {
                OperationResult? fanRes = _fanCoordinator.HandleSuspend();
                if (fanRes is not null)
                {
                    UpdateCachedJournal(_host.Journal.ReadDetailed());
                    _logger.Log("OEM_FAN", $"Suspend Auto revert (ok={fanRes.Succeeded}): {fanRes.Message}", Config.PersistDiagnosticLogs);
                }
                _host.HandleSuspend();
            }));
            return;
        }

        if (mode == PowerModes.Resume)
        {
            _isSuspended = false;
            lock (_thermalSampleLock)
            {
                _lastCpuCapturedUtc = null;
                _lastCpuSampleMono = null;
                _lastGpuCapturedUtc = null;
                _lastGpuSampleMono = null;
            }
            _logger.Log("POWER", "System resumed from sleep — refreshing inventory and governor.", Config.PersistDiagnosticLogs);
            Task.Run(() => RunSafelyCore("POWER", () =>
            {
                if (_isSuspended) return;
                OperationResult? fanRes = _fanCoordinator.HandleResume();
                if (fanRes is not null)
                {
                    UpdateCachedJournal(_host.Journal.ReadDetailed());
                    _logger.Log("OEM_FAN", $"Resume Auto revert (ok={fanRes.Succeeded}): {fanRes.Message}", Config.PersistDiagnosticLogs);
                }
                _host.Governor.Reset();
                RefreshInventoryLocked();
                RefreshTickLocked(evaluateAndApply: true);
            }));
            return;
        }

        if (mode == PowerModes.StatusChange && !_isSuspended)
        {
            _host.HandlePowerSourceChanged();
            // Debounce 750ms to coalesce rapid USB-C PD negotiation bursts.
            try
            {
                _statusChangeDebounceTimer.Change(750, Timeout.Infinite);
            }
            catch
            {
                // Ignore if disposed during shutdown.
            }
        }
    }

    public void RefreshFullInventory() => RunSafely("INVENTORY", () =>
    {
        RefreshInventoryLocked();
        RefreshTickLocked(evaluateAndApply: false);
    });

    private void RefreshInventoryLocked()
    {
        Inventory = _host.CollectInventory();
        FingerprintValid = Config.AccessLevel == AccessLevel.Level1WindowsSafe
            ? _host.FingerprintCache.VerifyOrInitialize(Inventory.Fingerprint).MatchesOrInitialized
            : _host.FingerprintCache.VerifyReadOnly(Inventory.Fingerprint).Valid;
        BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(Inventory.Conflicts);
        HasActiveConflict = BlockingConflictNames.Count > 0;
        HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(Inventory.Conflicts);
        _lastConflictCheckUtc = _host.Clock.UtcNow;
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        JournalReadResult journalRead = _host.Journal.ReadDetailed();
        CachedJournalStatus = journalRead.Status;
        CachedJournal = journalRead.Data;
        CachedCrashGuard = _host.CrashGuard.Load();
        Interlocked.Increment(ref _inventoryVersion);
    }

    private void RefreshTickLocked(bool evaluateAndApply)
    {
        if (_disposed || _isSuspended)
        {
            return;
        }

        // Only scan for competing processes every 30s when Level 1 is active or UI is visible.
        bool shouldCheckConflicts = Config.AccessLevel == AccessLevel.Level1WindowsSafe || _isUiVisible;
        if (shouldCheckConflicts && (_host.Clock.UtcNow - _lastConflictCheckUtc) >= TimeSpan.FromSeconds(30))
        {
            IReadOnlyList<ConflictEntry> detected = _host.Conflicts.DetectConflicts();
            BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(detected);
            HasActiveConflict = BlockingConflictNames.Count > 0;
            HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(detected);
            _lastConflictCheckUtc = _host.Clock.UtcNow;
        }

        TelemetryPollScope scope = _isUiVisible
            ? TelemetryPollScope.FullUiVisible
            : TelemetryPollScope.BackgroundMinimal;

        Snapshot = _host.CollectTelemetry(Config, suspended: _isSuspended, displayOff: _isSessionLocked, scope: scope);
        History.Add(Snapshot);
        UpdateMonotonicThermalTimestamps(Snapshot);

        if (_fanCoordinator.GetStatus().State == FanControlState.ManualConfirmed &&
            Snapshot.Thermal.EcFanMode is { IsAvailable: true, Value: "Auto" } &&
            _fanCoordinator.HandleExternalAutoOverride("External controller (e.g. Razer Synapse) returned fans to OEM Auto."))
        {
            UpdateCachedJournal(_host.Journal.ReadDetailed());
            _logger.Log("THERMAL_WATCHDOG", "Yielded manual fan supervision: fresh EC read-back reported Auto.", Config.PersistDiagnosticLogs);
            SetBanner("Fans returned to OEM Auto externally — Power Tray yielded manual control.", isSuccess: true);
        }

        if (_fanCoordinator.IsSupervisionActive)
        {
            int? fan1 = Snapshot.Thermal.Fan1Rpm.IsAvailable ? Snapshot.Thermal.Fan1Rpm.Value : null;
            int? fan2 = Snapshot.Thermal.Fan2Rpm.IsAvailable ? Snapshot.Thermal.Fan2Rpm.Value : null;
            var (cpuC, cpuMono, gpuC, gpuMono) = CaptureFirmwareTempsForWatchdog(Snapshot.Thermal);
            OperationResult? fanTickRes = _fanCoordinator.EvaluateTelemetryTick(
                fan1, fan2, cpuC, cpuMono, gpuC, gpuMono, Config.EnableReadOnlyEcSensors, _host.Clock.UtcNow);
            if (fanTickRes is not null)
            {
                UpdateCachedJournal(_host.Journal.ReadDetailed());
                _logger.Log("THERMAL_WATCHDOG", $"{fanTickRes.Message} (ok={fanTickRes.Succeeded})", Config.PersistDiagnosticLogs);
                SetBanner(fanTickRes.Succeeded ? fanTickRes.Message : $"Fan Auto unconfirmed — Retry: {fanTickRes.Message}", isSuccess: false);
            }
        }

        Decision = _host.Governor.Evaluate(Snapshot, Config, FingerprintValid, HasActiveConflict, BlockingConflictNames);

        if (evaluateAndApply &&
            Config.AccessLevel == AccessLevel.Level1WindowsSafe &&
            Decision.ShouldApply)
        {
            SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: false);
            OperationResult res = _host.Executor.ApplyProfile(
                Decision.EffectivePolicy,
                Config.PowerStrategy,
                ctx,
                alsoApplyPreferredRefreshRate: Config.AutoSwitchRefreshRate,
                preferredHighRefreshHz: Config.PreferredHighRefreshHz);

            UpdateCachedJournal(_host.Journal.ReadDetailed());

            if (res.Succeeded)
            {
                _host.Governor.MarkApplied(Decision.TargetProfile, Decision.DrainConstraintStep, Snapshot.CapturedAtUtc);
                SetBanner(res.Message, isSuccess: true);
                _logger.Log("ADAPTIVE", $"Applied {Decision.EffectivePolicy.DisplayName} (step={Decision.DrainConstraintStep}, source={Decision.ClassifiedSource}): {res.Message}", Config.PersistDiagnosticLogs);
                if (Config.NotifyOnChange)
                {
                    NotificationRequested?.Invoke("Power Tray Adaptive", $"{Decision.EffectivePolicy.DisplayName} mode applied.");
                }
            }
            else
            {
                SetBanner(res.Message, isSuccess: false);
                _logger.Log("ADAPTIVE_DENY", $"Rejected/failed {Decision.EffectivePolicy.DisplayName}: {res.Message}", Config.PersistDiagnosticLogs);
            }
        }

        StateUpdated?.Invoke();
    }

    public void SetAccessLevel(AccessLevel level) => RunSafely("ACCESS_LEVEL", () =>
    {
        if (level != AccessLevel.Level0Monitoring && level != AccessLevel.Level1WindowsSafe)
        {
            SetBanner("Only Level 0 (Monitoring) and Level 1 (Windows Safe Control) exist in Power Tray.", isSuccess: false);
            StateUpdated?.Invoke();
            return;
        }

        Config.AccessLevel = level;
        if (level == AccessLevel.Level0Monitoring)
        {
            Config.AdaptiveEnabled = false;
            Config.ManualPinnedProfile = null;
            if (_fanCoordinator.IsSupervisionActive)
            {
                OperationResult revertRes = _fanCoordinator.RequestAutoRevert("Power Control paused — fans returned to OEM Auto.", RazerSafePerfPreset.Balanced, isEmergency: true);
                UpdateCachedJournal(_host.Journal.ReadDetailed());
                if (!revertRes.Succeeded)
                {
                    SignalWatchdog();
                    SetBanner($"Fan Auto unconfirmed — Retry: {revertRes.Message}", isSuccess: false);
                }
            }
        }
        else
        {
            FingerprintValid = _host.FingerprintCache.VerifyOrInitialize(Inventory.Fingerprint).MatchesOrInitialized;
            IReadOnlyList<ConflictEntry> detected = _host.Conflicts.DetectConflicts();
            BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(detected);
            HasActiveConflict = BlockingConflictNames.Count > 0;
            HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(detected);
            _lastConflictCheckUtc = _host.Clock.UtcNow;
        }
        _host.ConfigStore.Save(Config);
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        Interlocked.Increment(ref _inventoryVersion);
        SetBanner(
            level == AccessLevel.Level1WindowsSafe
                ? "Power Control enabled. Your original Windows plan remains untouched."
                : "Switched to read-only monitoring.",
            isSuccess: true);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SelectProfile(ProfileId profileId) => RunSafely("PROFILE", () =>
    {
        if (Config.AccessLevel != AccessLevel.Level1WindowsSafe)
        {
            SetBanner("Turn on Power Control first to switch modes.", isSuccess: false);
            StateUpdated?.Invoke();
            return;
        }

        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        IReadOnlyList<ConflictEntry> detected = _host.Conflicts.DetectConflicts();
        BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(detected);
        HasActiveConflict = BlockingConflictNames.Count > 0;
        HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(detected);
        _lastConflictCheckUtc = _host.Clock.UtcNow;
        if (HasActiveConflict)
        {
            string who = string.Join(", ", BlockingConflictNames);
            SetBanner($"Cannot switch mode while {who} is running. Exit {who} and retry.", isSuccess: false);
            StateUpdated?.Invoke();
            return;
        }

        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        ProfilePolicy policy = ProfileCatalog.Get(profileId);
        OperationResult res = _host.Executor.ApplyProfile(
            policy,
            Config.PowerStrategy,
            ctx,
            alsoApplyPreferredRefreshRate: Config.AutoSwitchRefreshRate,
            preferredHighRefreshHz: Config.PreferredHighRefreshHz);

        UpdateCachedJournal(_host.Journal.ReadDetailed());
        SetBanner(res.Message, isSuccess: res.Succeeded);
        _logger.Log(res.Succeeded ? "PROFILE" : "PROFILE_DENY", $"User selected {profileId}: {res.Message}", Config.PersistDiagnosticLogs);
        if (res.Succeeded)
        {
            Config.ManualPinnedProfile = profileId;
            Config.AdaptiveEnabled = false;
            _host.ConfigStore.Save(Config);
            _host.Governor.MarkApplied(profileId, 0, Snapshot.CapturedAtUtc);
            RefreshInventoryLocked();
            if (Config.NotifyOnChange)
            {
                int? liveHz = _host.Display.GetPrimaryCurrentMode()?.RefreshHz;
                string hzPart = liveHz.HasValue ? $" • {liveHz.Value} Hz" : string.Empty;
                NotificationRequested?.Invoke("Power Tray", $"{policy.DisplayName} mode active{hzPart}.");
            }
        }
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetAdaptiveEnabled(bool enabled) => RunSafely("ADAPTIVE", () =>
    {
        Config.AdaptiveEnabled = enabled;
        if (enabled)
        {
            Config.ManualPinnedProfile = null;
            _host.Governor.Reset();
        }
        _host.ConfigStore.Save(Config);
        SetBanner(enabled ? "Adaptive Mode enabled." : "Adaptive Mode paused.", isSuccess: true);
        RefreshTickLocked(evaluateAndApply: enabled);
    });

    public void SetDeclaredAdapter(UserDeclaredAdapter adapter) => RunSafely("ADAPTER", () =>
    {
        Config.DeclaredExternalAdapter = adapter;
        _host.ConfigStore.Save(Config);
        _host.Governor.Reset();
        RefreshTickLocked(evaluateAndApply: true);
    });

    public void SetPowerStrategy(PowerControlStrategy strategy) => RunSafely("STRATEGY", () =>
    {
        Config.PowerStrategy = strategy;
        _host.ConfigStore.Save(Config);
        SetBanner($"Power strategy updated to {strategy}.", isSuccess: true);
        StateUpdated?.Invoke();
    });

    public void SetAutoRefreshRate(bool enabled) => RunSafely("SETTINGS", () =>
    {
        Config.AutoSwitchRefreshRate = enabled;
        if (enabled && !Config.PreferredHighRefreshHz.HasValue)
        {
            int? curHz = _host.Display.GetPrimaryCurrentMode()?.RefreshHz;
            if (curHz is > 60)
            {
                Config.PreferredHighRefreshHz = curHz;
            }
        }
        _host.ConfigStore.Save(Config);
        StateUpdated?.Invoke();
    });

    public void SetAllowRegistryGpuPrefs(bool enabled) => RunSafely("SETTINGS", () =>
    {
        Config.AllowRegistryGpuPreferences = enabled;
        _host.ConfigStore.Save(Config);
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        Interlocked.Increment(ref _inventoryVersion);
        StateUpdated?.Invoke();
    });

    public void SetRestoreOnExit(bool enabled) => RunSafely("SETTINGS", () =>
    {
        Config.RestoreOnFullExit = enabled;
        _host.ConfigStore.Save(Config);
        StateUpdated?.Invoke();
    });

    public void SetStartWithWindows(bool enabled) => RunSafely("STARTUP_REG", () =>
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (enabled)
            {
                string exePath = Environment.ProcessPath ?? string.Empty;
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue("PowerTray", $"\"{exePath}\" --minimized");
                }
            }
            else
            {
                key.DeleteValue("PowerTray", throwOnMissingValue: false);
            }

            Config.StartWithWindows = enabled;
            _host.ConfigStore.Save(Config);
            SetBanner(
                enabled
                    ? "Auto-start enabled in HKCU Run key."
                    : "Auto-start disabled.",
                isSuccess: true);
        }
        catch (Exception ex)
        {
            _logger.Log("STARTUP_REG_ERROR", $"Could not update startup setting: {ex.Message}", Config.PersistDiagnosticLogs);
            SetBanner($"Could not update startup setting: {ex.Message}", isSuccess: false);
        }
        StateUpdated?.Invoke();
    });

    public void SetNotifyOnChange(bool enabled) => RunSafely("SETTINGS", () =>
    {
        Config.NotifyOnChange = enabled;
        _host.ConfigStore.Save(Config);
        StateUpdated?.Invoke();
    });

    public void SetPersistDiagnosticLogs(bool enabled) => RunSafely("SETTINGS", () =>
    {
        Config.PersistDiagnosticLogs = enabled;
        _host.ConfigStore.Save(Config);
        if (enabled)
        {
            _logger.Log("SETTINGS", "Diagnostic event logging enabled.", enabled: true);
        }
        StateUpdated?.Invoke();
    });

    public void SetAutoCheckForUpdates(bool enabled) => RunSafely("SETTINGS", () =>
    {
        Config.AutoCheckForUpdates = enabled;
        _host.ConfigStore.Save(Config);
        _logger.Log("UPDATE", $"AutoCheckForUpdates={enabled}", Config.PersistDiagnosticLogs);
        StateUpdated?.Invoke();
    });

    public void MaybeAutoCheckForUpdates()
    {
        if (_disposed || !Config.AutoCheckForUpdates) return;
        if ((_host.Clock.UtcNow - _lastUpdateCheckUtc) < TimeSpan.FromHours(6)) return;
        CheckForUpdatesAsync(isAutomatic: true);
    }

    public void CheckForUpdatesAsync(bool isAutomatic = false)
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _updateCheckInFlight, 1, 0) != 0) return;

        lock (_cacheLock)
        {
            _isCheckingForUpdates = true;
            _updateStatusMessage = "Checking GitHub Releases…";
        }
        StateUpdated?.Invoke();

        Task.Run(async () =>
        {
            try
            {
                UpdateCheckResult res = await _updater.CheckForUpdatesAsync(AppVersionInfo.Current, _cts.Token).ConfigureAwait(false);
                lock (_cacheLock)
                {
                    _latestUpdate = res;
                    _updateStatusMessage = res.Message;
                    _isCheckingForUpdates = false;
                    // Throttle even on transient errors during auto-checks so opening the flyout never spams GitHub.
                    if (res.Status != UpdateCheckStatus.Error || isAutomatic)
                    {
                        _lastUpdateCheckUtc = _host.Clock.UtcNow;
                    }
                }
                _logger.Log("UPDATE", $"Check status={res.Status} latest={res.LatestVersion ?? "none"} auto={isAutomatic}", Config.PersistDiagnosticLogs);
                if (!isAutomatic && res.Status == UpdateCheckStatus.UpdateAvailable)
                {
                    SetBanner($"Update available: v{res.LatestVersion}. Open Settings to review release notes and install.", isSuccess: true);
                }
            }
            catch (OperationCanceledException)
            {
                lock (_cacheLock)
                {
                    _isCheckingForUpdates = false;
                    _updateStatusMessage = "Update check cancelled.";
                }
            }
            catch (Exception ex)
            {
                lock (_cacheLock)
                {
                    _isCheckingForUpdates = false;
                    _updateStatusMessage = $"Update check failed: {ex.Message}";
                    if (isAutomatic)
                    {
                        _lastUpdateCheckUtc = _host.Clock.UtcNow;
                    }
                }
                _logger.Log("UPDATE_ERROR", $"Check failed: {ex.GetType().Name}: {ex.Message}", Config.PersistDiagnosticLogs);
            }
            finally
            {
                Interlocked.Exchange(ref _updateCheckInFlight, 0);
                if (!_disposed) StateUpdated?.Invoke();
            }
        });
    }

    public void ApplyAvailableUpdateAsync()
    {
        if (_disposed) return;

        UpdateCheckResult? latest;
        lock (_cacheLock)
        {
            latest = _latestUpdate;
        }

        if (!ReleaseUpdateService.IsCryptographicAuthenticityConfigured || latest?.SignatureAsset is null)
        {
            OpenReleaseUrl(latest?.ReleasePageUrl);
            lock (_cacheLock)
            {
                _updateStatusMessage = "Opened GitHub Releases — automatic in-app install is disabled until releases are cryptographically signed.";
            }
            StateUpdated?.Invoke();
            return;
        }

        if (latest.Status != UpdateCheckStatus.UpdateAvailable ||
            (latest.PortableZipAsset is null && latest.SetupExeAsset is null) ||
            latest.ChecksumsAsset is null)
        {
            lock (_cacheLock)
            {
                _updateStatusMessage = "No signed update package is currently ready to install.";
            }
            StateUpdated?.Invoke();
            return;
        }

        if (_fanCoordinator.IsSupervisionActive || CachedJournal.HasFanSafetyObligation || CachedJournal.HasAnyPendingResource)
        {
            string msg = "Update blocked: return fans to OEM Auto and resolve any pending restore changes before updating.";
            lock (_cacheLock)
            {
                _updateStatusMessage = msg;
            }
            SetBanner(msg, isSuccess: false);
            StateUpdated?.Invoke();
            return;
        }

        if (Interlocked.CompareExchange(ref _updateApplyInFlight, 1, 0) != 0) return;

        lock (_cacheLock)
        {
            _isApplyingUpdate = true;
            _updateStatusMessage = $"Preparing v{latest.LatestVersion}…";
        }
        StateUpdated?.Invoke();

        Task.Run(async () =>
        {
            try
            {
                var progress = new Progress<string>(status =>
                {
                    lock (_cacheLock)
                    {
                        _updateStatusMessage = status;
                    }
                    if (!_disposed) StateUpdated?.Invoke();
                });

                string installDir = AppContext.BaseDirectory;
                var stage = await _updater.DownloadAndStageUpdateAsync(latest, installDir, progress, _cts.Token).ConfigureAwait(false);
                if (!stage.Succeeded || string.IsNullOrWhiteSpace(stage.ScriptPath))
                {
                    lock (_cacheLock)
                    {
                        _isApplyingUpdate = false;
                        _updateStatusMessage = stage.Message;
                    }
                    SetBanner(stage.Message, isSuccess: false);
                    _logger.Log("UPDATE_ERROR", $"Stage failed: {stage.Message}", Config.PersistDiagnosticLogs);
                    return;
                }

                // Re-check hardware safety state right before launching the updater script.
                if (_fanCoordinator.IsSupervisionActive || CachedJournal.HasFanSafetyObligation || CachedJournal.HasAnyPendingResource)
                {
                    string blockedMsg = "Update paused before restart: return fans to OEM Auto and resolve pending changes first.";
                    lock (_cacheLock)
                    {
                        _isApplyingUpdate = false;
                        _updateStatusMessage = blockedMsg;
                    }
                    SetBanner(blockedMsg, isSuccess: false);
                    return;
                }

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    WorkingDirectory = Path.GetTempPath(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-ExecutionPolicy");
                psi.ArgumentList.Add("Bypass");
                psi.ArgumentList.Add("-WindowStyle");
                psi.ArgumentList.Add("Hidden");
                psi.ArgumentList.Add("-File");
                psi.ArgumentList.Add(stage.ScriptPath);

                using var proc = System.Diagnostics.Process.Start(psi);
                if (proc is null)
                {
                    lock (_cacheLock)
                    {
                        _isApplyingUpdate = false;
                        _updateStatusMessage = "Could not start the detached updater helper.";
                    }
                    return;
                }

                lock (_cacheLock)
                {
                    _updateStatusMessage = $"Verified v{latest.LatestVersion}. Restarting to apply update…";
                }
                _logger.Log("UPDATE", $"Launched verified updater script for v{latest.LatestVersion}.", Config.PersistDiagnosticLogs);
            }
            catch (OperationCanceledException)
            {
                lock (_cacheLock)
                {
                    _isApplyingUpdate = false;
                    _updateStatusMessage = "Update download cancelled.";
                }
            }
            catch (Exception ex)
            {
                lock (_cacheLock)
                {
                    _isApplyingUpdate = false;
                    _updateStatusMessage = $"Update failed: {ex.Message}";
                }
                SetBanner($"Update failed: {ex.Message}", isSuccess: false);
                _logger.Log("UPDATE_ERROR", $"Apply failed: {ex.GetType().Name}: {ex.Message}", Config.PersistDiagnosticLogs);
            }
            finally
            {
                Interlocked.Exchange(ref _updateApplyInFlight, 0);
                if (!_disposed) StateUpdated?.Invoke();
            }
        });
    }

    public void OpenReleasesPage() => OpenReleaseUrl(ReleaseUpdateService.ReleasesPageUrl);

    private static void OpenReleaseUrl(string? url)
    {
        string safeUrl = url is not null &&
                         url.StartsWith($"https://github.com/{ReleaseUpdateService.RepoOwner}/{ReleaseUpdateService.RepoName}/", StringComparison.OrdinalIgnoreCase)
            ? url
            : ReleaseUpdateService.ReleasesPageUrl;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(safeUrl)
            {
                UseShellExecute = true,
            });
        }
        catch
        {
            // Ignore browser launch error.
        }
    }

    public void OpenLogsFolder()
    {
        try
        {
            PowerTrayPaths.EnsureDataDirectory();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = PowerTrayPaths.LogsDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            SetBanner($"Could not open logs folder: {ex.Message}", isSuccess: false);
            StateUpdated?.Invoke();
        }
    }

    public void SetEnableReadOnlyEcSensors(bool enabled) => RunSafely("EC_SENSORS", () =>
    {
        Config.EnableReadOnlyEcSensors = enabled;
        if (!enabled && _fanCoordinator.IsSupervisionActive)
        {
            OperationResult revertRes = _fanCoordinator.RequestAutoRevert("EC sensors disabled — fans returned to OEM Auto.", RazerSafePerfPreset.Balanced, isEmergency: true);
            UpdateCachedJournal(_host.Journal.ReadDetailed());
            if (!revertRes.Succeeded)
            {
                SignalWatchdog();
                SetBanner($"Fan Auto unconfirmed — Retry: {revertRes.Message}", isSuccess: false);
            }
        }
        _host.ConfigStore.Save(Config);
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        Interlocked.Increment(ref _inventoryVersion);
        SetBanner(
            enabled
                ? "Read-only hardware thermal & fan sensors enabled."
                : "Read-only Razer EC sensors paused (ACPI thermal fallback active).",
            isSuccess: true);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetRefreshRate(int refreshHz) => RunSafely("DISPLAY", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        int? previousHz = Snapshot.PrimaryDisplay?.RefreshHz;
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _host.Executor.SetRefreshRate(refreshHz, ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        _logger.Log(res.Succeeded ? "DISPLAY" : "DISPLAY_DENY", $"Refresh rate {refreshHz} Hz: {res.Message}", Config.PersistDiagnosticLogs);
        SetBanner(
            res.Succeeded && previousHz.HasValue && previousHz.Value != refreshHz
                ? $"✓ Display verified at {refreshHz} Hz (was {previousHz.Value} Hz)."
                : res.Message,
            isSuccess: res.Succeeded);
        if (res.Succeeded)
        {
            ProfileId activeProfile = Config.ManualPinnedProfile ?? Decision.TargetProfile;
            if (refreshHz > 60 || activeProfile is ProfileId.Balanced or ProfileId.Compute or ProfileId.Performance)
            {
                Config.PreferredHighRefreshHz = refreshHz;
                _host.ConfigStore.Save(Config);
            }
            RefreshInventoryLocked();
            if (Config.NotifyOnChange && previousHz != refreshHz)
            {
                NotificationRequested?.Invoke("Display Refresh Rate Changed", $"Primary display verified at {refreshHz} Hz.");
            }
        }
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetGpuPreference(string exePath, GpuPreferenceMode mode) => RunSafely("GPU_PREFS", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _host.Executor.SetGpuPreference(exePath, mode, ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        SetBanner(res.Message, isSuccess: res.Succeeded);
        RefreshInventoryLocked();
        StateUpdated?.Invoke();
    });

    public void OptimizeEverydayGpuApps() => RunSafely("GPU_PREFS", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        var currentEntries = _host.GpuPreferences.ReadKnownPreferences();
        OperationResult res = _host.Executor.OptimizeRecommendedIntegratedGpuApps(currentEntries, ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        _logger.Log(res.Succeeded ? "GPU_PREFS" : "GPU_PREFS_DENY", res.Message, Config.PersistDiagnosticLogs);
        SetBanner(res.Message, isSuccess: res.Succeeded);
        RefreshInventoryLocked();
        StateUpdated?.Invoke();
    });

    public void OpenWindowsGraphicsSettings() => _host.GpuPreferences.OpenWindowsGraphicsSettings();

    public void ApproveCurrentFingerprint() => RunSafely("FINGERPRINT", () =>
    {
        HardwareFingerprint fp = _host.SystemInfo.ReadFingerprint();
        _host.FingerprintCache.ApproveCurrent(fp);
        FingerprintValid = true;
        SetBanner("Updated hardware/BIOS fingerprint approved.", isSuccess: true);
        StateUpdated?.Invoke();
    });

    public void SetAllowAuditedOemHidControls(bool enabled) => RunSafely("OEM_HID", () =>
    {
        if (!enabled && _fanCoordinator.IsSupervisionActive)
        {
            OperationResult revertRes = _fanCoordinator.RequestAutoRevert("OEM HID controls disabled — fans returned to OEM Auto.", RazerSafePerfPreset.Balanced, isEmergency: true);
            UpdateCachedJournal(_host.Journal.ReadDetailed());
            if (!revertRes.Succeeded)
            {
                SignalWatchdog();
                SetBanner($"Fan Auto unconfirmed — Retry: {revertRes.Message}", isSuccess: false);
            }
        }
        Config.AllowAuditedOemHidControls = enabled;
        HasRazerOemCoexistenceWarning = enabled && Win32ConflictDetector.HasRazerOemControllerRunning(_host.Conflicts.DetectConflicts());
        _host.ConfigStore.Save(Config);
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        Interlocked.Increment(ref _inventoryVersion);
        _logger.Log("OEM_HID", $"AllowAuditedOemHidControls={enabled}", Config.PersistDiagnosticLogs);
        SetBanner(
            enabled
                ? "Opt-in Razer Blade 16 (0x029F) controls enabled (thermal watchdog active at ≥82°C CPU / ≥78°C GPU)."
                : "Razer Blade 16 HID write controls disabled (monitoring only).",
            isSuccess: true);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetUseWindowsAccentColor(bool enabled) => RunSafely("THEME", () =>
    {
        Config.UseWindowsAccentColor = enabled;
        _host.ConfigStore.Save(Config);
        ThemePreferenceChanged?.Invoke();
        StateUpdated?.Invoke();
    });

    public void SetOemFanAuto() => RunSafely("OEM_FAN", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        UpdateMonotonicThermalTimestamps(Snapshot);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _fanCoordinator.RequestAutoRevert("Fans returned to OEM Auto.", targetPreset: null, isEmergency: false, userCtx: ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        if (_fanCoordinator.IsSupervisionActive) SignalWatchdog();
        _logger.Log(res.Succeeded ? "OEM_FAN" : "OEM_FAN_DENY", res.Message, Config.PersistDiagnosticLogs);
        SetBanner(res.Succeeded ? res.Message : $"Fan Auto unconfirmed — Retry: {res.Message}", isSuccess: res.Succeeded);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetOemFanManualRpm(int rpm) => RunSafely("OEM_FAN", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        UpdateMonotonicThermalTimestamps(Snapshot);
        var (cpuC, cpuMono, gpuC, gpuMono) = CaptureFirmwareTempsForWatchdog(Snapshot.Thermal);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _fanCoordinator.RequestManualRpm(
            rpm, ctx, cpuC, cpuMono, gpuC, gpuMono, Config.EnableReadOnlyEcSensors);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        if (_fanCoordinator.IsSupervisionActive) SignalWatchdog();
        _logger.Log(res.Succeeded ? "OEM_FAN" : "OEM_FAN_DENY", $"Manual {rpm} RPM: {res.Message}", Config.PersistDiagnosticLogs);
        SetBanner(res.Message, isSuccess: res.Succeeded);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetOemPerfPreset(RazerSafePerfPreset preset) => RunSafely("OEM_PERF", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        UpdateMonotonicThermalTimestamps(Snapshot);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _fanCoordinator.ApplySafePerfPreset(preset, ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        if (_fanCoordinator.IsSupervisionActive) SignalWatchdog();
        _logger.Log(res.Succeeded ? "OEM_PERF" : "OEM_PERF_DENY", $"OEM preset {preset}: {res.Message}", Config.PersistDiagnosticLogs);
        SetBanner(res.Message, isSuccess: res.Succeeded);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetOemBatteryChargeLimit(int percent) => RunSafely("OEM_BATT", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _host.Executor.SetOemBatteryChargeLimit(percent, ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        _logger.Log(res.Succeeded ? "OEM_BATT" : "OEM_BATT_DENY", $"Battery Care {percent}%: {res.Message}", Config.PersistDiagnosticLogs);
        SetBanner(res.Message, isSuccess: res.Succeeded);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetOemKeyboardBrightness(int percent) => RunSafely("OEM_KBD", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _host.Executor.SetOemKeyboardBrightness(percent, ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        _logger.Log(res.Succeeded ? "OEM_KBD" : "OEM_KBD_DENY", $"Backlight {percent}%: {res.Message}", Config.PersistDiagnosticLogs);
        SetBanner(res.Message, isSuccess: res.Succeeded);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void SetOemLidLogoPower(bool enabled) => RunSafely("OEM_LOGO", () =>
    {
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        OperationResult res = _host.Executor.SetOemLidLogoPower(enabled, ctx);
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        _logger.Log(res.Succeeded ? "OEM_LOGO" : "OEM_LOGO_DENY", $"Lid logo {(enabled ? "on" : "off")}: {res.Message}", Config.PersistDiagnosticLogs);
        SetBanner(res.Message, isSuccess: res.Succeeded);
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void RestoreOemSettings() => RunSafely("RESTORE", () =>
    {
        Config.AccessLevel = AccessLevel.Level0Monitoring;
        Config.AdaptiveEnabled = false;
        Config.ManualPinnedProfile = null;
        _host.ConfigStore.Save(Config);

        RestoreSummary summary = _host.Executor.RestoreAllDetailed();
        LastRestoreSummary = summary;
        JournalReadResult afterRead = _host.Journal.ReadDetailed();
        UpdateCachedJournal(afterRead);

        bool fanVerified = summary.Resources.Any(r => r.ResourceId is "RestoreOemFanManual" or "RestoreOemFan" && r.IsResolved);
        _fanCoordinator.SyncAfterRestore(afterRead.Data, fanWasVerifiedAuto: fanVerified || (afterRead.IsReadable && !afterRead.Data.HasFanSafetyObligation));
        if (_fanCoordinator.IsSupervisionActive) SignalWatchdog();

        _logger.Log("RESTORE",
            $"RestoreAll complete={summary.IsComplete} pending={summary.PendingCount}: {string.Join(" | ", summary.Resources.Select(r => $"{r.ResourceId}={r.Outcome}"))}",
            Config.PersistDiagnosticLogs);

        if (summary.IsComplete)
        {
            _host.CrashGuard.Reset();
            SetBanner("Original settings restored and verified. Power Tray is now in monitoring mode.", isSuccess: true);
        }
        else
        {
            string details = string.Join("; ", summary.Unresolved.Select(r => $"{r.ResourceLabel}: {r.Message}"));
            if (!string.IsNullOrWhiteSpace(summary.FinalizationError))
            {
                details = string.IsNullOrEmpty(details) ? summary.FinalizationError : $"{details}; {summary.FinalizationError}";
            }
            SetBanner($"Restore incomplete ({summary.PendingCount} pending): {details}", isSuccess: false);
        }

        RefreshInventoryLocked();
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void ExportRedactedDiagnosticsToFile() => RunSafely("EXPORT", () =>
    {
        PowerTrayPaths.EnsureDataDirectory();
        string file = Path.Combine(PowerTrayPaths.LogsDirectory, $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        var payload = new
        {
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Version = AppVersionInfo.Current,
            AccessLevel = Config.AccessLevel,
            Inventory,
            Capabilities,
            Journal = _host.Journal.Load(),
            SafeCoreAudit = _host.SafeCore.GetRecentAuditEntries(100),
            RecentDecision = Decision,
        };
        string json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        string redacted = DiagnosticsRedactor.RedactText(json, Environment.UserName, Environment.MachineName);
        File.WriteAllText(file, redacted);
        SetBanner($"✓ Exported redacted diagnostics to {DiagnosticsRedactor.RedactPath(file)}", isSuccess: true);
        StateUpdated?.Invoke();
    });

    /// <summary>
    /// Updates monotonic sample timestamps ONLY for firmware-reported temperatures.
    /// OS/ACPI fallback readings are strictly ignored so they can never mask stale EC sensors.
    /// </summary>
    private void UpdateMonotonicThermalTimestamps(TelemetrySnapshot snap) =>
        UpdateMonotonicThermalTimestamps(snap.Thermal);

    private void UpdateMonotonicThermalTimestamps(ThermalFanSnapshot thermal)
    {
        double nowMono = _monoClock.ElapsedSeconds;
        int? fwCpu = OemThermalWatchdog.GetFirmwareTempOrNull(thermal.CpuTempC);
        int? fwGpu = OemThermalWatchdog.GetFirmwareTempOrNull(thermal.GpuTempC);
        lock (_thermalSampleLock)
        {
            if (fwCpu.HasValue &&
                (!_lastCpuCapturedUtc.HasValue || thermal.CpuTempC.TimestampUtc > _lastCpuCapturedUtc.Value))
            {
                _lastCpuCapturedUtc = thermal.CpuTempC.TimestampUtc;
                _lastCpuSampleMono = nowMono;
            }
            if (fwGpu.HasValue &&
                (!_lastGpuCapturedUtc.HasValue || thermal.GpuTempC.TimestampUtc > _lastGpuCapturedUtc.Value))
            {
                _lastGpuCapturedUtc = thermal.GpuTempC.TimestampUtc;
                _lastGpuSampleMono = nowMono;
            }
        }
    }

    private (int? CpuTempC, double? CpuMono, int? GpuTempC, double? GpuMono) CaptureFirmwareTempsForWatchdog(ThermalFanSnapshot thermal)
    {
        int? fwCpu = OemThermalWatchdog.GetFirmwareTempOrNull(thermal.CpuTempC);
        int? fwGpu = OemThermalWatchdog.GetFirmwareTempOrNull(thermal.GpuTempC);
        lock (_thermalSampleLock)
        {
            return (fwCpu, _lastCpuSampleMono, fwGpu, _lastGpuSampleMono);
        }
    }

    /// <summary>
    /// Restores normal coordinator operation after the user explicitly cancels an exit prompt
    /// (leaves RecoveryPending intact so manual fan writes remain blocked until Auto is confirmed).
    /// </summary>
    public void CancelShutdown()
    {
        if (!_disposed)
        {
            _fanCoordinator.ResumeAfterCancelledShutdown();
            SignalWatchdog();
        }
    }

    public sealed record ShutdownAttemptResult(bool CanExit, bool FanRecoveryPending, string? ErrorMessage);

    public ShutdownAttemptResult Shutdown(
        bool performRestoreIfConfigured,
        bool forceExitWithRecoveryPending = false,
        int workLockTimeoutMs = 3000)
    {
        if (_disposed) return new ShutdownAttemptResult(true, false, null);
        if (Interlocked.CompareExchange(ref _shutdownInFlight, 1, 0) != 0)
        {
            return new ShutdownAttemptResult(
                CanExit: false,
                FanRecoveryPending: true,
                ErrorMessage: "A previous shutdown / fan Auto-revert attempt is still waiting on hardware I/O.");
        }

        try
        {
            // 1. Quiesce new manual writes FIRST while HID transport & watchdog are still alive.
            _fanCoordinator.QuiesceNewManualWrites();

            bool fanFailed = false;
            string? fanErr = null;
            bool routineRestoreFailed = false;
            bool workLockAcquired = Monitor.TryEnter(_workLock, TimeSpan.FromMilliseconds(Math.Clamp(workLockTimeoutMs, 250, 5000)));
            try
            {
                if (!workLockAcquired)
                {
                    _logger.Log("SHUTDOWN", $"Timed out waiting for background work lock ({workLockTimeoutMs} ms); attempting direct emergency fan Auto release.", Config.PersistDiagnosticLogs);
                }

                // 2. Release manual fan control INDEPENDENTLY of Config.RestoreOnFullExit (does NOT require _workLock).
                if (_fanCoordinator.IsSupervisionActive || CachedJournal.HasFanSafetyObligation)
                {
                    OperationResult fanRes = _fanCoordinator.RequestAutoRevert(
                        "Application exit safety release — fans returned to OEM Auto.",
                        RazerSafePerfPreset.Balanced,
                        isEmergency: true);
                    JournalReadResult jAfterFan = _host.Journal.ReadDetailed();
                    UpdateCachedJournal(jAfterFan);

                    if (!fanRes.Succeeded || !fanRes.WasVerifiedByReadBack || jAfterFan.Data.HasFanSafetyObligation)
                    {
                        fanFailed = true;
                        fanErr = fanRes.Message;
                        if (!forceExitWithRecoveryPending)
                        {
                            SetBanner($"Fan Auto unconfirmed — Retry: {fanErr}", isSuccess: false);
                            StateUpdated?.Invoke();
                            return new ShutdownAttemptResult(CanExit: false, FanRecoveryPending: true, ErrorMessage: fanErr);
                        }
                    }
                }

                // 3. Stop background polling & watchdog now that fan safety attempt finished (or user chose exit-with-recovery-pending).
                _disposed = true;
                _statusChangeDebounceTimer.Dispose();
                _cts.Cancel();
                try { _wakeSignal.Set(); } catch { }
                SignalWatchdog();

                if (workLockAcquired && performRestoreIfConfigured && Config.RestoreOnFullExit)
                {
                    RestoreSummary summary = _host.Executor.RestoreAllDetailed();
                    LastRestoreSummary = summary;
                    routineRestoreFailed = !summary.IsComplete;
                    if (!summary.IsComplete && !forceExitWithRecoveryPending && summary.HasSafetyFailure)
                    {
                        _logger.Log("SHUTDOWN", $"Exit continuing with unresolved recovery (pending={summary.PendingCount}).", Config.PersistDiagnosticLogs);
                    }
                }
                else if (workLockAcquired && !fanFailed)
                {
                    _host.Executor.TryMarkRetainedOnCleanExit(out _);
                }
                else if (!workLockAcquired)
                {
                    routineRestoreFailed = performRestoreIfConfigured && Config.RestoreOnFullExit;
                }

                if (!fanFailed && !routineRestoreFailed && workLockAcquired)
                {
                    _host.CrashGuard.MarkCleanExit();
                    _logger.Log("SHUTDOWN", $"Clean shutdown (restoreIfConfigured={performRestoreIfConfigured && Config.RestoreOnFullExit}).", Config.PersistDiagnosticLogs);
                }
                else
                {
                    _logger.Log("SHUTDOWN", $"Shutdown with unresolved state (workLock={workLockAcquired}, fanFailed={fanFailed}, routineFailed={routineRestoreFailed}).", Config.PersistDiagnosticLogs);
                }
            }
            finally
            {
                if (workLockAcquired)
                {
                    Monitor.Exit(_workLock);
                }
            }

            if (_watchdogThread.IsAlive)
            {
                _watchdogThread.Join(TimeSpan.FromSeconds(1.5));
            }

            if (_workerThread.IsAlive)
            {
                _workerThread.Join(TimeSpan.FromSeconds(2));
            }

            if (!_workerThread.IsAlive && !_watchdogThread.IsAlive)
            {
                bool disposeLock = Monitor.TryEnter(_workLock, TimeSpan.FromSeconds(1));
                try
                {
                    if (disposeLock)
                    {
                        _host.Dispose();
                    }
                }
                finally
                {
                    if (disposeLock)
                    {
                        Monitor.Exit(_workLock);
                    }
                }

                _watchdogSignal.Dispose();
                _wakeSignal.Dispose();
                _cts.Dispose();
                if (Volatile.Read(ref _updateCheckInFlight) == 0 && Volatile.Read(ref _updateApplyInFlight) == 0)
                {
                    _updater.Dispose();
                }
            }
            else
            {
                _logger.Log("SHUTDOWN", $"Skipping native host disposal because background thread did not exit in time (workerAlive={_workerThread.IsAlive}, watchdogAlive={_watchdogThread.IsAlive}).", Config.PersistDiagnosticLogs);
            }

            return new ShutdownAttemptResult(true, fanFailed, fanErr);
        }
        finally
        {
            Volatile.Write(ref _shutdownInFlight, 0);
        }
    }

    public void Dispose() => _ = Shutdown(performRestoreIfConfigured: false, forceExitWithRecoveryPending: true);
}
