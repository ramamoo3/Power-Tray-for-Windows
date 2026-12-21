using System.Runtime.InteropServices;
using Microsoft.Win32;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Zero-handle, low-GC Win32 process name snapshot via CreateToolhelp32Snapshot.
/// Avoids allocating ~300 managed System.Diagnostics.Process wrappers every polling tick.
/// Inspects ONLY executable names and PIDs — never command lines, titles, or memory.
/// </summary>
internal static class Win32ProcessEnumerator
{
    private const uint Th32csSnapProcess = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static List<(uint Pid, string Name)> EnumerateProcesses()
    {
        var results = new List<(uint, string)>(256);
        IntPtr snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return results;
        }

        try
        {
            var entry = new ProcessEntry32W { dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>() };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    string exe = entry.szExeFile ?? string.Empty;
                    if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exe = exe[..^4];
                    }
                    if (!string.IsNullOrEmpty(exe))
                    {
                        results.Add((entry.th32ProcessID, exe));
                    }
                }
                while (Process32NextW(snapshot, ref entry));
            }
        }
        catch
        {
            // Keep read-only safety.
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return results;
    }
}

/// <summary>
/// Strictly READ-ONLY conflict detector. Never stops, disables, or alters any service or process.
/// </summary>
public sealed class Win32ConflictDetector : IConflictDetector
{
    private static readonly (string Pattern, string DisplayName, string Impact)[] KnownTools =
    {
        ("razer synapse", "Razer Synapse", "Coexists with Level 1 Windows plans; if opt-in OEM HID controls are enabled, avoid changing fan, performance, or battery-limit settings in Synapse simultaneously."),
        ("razersynapse", "Razer Synapse", "Coexists with Level 1 Windows plans; if opt-in OEM HID controls are enabled, avoid changing fan, performance, or battery-limit settings in Synapse simultaneously."),
        ("synapseservice", "Razer Synapse Service", "Coexists with Level 1 Windows plans; if opt-in OEM HID controls are enabled, avoid changing fan, performance, or battery-limit settings in Synapse simultaneously."),
        ("razerappengine", "Razer Synapse AppEngine", "Coexists with Level 1 Windows plans; if opt-in OEM HID controls are enabled, avoid changing fan, performance, or battery-limit settings in Synapse simultaneously."),
        ("rzaction", "Razer Action Service", "Background Razer service (coexists in Level 1)."),
        ("razerchroma", "Razer Chroma SDK", "Lighting service; can cause light background activity."),
        ("xtuservice", "Intel XTU Background Service", "Razer factory background service — coexists in Level 1 Windows plan mode."),
        ("intelxtu", "Intel XTU", "Active CPU power controller — Power Tray pauses writes to avoid conflicts."),
        ("xtuui", "Intel XTU", "Active CPU power controller — Power Tray pauses writes to avoid conflicts."),
        ("throttlestop", "ThrottleStop", "Active CPU power controller — Power Tray pauses writes to avoid conflicts."),
        ("razer-tray", "razer-ctl", "Another Razer hardware utility — Power Tray pauses writes to avoid conflicts."),
        ("r-helper", "R-Helper", "Another Razer hardware utility — Power Tray pauses writes to avoid conflicts."),
        ("ghelper", "G-Helper", "Another laptop power-plan utility — exit G-Helper so Power Tray can switch modes."),
        ("msiafterburner", "MSI Afterburner", "Monitoring tool that can keep the RTX 4080 awake."),
        ("hwinfo", "HWiNFO", "Sensor tool that may wake the RTX 4080 if polling GPU sensors."),
    };

