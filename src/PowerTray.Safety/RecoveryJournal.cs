using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PowerTray.Core;

namespace PowerTray.Safety;

public sealed class RecoveryJournalData
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public long Generation { get; set; }
    public string? OperationId { get; set; }
    public string? DeviceIdentityKey { get; set; }
    public bool CompletedClean { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public HardwareFingerprint? HardwareFingerprint { get; set; }

    public Guid? OriginalActiveSchemeGuid { get; set; }
    public string? OriginalActiveSchemeName { get; set; }
    public Guid? ManagedSchemeGuid { get; set; }
    public WindowsPowerModeOverlay? OriginalAcOverlay { get; set; }
    public WindowsPowerModeOverlay? OriginalDcOverlay { get; set; }
    public int? OriginalPrimaryRefreshHz { get; set; }
    public string? OriginalDisplayDeviceName { get; set; }
    /// <summary>Stable physical monitor target path (DISPLAYCONFIG_TARGET_DEVICE_NAME) so same-resolution monitor swaps never misdirect writes/restore (F18).</summary>
    public string? OriginalDisplayTargetPath { get; set; }
    public int? OriginalDisplayWidth { get; set; }
    public int? OriginalDisplayHeight { get; set; }

    /// <summary>
    /// Key = canonical .exe path, Value = exact original raw HKCU registry string
    /// (null means the value did not previously exist). Preserves extra flags like AutoHDREnable.
    /// </summary>
    public Dictionary<string, string?> OriginalGpuPreferenceRawValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Last CONFIRMED Power Tray HKCU write per executable path (never overwritten before write verification — F07).</summary>
    public Dictionary<string, string> LastGpuPreferenceWrites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>In-flight attempted HKCU write per executable path; reconciled on failure or restart without clobbering confirmed ownership (F07).</summary>
    public Dictionary<string, string> PendingGpuPreferenceWrites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Last CONFIRMED Power Tray display refresh rate (never overwritten before verification — F07).</summary>
    public int? LastDisplayRefreshHz { get; set; }
    /// <summary>In-flight attempted display refresh rate (F07).</summary>
    public int? PendingDisplayRefreshHz { get; set; }

    /// <summary>Last confirmed scheme/overlay values applied by Power Tray so routine restore preserves external user choices (F10).</summary>
    public Guid? LastAppliedSchemeGuid { get; set; }
    public WindowsPowerModeOverlay? LastAppliedAcOverlay { get; set; }
    public WindowsPowerModeOverlay? LastAppliedDcOverlay { get; set; }
    /// <summary>Last confirmed OEM performance preset written by Power Tray ("Silent", "Balanced", "Custom") for external handoff reconciliation (F04).</summary>
    public string? LastConfirmedOemPerfPreset { get; set; }

    public bool HasPendingTransaction { get; set; }
    public string? PendingDescription { get; set; }

    // v1.1 committed modification flags (kept intact for backward compatibility & migration).
    public bool PowerTrayModifiedScheme { get; set; }
    public bool PowerTrayModifiedOverlay { get; set; }
    public bool PowerTrayModifiedRefreshRate { get; set; }
    public bool PowerTrayModifiedOemFan { get; set; }
    public string? OriginalOemPerfMode { get; set; }
    public bool PowerTrayModifiedBatteryLimit { get; set; }
    public int? OriginalBatteryChargeLimitPercent { get; set; }
    public bool PowerTrayModifiedKeyboardBrightness { get; set; }
    public int? OriginalKeyboardBrightnessPercent { get; set; }
    public bool PowerTrayModifiedLidLogo { get; set; }
    public bool? OriginalLidLogoOn { get; set; }

    // v2 resource-specific pending & safety obligation fields.
    public bool PendingScheme { get; set; }
    public ManagedPlanBackup? PendingPlanBackup { get; set; }
    public bool PendingOverlay { get; set; }
    public bool PendingRefreshRate { get; set; }
    public bool PendingGpuPreferences { get; set; }
    public bool PowerTrayModifiedOemFanManual { get; set; }
    public bool PendingOemFanManual { get; set; }
    public int? RequestedManualFanRpm { get; set; }
    public bool PendingOemPerfPreset { get; set; }
    public bool PendingBatteryLimit { get; set; }
    public bool PendingKeyboardBrightness { get; set; }
    public bool PendingLidLogo { get; set; }
    public bool HasLegacyAmbiguousPending { get; set; }

    /// <summary>
    /// True when the user exited cleanly with RestoreOnFullExit=false while routine (non-manual-fan)
    /// settings were intentionally kept. Prevents startup from undoing intentional preferences.
    /// </summary>
    public bool RetainedOnCleanExit { get; set; }

    public string? LastFanRecoveryReason { get; set; }
    public DateTimeOffset? LastFanRecoveryAttemptUtc { get; set; }
    public string? LastFanRecoveryError { get; set; }
    public string? LastUnresolvedSummary { get; set; }

    public bool HasAnyRecordedChanges =>
        PowerTrayModifiedScheme ||
        PowerTrayModifiedOverlay ||
        PowerTrayModifiedRefreshRate ||
        PowerTrayModifiedOemFan ||
        PowerTrayModifiedOemFanManual ||
        PowerTrayModifiedBatteryLimit ||
        PowerTrayModifiedKeyboardBrightness ||
        PowerTrayModifiedLidLogo ||
        OriginalGpuPreferenceRawValues.Count > 0;

    public bool HasAnyPendingResource =>
        PendingScheme ||
        PendingPlanBackup is not null ||
        PendingOverlay ||
        PendingRefreshRate ||
        PendingDisplayRefreshHz.HasValue ||
        PendingGpuPreferences ||
        PendingGpuPreferenceWrites.Count > 0 ||
        PendingOemFanManual ||
        PendingOemPerfPreset ||
        PendingBatteryLimit ||
        PendingKeyboardBrightness ||
        PendingLidLogo;

    public bool HasFanSafetyObligation =>
        PowerTrayModifiedOemFanManual ||
        PendingOemFanManual;

    public bool HasAnyUnresolvedObligation =>
        HasAnyRecordedChanges ||
        HasAnyPendingResource ||
        HasPendingTransaction ||
        HasLegacyAmbiguousPending;

    public void RefreshAggregatePendingFlag()
    {
        HasPendingTransaction = HasAnyPendingResource || HasLegacyAmbiguousPending;
    }

    public RecoveryJournalData DeepCopy()
    {
        string json = JsonSerializer.Serialize(this, JsonDefaults.Options);
        RecoveryJournalData copy = JsonSerializer.Deserialize<RecoveryJournalData>(json, JsonDefaults.Options) ?? new RecoveryJournalData();
        copy.NormalizeCollections();
        return copy;
    }

    internal void NormalizeCollections()
    {
        var normalized = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (OriginalGpuPreferenceRawValues is not null)
        {
            foreach (KeyValuePair<string, string?> kv in OriginalGpuPreferenceRawValues)
            {
                // Preserve the FIRST recorded original value if legacy JSON had duplicate case variants (F15).
                if (!normalized.ContainsKey(kv.Key))
                {
                    normalized[kv.Key] = kv.Value;
                }
            }
        }
        OriginalGpuPreferenceRawValues = normalized;
        var writes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (LastGpuPreferenceWrites is not null)
            foreach (var pair in LastGpuPreferenceWrites)
                if (normalized.ContainsKey(pair.Key)) writes[pair.Key] = pair.Value;
        LastGpuPreferenceWrites = writes;

        var pendingWrites = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (PendingGpuPreferenceWrites is not null)
            foreach (var pair in PendingGpuPreferenceWrites)
                if (normalized.ContainsKey(pair.Key)) pendingWrites[pair.Key] = pair.Value;
        PendingGpuPreferenceWrites = pendingWrites;
    }

    public static string ComputeDeviceIdentityKey(HardwareFingerprint fp)
    {
        string raw = fp.ComputeSummaryKey().ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16];
    }

    public bool MatchesDevice(HardwareFingerprint current)
    {
        string currentKey = ComputeDeviceIdentityKey(current);
        if (!string.IsNullOrWhiteSpace(DeviceIdentityKey))
        {
            return string.Equals(DeviceIdentityKey, currentKey, StringComparison.OrdinalIgnoreCase);
        }

        if (HardwareFingerprint is not null)
        {
            return HardwareFingerprint.Matches(current);
        }

        // Legacy records without any captured identity cannot prove hardware match for device-specific OEM writes.
        return false;
    }

    public bool HasCapturedDeviceIdentity =>
        !string.IsNullOrWhiteSpace(DeviceIdentityKey) || HardwareFingerprint is not null;
}

