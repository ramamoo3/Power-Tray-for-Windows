using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerTray.Core;

/// <summary>
/// Redacts personal identifiers, usernames, hostnames, and local application paths
/// from user-initiated diagnostic exports using an allowlisted export schema (F20).
/// </summary>
public static class DiagnosticsRedactor
{
    // Match both ordinary paths and JSON-escaped drive / UNC paths in free-form messages.
    private static readonly Regex ExecutablePathRegex = new(
        @"(?:[a-z]:[\\/]|\\{2,4})[^""<>\r\n|]*?\.exe\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    // Scrub bare non-allowlisted *.exe basenames in audit/log/decision strings (F21).
    private static readonly Regex BareExecutableNameRegex = new(
        @"(?:(?<=[/\s""'(:=,\[\{])|^)([A-Za-z0-9][A-Za-z0-9._-]{0,127}\.exe)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex UsersPathRegex = new(
        @"(?i)([a-z]:\\{1,2}Users\\{1,2})([^\\/:*?""<>|\r\n]+)",
        RegexOptions.Compiled);

    private static readonly Regex SerialLineRegex = new(
        @"(?i)(""?(?:serial(?:number)?|service\s*tag|uuid|mac\s*address)""?\s*[:=]\s*""?)([^"",\r\n;}\]]+)(""?)",
        RegexOptions.Compiled);

    private static readonly HashSet<string> PublicAppAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "spotify.exe",
        "code.exe", "cursor.exe", "slack.exe", "notion.exe", "obsidian.exe",
        "discord.exe", "whatsapp.exe", "chatgpt.exe", "antigravity.exe",
        "ollama.exe", "ollama app.exe", "ollama_llama_server.exe", "llama-server.exe",
        "lm studio.exe", "lmstudio.exe", "blender.exe", "fusion360.exe",
        "lghub_system_tray.exe", "whisperwindows.exe",
        "powertray.exe", "powertray.cli.exe",
    };