    public IReadOnlyList<ConflictEntry> DetectConflicts()
    {
        var results = new List<ConflictEntry>();
        var runningNames = Win32ProcessEnumerator.EnumerateProcesses()
            .Select(p => p.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (string proc in runningNames)
        {
            foreach (var (pattern, display, impact) in KnownTools)
            {
                if (proc.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new ConflictEntry(display, $"Process ({proc})", true, false, impact));
                    break;
                }
            }
        }

        try
        {
            using RegistryKey? servicesRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", writable: false);
            if (servicesRoot is not null)
            {
                foreach (string svc in servicesRoot.GetSubKeyNames())
                {
                    if (svc.Contains("Razer", StringComparison.OrdinalIgnoreCase) ||
                        svc.Contains("RzAction", StringComparison.OrdinalIgnoreCase) ||
                        svc.Contains("XTU", StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new ConflictEntry(
                            svc,
                            "Installed Service (read-only notice)",
                            false,
                            true,
                            "Installed on system; Power Tray does not stop or modify services."));
                    }
                }
            }
        }
        catch
        {
            // Read-only best effort.
        }

        return results;
    }

    /// <summary>
    /// Returns active competing Windows power-plan / CPU-tuning apps that would fight Power Tray
    /// (Intel XTU UI, ThrottleStop, razer-ctl, R-Helper, G-Helper).
    /// RazerAppEngine / Razer Synapse and the factory Intel XTU Background Service coexist cleanly
    /// with Level 1 Windows power plans; when opt-in Razer OEM HID controls are enabled, Power Tray
    /// shows a dual-writer advisory and yields if an external controller switches fans back to Auto.
    /// </summary>
    public static IReadOnlyList<string> GetBlockingConflictNames(IReadOnlyList<ConflictEntry> conflicts) =>
        conflicts
            .Where(c =>
                c.IsRunning &&
                !c.Name.Equals("Intel XTU Background Service", StringComparison.OrdinalIgnoreCase) &&
                (c.Name.Equals("Intel XTU", StringComparison.OrdinalIgnoreCase) ||
                 c.Name.Contains("ThrottleStop", StringComparison.OrdinalIgnoreCase) ||
                 c.Name.Contains("razer-ctl", StringComparison.OrdinalIgnoreCase) ||
                 c.Name.Contains("R-Helper", StringComparison.OrdinalIgnoreCase) ||
                 c.Name.Contains("G-Helper", StringComparison.OrdinalIgnoreCase)))
            .Select(c => c.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static bool HasRazerOemControllerRunning(IReadOnlyList<ConflictEntry> conflicts) =>
        conflicts.Any(c =>
            c.IsRunning &&
            (c.Name.Equals("Razer Synapse", StringComparison.OrdinalIgnoreCase) ||
             c.Name.Equals("Razer Synapse Service", StringComparison.OrdinalIgnoreCase) ||
             c.Name.Equals("Razer Synapse AppEngine", StringComparison.OrdinalIgnoreCase)));

    public static bool HasActivePowerControllerConflict(IReadOnlyList<ConflictEntry> conflicts) =>
        GetBlockingConflictNames(conflicts).Count > 0;
}

public sealed class Win32CpuTelemetryReader : ICpuTelemetryReader
{
    private readonly object _lock = new();
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasBaseline;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    public Measurement<double> ReadTotalUtilizationPercent()
    {
        lock (_lock)
        {
            if (!GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user))
            {
                return Measurement<double>.Unavailable("GetSystemTimes", "%");
            }

            ulong curIdle = idle.ToUInt64();
            ulong curKernel = kernel.ToUInt64();
            ulong curUser = user.ToUInt64();

            if (!_hasBaseline || curIdle < _prevIdle || curKernel < _prevKernel || curUser < _prevUser)
            {
                _prevIdle = curIdle;
                _prevKernel = curKernel;
                _prevUser = curUser;
                _hasBaseline = true;
                return Measurement<double>.Unavailable("GetSystemTimes", "%");
            }

            ulong dIdle = curIdle - _prevIdle;
            ulong dTotal = (curKernel - _prevKernel) + (curUser - _prevUser);
            _prevIdle = curIdle;
            _prevKernel = curKernel;
            _prevUser = curUser;

            if (dTotal == 0 || dIdle > dTotal)
            {
                return Measurement<double>.Unavailable("GetSystemTimes", "%");
            }

            double busy = Math.Clamp((1.0 - (dIdle / (double)dTotal)) * 100.0, 0.0, 100.0);
            return Measurement<double>.Ok(Math.Round(busy, 1), "GetSystemTimes", MeasurementQuality.OperatingSystemReported, "%");
        }
    }
}