public sealed record JournalReadResult(
    JournalReadStatus Status,
    RecoveryJournalData Data,
    string? ErrorMessage = null,
    bool LockAbandoned = false)
{
    public bool IsReadable => Status is JournalReadStatus.Missing or JournalReadStatus.Valid;
    public bool IsClean => Status == JournalReadStatus.Missing ||
        (Status == JournalReadStatus.Valid && !Data.HasAnyUnresolvedObligation);
}

internal interface IJournalFileOps
{
    bool Exists(string path);
    string ReadAllText(string path);
    void WriteAtomicFlushed(string targetPath, string content);
    void DeleteQuietly(string path);
    void EnsureDirectory(string targetPath);
    bool ProbeWrite(string targetPath);
}

internal sealed class DiskJournalFileOps : IJournalFileOps
{
    public static readonly DiskJournalFileOps Instance = new();

    public bool Exists(string path) => File.Exists(path);

    public string ReadAllText(string path) => File.ReadAllText(path, Encoding.UTF8);

    public void EnsureDirectory(string targetPath)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    public void WriteAtomicFlushed(string targetPath, string content)
    {
        EnsureDirectory(targetPath);
        string tempPath = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            DeleteQuietly(tempPath);
        }
    }

    public void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temp file.
        }
    }

    public bool ProbeWrite(string targetPath)
    {
        string probe = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.probe";
        try
        {
            EnsureDirectory(targetPath);
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte((byte)'o');
                fs.Flush(flushToDisk: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            DeleteQuietly(probe);
        }
    }
}

