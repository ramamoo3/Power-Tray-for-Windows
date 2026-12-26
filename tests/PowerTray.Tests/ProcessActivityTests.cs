using PowerTray.Windows;

namespace PowerTray.Tests;

internal static partial class Program
{
    private static void ProcessActivityTests()
    {
        ProcessSample first = new(81, "Editor", 100, 0, 0, 32000, 2000, 40000,
            12, 70, 1, 8, 500, 200, 100, 50);
        var second = first with { UserTicks = 15000000, KernelTicks = 5000000,
            PrivateBytes = 1000, ReadBytes = 1500, WriteBytes = 800, Reads = 160, Writes = 70 };
        ProcessActivity Compare(ProcessSample? previous, double seconds = 2) =>
            ProcessActivity.Calculate(second, previous, seconds, 4, 300);

        Run("Process activity normalizes multi-core CPU and computes I/O and commit deltas", () =>
        {
            var row = Compare(first);
            Assert(row.Cpu == 25 && row.CpuTime == TimeSpan.FromSeconds(2), "CPU");
            Assert(row.ReadRate == 500 && row.WriteRate == 300 && row.PrivateChange == -500, "Bytes per second");
            Assert(row.ReadsPerSecond == 30 && row.WritesPerSecond == 10, "Operations per second");
            Assert(row.Matches("eDi") && row.Matches("81") && !row.Matches("8"), "Name or exact PID");
        });
        Run("Process rates reject stale, first, inaccessible, recycled and reset counters", () =>
        {
            foreach (var row in new[] { Compare(null), Compare(first, 0), Compare(first, 12),
                Compare(first with { CreationTime = 99 }), Compare(first with { CreationTime = null }),
                Compare(first with { Pid = 82 }) })
            {
                Assert(row.Cpu == null && row.ReadRate == null && row.PrivateChange == null, "No valid baseline");
            }
            var reset = Compare(first with { ReadBytes = 3000, UserTicks = 20000000, Writes = null });
            Assert(reset.ReadRate == null && reset.Cpu == null && reset.WritesPerSecond == null, "No wraparound or fake zeros");
            Assert(reset.WriteRate == 300, "Other counters still valid");
            Assert(Compare(second).Cpu == 0 && Compare(second).WriteRate == 0, "Idle is distinct from unavailable");
        });
        Run("[Audit Batch 2] ProcessActivity tracks protected null-CreationTime identity, summarizes frames & parses dGPU VRAM holders", () =>
        {
            var pplA = ProcessActivity.Calculate(first with { Pid = 444, Name = "MsMpEng", CreationTime = null }, null, 2, 4, 300);
            var pplB = ProcessActivity.Calculate(first with { Pid = 444, Name = "msmpeng", CreationTime = null }, null, 2, 4, 500);
            var pplDiffName = ProcessActivity.Calculate(first with { Pid = 444, Name = "Other", CreationTime = null }, null, 2, 4, 500);
            var normalSamePid = ProcessActivity.Calculate(first with { Pid = 444, Name = "MsMpEng", CreationTime = 999 }, null, 2, 4, 500);
            Assert(pplA.IsSameProcess(pplB), "Protected processes with matching PID & name must keep selection across ticks.");
            Assert(!pplA.IsSameProcess(pplDiffName), "Different process name on null CreationTime must not match.");
            Assert(!pplA.IsSameProcess(normalSamePid), "Protected process must never match normal process on recycled PID.");

            // Newly spawned process with CreationTime 50ms ahead of snapshot timestamp tolerates clock skew cleanly.
            var freshSpawn = ProcessActivity.Calculate(first with { CreationTime = 300 + TimeSpan.TicksPerMillisecond * 50 }, null, 2, 4, 300);
            Assert(freshSpawn.Age == TimeSpan.Zero, "Freshly spawned process within 1s skew tolerance must report Age=0 instead of null.");

            // SummarizeAll matches SummarizeFiltered with empty filter and preserves protected-process single selection.
            var active = Compare(first);
            var frame = new[] { active, pplA };
            var all = ProcessActivity.SummarizeAll(frame);
            var emptyFilter = ProcessActivity.SummarizeFiltered(frame, "", null);
            Assert(all == emptyFilter && all.Cpu == 25 && all.Commit == 3000, "Precomputed SummarizeAll must match empty-filter SummarizeFiltered.");
            var onlyPpl = ProcessActivity.SummarizeFiltered(frame, "", pplB);
            Assert(onlyPpl.Cpu == null && onlyPpl.Commit == 2000, "Selected protected process must summarize its own commit history.");

            // ParseVramHolders parses both executable names and fallback PID strings.
            var (byPid, byName) = ProcessActivity.ParseVramHolders(new[] { "whisper-windows.exe (420 MB)", "PID 9021 (1.2 GB)", "chrome (18 MB)" });
            Assert(byName["whisper-windows"] == "420 MB" && byName["CHROME"] == "18 MB" && byPid[9021] == "1.2 GB",
                "ParseVramHolders must normalize .exe suffix and PID entries cleanly.");
        });
    }
}
