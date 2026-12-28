namespace PowerTray.Windows;

/// <summary>In-memory counters for one process. A null creation time means rate identity cannot be verified.</summary>
public sealed record ProcessSample(
    int Pid, string Name, long? CreationTime, long? UserTicks, long? KernelTicks,
    long WorkingBytes, long PrivateBytes, long PeakBytes, int Threads, int Handles,
    int Session, int BasePriority, ulong? ReadBytes, ulong? WriteBytes, ulong? Reads, ulong? Writes);

public readonly record struct ProcessFrameTotals(double? Cpu, double? Commit, double? Read, double? Write);

public sealed record ProcessActivity(ProcessSample Sample, double? Cpu, double? ReadRate,
    double? WriteRate, double? ReadsPerSecond, double? WritesPerSecond, double? PrivateChange,
    TimeSpan? Age)
{
    public TimeSpan? CpuTime => Sample.UserTicks + Sample.KernelTicks is long ticks
        ? TimeSpan.FromTicks(ticks) : null;

    public bool Matches(string query) => query.Length == 0
        || Sample.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || (int.TryParse(query, out int pid) && pid == Sample.Pid);

    /// <summary>
    /// Tracks UI row identity across 2 s refreshes, including protected/elevated processes whose
    /// CreationTime is unreadable as a standard user (never used for rate math in Calculate).
    /// </summary>
    public bool IsSameProcess(ProcessActivity other)
    {
        if (Sample.Pid != other.Sample.Pid) return false;
        if (Sample.CreationTime.HasValue && other.Sample.CreationTime.HasValue)
            return Sample.CreationTime == other.Sample.CreationTime;
        if (!Sample.CreationTime.HasValue && !other.Sample.CreationTime.HasValue)
            return string.Equals(Sample.Name, other.Sample.Name, StringComparison.OrdinalIgnoreCase);
        return false;
    }

    public static ProcessFrameTotals SummarizeAll(IReadOnlyList<ProcessActivity> frame)
    {
        double? cpu = null, commit = null, read = null, write = null;
        foreach (var row in frame)
        {
            commit = (commit ?? 0) + row.Sample.PrivateBytes;
            if (row.Cpu is double percent) cpu = (cpu ?? 0) + percent;
            if (row.ReadRate is double r) read = (read ?? 0) + r;
            if (row.WriteRate is double w) write = (write ?? 0) + w;
        }
        return new(cpu, commit, read, write);
    }

    public static ProcessFrameTotals SummarizeFiltered(
        IReadOnlyList<ProcessActivity> frame, string filter, ProcessActivity? selected)
    {
        double? cpu = null, commit = null, read = null, write = null;
        foreach (var row in frame)
        {
            if (selected == null ? !row.Matches(filter) : !row.IsSameProcess(selected) && !ReferenceEquals(row, selected))
                continue;
            commit = (commit ?? 0) + row.Sample.PrivateBytes;
            if (row.Cpu is double percent) cpu = (cpu ?? 0) + percent;
            if (row.ReadRate is double r) read = (read ?? 0) + r;
            if (row.WriteRate is double w) write = (write ?? 0) + w;
        }
        return new(cpu, commit, read, write);
    }

    /// <summary>
    /// Builds a strict PID-keyed lookup from typed GPU VRAM records, clearing completely when the
    /// discrete GPU is missing, asleep (D3), or in an unknown power state (F31).
    /// </summary>
    public static IReadOnlyDictionary<int, PowerTray.Core.GpuProcessVramRecord> BuildTypedVramMap(
        PowerTray.Core.GpuAdapterInfo? discreteGpu)
    {
        var map = new Dictionary<int, PowerTray.Core.GpuProcessVramRecord>();
        if (discreteGpu is null ||
            discreteGpu.PowerState is PowerTray.Core.GpuPowerState.SleepingD3 or PowerTray.Core.GpuPowerState.Unknown ||
            discreteGpu.ActiveVramRecords is null ||
            discreteGpu.ActiveVramRecords.Count == 0)
        {
            return map;
        }

        foreach (PowerTray.Core.GpuProcessVramRecord rec in discreteGpu.ActiveVramRecords)
        {
            if (rec.Pid == 0 || rec.Pid > int.MaxValue || rec.DedicatedVramMb < 1.0 || !double.IsFinite(rec.DedicatedVramMb))
            {
                continue;
            }
            map[(int)rec.Pid] = rec;
        }
        return map;
    }

    /// <summary>
    /// Formats VRAM strictly for one process using PID + CreationTime verification so multiple same-name
    /// processes (e.g. chrome.exe) or recycled PIDs never inherit another process's VRAM allocation (F31).
    /// </summary>
    public static string FormatTypedVramForProcess(
        ProcessSample sample,
        IReadOnlyDictionary<int, PowerTray.Core.GpuProcessVramRecord> byPid)
    {
        if (!byPid.TryGetValue(sample.Pid, out PowerTray.Core.GpuProcessVramRecord? rec))
        {
            return "—";
        }

        // Guard against PID reuse between GPU PDH capture and process table enumeration.
        if (rec.StartTimeUtcTicks.HasValue && sample.CreationTime.HasValue &&
            rec.StartTimeUtcTicks.Value != sample.CreationTime.Value)
        {
            return "—";
        }

        return rec.DedicatedVramMb >= 1024.0
            ? $"{rec.DedicatedVramMb / 1024.0:F1} GB"
            : $"{Math.Round(rec.DedicatedVramMb):F0} MB";
    }

    /// <summary>
    /// Parses D0-only Win32GpuMonitor ActiveVramProcesses labels ("app.exe (420 MB)" or "PID 1234 (18 MB)")
    /// into lookup tables by PID and normalized process name without touching the GPU.
    /// </summary>
    public static (IReadOnlyDictionary<int, string> ByPid, IReadOnlyDictionary<string, string> ByName) ParseVramHolders(
        IReadOnlyList<string>? activeVramProcesses)
    {
        var byPid = new Dictionary<int, string>();
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (activeVramProcesses is null || activeVramProcesses.Count == 0)
            return (byPid, byName);

        foreach (string raw in activeVramProcesses)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string label = raw.Trim();
            string size = "VRAM";
            int open = label.LastIndexOf('(');
            int close = label.LastIndexOf(')');
            if (open > 0 && close > open + 1)
            {
                size = label[(open + 1)..close].Trim();
                label = label[..open].Trim();
            }

            if (label.StartsWith("PID ", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(label[4..].Trim(), out int pid) && pid > 0)
            {
                byPid[pid] = size;
            }
            else if (label.Length > 0)
            {
                string baseName = label.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? label[..^4]
                    : label;
                if (baseName.Length > 0)
                {
                    byName[baseName] = size;
                }
            }
        }
        return (byPid, byName);
    }

    public static ProcessActivity Calculate(ProcessSample current, ProcessSample? previous,
        double seconds, int logicalProcessors, long nowFileTime)
    {
        // Never attribute a recycled PID, unavailable sample or suspend gap to the new interval.
        bool valid = previous != null && current.CreationTime.HasValue
            && current.Pid == previous.Pid && current.CreationTime == previous.CreationTime
            && seconds is > 0 and <= 10;
        TimeSpan? age = current.CreationTime is long start && start > 0 && start <= nowFileTime + TimeSpan.TicksPerSecond
            ? TimeSpan.FromTicks(Math.Max(0L, nowFileTime - start)) : null;
        if (!valid) return new(current, null, null, null, null, null, null, age);

        double? Rate(ulong? end, ulong? begin) =>
            end >= begin ? (double?)(end - begin) / seconds : null;
        long? user = current.UserTicks - previous!.UserTicks;
        long? kernel = current.KernelTicks - previous.KernelTicks;
        double? cpu = user >= 0 && kernel >= 0 && logicalProcessors > 0
            ? Math.Min(100, (user.Value + kernel.Value) * 100d /
                (seconds * TimeSpan.TicksPerSecond * logicalProcessors)) : null;
        return new(current, cpu, Rate(current.ReadBytes, previous.ReadBytes),
            Rate(current.WriteBytes, previous.WriteBytes), Rate(current.Reads, previous.Reads),
            Rate(current.Writes, previous.Writes), (current.PrivateBytes - previous.PrivateBytes) / seconds, age);
    }
}
