using System.Runtime.InteropServices;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Read-only physical RAM reader via documented Win32 GlobalMemoryStatusEx.
/// Zero overhead, standard user, zero drivers.
/// </summary>
public sealed class Win32MemoryReader : IMemoryReader
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    public MemorySnapshot ReadMemory()
    {
        var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
        {
            return MemorySnapshot.Empty();
        }

        const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
        double totalGb = Math.Round(mem.ullTotalPhys / bytesPerGb, 1);
        double availGb = Math.Round(mem.ullAvailPhys / bytesPerGb, 1);
        double usedGb = Math.Round(Math.Max(0, (mem.ullTotalPhys - mem.ullAvailPhys) / bytesPerGb), 1);
        int loadPct = (int)Math.Clamp(mem.dwMemoryLoad, 0u, 100u);

        return new MemorySnapshot(
            UsedGb: Measurement<double>.Ok(usedGb, "GlobalMemoryStatusEx", MeasurementQuality.OperatingSystemReported, "GB"),
            TotalGb: Measurement<double>.Ok(totalGb, "GlobalMemoryStatusEx", MeasurementQuality.OperatingSystemReported, "GB"),
            AvailableGb: Measurement<double>.Ok(availGb, "GlobalMemoryStatusEx", MeasurementQuality.OperatingSystemReported, "GB"),
            LoadPercent: Measurement<int>.Ok(loadPct, "GlobalMemoryStatusEx", MeasurementQuality.OperatingSystemReported, "%"));
    }
}

/// <summary>
/// Read-only CPU clock reader combining documented powrprof.dll CallNtPowerInformation(ProcessorInformation)
/// with Task Manager's standard PDH counter (\Processor Information(_Total)\% Processor Performance).
/// Zero MSRs, zero WinRing0, zero admin.
/// </summary>
public sealed class Win32CpuFrequencyReader : ICpuFrequencyReader, IDisposable
{
    private const int InformationLevelProcessorInformation = 11;
    private const uint PdhFmtDouble = 0x00000200;

    private readonly object _lock = new();
    private IntPtr _pdhQuery;
    private IntPtr _pdhPerfCounter;
    private bool _pdhInitialized;
    private bool _pdhHasFirstSample;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public uint Padding;
        public double DoubleValue;
    }

    [DllImport("powrprof.dll")]
    private static extern int CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        [Out] ProcessorPowerInformation[] outputBuffer,
        uint outputBufferLength);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    public CpuFrequencySnapshot ReadFrequency()
    {
        lock (_lock)
        {
            if (_disposed) return CpuFrequencySnapshot.Empty();

            if (!TryReadProcessorPowerInfo(out uint baseMaxMhz, out uint currentMhz, out uint limitMhz))
            {
                return CpuFrequencySnapshot.Empty();
            }

            double baseGhz = Math.Round(baseMaxMhz / 1000.0, 2);
            double effectiveMhz = currentMhz;
            string source = "ProcessorPowerInfo";

            if (TryReadPdhProcessorPerformancePercent(out double perfPercent) && perfPercent > 1.0 && perfPercent < 400.0)
            {
                effectiveMhz = baseMaxMhz * (perfPercent / 100.0);
                source = "PDH+ProcessorPowerInfo";
            }

            double effectiveGhz = Math.Round(effectiveMhz / 1000.0, 2);
            bool isTurbo = effectiveMhz > (baseMaxMhz * 1.03);

            return new CpuFrequencySnapshot(
                EffectiveGhz: Measurement<double>.Ok(effectiveGhz, source, MeasurementQuality.OperatingSystemReported, "GHz"),
                BaseMaxGhz: Measurement<double>.Ok(baseGhz, "ProcessorPowerInfo", MeasurementQuality.FirmwareReported, "GHz"),
                ActiveLimitMhz: Measurement<int>.Ok((int)limitMhz, "ProcessorPowerInfo", MeasurementQuality.OperatingSystemReported, "MHz"),
                IsTurboActive: isTurbo);
        }
    }

    private static bool TryReadProcessorPowerInfo(out uint maxMhz, out uint avgCurrentMhz, out uint limitMhz)
    {
        maxMhz = 0;
        avgCurrentMhz = 0;
        limitMhz = 0;
        try
        {
            int count = Math.Max(1, Environment.ProcessorCount);
            var infos = new ProcessorPowerInformation[count];
            uint bufSize = (uint)(Marshal.SizeOf<ProcessorPowerInformation>() * count);
            int status = CallNtPowerInformation(InformationLevelProcessorInformation, IntPtr.Zero, 0, infos, bufSize);
            if (status != 0)
            {
                return false;
            }

            maxMhz = infos.Max(i => i.MaxMhz);
            limitMhz = infos.Max(i => i.MhzLimit);
            avgCurrentMhz = (uint)Math.Round(infos.Average(i => (double)i.CurrentMhz));
            return maxMhz > 0;
        }
        catch
        {
            return false;
        }
    }

    private bool TryReadPdhProcessorPerformancePercent(out double percent)
    {
        percent = 0;
        try
        {
            if (!_pdhInitialized)
            {
                _pdhInitialized = true;
                if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) != 0 || _pdhQuery == IntPtr.Zero)
                {
                    _pdhQuery = IntPtr.Zero;
                    return false;
                }

                uint addRc = PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _pdhPerfCounter);
                if (addRc != 0 || _pdhPerfCounter == IntPtr.Zero)
                {
                    PdhCloseQuery(_pdhQuery);
                    _pdhQuery = IntPtr.Zero;
                    _pdhPerfCounter = IntPtr.Zero;
                    return false;
                }

                // Prime first sample; rate counters need two samples before returning a valid value.
                PdhCollectQueryData(_pdhQuery);
                _pdhHasFirstSample = true;
                return false;
            }

            if (_pdhQuery == IntPtr.Zero || _pdhPerfCounter == IntPtr.Zero || !_pdhHasFirstSample)
            {
                return false;
            }

            if (PdhCollectQueryData(_pdhQuery) != 0)
            {
                return false;
            }

            // Pass PDH_FMT_NOCAP100 (0x8000) so turbo % Processor Performance values > 100% are not clamped,
            // and accept both PDH_CSTATUS_VALID_DATA (0) and PDH_CSTATUS_NEW_DATA (1) (F30).
            const uint PdhFmtNoCap100 = 0x00008000u;
            if (PdhGetFormattedCounterValue(_pdhPerfCounter, PdhFmtDouble | PdhFmtNoCap100, out _, out PdhFmtCounterValue val) != 0 ||
                val.CStatus is not (0 or 1) ||
                !double.IsFinite(val.DoubleValue))
            {
                return false;
            }

            percent = val.DoubleValue;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_pdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
                _pdhPerfCounter = IntPtr.Zero;
            }
        }
    }
}