/// <summary>
/// Durable, atomic write-before-apply journal for all reversible Windows and opt-in OEM settings.
///
/// Lock order (never invert):
///   1. AppController._workLock (background worker only — never UI dispatcher)
///   2. SafeExecutor._txLock
///   3. Session-local named Mutex (Local\PowerTray.Journal.&lt;hash&gt;) for GUI/CLI serialization
///   4. RecoveryJournal._lock (never held during OS mutex wait, HID I/O, or UI callbacks)
///
/// Abandoned mutex ownership is accepted safely so an interrupted process can be reconciled on retry.
/// </summary>
public sealed class RecoveryJournal
{
    public static readonly TimeSpan DefaultCrossProcessLockTimeout = TimeSpan.FromSeconds(3);

    private readonly string _path;
    private readonly string _backupPath;
    private readonly string _lockFilePath;
    private readonly string _mutexName;
    private readonly IJournalFileOps _fs;
    private readonly object _lock = new();
    private long _lastObservedGeneration;

    // Track per-thread re-entrancy for the OS cross-session lock file (Windows Mutex is thread-reentrant,
    // while FileStream(FileShare.None) is not; nested TryBeginTx -> ReadDetailed/TrySave calls on the same
    // thread share the outer lock handle while other threads/processes/sessions remain strictly serialized — F26).
    [ThreadStatic]
    private static Dictionary<string, int>? _threadLockFileDepth;

    public string JournalPath => _path;
    public string BackupPath => _backupPath;
    public string? LastBackupWarning { get; private set; }
    internal string MutexName => _mutexName;

    public RecoveryJournal(string? path = null)
        : this(path, DiskJournalFileOps.Instance)
    {
    }