/// <summary>
/// Privacy-preserving workload signal reader.
/// Inspects ONLY executable process names — NEVER window titles, URLs, prompts, keystrokes, or files.
/// Never assumes an idle Ollama background server means active AI inference.
/// </summary>
public sealed class Win32WorkloadSignalReader : IWorkloadSignalReader
{
    private static readonly string[] AiProcesses = { "ollama_llama_server", "llama-server", "lm studio", "lmstudio" };
    private static readonly string[] HeavyProcesses = { "blender", "fusion360" };

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public (string? ForegroundProcess, IReadOnlyList<string> RunningKnownHints, bool HasActiveAiHint, bool HasActiveHeavyHint) ReadSignals(
        IReadOnlyList<GpuAdapterInfo> gpus) => ReadSignals(gpus, scanBackgroundProcesses: true);

    public (string? ForegroundProcess, IReadOnlyList<string> RunningKnownHints, bool HasActiveAiHint, bool HasActiveHeavyHint) ReadSignals(
        IReadOnlyList<GpuAdapterInfo> gpus,
        bool scanBackgroundProcesses)
    {
        if (!scanBackgroundProcesses)
        {
            return (null, Array.Empty<string>(), false, false);
        }

        uint fgPid = 0;
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd != IntPtr.Zero)
            {
                GetWindowThreadProcessId(hwnd, out fgPid);
            }
        }
        catch
        {
            // Ignore foreground query race.
        }

        string? fgName = null;
        var hints = new List<string>();
        bool dgpuAwake = gpus.Any(g => g.IsDiscrete && g.PowerState is GpuPowerState.AwakeD0Active or GpuPowerState.AwakeD0Idle or GpuPowerState.DisplayRequired);
        bool hasActiveAi = false;
        bool hasActiveHeavy = false;
        int ollamaProcessCount = 0;
        var heavyMatchedNames = new List<string>();

        var processes = Win32ProcessEnumerator.EnumerateProcesses();
        foreach (var (pid, name) in processes)
        {
            if (fgPid > 0 && pid == fgPid)
            {
                fgName = name;
            }

            if (AiProcesses.Any(a => name.Contains(a, StringComparison.OrdinalIgnoreCase)))
            {
                hints.Add(name);
                if (dgpuAwake) hasActiveAi = true;
            }
            else if (name.Equals("ollama", StringComparison.OrdinalIgnoreCase))
            {
                ollamaProcessCount++;
            }
            else if (HeavyProcesses.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase)))
            {
                hints.Add(name);
                heavyMatchedNames.Add(name);
            }
        }

        // Modern Ollama (v0.5+) runs `ollama.exe serve` (1 process when idle) and spawns a second
        // `ollama.exe runner ...` child process while a model is actively loaded/inferring.
        if (ollamaProcessCount >= 2)
        {
            hints.Add("ollama (active runner)");
            if (dgpuAwake) hasActiveAi = true;
        }
        else if (ollamaProcessCount == 1)
        {
            hints.Add("ollama (idle server ignored unless inference active)");
        }

        foreach (string heavy in heavyMatchedNames)
        {
            if (dgpuAwake || string.Equals(fgName, heavy, StringComparison.OrdinalIgnoreCase))
            {
                hasActiveHeavy = true;
                break;
            }
        }

        return (fgName, hints.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), hasActiveAi, hasActiveHeavy);
    }
}
