namespace PowerTray.Core;

/// <summary>
/// Thread-safe, size-capped, privacy-redacted rolling event logger (%LOCALAPPDATA%\PowerTray\logs\powertray.log).
/// Logs ONLY operational lifecycle events (startup, mode changes, SafeCore decisions, sleep/resume, restore) —
/// NEVER personal browsing/app telemetry. Rotates cleanly at MaxBytes so disk usage stays bounded (&lt;= 4 MB).
/// </summary>
public sealed class DiagnosticLogger
{
    private readonly string _logPath;
    private readonly string _archivePath;
    private readonly long _maxBytes;
    private readonly string _userName;
    private readonly string _machineName;
    private readonly object _lock = new();

    public DiagnosticLogger(
        string? logPath = null,
        long maxBytes = 2 * 1024 * 1024,
        string? userName = null,
        string? machineName = null)
    {
        _logPath = logPath ?? Path.Combine(PowerTrayPaths.LogsDirectory, "powertray.log");
        _archivePath = _logPath + ".1";
        _maxBytes = Math.Clamp(maxBytes, 4 * 1024, 16 * 1024 * 1024);
        _userName = userName ?? Environment.UserName;
        _machineName = machineName ?? Environment.MachineName;
    }

    public string LogPath => _logPath;

    public void Log(string category, string message, bool enabled = true)
    {
        if (!enabled || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        string safeMsg = DiagnosticsRedactor.RedactText(message, _userName, _machineName)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);
        string line = $"[{DateTimeOffset.UtcNow:O}] [{category}] {safeMsg}{Environment.NewLine}";

        lock (_lock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (File.Exists(_logPath))
                {
                    var fi = new FileInfo(_logPath);
                    if (fi.Length >= _maxBytes)
                    {
                        File.Move(_logPath, _archivePath, overwrite: true);
                    }
                }

                File.AppendAllText(_logPath, line);
            }
            catch
            {
                // Logging must NEVER crash or block hardware control.
            }
        }
    }
}
