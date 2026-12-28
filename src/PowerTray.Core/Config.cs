using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerTray.Core;

public static class AppVersionInfo
{
    public static string Current { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        try
        {
            Assembly asm = typeof(AppVersionInfo).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
            Version? v = asm.GetName().Version;
            if (v is not null)
            {
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }
        catch
        {
            // Fallback below.
        }
        return "1.0.0";
    }
}

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    [JsonIgnore] internal string? LoadedJson { get; set; }
    [JsonIgnore] internal bool LoadedFromDisk { get; set; }
    /// <summary>True when loaded from an unsupported/future schema file; ConfigStore refuses to overwrite it (F22 / Probe 12).</summary>
    [JsonIgnore] public bool IsUnsupportedSchema { get; set; }

    /// <summary>Strictly defaults to Level 0 (Read-Only Monitoring) until user explicitly approves Level 1.</summary>
    public AccessLevel AccessLevel { get; set; } = AccessLevel.Level0Monitoring;

    public PowerControlStrategy PowerStrategy { get; set; } = PowerControlStrategy.DuplicatedScheme;

    /// <summary>
    /// Exact GUID of the Windows power scheme created and owned by Power Tray (F06).
    /// Prevents mutating or misclassifying any unrelated plan that happens to share the friendly name.
    /// </summary>
    public Guid? ManagedSchemeGuid { get; set; }

    /// <summary>Disabled by default until physical validation passes.</summary>
    public bool StartWithWindows { get; set; }

    public bool StartMinimizedToTray { get; set; } = true;

    /// <summary>Adaptive mode only runs actions when AccessLevel is Level1WindowsSafe.</summary>
    public bool AdaptiveEnabled { get; set; }

    public ProfileId? ManualPinnedProfile { get; set; }

    public ProfileId BatteryProfile { get; set; } = ProfileId.Eco;
    public ProfileId LimitedExternalProfile { get; set; } = ProfileId.Portable;
    public ProfileId FullPowerProfile { get; set; } = ProfileId.Balanced;
    public ProfileId UnknownExternalProfile { get; set; } = ProfileId.Portable;

    public UserDeclaredAdapter DeclaredExternalAdapter { get; set; } = UserDeclaredAdapter.AutoUnknown;

    /// <summary>Opt-in: off by default to avoid unexpected panel flicker during switches.</summary>
    public bool AutoSwitchRefreshRate { get; set; }

    /// <summary>
    /// User's preferred high refresh rate (e.g., 240 Hz) restored automatically when returning
    /// from Eco/Portable (60 Hz) to Balanced or Performance while AutoSwitchRefreshRate is enabled.
    /// Null means fall back to the original refresh rate recorded in RecoveryJournal.
    /// </summary>
    public int? PreferredHighRefreshHz { get; set; }

    /// <summary>Opt-in: off by default. Writes reversible HKCU DirectX UserGpuPreferences only for Win32 .exe apps.</summary>
    public bool AllowRegistryGpuPreferences { get; set; }

    /// <summary>Show subtle Windows tray notification when refresh rate or mode changes.</summary>
    public bool NotifyOnChange { get; set; } = true;

    /// <summary>Read-only vendor telemetry on the matching Blade 16 only.</summary>
    public bool EnableReadOnlyEcSensors { get; set; }
    public FanCurves CoolingCurves { get; set; } = FanCurves.Default;

    /// <summary>Fresh opt-in for cooling only. Never inherit the broader legacy permission.</summary>
    [JsonPropertyName("allowRazerCooling")]
    public bool AllowAuditedOemHidControls { get; set; }

    /// <summary>
    /// True (default) matches the user's Windows 11 Settings accent color.
    /// False uses Power Tray's default accessible blue accent.
    /// </summary>
    public bool UseWindowsAccentColor { get; set; } = true;

