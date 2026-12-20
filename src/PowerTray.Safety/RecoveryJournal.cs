using System.Text.Json;
using PowerTray.Core;

namespace PowerTray.Safety;

public sealed class RecoveryJournalData
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public HardwareFingerprint? HardwareFingerprint { get; set; }

    public Guid? OriginalActiveSchemeGuid { get; set; }
    public string? OriginalActiveSchemeName { get; set; }
    public Guid? ManagedSchemeGuid { get; set; }
    public WindowsPowerModeOverlay? OriginalAcOverlay { get; set; }
    public WindowsPowerModeOverlay? OriginalDcOverlay { get; set; }
    public int? OriginalPrimaryRefreshHz { get; set; }

    /// <summary>
    /// Key = canonical .exe path, Value = exact original raw HKCU registry string
    /// (null means the value did not previously exist). Preserves extra flags like AutoHDREnable.
    /// </summary>
    public Dictionary<string, string?> OriginalGpuPreferenceRawValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasPendingTransaction { get; set; }
    public string? PendingDescription { get; set; }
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

    public bool HasAnyRecordedChanges =>
        PowerTrayModifiedScheme ||
        PowerTrayModifiedOverlay ||
        PowerTrayModifiedRefreshRate ||
        PowerTrayModifiedOemFan ||
        PowerTrayModifiedBatteryLimit ||
        PowerTrayModifiedKeyboardBrightness ||
        PowerTrayModifiedLidLogo ||
        OriginalGpuPreferenceRawValues.Count > 0;
}

/// <summary>
/// Atomic write-before-apply journal for all reversible Level 1 Windows settings.
/// Survives process crashes so Recovery/Restore can revert cleanly.
/// </summary>
public sealed class RecoveryJournal
{
    private readonly string _path;
    private readonly object _lock = new();

    public RecoveryJournal(string? path = null)
    {
        _path = path ?? PowerTrayPaths.JournalPath;
    }

    public RecoveryJournalData Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return new RecoveryJournalData();
                }

                string json = File.ReadAllText(_path);
                return JsonSerializer.Deserialize<RecoveryJournalData>(json, JsonDefaults.Options) ?? new RecoveryJournalData();
            }
            catch
            {
                return new RecoveryJournalData();
            }
        }
    }

    public bool TrySave(RecoveryJournalData data, out string error)
    {
        lock (_lock)
        {
            string tempPath = $"{_path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                data.UpdatedAtUtc = DateTimeOffset.UtcNow;
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(data, JsonDefaults.Options);
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _path, overwrite: true);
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
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch
                {
                    // Ignore cleanup race.
                }
            }
        }
    }

    public bool CanWrite()
    {
        lock (_lock)
        {
            string probe = $"{_path}.{Environment.ProcessId}.{Guid.NewGuid():N}.probe";
            try
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(probe)) File.Delete(probe);
                }
                catch
                {
                    // Ignore cleanup race.
                }
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            TrySave(new RecoveryJournalData(), out _);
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
    /// Returns true if no cache exists yet or if cached hardware/BIOS matches current.
    /// Returns false if an existing cache differs or is corrupted.
    /// </summary>
    public (bool Valid, HardwareFingerprint? Cached, bool IsInitialized) VerifyReadOnly(HardwareFingerprint current)
    {
        lock (_lock)
        {
            try
            {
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

    public (bool MatchesOrInitialized, HardwareFingerprint? Cached) VerifyOrInitialize(HardwareFingerprint current)
    {
        lock (_lock)
        {
            var (valid, cached, initialized) = VerifyReadOnly(current);
            if (!initialized)
            {
                if (TrySave(current))
                {
                    return (true, current);
                }
                return (true, null);
            }

            return (valid, cached);
        }
    }

    public void ApproveCurrent(HardwareFingerprint current)
    {
        lock (_lock)
        {
            TrySave(current);
        }
    }

    private bool TrySave(HardwareFingerprint fp)
    {
        string temp = $"{_path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(temp, JsonSerializer.Serialize(fp, JsonDefaults.Options));
            File.Move(temp, _path, overwrite: true);
            return true;
        }
        catch
        {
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