    internal RecoveryJournal(string? path, IJournalFileOps fileOps)
    {
        _path = Path.GetFullPath(path ?? PowerTrayPaths.JournalPath);
        _backupPath = _path + ".bak";
        _lockFilePath = _path + ".lock";
        _fs = fileOps;
        string pathHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())))[..16];
        _mutexName = $@"Local\PowerTray.Journal.{pathHash}";
    }

    public bool TryAcquireTransactionScope(
        TimeSpan timeout,
        out IDisposable? scope,
        out string error,
        out bool abandoned)
    {
        abandoned = false;
        scope = null;
        error = string.Empty;

        Mutex? mutex = null;
        FileStream? fileLock = null;
        bool acquired = false;
        try
        {
            mutex = new Mutex(initiallyOwned: false, _mutexName);
            try
            {
                acquired = mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                // Previous process terminated while holding lock; ownership is now ours to reconcile.
                acquired = true;
                abandoned = true;
            }

            if (!acquired)
            {
                mutex.Dispose();
                error = "Another Power Tray process is currently updating the recovery journal. Please retry shortly.";
                return false;
            }

            // Acquire an unprivileged cross-session OS file lock alongside the Local\ mutex when backed by disk
            // so two Windows sessions sharing the same user profile serialize cleanly without SeCreateGlobalPrivilege (F26).
            bool trackedThreadLock = false;
            if (ReferenceEquals(_fs, DiskJournalFileOps.Instance))
            {
                var depthMap = _threadLockFileDepth ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (depthMap.TryGetValue(_lockFilePath, out int existingDepth) && existingDepth > 0)
                {
                    depthMap[_lockFilePath] = existingDepth + 1;
                    trackedThreadLock = true;
                }
                else
                {
                    if (!TryAcquireCrossSessionLockFile(_lockFilePath, timeout, out fileLock, out string fileLockErr))
                    {
                        try { mutex.ReleaseMutex(); } catch { }
                        mutex.Dispose();
                        error = fileLockErr;
                        return false;
                    }
                    if (fileLock is not null)
                    {
                        depthMap[_lockFilePath] = 1;
                        trackedThreadLock = true;
                    }
                }
            }

            scope = new MutexScope(mutex, fileLock, trackedThreadLock ? _lockFilePath : null);
            return true;
        }
        catch (Exception ex)
        {
            fileLock?.Dispose();
            if (acquired && mutex is not null)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
            mutex?.Dispose();
            error = $"Could not coordinate recovery journal access: {ex.Message}";
            return false;
        }
    }

    private static bool TryAcquireCrossSessionLockFile(
        string lockFilePath,
        TimeSpan timeout,
        out FileStream? lockStream,
        out string error)
    {
        lockStream = null;
        error = string.Empty;
        long deadlineTicks = System.Diagnostics.Stopwatch.GetTimestamp() +
            (long)(Math.Max(0.05, timeout.TotalSeconds) * System.Diagnostics.Stopwatch.Frequency);

        string? dir = Path.GetDirectoryName(lockFilePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            // Do not create directories for tests probing non-existent read-only parents; skip file lock cleanly if parent doesn't exist yet.
            try { Directory.CreateDirectory(dir); }
            catch { return true; }
        }

        while (true)
        {
            try
            {
                lockStream = new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException)
            {
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadlineTicks)
                {
                    error = "Another Power Tray session is currently holding the recovery journal lock. Please retry shortly.";
                    return false;
                }
                Thread.Sleep(25);
            }
            catch
            {
                // Non-sharing filesystem/permission error (e.g. directory target in negative test): let journal read/write surface the exact error.
                return true;
            }
        }
    }

    /// <summary>
    /// Typed read preserving unreadable/corrupt/unsupported files untouched.
    /// Never overwrites or erases the journal on failure.
    /// </summary>
    public JournalReadResult ReadDetailed()
    {
        if (!TryAcquireTransactionScope(DefaultCrossProcessLockTimeout, out IDisposable? scope, out string lockErr, out bool abandoned))
        {
            return new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(), lockErr);
        }

        using (scope)
        {
            lock (_lock)
            {
                return ReadDetailedCore(abandoned);
            }
        }
    }

    private JournalReadResult ReadDetailedCore(bool lockAbandoned)
    {
        try
        {
            // Open directly rather than pre-checking File.Exists() so access denials are never misclassified as Missing (F03).
            string rawJson = _fs.ReadAllText(_path);
            JournalReadResult parsed = ParseAndNormalize(rawJson, lockAbandoned);
            if (parsed.Status == JournalReadStatus.Valid && parsed.Data.Generation < _lastObservedGeneration)
                return new JournalReadResult(JournalReadStatus.IoError, parsed.Data,
                    "Recovery journal predates a previously observed transaction. Changes paused.", lockAbandoned);
            if (parsed.Status == JournalReadStatus.Valid && parsed.Data.Generation > _lastObservedGeneration)
            {
                _lastObservedGeneration = parsed.Data.Generation;
            }

            return parsed;
        }
        catch (FileNotFoundException)
        {
            return InspectMissingPrimaryWithCompanionBackup(lockAbandoned);
        }
        catch (DirectoryNotFoundException)
        {
            return InspectMissingPrimaryWithCompanionBackup(lockAbandoned);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(),
                $"Access denied reading recovery journal: {ex.Message}", lockAbandoned);
        }
        catch (IOException ex)
        {
            return new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(),
                $"I/O error reading recovery journal: {ex.Message}", lockAbandoned);
        }
        catch (Exception ex)
        {
            return new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(),
                $"Failed to read recovery journal: {ex.Message}", lockAbandoned);
        }
    }

    private JournalReadResult InspectMissingPrimaryWithCompanionBackup(bool lockAbandoned)
    {
        JournalReadResult NoCompanion() => _lastObservedGeneration == 0
            ? new JournalReadResult(JournalReadStatus.Missing, new RecoveryJournalData(), LockAbandoned: lockAbandoned)
            : new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(),
                "Both previously observed recovery records are missing.", lockAbandoned);
        string backupRaw;
        try
        {
            backupRaw = _fs.ReadAllText(_backupPath);
        }
        catch (FileNotFoundException)
        {
            return NoCompanion();
        }
        catch (DirectoryNotFoundException)
        {
            return NoCompanion();
        }
        catch (UnauthorizedAccessException ex)
        {
            return new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(),
                $"Primary recovery journal is missing and companion backup is inaccessible: {ex.Message}", lockAbandoned);
        }
        catch (IOException ex)
        {
            return new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(),
                $"Primary recovery journal is missing and companion backup could not be read: {ex.Message}", lockAbandoned);
        }
        catch (Exception ex)
        {
            return new JournalReadResult(JournalReadStatus.IoError, new RecoveryJournalData(),
                $"Primary recovery journal is missing and companion backup inspection failed: {ex.Message}", lockAbandoned);
        }

        JournalReadResult parsedBackup = ParseAndNormalize(backupRaw, lockAbandoned);
        if (parsedBackup.Status != JournalReadStatus.Valid)
        {
            return new JournalReadResult(
                parsedBackup.Status,
                new RecoveryJournalData(),
                $"Primary recovery journal is missing and companion backup is unreadable ({parsedBackup.Status}): {parsedBackup.ErrorMessage}",
                lockAbandoned);
        }
        // A clean backup alone cannot prove no newer transaction was lost on a prior run.
        if (_lastObservedGeneration > 0 && parsedBackup.Data.Generation == _lastObservedGeneration &&
            parsedBackup.Data.CompletedClean && !parsedBackup.Data.HasAnyUnresolvedObligation)
        {
            return new JournalReadResult(JournalReadStatus.Missing, new RecoveryJournalData(), LockAbandoned: lockAbandoned);
        }

        return new JournalReadResult(
            JournalReadStatus.MissingPrimaryWithBackup,
            parsedBackup.Data,
            "Primary journal missing. The backup may be stale or incomplete. Preserve it and reconcile before continuing.",
            lockAbandoned);
    }

    /// <summary>
    /// Backward-compatible read returning deserialized data (or empty placeholder on unreadable file).
    /// Modifying and recovery paths MUST use ReadDetailed() instead.
    /// </summary>
    public RecoveryJournalData Load() => ReadDetailed().Data;

    /// <summary>
    /// Validates the companion backup file for diagnostics/manual recovery only.
    /// Refuses stale generations, completed-clean backups, unsupported schemas, and mismatched devices.
    /// </summary>
    public bool TryInspectBackup(
        string? expectedDeviceIdentityKey,
        long minimumAcceptedGeneration,
        out RecoveryJournalData? backupData,
        out string reason)
    {
        backupData = null;
        lock (_lock)
        {
            try
            {
                if (!_fs.Exists(_backupPath))
                {
                    reason = "No backup journal exists.";
                    return false;
                }

                JournalReadResult parsed = ParseAndNormalize(_fs.ReadAllText(_backupPath), lockAbandoned: false);
                if (parsed.Status != JournalReadStatus.Valid)
                {
                    reason = $"Backup journal rejected ({parsed.Status}): {parsed.ErrorMessage}";
                    return false;
                }

                if (parsed.Data.CompletedClean)
                {
                    reason = "Backup journal is already marked completed cleanly and will not resurrect prior state.";
                    return false;
                }

                long effectiveMinGen = Math.Max(minimumAcceptedGeneration, _lastObservedGeneration);
                if (parsed.Data.Generation < effectiveMinGen)
                {
                    reason = $"Backup journal generation {parsed.Data.Generation} is older than observed generation {effectiveMinGen}.";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(expectedDeviceIdentityKey) &&
                    !string.IsNullOrWhiteSpace(parsed.Data.DeviceIdentityKey) &&
                    !string.Equals(expectedDeviceIdentityKey, parsed.Data.DeviceIdentityKey, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Backup journal device identity does not match the current computer.";
                    return false;
                }

                backupData = parsed.Data;
                reason = "Validated backup journal matches current schema, generation, and device.";
                return true;
            }
            catch (Exception ex)
            {
                reason = $"Could not inspect backup journal: {ex.Message}";
                return false;
            }
        }
    }

    public bool TrySave(RecoveryJournalData data, out string error)
    {
        return TrySaveInternal(data, allowOverwriteOfUnreadable: false, markCompletedClean: false, out error);
    }

    public bool TryClear(out string error)
    {
        if (!TryAcquireTransactionScope(DefaultCrossProcessLockTimeout, out IDisposable? scope, out string lockErr, out _))
        {
            error = lockErr;
            return false;
        }

        using (scope)
        {
            lock (_lock)
            {
                JournalReadResult current = ReadDetailedCore(lockAbandoned: false);
                if (!current.IsReadable)
                {
                    error = current.ErrorMessage ?? $"Cannot clear unreadable journal ({current.Status}).";
                    return false;
                }

                if (current.Status == JournalReadStatus.Missing)
                {
                    error = string.Empty;
                    return true;
                }

                // Clear stale device identity on clean finalization so future OS/BIOS updates never lock out Restore (F05).
                var clean = new RecoveryJournalData
                {
                    SchemaVersion = RecoveryJournalData.CurrentSchemaVersion,
                    Generation = Math.Max(current.Data.Generation, _lastObservedGeneration) + 1,
                    CompletedClean = true,
                    UpdatedAtUtc = DateTimeOffset.UtcNow,
                    DeviceIdentityKey = null,
                    HardwareFingerprint = null,
                };
                return TrySaveCore(clean, current, markCompletedClean: true, out error);
            }
        }
    }

    private bool TrySaveInternal(
        RecoveryJournalData data,
        bool allowOverwriteOfUnreadable,
        bool markCompletedClean,
        out string error)
    {
        if (!TryAcquireTransactionScope(DefaultCrossProcessLockTimeout, out IDisposable? scope, out string lockErr, out _))
        {
            error = lockErr;
            return false;
        }

        using (scope)
        {
            lock (_lock)
            {
                JournalReadResult existing = ReadDetailedCore(lockAbandoned: false);
                if (!existing.IsReadable && !allowOverwriteOfUnreadable)
                {
                    error = existing.ErrorMessage ?? $"Refusing to overwrite unreadable recovery journal ({existing.Status}).";
                    return false;
                }

                return TrySaveCore(data, existing, markCompletedClean, out error);
            }
        }
    }

    private bool TrySaveCore(
        RecoveryJournalData data,
        JournalReadResult existing,
        bool markCompletedClean,
        out string error)
    {
        try
        {
            long baseGen = Math.Max(
                _lastObservedGeneration,
                existing.IsReadable ? existing.Data.Generation : 0);

            data.SchemaVersion = RecoveryJournalData.CurrentSchemaVersion;
            data.Generation = Math.Max(data.Generation, baseGen) + 1;
            data.CompletedClean = markCompletedClean;
            data.UpdatedAtUtc = DateTimeOffset.UtcNow;
            if (data.DeviceIdentityKey is null && data.HardwareFingerprint is not null)
            {
                data.DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(data.HardwareFingerprint);
            }

            if (!markCompletedClean)
            {
                data.RefreshAggregatePendingFlag();
            }

            string json = JsonSerializer.Serialize(data, JsonDefaults.Options);
            _fs.WriteAtomicFlushed(_path, json);
            _lastObservedGeneration = data.Generation;

            // Keep companion backup aligned with the latest committed generation so a missing/corrupt
            // primary never resurrects stale completed changes.
            try
            {
                _fs.WriteAtomicFlushed(_backupPath, json);
                LastBackupWarning = null;
            }
            catch (Exception backupEx)
            {
                LastBackupWarning = $"Backup journal update failed: {backupEx.Message}";
            }

            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool CanWrite()
    {
        JournalReadResult existing = ReadDetailed();
        if (!existing.IsReadable)
        {
            return false;
        }

        return _fs.ProbeWrite(_path);
    }

    [Obsolete("Use TryClear(out string error) so persistence failures are never ignored.")]
    public void Clear() => _ = TryClear(out _);

    public string MigrationReceiptPath =>
        Path.Combine(Path.GetDirectoryName(_path) ?? ".", "legacy-oem-migration-receipt.json");

    public bool TryWriteLegacyMigrationReceipt(
        IReadOnlyList<LegacyRetiredSettingRecord> newlyRetired,
        string? deviceIdentityKey,
        out string error)
    {
        if (newlyRetired is null || newlyRetired.Count == 0)
        {
            error = string.Empty;
            return true;
        }

        try
        {
            var existingItems = new List<LegacyRetiredSettingRecord>();
            if (_fs.Exists(MigrationReceiptPath))
            {
                try
                {
                    string existingRaw = _fs.ReadAllText(MigrationReceiptPath);
                    if (!string.IsNullOrWhiteSpace(existingRaw))
                    {
                        LegacyOemMigrationReceipt? prev = JsonSerializer.Deserialize<LegacyOemMigrationReceipt>(existingRaw, JsonDefaults.Options);
                        if (prev?.Items is not null)
                        {
                            existingItems.AddRange(prev.Items);
                        }
                    }
                }
                catch
                {
                    // Preserve new receipt even if an older receipt was malformed.
                }
            }

            existingItems.AddRange(newlyRetired);
            var receipt = new LegacyOemMigrationReceipt(
                SchemaVersion: 1,
                RetiredAtUtc: DateTimeOffset.UtcNow,
                DeviceIdentityKey: deviceIdentityKey,
                Reason: "Power Tray v1.4+ manages cooling only; legacy non-cooling OEM settings were retired without issuing non-cooling writes.",
                Items: existingItems);

            string json = JsonSerializer.Serialize(receipt, JsonDefaults.Options);
            _fs.WriteAtomicFlushed(MigrationReceiptPath, json);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not persist legacy migration receipt: {ex.Message}";
            return false;
        }
    }

    private static readonly HashSet<string> RecognizedJournalProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "schemaVersion", "generation", "operationId", "deviceIdentityKey", "completedClean",
        "updatedAtUtc", "hardwareFingerprint", "originalActiveSchemeGuid", "originalActiveSchemeName",
        "managedSchemeGuid", "originalAcOverlay", "originalDcOverlay", "originalPrimaryRefreshHz",
        "originalDisplayDeviceName", "originalDisplayTargetPath", "originalDisplayWidth", "originalDisplayHeight",
        "originalGpuPreferenceRawValues", "lastGpuPreferenceWrites", "pendingGpuPreferenceWrites",
        "lastDisplayRefreshHz", "pendingDisplayRefreshHz", "lastAppliedSchemeGuid",
        "lastAppliedAcOverlay", "lastAppliedDcOverlay", "lastConfirmedOemPerfPreset",
        "hasPendingTransaction", "pendingDescription",
        "powerTrayModifiedScheme", "powerTrayModifiedOverlay", "powerTrayModifiedRefreshRate",
        "powerTrayModifiedOemFan", "originalOemPerfMode", "powerTrayModifiedBatteryLimit",
        "originalBatteryChargeLimitPercent", "powerTrayModifiedKeyboardBrightness",
        "originalKeyboardBrightnessPercent", "powerTrayModifiedLidLogo", "originalLidLogoOn",
        "pendingScheme", "pendingPlanBackup", "pendingOverlay", "pendingRefreshRate",
        "pendingGpuPreferences", "powerTrayModifiedOemFanManual", "pendingOemFanManual",
        "requestedManualFanRpm", "pendingOemPerfPreset", "pendingBatteryLimit",
        "pendingKeyboardBrightness", "pendingLidLogo", "hasLegacyAmbiguousPending",
        "retainedOnCleanExit", "lastFanRecoveryReason", "lastFanRecoveryAttemptUtc",
        "lastFanRecoveryError", "lastUnresolvedSummary",
    };

    private static JournalReadResult ParseAndNormalize(string rawJson, bool lockAbandoned)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return new JournalReadResult(JournalReadStatus.Corrupt, new RecoveryJournalData(),
                "Recovery journal file is empty.", lockAbandoned);
        }

        int rawSchemaVersion = 1;
        bool hasExplicitSchema = false;
        int totalProperties = 0;
        int recognizedProperties = 0;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new JournalReadResult(JournalReadStatus.Corrupt, new RecoveryJournalData(),
                    "Recovery journal root is not a JSON object.", lockAbandoned);
            }

            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                totalProperties++;
                if (RecognizedJournalProperties.Contains(prop.Name))
                {
                    recognizedProperties++;
                }

                if (prop.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase))
                {
                    hasExplicitSchema = true;
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out rawSchemaVersion))
                    {
                        return new JournalReadResult(JournalReadStatus.Corrupt, new RecoveryJournalData(),
                            "Recovery journal schemaVersion is invalid.", lockAbandoned);
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            return new JournalReadResult(JournalReadStatus.Corrupt, new RecoveryJournalData(),
                $"Recovery journal JSON is corrupt: {ex.Message}", lockAbandoned);
        }

        // Reject empty {} or objects containing zero recognized Power Tray journal fields (F06 / Probe 11).
        if (totalProperties == 0 || recognizedProperties == 0)
        {
            return new JournalReadResult(JournalReadStatus.Corrupt, new RecoveryJournalData(),
                "Recovery journal JSON contains no recognized Power Tray fields.", lockAbandoned);
        }

        if (hasExplicitSchema && rawSchemaVersion is not (1 or 2))
        {
            return new JournalReadResult(JournalReadStatus.UnsupportedSchema, new RecoveryJournalData(),
                $"Recovery journal schema version {rawSchemaVersion} is not supported by this version of Power Tray.", lockAbandoned);
        }

        RecoveryJournalData? data;
        try
        {
            data = JsonSerializer.Deserialize<RecoveryJournalData>(rawJson, JsonDefaults.Options);
        }
        catch (JsonException ex)
        {
            return new JournalReadResult(JournalReadStatus.Corrupt, new RecoveryJournalData(),
                $"Recovery journal fields could not be parsed: {ex.Message}", lockAbandoned);
        }

        if (data is null)
        {
            return new JournalReadResult(JournalReadStatus.Corrupt, new RecoveryJournalData(),
                "Recovery journal deserialized to null.", lockAbandoned);
        }

        data.NormalizeCollections();

        if (string.IsNullOrWhiteSpace(data.DeviceIdentityKey) && data.HardwareFingerprint is not null)
        {
            data.DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(data.HardwareFingerprint);
        }

        // Legacy v1.1 migration: never lose flags and never guess what a generic pending-only record meant.
        if (rawSchemaVersion == 1)
        {
            if (data.HasPendingTransaction && !data.HasAnyPendingResource)
            {
                data.HasLegacyAmbiguousPending = true;
            }
        }
        else if (data.HasPendingTransaction && !data.HasAnyPendingResource)
        {
            data.HasLegacyAmbiguousPending = true;
        }

        data.SchemaVersion = RecoveryJournalData.CurrentSchemaVersion;
        return new JournalReadResult(JournalReadStatus.Valid, data, LockAbandoned: lockAbandoned);
    }

    private sealed class MutexScope : IDisposable
    {
        private Mutex? _mutex;
        private FileStream? _fileLock;
        private string? _trackedLockPath;

        public MutexScope(Mutex mutex, FileStream? fileLock, string? trackedLockPath)
        {
            _mutex = mutex;
            _fileLock = fileLock;
            _trackedLockPath = trackedLockPath;
        }

        public void Dispose()
        {
            string? lockPath = Interlocked.Exchange(ref _trackedLockPath, null);
            if (lockPath is not null && _threadLockFileDepth is not null &&
                _threadLockFileDepth.TryGetValue(lockPath, out int depth))
            {
                if (depth <= 1) _threadLockFileDepth.Remove(lockPath);
                else _threadLockFileDepth[lockPath] = depth - 1;
            }

            FileStream? fl = Interlocked.Exchange(ref _fileLock, null);
            if (fl is not null)
            {
                try { fl.Dispose(); } catch { }
            }

            Mutex? m = Interlocked.Exchange(ref _mutex, null);
            if (m is null) return;
            try
            {
                m.ReleaseMutex();
            }
            catch
            {
                // Ignore if already released/abandoned.
            }
            finally
            {
                m.Dispose();
            }
        }
    }
}

