namespace PowerTray.Windows;

internal static class GpuPowerSample
{
    // NVML usage and the enforced limit can refer to different time windows.
    // Allow transient overshoot. Reject extreme mismatches rather than inventing
    // a reading at the limit. No hardware writes, retries or additional polling.
    internal static (double? Watts, double? Percent) Validate(double? watts, double? limit)
    {
        if (watts is not double w || !double.IsFinite(w) || w < 0 || w > 3000)
            return (null, null);
        if (limit is not double cap || !double.IsFinite(cap) || cap <= 0)
            return (w, null);
        if (w > Math.Max(200, 4 * cap)) return (null, null);
        return (w, Math.Round(Math.Min(100, w / cap * 100), 1));
    }
}