/// <summary>
/// Strictly read-only hardware CPU wattage reader using Windows 11's built-in standard-user
/// Intel RAPL Energy Meter PDH counters (\Energy Meter(RAPL_Package0_PKG/PP0/PP1)\Power).
/// Zero WinRing0, zero kernel drivers, zero admin privileges, zero discrete GPU wake.
/// </summary>
public sealed class Win32CpuPowerReader : ICpuPowerReader
{
    private const uint PdhFmtDouble = 0x00000200;

    private readonly object _lock = new();
    private IntPtr _pdhQuery;
    private IntPtr _pkgCounter;
    private IntPtr _pp0Counter;
    private IntPtr _pp1Counter;
    private bool _initialized;
    private bool _hasPrimed;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public uint Padding;
        public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    public CpuPowerSnapshot ReadCpuPower(int primeDelayMs = 0)
    {
        lock (_lock)
        {
            if (_disposed) return CpuPowerSnapshot.Empty();

            try
            {
                if (!_initialized)
                {
                    _initialized = true;
                    if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) != 0 || _pdhQuery == IntPtr.Zero)
                    {
                        _pdhQuery = IntPtr.Zero;
                        return CpuPowerSnapshot.Empty();
                    }

                    _ = PdhAddEnglishCounterW(_pdhQuery, @"\Energy Meter(RAPL_Package0_PKG)\Power", IntPtr.Zero, out _pkgCounter);
                    _ = PdhAddEnglishCounterW(_pdhQuery, @"\Energy Meter(RAPL_Package0_PP0)\Power", IntPtr.Zero, out _pp0Counter);
                    _ = PdhAddEnglishCounterW(_pdhQuery, @"\Energy Meter(RAPL_Package0_PP1)\Power", IntPtr.Zero, out _pp1Counter);

                    if (_pkgCounter == IntPtr.Zero && _pp0Counter == IntPtr.Zero)
                    {
                        PdhCloseQuery(_pdhQuery);
                        _pdhQuery = IntPtr.Zero;
                        return CpuPowerSnapshot.Empty();
                    }

                    // Rate counters require an initial baseline sample.
                    PdhCollectQueryData(_pdhQuery);
                    _hasPrimed = true;

                    if (primeDelayMs <= 0)
                    {
                        return CpuPowerSnapshot.Empty();
                    }
                    Thread.Sleep(Math.Clamp(primeDelayMs, 50, 1000));
                }

                if (_pdhQuery == IntPtr.Zero || !_hasPrimed)
                {
                    return CpuPowerSnapshot.Empty();
                }

                if (PdhCollectQueryData(_pdhQuery) != 0)
                {
                    return CpuPowerSnapshot.Empty();
                }

                double? pkgW = ReadCounterWatts(_pkgCounter);
                double? pp0W = ReadCounterWatts(_pp0Counter);
                double? pp1W = ReadCounterWatts(_pp1Counter);

                return new CpuPowerSnapshot(
                    PackageWatts: pkgW.HasValue
                        ? Measurement<double>.Ok(pkgW.Value, "Windows RAPL Energy Meter", MeasurementQuality.Measured, "W")
                        : Measurement<double>.Unavailable("Windows RAPL Energy Meter", "W"),
                    CoresWatts: pp0W.HasValue
                        ? Measurement<double>.Ok(pp0W.Value, "Windows RAPL Energy Meter", MeasurementQuality.Measured, "W")
                        : Measurement<double>.Unavailable("Windows RAPL Energy Meter", "W"),
                    IntegratedGpuWatts: pp1W.HasValue
                        ? Measurement<double>.Ok(pp1W.Value, "Windows RAPL Energy Meter", MeasurementQuality.Measured, "W")
                        : Measurement<double>.Unavailable("Windows RAPL Energy Meter", "W"));
            }
            catch
            {
                return CpuPowerSnapshot.Empty();
            }
        }
    }

    private static double? ReadCounterWatts(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        if (PdhGetFormattedCounterValue(counter, PdhFmtDouble, out _, out PdhFmtCounterValue val) != 0 ||
            val.CStatus is not (0 or 1) ||
            !double.IsFinite(val.DoubleValue) ||
            val.DoubleValue < 0.0 ||
            val.DoubleValue > 350_000.0)
        {
            return null;
        }

        // Windows Energy Meter reports milliwatts (mW) -> convert to Watts (W).
        return Math.Round(val.DoubleValue / 1000.0, 1);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_pdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
                _pkgCounter = IntPtr.Zero;
                _pp0Counter = IntPtr.Zero;
                _pp1Counter = IntPtr.Zero;
            }
        }
    }
}