    /// <summary>
    /// Opt-in automatic update check against public GitHub Releases when opening the tray panel or Settings
    /// (throttled to once every 6 hours, zero telemetry, OFF by default).
    /// </summary>
    public bool AutoCheckForUpdates { get; set; }

    /// <summary>Default safe behavior: keep Power Tray running or revert reversible policies on full exit.</summary>
    public bool RestoreOnFullExit { get; set; } = true;

    public bool AutoDetectAiWorkloads { get; set; } = true;
    public bool AutoPerformanceForGames { get; set; }

    /// <summary>Conservative telemetry history default: in-memory only, no disk logging of usage history.</summary>
    public bool PersistDiagnosticLogs { get; set; } = true;

    public int ActivePollIntervalSeconds { get; set; } = 3;
    public int BackgroundPollIntervalSeconds { get; set; } = 5;
    public int IdlePollIntervalSeconds { get; set; } = 15;
    public int MinimumProfileDwellSeconds { get; set; } = 30;
    public int DrainAverageWindowSeconds { get; set; } = 30;
    public double DrainInvestigateWatts { get; set; } = 3.0;
    public double DrainConstrainWatts { get; set; } = 8.0;
    public double TelemetryStaleSeconds { get; set; } = 30.0;

    public AppConfig SanitizeAndValidate()
    {
        var copy = (AppConfig)MemberwiseClone();
        if (SchemaVersion != 1) return new AppConfig();
        if (copy.CoolingCurves is null || copy.CoolingCurves.ValidationError() != null)
            copy.CoolingCurves = FanCurves.Default;
        if (!copy.EnableReadOnlyEcSensors) copy.AllowAuditedOemHidControls = false;
        if (copy.AdaptiveEnabled) copy.ManualPinnedProfile = null;
        copy.SchemaVersion = 1;

        // Hard safety clamp: Level 2 is disabled in v1.0, and no Level 3 exists.
        if (copy.AccessLevel != AccessLevel.Level0Monitoring && copy.AccessLevel != AccessLevel.Level1WindowsSafe)
        {
            copy.AccessLevel = AccessLevel.Level0Monitoring;
        }

        if (!Enum.IsDefined(copy.PowerStrategy))
        {
            copy.PowerStrategy = PowerControlStrategy.DuplicatedScheme;
        }

        if (!Enum.IsDefined(copy.BatteryProfile) || !ProfileCatalog.Get(copy.BatteryProfile).AllowOnBattery) copy.BatteryProfile = ProfileId.Eco;
        if (!Enum.IsDefined(copy.LimitedExternalProfile) || !ProfileCatalog.Get(copy.LimitedExternalProfile).AllowOnLimitedExternal) copy.LimitedExternalProfile = ProfileId.Portable;
        if (!Enum.IsDefined(copy.FullPowerProfile)) copy.FullPowerProfile = ProfileId.Balanced;
        if (!Enum.IsDefined(copy.UnknownExternalProfile) || !ProfileCatalog.Get(copy.UnknownExternalProfile).AllowOnLimitedExternal) copy.UnknownExternalProfile = ProfileId.Portable;
        if (!Enum.IsDefined(copy.DeclaredExternalAdapter)) copy.DeclaredExternalAdapter = UserDeclaredAdapter.AutoUnknown;
        if (copy.ManualPinnedProfile.HasValue && !Enum.IsDefined(copy.ManualPinnedProfile.Value))
        {
            copy.ManualPinnedProfile = null;
        }
        if (copy.PreferredHighRefreshHz.HasValue && copy.PreferredHighRefreshHz.Value is < 30 or > 480)
        {
            copy.PreferredHighRefreshHz = null;
        }

        copy.ActivePollIntervalSeconds = Math.Clamp(copy.ActivePollIntervalSeconds, 2, 60);
        copy.BackgroundPollIntervalSeconds = Math.Clamp(copy.BackgroundPollIntervalSeconds, 3, 120);
        copy.IdlePollIntervalSeconds = Math.Clamp(copy.IdlePollIntervalSeconds, 5, 300);
        copy.MinimumProfileDwellSeconds = Math.Clamp(copy.MinimumProfileDwellSeconds, 10, 600);
        copy.DrainAverageWindowSeconds = Math.Clamp(copy.DrainAverageWindowSeconds, 10, 300);

        double invW = double.IsFinite(copy.DrainInvestigateWatts) ? copy.DrainInvestigateWatts : 3.0;
        copy.DrainInvestigateWatts = Math.Clamp(invW, 1.0, 40.0);

        double conW = double.IsFinite(copy.DrainConstrainWatts) ? copy.DrainConstrainWatts : 8.0;
        copy.DrainConstrainWatts = Math.Clamp(conW, Math.Max(copy.DrainInvestigateWatts, 2.0), 80.0);

        double staleS = double.IsFinite(copy.TelemetryStaleSeconds) ? copy.TelemetryStaleSeconds : 30.0;
        copy.TelemetryStaleSeconds = Math.Clamp(staleS, 10.0, 300.0);

        // Enforce conservative startup policy until user explicitly chooses otherwise via validated UI.
        return copy;
    }
}

