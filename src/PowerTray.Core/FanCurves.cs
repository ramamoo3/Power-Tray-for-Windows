using System.Collections.Immutable;

namespace PowerTray.Core;

public readonly record struct FanCurvePoint(int Celsius, int Rpm);

/// <summary>Saved preferences only. Running a curve requires a new supervised session.</summary>
public sealed record FanCurves(ImmutableArray<FanCurvePoint> Cpu, ImmutableArray<FanCurvePoint> Gpu)
{
    public const int PointCount = 5;
    public const int CpuReleaseC = 82;
    public const int GpuReleaseC = 78;

    public static FanCurves Default { get; } = new(
        [new(40, 2000), new(55, 2400), new(65, 3100), new(73, 4000), new(80, 5000)],
        [new(35, 2000), new(50, 2400), new(60, 3100), new(69, 4000), new(76, 5000)]);

    public string? ValidationError() =>
        Check(Cpu, "CPU", CpuReleaseC) ?? Check(Gpu, "GPU", GpuReleaseC);

    private static string? Check(ImmutableArray<FanCurvePoint> points, string name, int limit)
    {
        if (points.IsDefault || points.Length != PointCount) return $"Enter {PointCount} {name} points.";
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (p.Celsius < 1 || p.Celsius >= limit || (i > 0 && p.Celsius <= points[i - 1].Celsius))
                return $"{name} point {i + 1} needs an increasing temperature from 1 to {limit - 1} °C.";
            if (p.Rpm is < RazerEcProtocol.Blade16MinManualRpm or > RazerEcProtocol.Blade16MaxManualRpm ||
                p.Rpm % RazerEcProtocol.Blade16RpmStep != 0)
                return $"{name} point {i + 1} needs 2,000–5,000 RPM in steps of 100.";
            if (i > 0 && p.Rpm < points[i - 1].Rpm)
                return $"{name} point {i + 1} cannot lower RPM as temperature rises.";
        }
        return null;
    }

    public int? TargetRpm(int? cpuC, int? gpuC)
    {
        if (cpuC is not (>= 1 and < CpuReleaseC) || gpuC is not (>= 1 and < GpuReleaseC) ||
            ValidationError() != null) return null;
        return Math.Max(Interpolate(Cpu, cpuC.Value), Interpolate(Gpu, gpuC.Value));
    }

    private static int Interpolate(ImmutableArray<FanCurvePoint> points, int c)
    {
        if (c <= points[0].Celsius) return points[0].Rpm;
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            if (c > b.Celsius) continue;
            // Round upward to the next supported setpoint, never below interpolated demand.
            const int step = RazerEcProtocol.Blade16RpmStep;
            int span = (b.Celsius - a.Celsius) * step;
            int rise = (b.Rpm - a.Rpm) * (c - a.Celsius);
            return a.Rpm + step * ((rise + span - 1) / span);
        }
        return points[^1].Rpm;
    }
}