    private static readonly HashSet<string> SystemProcessAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm.exe", "csrss.exe", "explorer.exe", "searchhost.exe", "shellexperiencehost.exe",
        "startmenuexperiencehost.exe", "textinputhost.exe", "applicationframehost.exe",
        "windowsterminal.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "conhost.exe",
        "svchost.exe", "msedgewebview2.exe", "nvcontainer.exe", "nvidia overlay.exe",
        "rzsynapse.exe", "razer synapse 3.exe", "system", "idle",
    };

    private static readonly HashSet<string> StandardPowerSchemeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Balanced", "Power saver", "High performance", "Ultimate Performance",
        "Power Tray", "Power Tray Managed",
    };

    public static string RedactText(string input, string? userName = null, string? machineName = null)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string result = ExecutablePathRegex.Replace(input, "[REDACTED_APP].exe");
        result = BareExecutableNameRegex.Replace(result, static m =>
        {
            string exe = m.Groups[1].Value;
            return PublicAppAllowlist.Contains(exe) || SystemProcessAllowlist.Contains(exe)
                ? exe
                : "[REDACTED_APP].exe";
        });
        result = UsersPathRegex.Replace(result, "$1<REDACTED>");
        result = SerialLineRegex.Replace(result, "$1<REDACTED>$3");

        if (!string.IsNullOrWhiteSpace(userName) && userName.Length >= 3)
        {
            // Use identifier boundaries so short usernames (e.g. "dev" or "ben") never corrupt normal words like "device".
            result = Regex.Replace(
                result,
                $@"(?<![A-Za-z0-9_]){Regex.Escape(userName)}(?![A-Za-z0-9_])",
                "<USER>",
                RegexOptions.IgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(machineName) && machineName.Length >= 3)
        {
            result = Regex.Replace(
                result,
                $@"(?<![A-Za-z0-9_]){Regex.Escape(machineName)}(?![A-Za-z0-9_])",
                "<HOST>",
                RegexOptions.IgnoreCase);
        }

        return result;
    }

    public static string RedactPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        return UsersPathRegex.Replace(path, "$1<REDACTED>");
    }

    /// <summary>
    /// Replaces arbitrary local application paths (including non-profile drives like D:\Clients\Acme\secret.exe)
    /// with a deterministic hashed token so support exports never disclose private directories or internal app names (F20).
    /// </summary>
    public static string SanitizeExecutablePathForExport(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return "[EMPTY_PATH]";
        }

        string normalized = executablePath.Trim();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized.ToUpperInvariant()));
        string tag = Convert.ToHexString(hash)[..8];

        string fileName = Path.GetFileName(normalized);
        if (!string.IsNullOrWhiteSpace(fileName) && PublicAppAllowlist.Contains(fileName))
        {
            return $"[APP#{tag}]/{fileName}";
        }

        return $"[REDACTED_APP#{tag}].exe";
    }

    public static string SanitizeDisplayNameForExport(string? executablePath, string? displayName)
    {
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            string fileName = Path.GetFileName(executablePath.Trim());
            if (!string.IsNullOrWhiteSpace(fileName) && PublicAppAllowlist.Contains(fileName))
            {
                return string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(fileName) : displayName;
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes((executablePath ?? displayName ?? string.Empty).ToUpperInvariant()));
        return $"[REDACTED_APP#{Convert.ToHexString(hash)[..8]}]";
    }

    /// <summary>
    /// Sanitizes process labels such as active VRAM holders ("SecretTool (512 MB)" or "PrivateApp.exe")
    /// so non-allowlisted local executable names never leak into exported support bundles (F21).
    /// </summary>
    public static string SanitizeProcessLabelForExport(string? rawLabel)
    {
        if (string.IsNullOrWhiteSpace(rawLabel))
        {
            return "[EMPTY_PROC]";
        }

        string trimmed = rawLabel.Trim();
        string processPart = trimmed;
        string suffix = string.Empty;
        int parenIdx = trimmed.IndexOf(" (", StringComparison.Ordinal);
        if (parenIdx > 0 && trimmed.EndsWith(')'))
        {
            processPart = trimmed[..parenIdx].Trim();
            suffix = trimmed[parenIdx..];
        }

        string baseName = Path.GetFileName(processPart);
        string candidateExe = baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? baseName
            : baseName + ".exe";

        if (PublicAppAllowlist.Contains(candidateExe) ||
            SystemProcessAllowlist.Contains(candidateExe) ||
            SystemProcessAllowlist.Contains(baseName))
        {
            return $"{baseName}{suffix}";
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(baseName.ToUpperInvariant()));
        return $"[REDACTED_PROC#{Convert.ToHexString(hash)[..8]}]{suffix}";
    }

    private static readonly Guid BuiltInPowerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid BuiltInHighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    /// <summary>
    /// Preserves well-known Windows and Power Tray power-scheme names while hashing custom
    /// user-authored scheme names so personal or company labels are not leaked in exports (F21).
    /// </summary>
    public static string? SanitizePowerSchemeNameForExport(string? schemeName, Guid? schemeGuid = null)
    {
        if (string.IsNullOrWhiteSpace(schemeName))
        {
            return schemeName;
        }

        string trimmed = schemeName.Trim();
        if (StandardPowerSchemeNames.Contains(trimmed))
        {
            return trimmed;
        }

        if (schemeGuid == WindowsPowerGuids.BalancedScheme) return "Balanced";
        if (schemeGuid == BuiltInPowerSaverGuid) return "Power saver";
        if (schemeGuid == BuiltInHighPerformanceGuid) return "High performance";

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(trimmed.ToUpperInvariant()));
        return $"[CUSTOM_SCHEME#{Convert.ToHexString(hash)[..8]}]";
    }

    /// <summary>
    /// Builds an allowlisted, privacy-safe diagnostics JSON document shared by both GUI and CLI exports (F20/F21).
    /// Raw HKCU executable paths, private basenames, custom power-scheme labels, and arbitrary local directory trees are never serialized.
    /// </summary>
    public static string SerializeSafeDiagnosticsExport(
        string version,
        AccessLevel accessLevel,
        SystemInventory inventory,
        IReadOnlyList<CapabilityEntry> capabilities,
        JournalReadStatus journalStatus,
        IEnumerable<string> journalOriginalGpuPreferenceKeys,
        bool journalHasPending,
        bool journalHasFanObligation,
        bool journalHasRecordedChanges,
        string? journalOriginalSchemeName,
        IReadOnlyList<string> safeCoreAudit,
        GovernorDecision? recentDecision = null,
        string? userName = null,
        string? machineName = null)
    {
        var sanitizedPrefs = inventory.GpuPreferences.Select(p => new
        {
            App = SanitizeDisplayNameForExport(p.ExecutablePath, p.DisplayName),
            PathToken = SanitizeExecutablePathForExport(p.ExecutablePath),
            p.Mode,
            p.ExistsOnDisk,
            p.IsRecommendedIntegrated,
        }).ToList();

        var sanitizedGpus = inventory.Gpus.Select(g => g with
        {
            ActiveVramProcesses = g.ActiveVramProcesses?.Select(SanitizeProcessLabelForExport).ToList(),
            ActiveVramRecords = g.ActiveVramRecords?.Select(r => new GpuProcessVramRecord(
                Pid: 0,
                ProcessName: SanitizeProcessLabelForExport(r.ProcessName),
                DedicatedVramMb: r.DedicatedVramMb,
                SampledAtUtc: r.SampledAtUtc,
                StartTimeUtcTicks: null,
                AdapterInstanceId: null)).ToList(),
        }).ToList();

        var sanitizedDisplayModes = inventory.CurrentDisplayModes
            .Select(m => m with { MonitorDevicePath = null })
            .ToList();
        var sanitizedAvailableHz = inventory.AvailablePrimaryRefreshRates
            .Select(m => m with { MonitorDevicePath = null })
            .ToList();

        var sanitizedSchemes = inventory.PowerSchemes.Select(s => s with
        {
            Name = SanitizePowerSchemeNameForExport(s.Name, s.Guid) ?? "[CUSTOM_SCHEME]",
        }).ToList();

        PowerPlanSettingsSnapshot? sanitizedActiveSettings = inventory.ActivePowerSettings is null
            ? null
            : inventory.ActivePowerSettings with
            {
                SchemeName = SanitizePowerSchemeNameForExport(inventory.ActivePowerSettings.SchemeName, inventory.ActivePowerSettings.SchemeGuid) ?? "[CUSTOM_SCHEME]",
            };

        var sanitizedJournalPrefTokens = journalOriginalGpuPreferenceKeys
            .Select(SanitizeExecutablePathForExport)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        var sanitizedAudit = safeCoreAudit
            .Select(line => RedactText(line, userName, machineName))
            .ToList();

        GovernorDecision? sanitizedDecision = recentDecision is null
            ? null
            : recentDecision with
            {
                Headline = RedactText(recentDecision.Headline, userName, machineName),
                Reasons = recentDecision.Reasons.Select(r => RedactText(r, userName, machineName)).ToList(),
                Warnings = recentDecision.Warnings.Select(w => RedactText(w, userName, machineName)).ToList(),
                SupplyWarning = recentDecision.SupplyWarning is null ? null : RedactText(recentDecision.SupplyWarning, userName, machineName),
            };

        var payload = new
        {
            ExportedAtUtc = DateTimeOffset.UtcNow,
            Version = version,
            AccessLevel = accessLevel,
            Inventory = new
            {
                inventory.CapturedAtUtc,
                inventory.Fingerprint,
                inventory.WindowsDisplayVersion,
                inventory.OsArchitecture,
                inventory.BiosReleaseDate,
                inventory.CpuTopology,
                Gpus = sanitizedGpus,
                CurrentDisplayModes = sanitizedDisplayModes,
                AvailablePrimaryRefreshRates = sanitizedAvailableHz,
                inventory.RazerUsbDevices,
                PowerSchemes = sanitizedSchemes,
                ActivePowerSettings = sanitizedActiveSettings,
                inventory.Conflicts,
                GpuPreferences = sanitizedPrefs,
                inventory.Battery,
                inventory.IsElevatedProcess,
            },
            Capabilities = capabilities,
            JournalSummary = new
            {
                Status = journalStatus,
                HasPendingTransaction = journalHasPending,
                HasFanSafetyObligation = journalHasFanObligation,
                HasAnyRecordedChanges = journalHasRecordedChanges,
                OriginalActiveSchemeName = SanitizePowerSchemeNameForExport(journalOriginalSchemeName),
                TrackedGpuPreferenceTokens = sanitizedJournalPrefTokens,
            },
            SafeCoreAudit = sanitizedAudit,
            RecentDecision = sanitizedDecision,
        };

        string json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        return RedactText(json, userName, machineName);
    }
}