public static class PowerTrayPaths
{
    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerTray");

    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
    public static string ConfigBackupPath => Path.Combine(DataDirectory, "config.json.bak");
    public static string JournalPath => Path.Combine(DataDirectory, "recovery-journal.json");
    public static string FingerprintPath => Path.Combine(DataDirectory, "hardware-fingerprint.json");
    public static string CrashStatePath => Path.Combine(DataDirectory, "crash-guard.json");
    public static string LogsDirectory => Path.Combine(DataDirectory, "logs");

    public static void EnsureDataDirectory()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}

// Read legacy pins and journal records without exposing a fifth profile in the UI.
internal sealed class ProfileIdConverter : JsonConverter<ProfileId>
{
    public override ProfileId Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int id))
            return id == 3 ? ProfileId.Performance : (ProfileId)id;
        if (reader.TokenType == JsonTokenType.String && reader.GetString() is string text)
        {
            if (text.Equals("Compute", StringComparison.OrdinalIgnoreCase) || text == "3")
                return ProfileId.Performance;
            if (Enum.TryParse<ProfileId>(text, true, out var profile)) return profile;
        }
        throw new JsonException("Invalid power profile.");
    }

    public override void Write(Utf8JsonWriter writer, ProfileId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new ProfileIdConverter(), new JsonStringEnumConverter() },
    };
}

public sealed class ConfigStore
{
    private readonly string _path;
    private readonly string _backupPath;
    private readonly object _lock = new();

    public ConfigStore(string? path = null)
    {
        _path = path ?? PowerTrayPaths.ConfigPath;
        _backupPath = _path + ".bak";
    }