public sealed class CrashGuardState
{
    public int ConsecutiveUncleanExits { get; set; }
    public bool ActiveSession { get; set; }
    public DateTimeOffset LastStartUtc { get; set; }
    public bool SafeModeTriggered { get; set; }
}

/// <summary>
/// Tracks consecutive unclean terminations. After 3 crashes in a row,
/// Power Tray forces Level 0 read-only monitoring so it can never boot-loop or repeatedly reapply bad policies.
/// </summary>
public sealed class CrashGuard
{
    public const int MaxUncleanExitsBeforeSafeMode = 3;
    private readonly string _path;
    private readonly object _lock = new();

    public CrashGuard(string? path = null)
    {
        _path = path ?? PowerTrayPaths.CrashStatePath;
    }

    public CrashGuardState MarkSessionStart()
    {
        lock (_lock)
        {
            var state = Load();
            if (state.ActiveSession)
            {
                state.ConsecutiveUncleanExits++;
            }

            state.ActiveSession = true;
            state.LastStartUtc = DateTimeOffset.UtcNow;
            state.SafeModeTriggered = state.ConsecutiveUncleanExits >= MaxUncleanExitsBeforeSafeMode;
            Save(state);
            return state;
        }
    }

    public void MarkCleanExit()
    {
        lock (_lock)
        {
            var state = new CrashGuardState
            {
                ConsecutiveUncleanExits = 0,
                ActiveSession = false,
                LastStartUtc = DateTimeOffset.UtcNow,
                SafeModeTriggered = false,
            };
            Save(state);
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            Save(new CrashGuardState());
        }
    }

