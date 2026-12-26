using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerTray.Windows;

/// <summary>Dashboard-only, read-only process sampling. One instance per visible sampling session.</summary>
public sealed class ProcessActivityReader
{
    private const uint QueryLimitedInformation = 0x1000;
    private readonly int _processors = (int)GetActiveProcessorCount(ushort.MaxValue);
    private Dictionary<int, ProcessSample> _previous = new();
    private long _last;

    public IReadOnlyList<ProcessActivity> Read(CancellationToken cancellationToken)
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = _last > 0 ? (now - _last) / (double)Stopwatch.Frequency : 0;
        var next = new Dictionary<int, ProcessSample>();
        var rows = new List<ProcessActivity>();
        // Use the OS snapshot for memory and counts even when the process denies a query handle.
        var processes = Process.GetProcesses();
        var fileTime = DateTime.UtcNow.ToFileTimeUtc();
        long maxCreationTime = fileTime + TimeSpan.TicksPerSecond;
        try
        {
            foreach (var process in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (process.Id == 0) continue; // Idle time is not application CPU usage.
                try
                {
                    var sample = Capture(process, maxCreationTime);
                    if (!next.TryAdd(sample.Pid, sample)) continue;
                    rows.Add(ProcessActivity.Calculate(sample, _previous.GetValueOrDefault(sample.Pid),
                        seconds, _processors, fileTime));
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException)
                {
                    // Exited during enumeration. Keep the rest of the snapshot.
                }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
        _previous = next;
        _last = now;
        return rows;
    }

    private static ProcessSample Capture(Process process, long maxCreationTime)
    {
        long? created = null, user = null, kernel = null;
        IoCounters? io = null;
        using var handle = OpenProcess(QueryLimitedInformation, false, process.Id);
        if (!handle.IsInvalid && GetProcessTimes(handle, out long start, out long exit,
                out long kernelTime, out long userTime) && start > 0 && start <= maxCreationTime && exit == 0)
        {
            created = start;
            user = userTime;
            kernel = kernelTime;
            if (GetProcessIoCounters(handle, out var counters)) io = counters;
        }
        return new(process.Id, process.ProcessName, created, user, kernel,
            process.WorkingSet64, process.PrivateMemorySize64, process.PeakWorkingSet64,
            process.Threads.Count, process.HandleCount, process.SessionId, process.BasePriority,
            io?.ReadBytes, io?.WriteBytes, io?.Reads, io?.Writes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong Reads, Writes, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);
}
