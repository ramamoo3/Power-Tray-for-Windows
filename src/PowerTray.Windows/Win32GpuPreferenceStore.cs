using System.Diagnostics;
using Microsoft.Win32;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Manages per-app GPU preferences in HKCU\Software\Microsoft\DirectX\UserGpuPreferences.
/// Never touches HKLM. Requires app restart for Windows to apply changes.
/// Note: Packaged Microsoft Store / MSIX apps are best configured in Windows Settings UI directly.
/// </summary>
public sealed class Win32GpuPreferenceStore : IGpuPreferenceStore
{
    private const string RegistryPath = @"Software\Microsoft\DirectX\UserGpuPreferences";

    private static readonly (string Name, string[] CandidatePaths, bool RecommendIntegrated)[] CommonApps =
    {
        ("Google Chrome", new[]
        {
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        }, true),
        ("Microsoft Edge", new[]
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        }, true),
        ("Brave Browser", new[]
        {
            @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
        }, true),
        ("Mozilla Firefox", new[]
        {
            @"C:\Program Files\Mozilla Firefox\firefox.exe",
        }, true),
        ("Spotify", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Spotify\Spotify.exe"),
        }, true),
        ("Antigravity", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Antigravity\Antigravity.exe"),
        }, true),
        ("Visual Studio Code", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe"),
            @"C:\Program Files\Microsoft VS Code\Code.exe",
        }, true),
        ("Cursor", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\cursor\Cursor.exe"),
        }, true),
        ("Slack", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"slack\slack.exe"),
        }, true),
        ("Notion", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Notion\Notion.exe"),
        }, true),
        ("Obsidian", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Obsidian\Obsidian.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Obsidian\Obsidian.exe"),
        }, true),
        ("Logitech G HUB Tray", new[]
        {
            @"C:\Program Files\LGHUB\system_tray\lghub_system_tray.exe",
        }, true),
        // Local AI / STT / 3D apps: listed for visibility, NEVER auto-forced to iGPU by one-click optimizer.
        ("Whisper Windows", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Whisper Windows\WhisperWindows.exe"),
        }, false),
        ("Ollama", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Ollama\ollama app.exe"),
        }, false),
        ("LM Studio", new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"LM-Studio\LM Studio.exe"),
        }, false),
    };

    public IReadOnlyList<GpuPreferenceEntry> ReadKnownPreferences()
    {
        var entries = new Dictionary<string, GpuPreferenceEntry>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
            if (key is not null)
            {
                foreach (string name in key.GetValueNames())
                {
                    if (string.Equals(name, "DirectXUserGlobalSettings", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string raw = key.GetValue(name)?.ToString() ?? string.Empty;
                    GpuPreferenceMode mode = ParseMode(raw);
                    bool exists = Path.IsPathFullyQualified(name) && File.Exists(name);
                    string display = Path.GetFileNameWithoutExtension(name);
                    entries[name] = new GpuPreferenceEntry(name, string.IsNullOrEmpty(display) ? name : display, mode, exists, IsRecommendedIntegrated(display));
                }
            }
        }
        catch
        {
            // Read-only fallback.
        }

        foreach (var (name, paths, recIntegrated) in CommonApps)
        {
            string? found = paths.FirstOrDefault(File.Exists);
            if (found is not null && !entries.ContainsKey(found))
            {
                entries[found] = new GpuPreferenceEntry(found, name, GpuPreferenceMode.LetWindowsDecide, true, recIntegrated);
            }
        }

        // Dynamic versioned install locations (Discord app-*, Blender Foundation\Blender *).
        TryAddVersionedApp(entries, "Discord",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord"),
            "app-*", "Discord.exe", recommendIntegrated: true);
        TryAddVersionedApp(entries, "Blender",
            @"C:\Program Files\Blender Foundation",
            "Blender*", "blender.exe", recommendIntegrated: false);

        return entries.Values
            .OrderByDescending(e => e.ExistsOnDisk)
            .ThenByDescending(e => e.IsRecommendedIntegrated)
            .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void TryAddVersionedApp(
        Dictionary<string, GpuPreferenceEntry> entries,
        string displayName,
        string baseDir,
        string subPattern,
        string exeName,
        bool recommendIntegrated)
    {
        try
        {
            if (!Directory.Exists(baseDir)) return;
            string? latestDir = Directory.GetDirectories(baseDir, subPattern)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (latestDir is null) return;
            string exePath = Path.Combine(latestDir, exeName);
            if (File.Exists(exePath) && !entries.ContainsKey(exePath))
            {
                entries[exePath] = new GpuPreferenceEntry(exePath, displayName, GpuPreferenceMode.LetWindowsDecide, true, recommendIntegrated);
            }
        }
        catch
        {
            // Ignore filesystem access error.
        }
    }

    public GpuPreferenceMode ReadPreference(string executablePath) =>
        ParseMode(ReadRawPreferenceValue(executablePath));

    public string? ReadRawPreferenceValue(string executablePath) =>
        TryReadRawPreferenceValue(executablePath, out string? raw, out _) ? raw : null;

    public bool TryReadRawPreferenceValue(string executablePath, out string? rawValue, out string error)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: false);
            rawValue = key?.GetValue(executablePath)?.ToString();
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            rawValue = null;
            error = ex.Message;
            return false;
        }
    }

    public bool TrySetPreference(string executablePath, GpuPreferenceMode mode, out string error)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath, writable: true);
            string existing = key.GetValue(executablePath)?.ToString() ?? string.Empty;
            string updated = ReplaceGpuPreferenceToken(existing, (int)mode);
            key.SetValue(executablePath, updated, RegistryValueKind.String);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool TrySetRawPreferenceValue(string executablePath, string? rawValue, out string error)
    {
        if (rawValue is null)
        {
            return TryRemovePreference(executablePath, out error);
        }

        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryPath, writable: true);
            key.SetValue(executablePath, rawValue, RegistryValueKind.String);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool TryRemovePreference(string executablePath, out string error)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: true);
            if (key is not null && key.GetValue(executablePath) is not null)
            {
                key.DeleteValue(executablePath, throwOnMissingValue: false);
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

    public void OpenWindowsGraphicsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics")
            {
                UseShellExecute = true,
            });
        }
        catch
        {
            // Ignore shell launch error.
        }
    }

    private static GpuPreferenceMode ParseMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return GpuPreferenceMode.LetWindowsDecide;
        }
        if (raw.Contains("GpuPreference=1", StringComparison.OrdinalIgnoreCase))
        {
            return GpuPreferenceMode.PowerSavingIntegrated;
        }
        if (raw.Contains("GpuPreference=2", StringComparison.OrdinalIgnoreCase))
        {
            return GpuPreferenceMode.HighPerformanceDiscrete;
        }
        return GpuPreferenceMode.LetWindowsDecide;
    }

    private static string ReplaceGpuPreferenceToken(string existing, int modeValue)
    {
        var parts = existing
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        parts.Insert(0, $"GpuPreference={modeValue}");
        return string.Join(";", parts) + ";";
    }

    private static bool IsRecommendedIntegrated(string name) =>
        name.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("msedge", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("brave", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("firefox", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("spotify", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("whatsapp", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("chatgpt", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("antigravity", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("cursor", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("discord", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("slack", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("notion", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("obsidian", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("lghub_system_tray", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("code", StringComparison.OrdinalIgnoreCase);
}