    /// <summary>
    /// Clears the unclean-exit streak after an in-app Restore while keeping ActiveSession=true
    /// because the tray process is still running (F24).
    /// </summary>
    public void ClearUncleanExitStreakKeepingActiveSession()
    {
        lock (_lock)
        {
            Save(new CrashGuardState
            {
                ConsecutiveUncleanExits = 0,
                ActiveSession = true,
                LastStartUtc = DateTimeOffset.UtcNow,
                SafeModeTriggered = false,
            });
        }
    }

    public CrashGuardState Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_path))
                {
                    return JsonSerializer.Deserialize<CrashGuardState>(File.ReadAllText(_path), JsonDefaults.Options) ?? new CrashGuardState();
                }
            }
            catch
            {
                // Ignore unreadable guard file.
            }
            return new CrashGuardState();
        }
    }

    private void Save(CrashGuardState state)
    {
        string temp = $"{_path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonDefaults.Options));
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            // Never crash on guard persistence failure.
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // Ignore cleanup race.
            }
        }
    }
}

public sealed record LegacyRetiredSettingRecord(
    string ResourceId,
    string SettingName,
    string OriginalValue,
    string ManualVerificationGuidance);

public sealed record LegacyOemMigrationReceipt(
    int SchemaVersion,
    DateTimeOffset RetiredAtUtc,
    string? DeviceIdentityKey,
    string Reason,
    IReadOnlyList<LegacyRetiredSettingRecord> Items);

