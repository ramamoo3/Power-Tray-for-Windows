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
/// All Win32 / PDH / process work runs on a single serialized background worker — NEVER on the WPF UI thread.
/// </summary>
internal sealed class AppController : IDisposable
{
    private readonly WindowsPlatformHost _host = new();
    private readonly DiagnosticLogger _logger = new();
    private readonly StopwatchMonotonicClock _monoClock = new();
    private readonly FanControlCoordinator _fanCoordinator;
    private readonly ReleaseUpdateService _updater = new();
    private readonly object _workLock = new();
    private readonly object _cacheLock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _wakeSignal = new(false);
    private readonly System.Threading.Timer _statusChangeDebounceTimer;
    private readonly Thread _workerThread;
    private readonly Thread _watchdogThread;
    private readonly AutoResetEvent _fanWake = new(false);
    private Task<ThermalFanSnapshot>? _sensorTask;
    private double _sensorStarted;
    private long _coolingSession;

    private DateTimeOffset _lastConflictCheckUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPollErrorLogUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSupplyWarnLogUtc = DateTimeOffset.MinValue;
    private int _consecutivePollErrors;
    private int _shutdownInFlight;
    private int _updateCheckInFlight;
    private int _updateApplyInFlight;
    private DateTimeOffset _lastUpdateCheckUtc = DateTimeOffset.MinValue;
    private UpdateCheckResult? _latestUpdate;
    private string? _updateStatusMessage;
    private bool _isCheckingForUpdates;
    private bool _isApplyingUpdate;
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
    public PowerTray.Governor.ChargeReport Charging => _host.Governor.Charging;
    private volatile string[] _chargeEvents = [];
    private bool _historyLoaded;
    public IReadOnlyList<string> ChargeEvents => _chargeEvents;

    private long _uiVisibilityGen;