    public (AppConfig Config, string? Warning) Load()
    {
        lock (_lock)
        {
            string? json = null;
            try
            {
                json = File.ReadAllText(_path);
                using var document = JsonDocument.Parse(json);
                if (!document.RootElement.TryGetProperty("schemaVersion", out var schema) ||
                    schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1)
                    return (new AppConfig { LoadedJson = json, LoadedFromDisk = true, IsUnsupportedSchema = true },
                        "Unsupported configuration version. File preserved read-only; write permissions paused in monitoring mode.");
                AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonDefaults.Options);
                if (parsed is not null)
                {
                    if (parsed.SchemaVersion != 1) throw new JsonException("Incompatible configuration.");
                    parsed.LoadedJson = json;
                    parsed.LoadedFromDisk = true;
                    return (parsed.SanitizeAndValidate(), null);
                }

                throw new JsonException("Configuration file deserialized to null.");
            }
            catch (FileNotFoundException)
            {
                return (new AppConfig { LoadedFromDisk = true }, null);
            }
            catch (DirectoryNotFoundException)
            {
                return (new AppConfig { LoadedFromDisk = true }, null);
            }
            catch (Exception ex)
            {
                // Attempt backup recovery for UI/non-write preferences, but NEVER silently reinstate
                // write permissions that the user may have revoked before corruption (F13).
                try
                {
                    string backupJson = File.ReadAllText(_backupPath);
                    using var backupDoc = JsonDocument.Parse(backupJson);
                    if (!backupDoc.RootElement.TryGetProperty("schemaVersion", out var bSchema) ||
                        bSchema.ValueKind != JsonValueKind.Number || !bSchema.TryGetInt32(out int bVer) || bVer != 1)
                    {
                        throw new JsonException("Backup configuration schema version is unsupported.");
                    }
                    AppConfig? backup = JsonSerializer.Deserialize<AppConfig>(backupJson, JsonDefaults.Options);
                    if (backup is not null && backup.SchemaVersion == 1)
                    {
                        AppConfig recovered = backup.SanitizeAndValidate();
                        recovered.LoadedFromDisk = true;
                        recovered.LoadedJson = json;
                        recovered.AccessLevel = AccessLevel.Level0Monitoring;
                        recovered.AdaptiveEnabled = false;
                        recovered.ManualPinnedProfile = null;
                        recovered.AllowAuditedOemHidControls = false;
                        recovered.AllowRegistryGpuPreferences = false;
                        recovered.AutoSwitchRefreshRate = false;
                        return (recovered, $"Configuration was corrupted ({ex.Message}); restored preferences from backup with write permissions paused in Level 0.");
                    }
                }
                catch
                {
                    // Ignore secondary failure and fall back to safe defaults.
                }

                return (new AppConfig { LoadedFromDisk = true, LoadedJson = json }, $"Configuration was unreadable ({ex.Message}); loaded safe Level 0 defaults.");
            }
        }
    }

    public void Save(AppConfig config)
    {
        lock (_lock)
        {
            AppConfig clean = config.SanitizeAndValidate();
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            // Never overwrite an unsupported/future schema configuration file or rotate its backup (F22 / Probe 12).
            if (config.IsUnsupportedSchema)
            {
                throw new IOException("Refusing to overwrite unsupported configuration schema. Original file preserved read-only.");
            }

            // Serialize the compare and replace across CLI/tray processes. A stale
            // settings dialog must never restore a previously revoked permission.
            using var lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            string? current = File.Exists(_path) ? File.ReadAllText(_path) : null;
            if (!string.IsNullOrWhiteSpace(current))
            {
                try
                {
                    using var curDoc = JsonDocument.Parse(current);
                    if (!curDoc.RootElement.TryGetProperty("schemaVersion", out var curSchema) ||
                        curSchema.ValueKind != JsonValueKind.Number || !curSchema.TryGetInt32(out int curVer) || curVer != 1)
                    {
                        throw new IOException("Refusing to overwrite unsupported configuration schema on disk. Original file preserved read-only.");
                    }
                }
                catch (JsonException)
                {
                    // Corrupt on-disk JSON may still be repaired if LoadedJson matches (normal recovery save).
                }
            }
            if (config.LoadedFromDisk && config.LoadedJson != current)
            {
                config.AccessLevel = AccessLevel.Level0Monitoring;
                config.AdaptiveEnabled = false;
                config.ManualPinnedProfile = null;
                config.AllowAuditedOemHidControls = false;
                config.AllowRegistryGpuPreferences = false;
                config.AutoSwitchRefreshRate = false;
                throw new IOException("Settings changed in another session. Changes paused. Reload before saving.");
            }

            string json = JsonSerializer.Serialize(clean, JsonDefaults.Options);
            string tempPath = $"{_path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tempPath, json);

                if (File.Exists(_path))
                {
                    File.Copy(_path, _backupPath, overwrite: true);
                }

                File.Move(tempPath, _path, overwrite: true);
                config.LoadedFromDisk = true;
                config.LoadedJson = json;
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
}