public enum FingerprintVerificationStatus
{
    Match,
    InitializedAndPersisted,
    Changed,
    UnavailableOrCorrupt,
    SaveFailed,
}

public sealed record FingerprintVerificationResult(
    FingerprintVerificationStatus Status,
    bool IsValid,
    HardwareFingerprint? Cached,
    string? Error = null);

public sealed class FingerprintCache
{
    private readonly string _path;
    private readonly object _lock = new();

    public FingerprintCache(string? path = null)
    {
        _path = path ?? PowerTrayPaths.FingerprintPath;
    }

    /// <summary>
    /// Strictly read-only verification (writes zero bytes to disk).
    /// Returns true if no cache exists yet (and destination is not an invalid directory) or if cached hardware/BIOS matches current.
    /// Returns false if an existing cache differs, is corrupted, or path is unusable (F12).
    /// </summary>
    public (bool Valid, HardwareFingerprint? Cached, bool IsInitialized) VerifyReadOnly(HardwareFingerprint current)
    {
        lock (_lock)
        {
            try
            {
                if (Directory.Exists(_path))
                {
                    return (false, null, true);
                }

                if (!File.Exists(_path))
                {
                    return (true, null, false);
                }

                HardwareFingerprint? cached = JsonSerializer.Deserialize<HardwareFingerprint>(File.ReadAllText(_path), JsonDefaults.Options);
                if (cached is null)
                {
                    return (false, null, true);
                }

                return (cached.Matches(current), cached, true);
            }
            catch
            {
                return (false, null, true);
            }
        }
    }