    private void RecordChargeEvent()
    {
        if (!_historyLoaded && Config.PersistDiagnosticLogs)
        {
            _historyLoaded = true;
            try
            {
                var recent = new Queue<string>();
                // Read only the bounded tail of rotated + active logs (64 KiB cap) so cold startup never scans 4 MB (F33).
                foreach (string path in new[] { _logger.LogPath + ".1", _logger.LogPath })
                {
                    foreach (string line in ReadBoundedLogTailLines(path, maxBytes: 64 * 1024))
                    {
                        int i = line.IndexOf("] [CHARGE] ", StringComparison.Ordinal);
                        if (i <= 1 || !DateTimeOffset.TryParse(line[1..i], out var time)) continue;
                        recent.Enqueue($"{time.LocalDateTime:MMM dd HH:mm:ss}  {line[(i + 11)..]}");
                        if (recent.Count > 40) recent.Dequeue();
                    }
                }
                _chargeEvents = _chargeEvents.Concat(recent.Reverse()).Take(40).ToArray();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (Charging.Event is not string entry) return;
        _logger.Log("CHARGE", entry, Config.PersistDiagnosticLogs);
        _chargeEvents = _chargeEvents.Prepend($"{Snapshot.CapturedAtUtc.LocalDateTime:MMM dd HH:mm:ss}  {entry}").Take(40).ToArray();
    }

    internal static IReadOnlyList<string> ReadBoundedLogTailLines(string path, int maxBytes = 64 * 1024)
    {
        if (!File.Exists(path)) return Array.Empty<string>();
        var lines = new List<string>();
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        bool soughtMidFile = false;
        if (stream.Length > maxBytes)
        {
            stream.Seek(stream.Length - maxBytes, SeekOrigin.Begin);
            soughtMidFile = true;
        }
        using var reader = new StreamReader(stream);
        if (soughtMidFile)
        {
            // Discard partial first line after mid-file seek.
            _ = reader.ReadLine();
        }
        while (reader.ReadLine() is string line)
        {
            lines.Add(line);
        }
        return lines;
    }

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

    private readonly Queue<(string Category, Action Work)> _commandQueue = new();
    private readonly object _commandQueueLock = new();
    private bool _commandDrainRunning;

    /// <summary>
    /// Enqueues ordinary settings/control actions on a strict FIFO command queue so rapid UI
    /// interactions (e.g. enable -> disable, access + adaptive) never execute out of order (F23).
    /// Emergency fan Auto release bypasses this queue independently.
    /// </summary>
    private void RunSafely(string category, Action lockedWork)
    {
        bool startDrainer = false;
        lock (_commandQueueLock)
        {
            _commandQueue.Enqueue((category, lockedWork));
            if (!_commandDrainRunning)
            {
                _commandDrainRunning = true;
                startDrainer = true;
            }
        }
        if (startDrainer)
        {
            Task.Run(DrainCommandQueue);
        }
    }

    private void DrainCommandQueue()
    {
        while (true)
        {
            (string Category, Action Work) item;
            lock (_commandQueueLock)
            {
                if (_commandQueue.Count == 0)
                {
                    _commandDrainRunning = false;
                    return;
                }
                item = _commandQueue.Dequeue();
            }
            RunSafelyCore(item.Category, item.Work);
        }
    }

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

    /// <summary>
    /// Persists configuration changes and rolls back in-memory permission grants if saving fails,
    /// while always honoring immediate permission revocations even when disk writes fail (F23).
    /// </summary>
    private bool TrySaveConfigOrRollback(Action mutate, Action revertOnFailure, string failurePrefix)
    {
        mutate();
        try
        {
            _host.ConfigStore.Save(Config);
            return true;
        }
        catch (Exception ex)
        {
            revertOnFailure();
            _logger.Log("CONFIG_SAVE_ERR", $"{failurePrefix}: {ex.Message}", Config.PersistDiagnosticLogs);
            SetBanner($"{failurePrefix}: {ex.Message}", isSuccess: false);
            Capabilities = _host.EvaluateCapabilities(Config, Inventory);
            Interlocked.Increment(ref _inventoryVersion);
            StateUpdated?.Invoke();
            return false;
        }
    }

    public AppController(bool startMinimized = false)
    {
        _isUiVisible = !startMinimized;
        _fanCoordinator = new FanControlCoordinator(_host.Executor, _host.ThermalWatchdog, _host.Clock, _monoClock);
        _host.ThermalFans.DeviceReconnected += OnThermalDeviceReconnected;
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
        string? legacyMigrationAdvisory = null;
        if (journalRead.IsReadable &&
            _host.Executor.TryRetireLegacyNonCoolingRecords(out legacyMigrationAdvisory) &&
            legacyMigrationAdvisory is not null)
        {
            journalRead = _host.Journal.ReadDetailed();
            _logger.Log("MIGRATION", legacyMigrationAdvisory, Config.PersistDiagnosticLogs);
            if (string.IsNullOrWhiteSpace(LastBannerMessage))
            {
                SetBanner(legacyMigrationAdvisory, isSuccess: false);
            }
        }
        CachedJournalStatus = journalRead.Status;
        CachedJournal = journalRead.Data;

        // Prioritize minimal identity + safety recovery BEFORE heavy full-system inventory enumeration (F33)
        // so slow optional readers (display/GPU/process scans) can never delay emergency fan recovery.
        HardwareFingerprint startupFp = _host.SystemInfo.ReadFingerprint();
        FingerprintValid = Config.AccessLevel == AccessLevel.Level1WindowsSafe
            ? _host.FingerprintCache.VerifyOrInitialize(startupFp).MatchesOrInitialized
            : _host.FingerprintCache.VerifyReadOnly(startupFp).Valid;

        // Reconcile interrupted/safety obligations BEFORE automation, full inventory, or new OEM writes,
        // without undoing intentional routine preferences saved on a clean exit.
        if (!journalRead.IsReadable)
        {
            Config.AccessLevel = AccessLevel.Level0Monitoring;
            Config.AdaptiveEnabled = false;
            if (journalRead.Data.HasFanSafetyObligation)
                _fanCoordinator.SeedFromJournal(journalRead.Data);
            SetBanner($"Recovery journal unreadable ({journalRead.Status}). Modifying actions paused; monitoring remains active.", isSuccess: false);
        }
        else if (journalRead.Data.HasFanSafetyObligation || journalRead.Data.HasAnyPendingResource || journalRead.Data.HasLegacyAmbiguousPending ||
                 ((journalRead.LockAbandoned || CachedCrashGuard.ConsecutiveUncleanExits > 0) &&
                  journalRead.Data.HasAnyRecordedChanges && !journalRead.Data.RetainedOnCleanExit))
        {
            bool fanOnly = journalRead.Data.RetainedOnCleanExit;
            RestoreSummary startupRestore = _host.Executor.RestoreAllDetailed(includeRoutineCleanup: !fanOnly);
            LastRestoreSummary = startupRestore;
            JournalReadResult afterRead = _host.Journal.ReadDetailed();
            CachedJournalStatus = afterRead.Status;
            CachedJournal = afterRead.Data;
            if (!startupRestore.IsComplete)
            {
                Config.AccessLevel = AccessLevel.Level0Monitoring;
                Config.AdaptiveEnabled = false;
                _fanCoordinator.SeedFromJournal(afterRead.Data);
                bool quarantined = _fanCoordinator.GetStatus().IsQuarantinedForeignObligation;
                SetBanner(quarantined
                    ? "Fan recovery record belongs to another or unverified device and was quarantined. Verify both fan zones on the original Blade 16."
                    : afterRead.Data.HasFanSafetyObligation
                        ? "Fan Auto is unconfirmed. Recovery will retry. Check both fans in Razer Synapse."
                        : $"Recovery pending ({startupRestore.PendingCount} item(s)). Review Restore details.", isSuccess: false);
            }
            else if (!startupRestore.IsVerifiedNoOp)
            {
                _fanCoordinator.SyncAfterRestore(afterRead.Data, fanWasVerifiedAuto: startupRestore.Resources.Any(r => r.ResourceId == "RestoreOemFanManual" && r.IsResolved));
                SetBanner(legacyMigrationAdvisory is not null
                    ? $"Recovered interrupted settings from previous session. {legacyMigrationAdvisory}"
                    : "Recovered interrupted settings from previous session.", isSuccess: legacyMigrationAdvisory is null);
            }
        }

        Inventory = _host.CollectInventory();
        BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(Inventory.Conflicts);
        HasActiveConflict = BlockingConflictNames.Count > 0;
        HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(Inventory.Conflicts);
        _lastConflictCheckUtc = _host.Clock.UtcNow;

        TelemetryPollScope initialScope = startMinimized
            ? TelemetryPollScope.BackgroundMinimal
            : TelemetryPollScope.FullUiVisible;
        Snapshot = _host.CollectTelemetry(Config, scope: initialScope);
        History.Add(Snapshot);
        Decision = _host.Governor.Evaluate(Snapshot, Config, FingerprintValid, HasActiveConflict, BlockingConflictNames);
        RecordChargeEvent();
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
        _watchdogThread = new Thread(ThermalWatchdogLoop) { IsBackground = true, Name = "PowerTray.ThermalWatchdog" };
        _watchdogThread.Start();
        _workerThread.Start();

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
        double lastTickDurationSec = 0.0;
        while (!_cts.IsCancellationRequested && !_disposed)
        {
            int intervalSec = ComputePollIntervalSeconds();
            // Subtract prior tick duration so 15 s idle polling doesn't drift past DrainMonitor's window (F11).
            double waitSeconds = Math.Max(1.0, intervalSec - lastTickDurationSec);
            bool signaled = false;
            try
            {
                signaled = _wakeSignal.WaitOne(TimeSpan.FromSeconds(waitSeconds));
            }
            catch
            {
                break;
            }

            if (_cts.IsCancellationRequested || _disposed || _isSuspended)
            {
                lastTickDurationSec = 0.0;
                continue;
            }

            int mode = Interlocked.Exchange(ref _pendingWakeMode, 0);
            bool evaluateAndApply = !signaled || mode != 1;
            double tickStart = _monoClock.ElapsedSeconds;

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
            finally
            {
                lastTickDurationSec = Math.Clamp(_monoClock.ElapsedSeconds - tickStart, 0.0, Math.Max(0.0, intervalSec - 1.0));
            }
        }
    }

    private void OnThermalDeviceReconnected()
    {
        if (_disposed) return;
        _fanCoordinator.NotifyDeviceReconnected();
        _fanWake.Set();
    }

    // The watchdog does not wait for the telemetry worker or the WPF dispatcher.
    // Keep at most one outstanding read. Late results never renew a stale deadline.
    private void ThermalWatchdogLoop()
    {
        while (!_disposed && !_cts.IsCancellationRequested)
        {
            _fanWake.WaitOne(TimeSpan.FromSeconds(1));
            if (_disposed || _isSuspended || !_fanCoordinator.IsSupervisionActive) continue;
            try
            {
                bool enabled = Config.EnableReadOnlyEcSensors && Config.AllowAuditedOemHidControls &&
                    Config.AccessLevel == AccessLevel.Level1WindowsSafe && !_isSessionLocked;
                var now = _host.Clock.UtcNow;
                OperationResult? result = _fanCoordinator.EvaluateTelemetryTick(
                    null, null, null, null, null, null, enabled, now, updateFanTach: false);
                if (result is null && _fanCoordinator.GetStatus().State is FanControlState.ManualConfirmed or FanControlState.Applying)
                {
                    if (_sensorTask is null)
                    {
                        _sensorStarted = _monoClock.ElapsedSeconds;
                        _sensorTask = Task.Run(() => _host.ThermalFans.ReadWatchdogTemperaturesOnly(true));
                    }
                    if (Task.WhenAny(_sensorTask, Task.Delay(500)).GetAwaiter().GetResult() == _sensorTask)
                    {
                        var sampleTask = _sensorTask;
                        _sensorTask = null;
                        var sample = sampleTask.GetAwaiter().GetResult();
                        if (_monoClock.ElapsedSeconds - _sensorStarted < OemThermalWatchdog.MaxMissingTelemetrySeconds)
                            result = _fanCoordinator.EvaluateTelemetryTick(null, null,
                                OemThermalWatchdog.GetFirmwareTempOrNull(sample.CpuTempC), _sensorStarted,
                                OemThermalWatchdog.GetFirmwareTempOrNull(sample.GpuTempC), _sensorStarted,
                                enabled, _host.Clock.UtcNow, updateFanTach: false);
                    }
                }
                if (result is not null) ReportFanResult(result);
            }
            catch (Exception ex)
            {
                try { ReportFanResult(_fanCoordinator.RequestAutoRevert($"Watchdog read failed ({ex.GetType().Name}). Returning to Auto.")); }
                catch (Exception failure) { System.Diagnostics.Debug.WriteLine(failure); }
            }
        }
    }

    private void ReportFanResult(OperationResult result)
    {
        if (_disposed) return;
        UpdateCachedJournal(_host.Journal.ReadDetailed());
        SetBanner(result.Message, result.Succeeded && result.WasVerifiedByReadBack);
        _logger.Log("OEM_FAN", result.Message, Config.PersistDiagnosticLogs);
        StateUpdated?.Invoke();
    }

    private void InvalidateManualRequests()
    {
        Interlocked.Increment(ref _coolingSession);
        _fanWake.Set();
    }

    private void ReleaseManualIfNeeded(string reason)
    {
        InvalidateManualRequests();
        if (_fanCoordinator.IsSupervisionActive || CachedJournal.HasFanSafetyObligation)
            ReportFanResult(_fanCoordinator.RequestAutoRevert(reason));
    }

    private void ConfigureCooling(bool sensors, bool control)
    {
        if (!sensors || !control) ReleaseManualIfNeeded("Fan controls disabled. Returning to Razer Auto.");
        Config.EnableReadOnlyEcSensors = sensors;
        Config.AllowAuditedOemHidControls = sensors && control;
        _host.ConfigStore.Save(Config);
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        Interlocked.Increment(ref _inventoryVersion);
        RefreshTickLocked(evaluateAndApply: false);
    }

    public void SetUiVisible(bool visible)
    {
        _isUiVisible = visible;
        long gen = Interlocked.Increment(ref _uiVisibilityGen);
        if (!visible)
        {
            // Keep native PDH/NVML release off the UI dispatcher thread and guard against a late
            // release racing with a quick reopen via visibility generation tagging (F32/F33).
            Task.Run(() =>
            {
                if (_disposed || Volatile.Read(ref _uiVisibilityGen) != gen || _isUiVisible) return;
                _host.Gpu.ReleaseLivePollingHandles();
            });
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
            InvalidateManualRequests();
            if (_fanCoordinator.IsSupervisionActive) SetOemFanAuto();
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
            InvalidateManualRequests();
            bool waitForFanRelease = _fanCoordinator.IsSupervisionActive;
            Task suspendTask = Task.Run(() =>
            {
                if (_disposed) return;
                try
                {
                    var result = _fanCoordinator.HandleSuspend();
                    if (result is not null) ReportFanResult(result);
                }
                finally { if (_isSuspended && !_disposed) _host.HandleSuspend(); }
            });
            if (waitForFanRelease)
            {
                try { _ = suspendTask.Wait(TimeSpan.FromMilliseconds(1500)); } catch { }
            }
            return;
        }

        if (mode == PowerModes.Resume)
        {
            _isSuspended = false;
            _logger.Log("POWER", "System resumed from sleep — refreshing inventory and governor.", Config.PersistDiagnosticLogs);
            Task.Run(() => RunSafelyCore("POWER", () =>
            {
                if (_isSuspended) return;
                var recovery = _fanCoordinator.HandleResume();
                if (recovery is not null) ReportFanResult(recovery);
                _host.HandlePowerSourceChanged();
                _host.Governor.Reset();
                RefreshInventoryLocked();
                RefreshTickLocked(evaluateAndApply: true);
            }));
            return;
        }

        if (mode == PowerModes.StatusChange && !_isSuspended)
        {
            int debounceMs = _host.HandlePowerSourceChanged();
            // Coalesce rapid USB-C PD negotiation bursts (5 s settle window on Battery -> AC; 750 ms otherwise).
            try
            {
                _statusChangeDebounceTimer.Change(debounceMs, Timeout.Infinite);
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

    /// <summary>
    /// Best-effort bounded fan Auto release for unhandled exceptions so manual fan targets
    /// do not outlive an unexpected process crash when the HID transport is still responsive.
    /// </summary>
    public void TryEmergencyReleaseFansBestEffort(string reason, int timeoutMs = 1200)
    {
        if (_disposed || !_fanCoordinator.IsSupervisionActive)
        {
            return;
        }

        try
        {
            Task releaseTask = Task.Run(() =>
            {
                if (_disposed) return;
                var res = _fanCoordinator.RequestAutoRevert(reason);
                if (res is not null) ReportFanResult(res);
            });
            _ = releaseTask.Wait(TimeSpan.FromMilliseconds(Math.Clamp(timeoutMs, 200, 3000)));
        }
        catch
        {
            // Never throw inside a crash handler; durable recovery journal remains for next startup.
        }
    }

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
        string? legacyMigrationAdvisory = null;
        if (journalRead.IsReadable &&
            _host.Executor.TryRetireLegacyNonCoolingRecords(out legacyMigrationAdvisory) &&
            legacyMigrationAdvisory is not null)
        {
            journalRead = _host.Journal.ReadDetailed();
            _logger.Log("MIGRATION", legacyMigrationAdvisory, Config.PersistDiagnosticLogs);
            if (string.IsNullOrWhiteSpace(LastBannerMessage))
            {
                SetBanner(legacyMigrationAdvisory, isSuccess: false);
            }
        }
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

        // Locked sessions and minimized windows never trigger live FullUiVisible GPU/EC polling (F32).
        TelemetryPollScope scope = (_isUiVisible && !_isSessionLocked)
            ? TelemetryPollScope.FullUiVisible
            : TelemetryPollScope.BackgroundMinimal;

        bool curveActive = _fanCoordinator.GetStatus().CurveActive;
        double sampledAt = _monoClock.ElapsedSeconds;
        Snapshot = _host.CollectTelemetry(Config, suspended: _isSuspended, displayOff: _isSessionLocked,
            scope: scope, curveActive: curveActive,
            sampleChargePower: !_isSuspended && !_isSessionLocked && Config.AdaptiveEnabled &&
                _host.Governor.Charging.SampleLoad);
        History.Add(Snapshot);
        if (_fanCoordinator.GetStatus().State == FanControlState.ManualConfirmed &&
            Snapshot.Thermal.EcFanMode is { IsAvailable: true, Value: "Auto" } &&
            _fanCoordinator.HandleExternalAutoOverride("Both Razer zones returned to Auto externally."))
            UpdateCachedJournal(_host.Journal.ReadDetailed());
        if (_fanCoordinator.IsSupervisionActive)
        {
            var th = Snapshot.Thermal;
            var result = _fanCoordinator.EvaluateTelemetryTick(
                th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value : null,
                th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value : null,
                OemThermalWatchdog.GetFirmwareTempOrNull(th.CpuTempC), null,
                OemThermalWatchdog.GetFirmwareTempOrNull(th.GpuTempC), null,
                Config.EnableReadOnlyEcSensors, _host.Clock.UtcNow,
                updateFanTach: curveActive || scope == TelemetryPollScope.FullUiVisible);
            if (result is not null) ReportFanResult(result);
            else if (curveActive)
            {
                var change = _fanCoordinator.UpdateCurve(
                    OemThermalWatchdog.GetFirmwareTempOrNull(th.CpuTempC),
                    OemThermalWatchdog.GetFirmwareTempOrNull(th.GpuTempC), sampledAt,
                    th.IsVerifiedBlade16Hid && th.EcFanMode is { IsAvailable: true, Value: "Manual" } &&
                    th.EcPerfMode is { IsAvailable: true, Value: "Balanced" },
                    th.EcFanSetpointRpm is { IsAvailable: true } sp ? sp.Value : null, HasActiveConflict,
                    () => _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: false));
                if (change != null)
                {
                    if (change.Succeeded && _fanCoordinator.GetStatus().CurveActive)
                        UpdateCachedJournal(_host.Journal.ReadDetailed());
                    else ReportFanResult(change);
                }
            }
        }
        Decision = _host.Governor.Evaluate(Snapshot, Config, FingerprintValid, HasActiveConflict, BlockingConflictNames);
        RecordChargeEvent();

        // Revalidate without rewriting a plan edited elsewhere.
        if (Decision.TargetVerified && Config.PowerStrategy == PowerControlStrategy.DuplicatedScheme &&
            Config.ManagedSchemeGuid is Guid managed && _monoClock.ElapsedSeconds >= _nextPlanCheck)
        {
            _nextPlanCheck = _monoClock.ElapsedSeconds + 30;
            _planDrift = !_host.Power.VerifyPolicyApplied(managed, Decision.EffectivePolicy, out _,
                ProfileCatalog.ResolveDcPolicy(Decision.EffectivePolicy, Decision.ClassifiedSource == PowerSourceKind.Battery));
        }
        if (_planDrift && Decision.TargetVerified)
            Decision = Decision with { TargetVerified = false, SupplyWarning = null,
                Headline = "Windows settings changed or could not be verified. Select a profile to reapply." };

        if (Decision.SupplyWarning is string warning)
        {
            DateTimeOffset now = _host.Clock.UtcNow;
            if (!_supplyWarningShown || (now - _lastSupplyWarnLogUtc) >= TimeSpan.FromMinutes(5))
            {
                _lastSupplyWarnLogUtc = now;
                GpuAdapterInfo? dgpu = Snapshot.Gpus.FirstOrDefault(g => g.IsDiscrete);
                string batW = Snapshot.Battery.SignedRateMw.IsAvailable ? $"{Snapshot.Battery.SignedRateMw.Value / 1000.0:F1}W" : "n/a";
                string cpuW = Snapshot.CpuPower.PackageWatts.IsAvailable ? $"{Snapshot.CpuPower.PackageWatts.Value:F1}W" : "n/a";
                string gpuW = dgpu?.PowerWatts is double gw ? $"{gw:F1}W" : (dgpu?.PowerState == GpuPowerState.SleepingD3 ? "0.0W" : "n/a");
                string gpuState = dgpu?.PowerState.ToString() ?? "None";
                string ecW = Snapshot.Thermal.EcChargerWatts.IsAvailable ? $"{Snapshot.Thermal.EcChargerWatts.Value}W" : "n/a";
                string ecCode = Snapshot.Thermal.EcChargerRawCode is byte code ? $"0x{code:X2}" : "n/a";
                _logger.Log("SUPPLY_WARN",
                    $"Bat={batW} Cpu={cpuW} Gpu={gpuW} ({gpuState}) Ec={ecW} ({ecCode}) Step={Decision.DrainConstraintStep}/4: {warning}",
                    Config.PersistDiagnosticLogs);
            }
            if (!_supplyWarningShown && Config.NotifyOnChange)
                NotificationRequested?.Invoke("Battery still draining", warning);
            _supplyWarningShown = true;
        }
        else if (Decision.DrainConstraintStep != 4 || _host.Governor.Charging.Recovered)
        {
            _supplyWarningShown = false;
            _lastSupplyWarnLogUtc = DateTimeOffset.MinValue;
        }

        var request = (Decision.TargetProfile, Decision.DrainConstraintStep, Config.PowerStrategy, Decision.ClassifiedSource);
        bool acOnlineNow = Snapshot.Battery.IsOnAcPower.IsAvailable && Snapshot.Battery.IsOnAcPower.Value;
        bool inPlugInSettle = _host.IsInAcPlugInSettleWindow(Snapshot.CapturedAtUtc, acOnlineNow);
        bool deferPlugInSettle = PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle(
            inPlugInSettle,
            Decision.VerifiedProfile,
            Decision.ClassifiedSource,
            Config.ManualPinnedProfile.HasValue);

        if (deferPlugInSettle &&
            evaluateAndApply &&
            Config.AccessLevel == AccessLevel.Level1WindowsSafe &&
            Decision.ShouldApply)
        {
            int wakeDelayMs = Math.Max(250, _host.RemainingAcPlugInSettleMs(Snapshot.CapturedAtUtc, acOnlineNow) + 150);
            try { _statusChangeDebounceTimer.Change(wakeDelayMs, Timeout.Infinite); } catch { }
        }
        else if (evaluateAndApply &&
            (_unverifiedProfile != request || _monoClock.ElapsedSeconds >= _retryProfileAfter) &&
            Config.AccessLevel == AccessLevel.Level1WindowsSafe &&
            Decision.ShouldApply)
        {
            SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: false);
            OperationResult res = _host.Executor.ApplyProfile(
                Decision.EffectivePolicy,
                Config.PowerStrategy,
                ctx,
                alsoApplyPreferredRefreshRate: Config.AutoSwitchRefreshRate,
                preferredHighRefreshHz: Config.PreferredHighRefreshHz,
                knownManagedSchemeGuid: Config.ManagedSchemeGuid);

            JournalReadResult afterApply = _host.Journal.ReadDetailed();
            UpdateCachedJournal(afterApply);
            if (afterApply.IsReadable && afterApply.Data.ManagedSchemeGuid.HasValue && Config.ManagedSchemeGuid != afterApply.Data.ManagedSchemeGuid)
            {
                Config.ManagedSchemeGuid = afterApply.Data.ManagedSchemeGuid;
                _host.ConfigStore.Save(Config);
            }

            bool onlyUnsupportedDisplayHz = res.Succeeded && !res.WasVerifiedByReadBack &&
                res.Message.Contains("is not reported as supported by the primary display", StringComparison.OrdinalIgnoreCase);

            if (res.Succeeded && (res.WasVerifiedByReadBack || onlyUnsupportedDisplayHz))
            {
                _unverifiedProfile = null;
                _planDrift = false;
                Decision = Decision with
                {
                    VerifiedProfile = Decision.TargetProfile,
                    TargetVerified = res.WasVerifiedByReadBack,
                    ShouldApply = false,
                    Headline = res.WasVerifiedByReadBack
                        ? $"{Decision.TargetProfile} verified · step {Decision.DrainConstraintStep}/4."
                        : $"{Decision.TargetProfile} power verified · preferred display refresh unsupported.",
                };
                _host.Governor.MarkApplied(Decision.TargetProfile, Decision.DrainConstraintStep, Snapshot.CapturedAtUtc, Config.PowerStrategy);
                Inventory = Inventory with
                {
                    ActivePowerSettings = _host.Power.ReadActiveSchemeSettings(),
                    PowerSchemes = _host.Power.ListSchemes(),
                };
                Interlocked.Increment(ref _inventoryVersion);
                SetBanner(res.Message, isSuccess: true);
                _logger.Log("ADAPTIVE", $"Applied {Decision.EffectivePolicy.DisplayName} (step={Decision.DrainConstraintStep}, source={Decision.ClassifiedSource}): {res.Message}", Config.PersistDiagnosticLogs);
                if (res.WasVerifiedByReadBack && Config.NotifyOnChange)
                {
                    NotificationRequested?.Invoke("Power Tray Adaptive", $"{Decision.EffectivePolicy.DisplayName} mode applied.");
                }
            }
            else
            {
                // Back off identical incomplete requests. Never delay a source or drain-step change.
                _planDrift = true;
                _nextPlanCheck = 0;
                _unverifiedProfile = request;
                Decision = Decision with { TargetVerified = false, Headline = $"{Decision.TargetProfile} unverified. {res.Message}" };
                _retryProfileAfter = _monoClock.ElapsedSeconds + 30;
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

        AccessLevel prevLevel = Config.AccessLevel;
        bool prevAdaptive = Config.AdaptiveEnabled;
        ProfileId? prevPin = Config.ManualPinnedProfile;

        if (level == AccessLevel.Level0Monitoring)
        {
            // Immediately honor permission revocation in memory even if disk save fails (F23).
            Config.AccessLevel = AccessLevel.Level0Monitoring;
            Config.AdaptiveEnabled = false;
            Config.ManualPinnedProfile = null;
            ReleaseManualIfNeeded("Power Control disabled. Returning to Razer Auto.");
            try
            {
                _host.ConfigStore.Save(Config);
                SetBanner("Switched to read-only monitoring.", isSuccess: true);
            }
            catch (Exception ex)
            {
                SetBanner($"Monitoring mode active, but saving settings failed: {ex.Message}", isSuccess: false);
            }
            Capabilities = _host.EvaluateCapabilities(Config, Inventory);
            Interlocked.Increment(ref _inventoryVersion);
            RefreshTickLocked(evaluateAndApply: false);
            return;
        }

        FingerprintValid = _host.FingerprintCache.VerifyOrInitialize(Inventory.Fingerprint).MatchesOrInitialized;
        IReadOnlyList<ConflictEntry> detected = _host.Conflicts.DetectConflicts();
        BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(detected);
        HasActiveConflict = BlockingConflictNames.Count > 0;
        HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(detected);
        _lastConflictCheckUtc = _host.Clock.UtcNow;

        if (!TrySaveConfigOrRollback(
            () => Config.AccessLevel = level,
            () =>
            {
                Config.AccessLevel = prevLevel;
                Config.AdaptiveEnabled = prevAdaptive;
                Config.ManualPinnedProfile = prevPin;
            },
            "Could not save Power Control permission"))
        {
            return;
        }

        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        Interlocked.Increment(ref _inventoryVersion);
        SetBanner("Power Control enabled. Your original Windows plan remains untouched.", isSuccess: true);
        RefreshTickLocked(evaluateAndApply: false);
    });

    /// <summary>
    /// Atomic combined command for the tray menu Adaptive toggle so enabling Power Control + Adaptive
    /// never splits across two separately ordered background tasks (F23).
    /// </summary>
    public void SetAdaptiveWithPowerControl(bool enabled) => RunSafely("ADAPTIVE", () =>
    {
        if (!enabled)
        {
            Config.AdaptiveEnabled = false;
            try
            {
                _host.ConfigStore.Save(Config);
                SetBanner("Adaptive Mode paused.", isSuccess: true);
            }
            catch (Exception ex)
            {
                SetBanner($"Adaptive Mode paused, but saving settings failed: {ex.Message}", isSuccess: false);
            }
            RefreshTickLocked(evaluateAndApply: false);
            return;
        }

        AccessLevel prevLevel = Config.AccessLevel;
        bool prevAdaptive = Config.AdaptiveEnabled;
        ProfileId? prevPin = Config.ManualPinnedProfile;

        FingerprintValid = _host.FingerprintCache.VerifyOrInitialize(Inventory.Fingerprint).MatchesOrInitialized;
        IReadOnlyList<ConflictEntry> detected = _host.Conflicts.DetectConflicts();
        BlockingConflictNames = Win32ConflictDetector.GetBlockingConflictNames(detected);
        HasActiveConflict = BlockingConflictNames.Count > 0;
        HasRazerOemCoexistenceWarning = Config.AllowAuditedOemHidControls && Win32ConflictDetector.HasRazerOemControllerRunning(detected);
        _lastConflictCheckUtc = _host.Clock.UtcNow;

        if (!TrySaveConfigOrRollback(
            () =>
            {
                Config.AccessLevel = AccessLevel.Level1WindowsSafe;
                Config.AdaptiveEnabled = true;
                Config.ManualPinnedProfile = null;
            },
            () =>
            {
                Config.AccessLevel = prevLevel;
                Config.AdaptiveEnabled = prevAdaptive;
                Config.ManualPinnedProfile = prevPin;
            },
            "Could not save Adaptive Mode settings"))
        {
            return;
        }

        _host.Governor.Reset();
        Capabilities = _host.EvaluateCapabilities(Config, Inventory);
        Interlocked.Increment(ref _inventoryVersion);
        SetBanner("Power Control & Adaptive Mode enabled.", isSuccess: true);
        RefreshTickLocked(evaluateAndApply: true);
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
        // Re-selecting Portable must not bypass an existing discharge restriction.
        var current = _host.Governor.Evaluate(Snapshot, Config, FingerprintValid, HasActiveConflict, BlockingConflictNames);
        int step = profileId == ProfileId.Eco ? 0 : current.DrainConstraintStep;
        ProfilePolicy policy = ProfileCatalog.ApplyDrainConstraint(ProfileCatalog.Get(profileId), step);
        OperationResult res = _host.Executor.ApplyProfile(
            policy,
            Config.PowerStrategy,
            ctx,
            alsoApplyPreferredRefreshRate: Config.AutoSwitchRefreshRate,
            preferredHighRefreshHz: Config.PreferredHighRefreshHz,
            knownManagedSchemeGuid: Config.ManagedSchemeGuid);

        JournalReadResult afterSelect = _host.Journal.ReadDetailed();
        UpdateCachedJournal(afterSelect);
        if (afterSelect.IsReadable && afterSelect.Data.ManagedSchemeGuid.HasValue)
        {
            Config.ManagedSchemeGuid = afterSelect.Data.ManagedSchemeGuid;
        }
        SetBanner(res.Message, isSuccess: res.Succeeded && res.WasVerifiedByReadBack);
        _logger.Log(res.Succeeded ? "PROFILE" : "PROFILE_DENY", $"User selected {profileId}: {res.Message}", Config.PersistDiagnosticLogs);
        _planDrift = !res.WasVerifiedByReadBack || !res.Succeeded;
        _nextPlanCheck = 0;
        if (res.Succeeded)
        {
            Config.ManualPinnedProfile = profileId;
            Config.AdaptiveEnabled = false;
            _host.ConfigStore.Save(Config);
            if (res.WasVerifiedByReadBack)
                _host.Governor.MarkApplied(profileId, step, Snapshot.CapturedAtUtc, Config.PowerStrategy);
            RefreshInventoryLocked();
            if (res.WasVerifiedByReadBack && Config.NotifyOnChange)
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
        if (!enabled)
        {
            Config.AdaptiveEnabled = false;
            try
            {
                _host.ConfigStore.Save(Config);
                SetBanner("Adaptive Mode paused.", isSuccess: true);
            }
            catch (Exception ex)
            {
                SetBanner($"Adaptive Mode paused, but saving settings failed: {ex.Message}", isSuccess: false);
            }
            RefreshTickLocked(evaluateAndApply: false);
            return;
        }

        bool prevAdaptive = Config.AdaptiveEnabled;
        ProfileId? prevPin = Config.ManualPinnedProfile;
        if (!TrySaveConfigOrRollback(
            () =>
            {
                Config.AdaptiveEnabled = true;
                Config.ManualPinnedProfile = null;
            },
            () =>
            {
                Config.AdaptiveEnabled = prevAdaptive;
                Config.ManualPinnedProfile = prevPin;
            },
            "Could not save Adaptive Mode"))
        {
            return;
        }

        _host.Governor.Reset();
        SetBanner("Adaptive Mode enabled.", isSuccess: true);
        RefreshTickLocked(evaluateAndApply: true);
    });

    public void SetDeclaredAdapter(UserDeclaredAdapter adapter) => RunSafely("ADAPTER", () =>
    {
        UserDeclaredAdapter prev = Config.DeclaredExternalAdapter;
        if (!TrySaveConfigOrRollback(
            () => Config.DeclaredExternalAdapter = adapter,
            () => Config.DeclaredExternalAdapter = prev,
            "Could not save adapter setting"))
        {
            return;
        }
        _host.Governor.Reset();
        RefreshTickLocked(evaluateAndApply: true);
    });

    public void SetPowerStrategy(PowerControlStrategy strategy) => RunSafely("STRATEGY", () =>
    {
        PowerControlStrategy prev = Config.PowerStrategy;
        if (!TrySaveConfigOrRollback(
            () => Config.PowerStrategy = strategy,
            () => Config.PowerStrategy = prev,
            "Could not save power strategy"))
        {
            return;
        }
        SetBanner($"Power strategy updated to {strategy}.", isSuccess: true);
        RefreshTickLocked(evaluateAndApply: Config.AccessLevel == AccessLevel.Level1WindowsSafe);
    });

    public void SetAutoRefreshRate(bool enabled) => RunSafely("SETTINGS", () =>
    {
        bool prevAuto = Config.AutoSwitchRefreshRate;
        int? prevHigh = Config.PreferredHighRefreshHz;
        int? nextHigh = prevHigh;
        if (enabled && !nextHigh.HasValue)
        {
            int? curHz = _host.Display.GetPrimaryCurrentMode()?.RefreshHz;
            if (curHz is > 60)
            {
                nextHigh = curHz;
            }
        }
        if (!enabled)
        {
            Config.AutoSwitchRefreshRate = false;
            try { _host.ConfigStore.Save(Config); } catch (Exception ex) { SetBanner($"Auto refresh disabled, but saving failed: {ex.Message}", isSuccess: false); }
            StateUpdated?.Invoke();
            return;
        }
        if (!TrySaveConfigOrRollback(
            () => { Config.AutoSwitchRefreshRate = true; Config.PreferredHighRefreshHz = nextHigh; },
            () => { Config.AutoSwitchRefreshRate = prevAuto; Config.PreferredHighRefreshHz = prevHigh; },
            "Could not save Auto-Hz setting"))
        {
            return;
        }
        _unverifiedProfile = null;
        StateUpdated?.Invoke();
    });

    public void SetAllowRegistryGpuPrefs(bool enabled) => RunSafely("SETTINGS", () =>
    {
        if (!enabled)
        {
            Config.AllowRegistryGpuPreferences = false;
            try { _host.ConfigStore.Save(Config); } catch (Exception ex) { SetBanner($"GPU preference writes disabled, but saving failed: {ex.Message}", isSuccess: false); }
            Capabilities = _host.EvaluateCapabilities(Config, Inventory);
            Interlocked.Increment(ref _inventoryVersion);
            StateUpdated?.Invoke();
            return;
        }
        bool prev = Config.AllowRegistryGpuPreferences;
        if (!TrySaveConfigOrRollback(
            () => Config.AllowRegistryGpuPreferences = true,
            () => Config.AllowRegistryGpuPreferences = prev,
            "Could not save GPU preference permission"))
        {
            return;
        }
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

        JournalReadResult entryJournal = _host.Journal.ReadDetailed();
        UpdateCachedJournal(entryJournal);
        if (_fanCoordinator.IsSupervisionActive ||
            !entryJournal.IsReadable ||
            entryJournal.Data.HasFanSafetyObligation ||
            entryJournal.Data.HasAnyPendingResource ||
            entryJournal.Data.HasLegacyAmbiguousPending)
        {
            string msg = !entryJournal.IsReadable
                ? $"Update blocked: recovery journal is unreadable ({entryJournal.Status}). Resolve recovery before updating."
                : "Update blocked: return fans to OEM Auto and resolve any pending restore changes before updating.";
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

                // Re-read the durable recovery journal live right before launching the updater helper (F39).
                JournalReadResult preLaunchJournal = _host.Journal.ReadDetailed();
                UpdateCachedJournal(preLaunchJournal);
                if (_fanCoordinator.IsSupervisionActive ||
                    !preLaunchJournal.IsReadable ||
                    preLaunchJournal.Data.HasFanSafetyObligation ||
                    preLaunchJournal.Data.HasAnyPendingResource ||
                    preLaunchJournal.Data.HasLegacyAmbiguousPending)
                {
                    TryDeleteStagedUpdateDirectory(stage.ScriptPath);
                    string blockedMsg = !preLaunchJournal.IsReadable
                        ? $"Update paused before restart: recovery journal is unreadable ({preLaunchJournal.Status})."
                        : "Update paused before restart: return fans to OEM Auto and resolve pending changes first.";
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
                    TryDeleteStagedUpdateDirectory(stage.ScriptPath);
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
                if (!_disposed) StateUpdated?.Invoke();

                // Monitor early helper exit so the UI is never stranded in "Applying update…" if the helper
                // aborts (e.g., manifest rejection, exit-timeout code 2, or security policy block) (F39).
                bool exitedEarly = proc.WaitForExit(14000);
                if (!_disposed && Volatile.Read(ref _shutdownInFlight) == 0)
                {
                    string failMsg = exitedEarly
                        ? $"Updater helper exited early (code {proc.ExitCode}) before restarting Power Tray. Check logs or download from GitHub Releases."
                        : "Updater helper did not trigger a restart within 14 s. You may retry or download from GitHub Releases.";
                    if (exitedEarly)
                    {
                        TryDeleteStagedUpdateDirectory(stage.ScriptPath);
                    }
                    lock (_cacheLock)
                    {
                        _isApplyingUpdate = false;
                        _updateStatusMessage = failMsg;
                    }
                    SetBanner(failMsg, isSuccess: false);
                    _logger.Log("UPDATE_ERROR", failMsg, Config.PersistDiagnosticLogs);
                }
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

    private static void TryDeleteStagedUpdateDirectory(string? scriptPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(scriptPath)) return;
            string? dir = Path.GetDirectoryName(scriptPath);
            if (!string.IsNullOrWhiteSpace(dir) &&
                Directory.Exists(dir) &&
                Path.GetFileName(dir).StartsWith("PowerTray-Update-", StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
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

    public void SetEnableReadOnlyEcSensors(bool enabled) =>
        RunSafely("EC_SENSORS", () => ConfigureCooling(enabled, enabled && Config.AllowAuditedOemHidControls));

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
            if (refreshHz > 60 || activeProfile is ProfileId.Balanced or ProfileId.Performance)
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
        if (_host.FingerprintCache.TryApproveCurrent(fp, out string err))
        {
            FingerprintValid = true;
            SetBanner("Updated hardware/BIOS fingerprint approved and saved.", isSuccess: true);
        }
        else
        {
            FingerprintValid = false;
            SetBanner($"Could not save approved hardware/BIOS fingerprint: {err}", isSuccess: false);
        }
        StateUpdated?.Invoke();
    });

    public void SetAllowAuditedOemHidControls(bool enabled) =>
        RunSafely("OEM_FAN", () => ConfigureCooling(enabled || Config.EnableReadOnlyEcSensors, enabled));

    public void SetUseWindowsAccentColor(bool enabled) => RunSafely("THEME", () =>
    {
        Config.UseWindowsAccentColor = enabled;
        _host.ConfigStore.Save(Config);
        ThemePreferenceChanged?.Invoke();
        StateUpdated?.Invoke();
    });

    // Run emergency release independently of the ordinary settings queue.
    public void SetOemFanAuto()
    {
        if ((!Config.AllowAuditedOemHidControls || Config.AccessLevel != AccessLevel.Level1WindowsSafe) &&
            !_fanCoordinator.IsSupervisionActive && !CachedJournal.HasFanSafetyObligation) return;
        InvalidateManualRequests();
        Task.Run(() =>
        {
            if (_disposed) return;
            try
            {
                ReportFanResult(_fanCoordinator.RequestAutoRevert("Razer Auto requested for both fan zones."));
                RequestBackgroundWake(evaluateAndApply: false);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        });
    }

    public void SetOemFanManualRpm(int rpm) => StartFanControl(rpm, null);

    public void StartDynamicCooling(FanCurves curves) => StartFanControl(null, curves);

    private void StartFanControl(int? rpm, FanCurves? curves)
    {
        long session = Interlocked.Read(ref _coolingSession);
        long generation = _fanCoordinator.ReleaseGeneration;
        bool Current() => generation == _fanCoordinator.ReleaseGeneration && !_isSuspended && !_isSessionLocked && !_disposed &&
            Volatile.Read(ref _shutdownInFlight) == 0 && session == Interlocked.Read(ref _coolingSession);
        RunSafely("OEM_FAN", () =>
        {
            if (!Current()) return;
            Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
            SafeCoreContext ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
            if (!Config.AllowAuditedOemHidControls || !Config.EnableReadOnlyEcSensors ||
                Config.AccessLevel != AccessLevel.Level1WindowsSafe || !Current())
            {
                SetBanner("Enable Power Control, EC sensors and Razer cooling in Settings first.", false);
                StateUpdated?.Invoke();
                return;
            }
            if (curves != null)
            {
                if (curves.ValidationError() is string error)
                {
                    SetBanner(error, false);
                    StateUpdated?.Invoke();
                    return;
                }
                var old = Config.CoolingCurves;
                Config.CoolingCurves = curves;
                try { _host.ConfigStore.Save(Config); }
                catch { Config.CoolingCurves = old; throw; }
            }
            double sampledAt = _monoClock.ElapsedSeconds;
            var fresh = _host.ThermalFans.ReadWatchdogTemperaturesOnly(true);
            ctx = ctx with { FirmwareTempsFresh = OemThermalWatchdog.AreFirmwareTempsFresh(fresh, _host.Clock.UtcNow) };
            int? cpu = OemThermalWatchdog.GetFirmwareTempOrNull(fresh.CpuTempC);
            int? gpu = OemThermalWatchdog.GetFirmwareTempOrNull(fresh.GpuTempC);
            bool Permitted() => Current() && Config.AllowAuditedOemHidControls && Config.EnableReadOnlyEcSensors &&
                Config.AccessLevel == AccessLevel.Level1WindowsSafe;
            var result = curves != null
                ? _fanCoordinator.StartCurve(curves, ctx, cpu, gpu, sampledAt, Permitted)
                : _fanCoordinator.RequestManualRpm(rpm!.Value, ctx, cpu, sampledAt, gpu, sampledAt, true, Permitted);
            _fanWake.Set();
            ReportFanResult(result);
            if (result.Succeeded && curves != null)
            {
                SetBanner("Dynamic cooling active. The higher CPU or GPU demand sets both fans.", true);
                RequestBackgroundWake(evaluateAndApply: false);
            }
            RefreshTickLocked(evaluateAndApply: false);
        });
    }

    public void SetOemPerfPreset(RazerSafePerfPreset preset) => RunSafely("OEM_PERF", () =>
    {
        if (_isSuspended || _isSessionLocked || Volatile.Read(ref _shutdownInFlight) != 0) return;
        Snapshot = _host.CollectTelemetry(Config, scope: TelemetryPollScope.FullUiVisible);
        var ctx = _host.BuildSafeCoreContext(Config, Snapshot, isExplicitUserAction: true);
        ReportFanResult(_fanCoordinator.ApplySafePerfPreset(preset, ctx));
        RefreshTickLocked(evaluateAndApply: false);
    });

    public void RestoreOemSettings() => RunSafely("RESTORE", () =>
    {
        ReleaseManualIfNeeded("Restore requested. Returning to Razer Auto.");
        Config.AccessLevel = AccessLevel.Level0Monitoring;
        Config.AdaptiveEnabled = false;
        Config.ManualPinnedProfile = null;
        string? configSaveWarning = null;
        try
        {
            _host.ConfigStore.Save(Config);
        }
        catch (Exception ex)
        {
            // Never let a read-only or unsupported config schema suppress safety recovery (F22).
            configSaveWarning = ex.Message;
            _logger.Log("RESTORE_CFG_WARN", $"Config save skipped during restore: {ex.Message}", Config.PersistDiagnosticLogs);
        }

        RestoreSummary summary = _host.Executor.RestoreAllDetailed();
        LastRestoreSummary = summary;
        JournalReadResult afterRead = _host.Journal.ReadDetailed();
        UpdateCachedJournal(afterRead);
        _fanCoordinator.SyncAfterRestore(afterRead.Data, summary.Resources.Any(r => r.IsResolved &&
            r.ResourceId is "RestoreOemFanManual" or "RestoreOemFan"));

        _logger.Log("RESTORE",
            $"RestoreAll complete={summary.IsComplete} pending={summary.PendingCount}: {string.Join(" | ", summary.Resources.Select(r => $"{r.ResourceId}={r.Outcome}"))}",
            Config.PersistDiagnosticLogs);

        if (summary.IsComplete)
        {
            // Keep ActiveSession=true while the tray stays running so a subsequent crash is still detected (F24).
            _host.CrashGuard.ClearUncleanExitStreakKeepingActiveSession();
            var legacyNotes = summary.Resources
                .Where(r => r.Outcome == RestoreResourceOutcome.RetiredUnsupported)
                .Select(r => r.Message)
                .ToList();
            string baseMsg = legacyNotes.Count > 0
                ? $"Original settings restored. {string.Join(" ", legacyNotes)}"
                : "Original settings restored and verified. Power Tray is now in monitoring mode.";
            if (configSaveWarning is not null)
            {
                baseMsg += $" (Note: config file was preserved unchanged: {configSaveWarning})";
            }
            SetBanner(baseMsg, isSuccess: legacyNotes.Count == 0 && configSaveWarning is null);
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
        JournalReadResult journalRead = _host.Journal.ReadDetailed();
        string redacted = DiagnosticsRedactor.SerializeSafeDiagnosticsExport(
            version: AppVersionInfo.Current,
            accessLevel: Config.AccessLevel,
            inventory: Inventory,
            capabilities: Capabilities,
            journalStatus: journalRead.Status,
            journalOriginalGpuPreferenceKeys: journalRead.Data.OriginalGpuPreferenceRawValues.Keys,
            journalHasPending: journalRead.Data.HasPendingTransaction,
            journalHasFanObligation: journalRead.Data.HasFanSafetyObligation,
            journalHasRecordedChanges: journalRead.Data.HasAnyRecordedChanges,
            journalOriginalSchemeName: journalRead.Data.OriginalActiveSchemeName,
            safeCoreAudit: _host.SafeCore.GetRecentAuditEntries(100),
            recentDecision: Decision,
            userName: Environment.UserName,
            machineName: Environment.MachineName);
        File.WriteAllText(file, redacted);
        SetBanner($"✓ Exported redacted diagnostics to {DiagnosticsRedactor.RedactPath(file)}", isSuccess: true);
        StateUpdated?.Invoke();
    });

    private bool _supplyWarningShown;
    private bool _planDrift;
    private double _nextPlanCheck;
    private (ProfileId Target, int Step, PowerControlStrategy Strategy, PowerSourceKind Source)? _unverifiedProfile;
    private double _retryProfileAfter;
    private int _shutdownCancelled;
    private readonly object _shutdownCommit = new();

    /// <summary>
    /// Restores normal coordinator operation after the user explicitly cancels an exit prompt
    /// (leaves RecoveryPending intact so manual fan writes remain blocked until Auto is confirmed).
    /// Also signals any timed-out in-flight Shutdown() task not to tear down workers or dispose the host (F17).
    /// </summary>
    public bool CancelShutdown()
    {
        lock (_shutdownCommit)
        {
            if (_disposed) return false;
            Volatile.Write(ref _shutdownCancelled, 1);
            _fanCoordinator.ResumeAfterCancelledShutdown();
            return true;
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
                ErrorMessage: "A previous shutdown is still in progress.");
        }

        Volatile.Write(ref _shutdownCancelled, 0);
        try
        {
            // Stop new work before finishing Windows recovery.
            _fanCoordinator.QuiesceNewManualWrites();

            InvalidateManualRequests();
            bool fanFailed = false;
            if (_fanCoordinator.IsSupervisionActive || CachedJournal.HasFanSafetyObligation)
            {
                var release = _fanCoordinator.RequestAutoRevert("Shutdown requested. Returning both fan zones to Auto.");
                ReportFanResult(release);
                fanFailed = !release.Succeeded || !release.WasVerifiedByReadBack || CachedJournal.HasFanSafetyObligation;
                if (fanFailed && !forceExitWithRecoveryPending)
                {
                    // Release only the temporary shutdown-only gate; RecoveryPending remains active to block manual writes (F25).
                    _fanCoordinator.ResumeAfterCancelledShutdown();
                    return new ShutdownAttemptResult(false, true, $"Razer Auto is unconfirmed. {release.Message}");
                }
            }
            bool routineRestoreFailed = false;
            bool workLockAcquired = Monitor.TryEnter(_workLock, TimeSpan.FromMilliseconds(Math.Clamp(workLockTimeoutMs, 250, 5000)));
            try
            {
                if (!workLockAcquired)
                {
                    if (!forceExitWithRecoveryPending)
                    {
                        // Refused exit due to busy work lock must release temporary shutdown quiesce so tray stays operable (F25).
                        _fanCoordinator.ResumeAfterCancelledShutdown();
                        return new ShutdownAttemptResult(false, false, "Background settings work is still running.");
                    }
                }

                if (Volatile.Read(ref _shutdownCancelled) != 0 && !forceExitWithRecoveryPending)
                {
                    _fanCoordinator.ResumeAfterCancelledShutdown();
                    return new ShutdownAttemptResult(CanExit: false, FanRecoveryPending: fanFailed, ErrorMessage: "Shutdown cancelled by user.");
                }

                if (workLockAcquired && performRestoreIfConfigured && Config.RestoreOnFullExit)
                {
                    RestoreSummary summary = _host.Executor.RestoreAllDetailed();
                    LastRestoreSummary = summary;
                    routineRestoreFailed = !summary.IsComplete;
                    if (!summary.IsComplete && !forceExitWithRecoveryPending && summary.HasSafetyFailure)
                    {
                        _logger.Log("SHUTDOWN", $"Blocking exit due to safety-critical unresolved recovery (pending={summary.PendingCount}).", Config.PersistDiagnosticLogs);
                        _fanCoordinator.ResumeAfterCancelledShutdown();
                        return new ShutdownAttemptResult(false, true,
                            $"Safety-critical recovery did not complete ({summary.PendingCount} item(s) pending). {summary.RetryInstruction}");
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

                // Restore can block. Keep cancellation reversible until the final commit.
                lock (_shutdownCommit)
                {
                    if (_shutdownCancelled != 0 && !forceExitWithRecoveryPending)
                    {
                        _fanCoordinator.ResumeAfterCancelledShutdown();
                        return new ShutdownAttemptResult(false, fanFailed, "Shutdown cancelled during recovery.");
                    }
                    _disposed = true;
                }
                _statusChangeDebounceTimer.Dispose();
                _cts.Cancel();
                try { _wakeSignal.Set(); } catch { }
                _fanWake.Set();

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

            if (_workerThread.IsAlive)
            {
                _workerThread.Join(TimeSpan.FromSeconds(2));
            }

            if (_watchdogThread.IsAlive) _watchdogThread.Join(TimeSpan.FromSeconds(2));
            if (!_workerThread.IsAlive && !_watchdogThread.IsAlive && _sensorTask is not { IsCompleted: false })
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
                _host.ThermalFans.DeviceReconnected -= OnThermalDeviceReconnected;
                _fanWake.Dispose();
                _wakeSignal.Dispose();
                _cts.Dispose();
                if (Volatile.Read(ref _updateCheckInFlight) == 0 && Volatile.Read(ref _updateApplyInFlight) == 0)
                {
                    _updater.Dispose();
                }
            }
            else
            {
                _logger.Log("SHUTDOWN", "Skipping native host disposal while a worker is still running.", Config.PersistDiagnosticLogs);
            }

            return new ShutdownAttemptResult(true, fanFailed, fanFailed ? "Razer Auto is unconfirmed." : null);
        }
        finally
        {
            Volatile.Write(ref _shutdownInFlight, 0);
        }
    }

    public void Dispose() => _ = Shutdown(performRestoreIfConfigured: false, forceExitWithRecoveryPending: true);
}