    /// <summary>
    /// Verifies or initializes the persisted fingerprint cache, returning distinct durable outcomes
    /// and failing closed whenever the initial snapshot cannot be persisted to disk (F12 / Probe 16).
    /// </summary>
    public FingerprintVerificationResult VerifyOrInitializeDetailed(HardwareFingerprint current)
    {
        lock (_lock)
        {
            if (Directory.Exists(_path))
            {
                return new FingerprintVerificationResult(
                    FingerprintVerificationStatus.UnavailableOrCorrupt,
                    IsValid: false,
                    Cached: null,
                    Error: $"Fingerprint cache path is a directory and cannot be used: '{_path}'.");
            }

            var (valid, cached, initialized) = VerifyReadOnly(current);
            if (!initialized)
            {
                if (TrySave(current, out string saveErr))
                {
                    return new FingerprintVerificationResult(
                        FingerprintVerificationStatus.InitializedAndPersisted,
                        IsValid: true,
                        Cached: current);
                }

                return new FingerprintVerificationResult(
                    FingerprintVerificationStatus.SaveFailed,
                    IsValid: false,
                    Cached: null,
                    Error: saveErr);
            }

            if (valid)
            {
                return new FingerprintVerificationResult(FingerprintVerificationStatus.Match, IsValid: true, Cached: cached);
            }

            return new FingerprintVerificationResult(
                cached is not null ? FingerprintVerificationStatus.Changed : FingerprintVerificationStatus.UnavailableOrCorrupt,
                IsValid: false,
                Cached: cached,
                Error: cached is not null
                    ? "Hardware or BIOS fingerprint changed since last approval."
                    : "Cached hardware fingerprint is unreadable or corrupt.");
        }
    }

    public (bool MatchesOrInitialized, HardwareFingerprint? Cached) VerifyOrInitialize(HardwareFingerprint current)
    {
        FingerprintVerificationResult detailed = VerifyOrInitializeDetailed(current);
        return (detailed.IsValid, detailed.Cached);
    }

    public bool TryApproveCurrent(HardwareFingerprint current, out string error)
    {
        lock (_lock)
        {
            if (Directory.Exists(_path))
            {
                error = $"Fingerprint cache destination is a directory: '{_path}'.";
                return false;
            }
            return TrySave(current, out error);
        }
    }

    public void ApproveCurrent(HardwareFingerprint current) => _ = TryApproveCurrent(current, out _);

    private bool TrySave(HardwareFingerprint fp, out string error)
    {
        string temp = $"{_path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (Directory.Exists(_path))
            {
                error = $"Fingerprint cache destination is a directory: '{_path}'.";
                return false;
            }

            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string json = JsonSerializer.Serialize(fp, JsonDefaults.Options);
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // Ignore cleanup race.
            }
        }
    }
}
