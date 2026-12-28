using System.Runtime.InteropServices;
using Microsoft.Win32;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Strictly WAKE-SAFE GPU state &amp; D0-only activity monitor.
/// Never creates Direct3D/Vulkan/DXGI contexts.
/// - Baseline D-state: PnP DEVPKEY_Device_PowerData (CM_POWER_DATA) + EnumDisplayDevicesW only.
/// - Live utilization %, dedicated VRAM, active VRAM-holding processes, and D0-only NVML power/temp:
///   ONLY queried via Windows DxgKrnl PDH counters and nvml.dll WHEN CM_POWER_DATA has ALREADY confirmed
///   the discrete GPU is awake (D0) and live activity polling is requested (UI visible). The moment the GPU
///   enters SleepingD3 (or UI hides / system suspends), all PDH handles and NVML are shut down immediately
///   so Power Tray can NEVER wake or keep a sleeping RTX 4080 awake.
/// </summary>
public sealed class Win32GpuMonitor : IGpuMonitor, IDisposable
{
    private static readonly Guid GuidDevClassDisplay = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private const uint DigcfPresent = 0x00000002;
    private const uint DevPropTypeBinary = 0x00001003; // DEVPROP_TYPE_BYTE (0x03) | DEVPROP_TYPEMOD_ARRAY (0x1000)
    private const uint DisplayDeviceAttachedToDesktop = 0x00000001;
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;
    private const uint KmtQaiGetSegmentSize = 3;
    private const uint KmtQaiAdapterRegistryInfo = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtAdapterInfo
    {
        public uint hAdapter;
        public Luid AdapterLuid;
        public uint NumOfSources;
        public int bPresentMoveRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtEnumAdapters2
    {
        public uint NumAdapters;
        public IntPtr pAdapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtQueryAdapterInfo
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtCloseAdapter
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct D3dkmtAdapterRegistryInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string AdapterString;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string BiosString;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DacType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string ChipType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3dkmtSegmentSizeInfo
    {
        public ulong DedicatedVideoMemorySize;
        public ulong DedicatedSystemMemorySize;
        public ulong SharedSystemMemorySize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public uint Padding;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItemW
    {
        public IntPtr szName;
        public PdhFmtCounterValue FmtValue;
    }

    private static readonly DevPropKey DevpkeyDevicePowerData = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 32,
    };

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SpDevInfoData devInfoData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceId(
        IntPtr deviceInfoSet,
        ref SpDevInfoData devInfoData,
        System.Text.StringBuilder instanceId,
        uint instanceIdSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DevPropKey propertyKey,
        out uint propertyType,
        [Out] byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3dkmtEnumAdapters2 p);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3dkmtQueryAdapterInfo p);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3dkmtCloseAdapter p);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhFmtCounterValue value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(
        IntPtr counter,
        uint format,
        ref uint bufferSize,
        out uint itemCount,
        IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    private sealed record CachedGpuNode(
        uint DevInst,
        string InstanceId,
        string Name,
        string DriverVersion,
        string Provider,
        bool IsDiscrete,
        bool IsIntegrated);

    private readonly object _cacheLock = new();
    private readonly object _pdhLock = new();
    private List<CachedGpuNode>? _cachedNodes;
    private Dictionary<string, List<string>>? _cachedAttachedDisplays;
    private DateTimeOffset _lastDisplayScanUtc = DateTimeOffset.MinValue;

    // D0-only WDDM LUID & LUID-scoped PDH handles keyed per discrete adapter (NEVER touched when dGPU is in non-D0 sleep).
    private sealed class PdhAdapterQuery
    {
        public IntPtr Query;
        public IntPtr VramCounter;
        public IntPtr EngineCounter;
        public IntPtr ProcMemCounter;
        public bool Primed;
    }

    private readonly Dictionary<string, (string? LuidTag, double? TotalVramMb)> _luidByInstanceId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PdhAdapterQuery> _pdhByLuid = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    // D0-only NVML function pointers (strictly loaded/initialized only when NVIDIA dGPU is confirmed awake in D0).
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlInitV2Fn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlShutdownFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetCountV2Fn(out uint deviceCount);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetHandleByIndexV2Fn(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetNameFn(IntPtr device, [Out] byte[] name, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetPowerUsageFn(IntPtr device, out uint milliWatts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetEnforcedPowerLimitFn(IntPtr device, out uint milliWatts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetPowerManagementLimitFn(IntPtr device, out uint milliWatts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NvmlDeviceGetTemperatureFn(IntPtr device, uint sensorType, out uint tempC);

    private IntPtr _nvmlLib;
    private bool _nvmlLoadAttempted;
    private bool _nvmlInitialized;
    private NvmlInitV2Fn? _nvmlInit;
    private NvmlShutdownFn? _nvmlShutdown;
    private NvmlDeviceGetCountV2Fn? _nvmlGetCount;
    private NvmlDeviceGetHandleByIndexV2Fn? _nvmlGetHandle;
    private NvmlDeviceGetPowerUsageFn? _nvmlGetPowerUsage;
    private NvmlDeviceGetEnforcedPowerLimitFn? _nvmlGetEnforcedLimit;
    private NvmlDeviceGetPowerManagementLimitFn? _nvmlGetMgmtLimit;
    private NvmlDeviceGetTemperatureFn? _nvmlGetTemperature;

    /// <summary>
    /// Immediately closes live WDDM GPU PDH query handles and shuts down NVML without touching static node cache.
    /// Called whenever UI hides to tray or background polling skips live GPU queries so zero GPU/NVML handles stay open.
    /// </summary>
    public void ReleaseLivePollingHandles()
    {
        lock (_pdhLock)
        {
            ClosePdhQueryLocked();
            CloseNvmlLocked();
        }
    }

    public void InvalidateCache(bool closePdh = false)
    {
        lock (_cacheLock)
        {
            _cachedNodes = null;
            _cachedAttachedDisplays = null;
            _lastDisplayScanUtc = DateTimeOffset.MinValue;
        }
        if (closePdh)
        {
            lock (_pdhLock)
            {
                ClosePdhQueryLocked();
                CloseNvmlLocked();
                _luidByInstanceId.Clear();
            }
        }
    }

    public IReadOnlyList<GpuAdapterInfo> ReadAdaptersWakeSafe() =>
        ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: true, primeDelayMs: 0, allowNvml: true);

    public IReadOnlyList<GpuAdapterInfo> ReadAdaptersWakeSafe(bool includeLiveActivityWhenAwake, int primeDelayMs = 0, bool allowNvml = true)
    {
        List<CachedGpuNode> nodes;
        Dictionary<string, List<string>> attachedByAdapterName;

        lock (_cacheLock)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (_cachedNodes is null)
            {
                _cachedNodes = DiscoverStaticGpuNodes();
            }
            if (_cachedAttachedDisplays is null || (now - _lastDisplayScanUtc) >= TimeSpan.FromSeconds(30))
            {
                _cachedAttachedDisplays = ReadAttachedDisplaysByAdapter();
                _lastDisplayScanUtc = now;
            }
            nodes = _cachedNodes;
            attachedByAdapterName = _cachedAttachedDisplays;
        }

        // Fast steady-state path: query wake-safe CM_POWER_DATA per cached DevInst (~0.05ms).
        var adapters = BuildAdapterList(nodes, attachedByAdapterName, includeLiveActivityWhenAwake, primeDelayMs, allowNvml, out bool anyInvalidDevNode);
        if (anyInvalidDevNode)
        {
            InvalidateCache(closePdh: true);
            lock (_cacheLock)
            {
                _cachedNodes = DiscoverStaticGpuNodes();
                _cachedAttachedDisplays = ReadAttachedDisplaysByAdapter();
                _lastDisplayScanUtc = DateTimeOffset.UtcNow;
                nodes = _cachedNodes;
                attachedByAdapterName = _cachedAttachedDisplays;
            }
            adapters = BuildAdapterList(nodes, attachedByAdapterName, includeLiveActivityWhenAwake, primeDelayMs, allowNvml, out _);
        }

        return adapters;
    }

    private List<GpuAdapterInfo> BuildAdapterList(
        List<CachedGpuNode> nodes,
        Dictionary<string, List<string>> attachedByAdapterName,
        bool includeLiveActivityWhenAwake,
        int primeDelayMs,
        bool allowNvml,
        out bool anyInvalidDevNode)
    {
        anyInvalidDevNode = false;
        var adapters = new List<GpuAdapterInfo>(nodes.Count);
        bool anyDiscreteAwake = false;
        bool uniqueDiscrete = nodes.Count(n => n.IsDiscrete) == 1;
        // Strict NVML gate (F16): hidden background polls pass allowNvml=false so NVML runs ONLY when UI is visibly open.
        bool pollNvml = allowNvml && uniqueDiscrete && nodes.Count(IsNvidiaAdapter) == 1;

        foreach (CachedGpuNode node in nodes)
        {
            List<string> attached = attachedByAdapterName
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) &&
                             (kv.Key.Contains(node.Name, StringComparison.OrdinalIgnoreCase) ||
                              node.Name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)))
                .SelectMany(kv => kv.Value)
                .Distinct()
                .ToList();

            GpuPowerState pState = ReadDevicePowerState(node.DevInst, attached.Count > 0 && node.IsDiscrete, out bool confirmedHardwareD0, out bool devNodeInvalid);
            if (devNodeInvalid)
            {
                anyInvalidDevNode = true;
            }

            double? utilPct = null;
            double? vramUsedMb = null;
            double? vramTotalMb = null;
            IReadOnlyList<string>? activeProcs = null;
            IReadOnlyList<GpuProcessVramRecord>? activeRecords = null;
            double? powerW = null;
            double? powerLimitW = null;
            double? powerPct = null;
            int? nvmlTempC = null;

            if (node.IsDiscrete)
            {
                // STRICT D0 GATE (F09): ONLY poll PDH/NVML when CM_POWER_DATA explicitly returned PowerDeviceD0 (1).
                // Never poll on D1/D2/D3 or failed CM_Get_DevNode_PropertyW reads.
                if (confirmedHardwareD0)
                {
                    anyDiscreteAwake = true;
                    if (includeLiveActivityWhenAwake && uniqueDiscrete)
                    {
                        (utilPct, vramUsedMb, vramTotalMb, activeProcs, activeRecords) = ReadDiscreteActivityWhileAwake(node.InstanceId, node.Name, primeDelayMs);
                        pState = GpuActivityClassifier.RefineAwakeState(pState, utilPct, vramUsedMb);
                        if (pollNvml && IsNvidiaAdapter(node))
                        {
                            (powerW, powerLimitW, powerPct, nvmlTempC) = ReadNvmlPowerWhileAwake();
                        }
                    }
                }
            }

            adapters.Add(new GpuAdapterInfo(
                Name: node.Name,
                DriverVersion: node.DriverVersion,
                Provider: node.Provider,
                DeviceInstanceId: node.InstanceId,
                IsDiscrete: node.IsDiscrete,
                IsIntegrated: node.IsIntegrated,
                PowerState: pState,
                HasAttachedDisplay: attached.Count > 0 && node.IsDiscrete,
                AttachedDisplays: attached,
                UtilizationPercent: utilPct,
                DedicatedVramUsedMb: vramUsedMb,
                DedicatedVramTotalMb: vramTotalMb,
                ActiveVramProcesses: activeProcs,
                PowerWatts: powerW,
                PowerLimitWatts: powerLimitW,
                PowerPercent: powerPct,
                TemperatureC: nvmlTempC,
                ActiveVramRecords: activeRecords));
        }

        // CRITICAL WAKE-SAFETY: If discrete GPU is sleeping (D3) or activity polling is off,
        // close our GPU PDH query and shut down NVML immediately so we hold ZERO GPU handles while it sleeps.
        if (!anyDiscreteAwake || !includeLiveActivityWhenAwake || !uniqueDiscrete)
        {
            lock (_pdhLock)
            {
                ClosePdhQueryLocked();
                CloseNvmlLocked();
            }
        }

        return adapters;
    }

    private (double? UtilPct, double? VramUsedMb, double? VramTotalMb, IReadOnlyList<string>? ActiveProcs, IReadOnlyList<GpuProcessVramRecord>? ActiveRecords)
        ReadDiscreteActivityWhileAwake(string instanceId, string discreteName, int primeDelayMs)
    {
        lock (_pdhLock)
        {
            if (_disposed) return (null, null, null, null, null);

            if (!_luidByInstanceId.TryGetValue(instanceId, out var luidEntry))
            {
                luidEntry = TryDiscoverDiscreteAdapterLuid(discreteName);
                _luidByInstanceId[instanceId] = luidEntry;
            }

            string? luidTag = luidEntry.LuidTag;
            double? totalVramMb = luidEntry.TotalVramMb;
            if (string.IsNullOrEmpty(luidTag))
            {
                return (null, null, totalVramMb, null, null);
            }

            try
            {
                if (!_pdhByLuid.TryGetValue(luidTag, out PdhAdapterQuery? handles) || handles.Query == IntPtr.Zero)
                {
                    if (PdhOpenQueryW(null, IntPtr.Zero, out IntPtr q) != 0 || q == IntPtr.Zero)
                    {
                        return (null, null, totalVramMb, null, null);
                    }

                    handles = new PdhAdapterQuery { Query = q };
                    _ = PdhAddEnglishCounterW(q, $@"\GPU Adapter Memory({luidTag}_phys_0)\Dedicated Usage", IntPtr.Zero, out handles.VramCounter);
                    _ = PdhAddEnglishCounterW(q, $@"\GPU Engine(*{luidTag}*)\Utilization Percentage", IntPtr.Zero, out handles.EngineCounter);
                    _ = PdhAddEnglishCounterW(q, $@"\GPU Process Memory(*{luidTag}*)\Dedicated Usage", IntPtr.Zero, out handles.ProcMemCounter);

                    // Prime baseline for rate counters (GPU Engine % needs 2 samples; VRAM & Process Memory work on sample 1).
                    PdhCollectQueryData(q);
                    handles.Primed = true;
                    _pdhByLuid[luidTag] = handles;

                    if (primeDelayMs <= 0)
                    {
                        double? initialVram = ReadSingleCounterMb(handles.VramCounter);
                        var (initialLabels, initialRecords) = ReadVramHolderProcesses(handles.ProcMemCounter, instanceId);
                        return (null, initialVram, totalVramMb, initialLabels, initialRecords);
                    }

                    Thread.Sleep(Math.Clamp(primeDelayMs, 50, 1000));
                }

                if (!handles.Primed || PdhCollectQueryData(handles.Query) != 0)
                {
                    return (null, null, totalVramMb, null, null);
                }

                double? vramMb = ReadSingleCounterMb(handles.VramCounter);
                double? utilPct = ReadEngineMaxUtilizationPercent(handles.EngineCounter);
                var (holders, records) = ReadVramHolderProcesses(handles.ProcMemCounter, instanceId);
                return (utilPct, vramMb, totalVramMb, holders, records);
            }
            catch
            {
                ClosePdhQueryLocked(luidTag);
                return (null, null, totalVramMb, null, null);
            }
        }
    }

    private static (string? LuidTag, double? DedicatedVramMb) TryDiscoverDiscreteAdapterLuid(string discreteName)
    {
        try
        {
            var e = new D3dkmtEnumAdapters2();
            if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0 || e.NumAdapters > 256)
            {
                return (null, null);
            }

            EnumeratedD3dkmtAdapter[] adapters;
            int infoSize = Marshal.SizeOf<D3dkmtAdapterInfo>();
            e.pAdapters = Marshal.AllocHGlobal((int)(infoSize * e.NumAdapters));
            try
            {
                if (D3DKMTEnumAdapters2(ref e) != 0 || e.NumAdapters == 0 || e.NumAdapters > 256)
                {
                    return (null, null);
                }

                adapters = new EnumeratedD3dkmtAdapter[e.NumAdapters];
                for (int i = 0; i < e.NumAdapters; i++)
                {
                    var info = Marshal.PtrToStructure<D3dkmtAdapterInfo>(IntPtr.Add(e.pAdapters, i * infoSize));
                    adapters[i] = new EnumeratedD3dkmtAdapter(info.hAdapter, info.AdapterLuid.HighPart, info.AdapterLuid.LowPart);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(e.pAdapters);
            }

            // Close every enumerated D3DKMT adapter handle in one outer finally even on early match or failure (F28).
            return D3dkmtAdapterSelection.DiscoverDiscreteAdapterLuid(
                adapters,
                discreteName,
                QuerySingleD3dkmtAdapterInfo,
                CloseSingleD3dkmtAdapter);
        }
        catch
        {
            return (null, null);
        }
    }

    private static (string? AdapterString, ulong DedicatedBytes) QuerySingleD3dkmtAdapterInfo(uint hAdapter)
    {
        string? adapterStr = null;
        ulong dedBytes = 0;

        int regSz = Marshal.SizeOf<D3dkmtAdapterRegistryInfo>();
        int segSz = Marshal.SizeOf<D3dkmtSegmentSizeInfo>();
        IntPtr regBuf = IntPtr.Zero;
        IntPtr segBuf = IntPtr.Zero;
        try
        {
            regBuf = Marshal.AllocHGlobal(regSz);
            segBuf = Marshal.AllocHGlobal(segSz);
            Marshal.Copy(new byte[regSz], 0, regBuf, regSz);
            Marshal.Copy(new byte[segSz], 0, segBuf, segSz);

            var qReg = new D3dkmtQueryAdapterInfo
            {
                hAdapter = hAdapter,
                Type = KmtQaiAdapterRegistryInfo,
                pPrivateDriverData = regBuf,
                PrivateDriverDataSize = (uint)regSz,
            };
            if (D3DKMTQueryAdapterInfo(ref qReg) == 0)
            {
                adapterStr = Marshal.PtrToStructure<D3dkmtAdapterRegistryInfo>(regBuf).AdapterString;
            }

            var qSeg = new D3dkmtQueryAdapterInfo
            {
                hAdapter = hAdapter,
                Type = KmtQaiGetSegmentSize,
                pPrivateDriverData = segBuf,
                PrivateDriverDataSize = (uint)segSz,
            };
            if (D3DKMTQueryAdapterInfo(ref qSeg) == 0)
            {
                dedBytes = Marshal.PtrToStructure<D3dkmtSegmentSizeInfo>(segBuf).DedicatedVideoMemorySize;
            }
        }
        finally
        {
            if (regBuf != IntPtr.Zero) Marshal.FreeHGlobal(regBuf);
            if (segBuf != IntPtr.Zero) Marshal.FreeHGlobal(segBuf);
        }

        return (adapterStr, dedBytes);
    }

    private static void CloseSingleD3dkmtAdapter(uint hAdapter)
    {
        var close = new D3dkmtCloseAdapter { hAdapter = hAdapter };
        D3DKMTCloseAdapter(ref close);
    }

    private static bool IsValidPdhStatus(uint cStatus) => cStatus is 0 or 1; // PDH_CSTATUS_VALID_DATA or PDH_CSTATUS_NEW_DATA (F30)

    private static double? ReadSingleCounterMb(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        if (PdhGetFormattedCounterValue(counter, PdhFmtDouble, out _, out PdhFmtCounterValue val) != 0 ||
            !IsValidPdhStatus(val.CStatus) ||
            !double.IsFinite(val.DoubleValue) ||
            val.DoubleValue < 0)
        {
            return null;
        }
        return Math.Round(val.DoubleValue / (1024.0 * 1024.0), 1);
    }

    private static double? ReadEngineMaxUtilizationPercent(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        var items = ReadCounterArray(counter, out bool succeeded);
        if (!succeeded) return null;
        if (items.Count == 0) return 0.0;

        // Sum utilization per physical engine ordinal (e.g. phys_0_eng_0_engtype_3D) across processes,
        // then take the busiest single engine so two distinct Copy/Video engines at 60% do not sum to 100% (F30).
        var byEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, val) in items)
        {
            if (val <= 0.0 || !double.IsFinite(val)) continue;
            string engKey = ExtractEngineKey(name);
            byEngine[engKey] = byEngine.GetValueOrDefault(engKey) + val;
        }

        double maxPct = byEngine.Count > 0 ? byEngine.Values.Max() : 0.0;
        return Math.Round(Math.Clamp(maxPct, 0.0, 100.0), 1);
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static long? TryReadProcessCreationTime(uint pid)
    {
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            return GetProcessTimes(h, out long createTime, out _, out _, out _) ? createTime : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    private static (IReadOnlyList<string>? Labels, IReadOnlyList<GpuProcessVramRecord>? Records) ReadVramHolderProcesses(
        IntPtr counter,
        string adapterInstanceId)
    {
        if (counter == IntPtr.Zero) return (null, null);
        var items = ReadCounterArray(counter, out bool succeeded);
        if (!succeeded) return (null, null);
        if (items.Count == 0) return (Array.Empty<string>(), Array.Empty<GpuProcessVramRecord>());

        var pidToMb = new Dictionary<uint, double>();
        foreach (var (name, bytes) in items)
        {
            double mb = bytes / (1024.0 * 1024.0);
            if (mb < 1.0 || !double.IsFinite(mb)) continue;
            if (TryParsePidFromInstance(name, out uint pid) && pid > 4)
            {
                pidToMb[pid] = pidToMb.GetValueOrDefault(pid) + mb;
            }
        }

        if (pidToMb.Count == 0)
        {
            return (Array.Empty<string>(), Array.Empty<GpuProcessVramRecord>());
        }

        var procNames = Win32ProcessEnumerator.EnumerateProcesses()
            .GroupBy(p => p.Pid)
            .ToDictionary(g => g.Key, g => g.First().Name);

        DateTimeOffset sampledAt = DateTimeOffset.UtcNow;
        var ordered = pidToMb.OrderByDescending(kv => kv.Value).ToList();

        // Carry full typed PID + CreationTime records so ProcessAnalytics attributes VRAM strictly 1:1 per process (F31).
        var records = new List<GpuProcessVramRecord>(ordered.Count);
        foreach (var kv in ordered)
        {
            string label = procNames.TryGetValue(kv.Key, out string? n) ? n : $"PID {kv.Key}";
            records.Add(new GpuProcessVramRecord(
                Pid: kv.Key,
                ProcessName: label,
                DedicatedVramMb: Math.Round(kv.Value, 1),
                SampledAtUtc: sampledAt,
                StartTimeUtcTicks: TryReadProcessCreationTime(kv.Key),
                AdapterInstanceId: adapterInstanceId));
        }

        var topLabels = records
            .Take(3)
            .Select(r =>
            {
                string size = r.DedicatedVramMb >= 1024.0 ? $"{r.DedicatedVramMb / 1024.0:F1} GB" : $"{Math.Round(r.DedicatedVramMb):F0} MB";
                return $"{r.ProcessName} ({size})";
            })
            .ToList();

        return (topLabels, records);
    }

    private static List<(string Name, double Value)> ReadCounterArray(IntPtr counter, out bool succeeded)
    {
        succeeded = false;
        var results = new List<(string, double)>();
        uint bufSize = 0;
        uint rc = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufSize, out uint count, IntPtr.Zero);
        if (rc != PdhMoreData || bufSize == 0 || bufSize > 4 * 1024 * 1024)
        {
            return results;
        }

        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            rc = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufSize, out count, buf);
            if (rc != 0)
            {
                return results;
            }
            succeeded = true;
            if (count == 0)
            {
                return results;
            }

            int stride = Marshal.SizeOf<PdhFmtCounterValueItemW>();
            for (uint i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhFmtCounterValueItemW>(IntPtr.Add(buf, (int)(i * stride)));
                if (!IsValidPdhStatus(item.FmtValue.CStatus) || !double.IsFinite(item.FmtValue.DoubleValue))
                {
                    continue;
                }
                string name = item.szName != IntPtr.Zero ? (Marshal.PtrToStringUni(item.szName) ?? string.Empty) : string.Empty;
                results.Add((name, item.FmtValue.DoubleValue));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        return results;
    }

    private static string ExtractEngineKey(string instanceName)
    {
        int physIdx = instanceName.IndexOf("_phys_", StringComparison.OrdinalIgnoreCase);
        if (physIdx >= 0 && physIdx + 1 < instanceName.Length)
        {
            return instanceName[(physIdx + 1)..];
        }
        int engIdx = instanceName.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
        if (engIdx >= 0 && engIdx + 1 < instanceName.Length)
        {
            return instanceName[(engIdx + 1)..];
        }
        int typeIdx = instanceName.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
        if (typeIdx >= 0 && typeIdx + 9 < instanceName.Length)
        {
            return instanceName[(typeIdx + 9)..];
        }
        return "other";
    }

    private static bool TryParsePidFromInstance(string instanceName, out uint pid)
    {
        pid = 0;
        if (!instanceName.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        int end = instanceName.IndexOf('_', 4);
        if (end <= 4)
        {
            return false;
        }
        return uint.TryParse(instanceName.AsSpan(4, end - 4), out pid);
    }

    private void ClosePdhQueryLocked(string? onlyLuidTag = null)
    {
        if (onlyLuidTag is not null)
        {
            if (_pdhByLuid.TryGetValue(onlyLuidTag, out PdhAdapterQuery? h))
            {
                if (h.Query != IntPtr.Zero)
                {
                    try { PdhCloseQuery(h.Query); } catch { }
                }
                _pdhByLuid.Remove(onlyLuidTag);
            }
            return;
        }

        foreach (PdhAdapterQuery h in _pdhByLuid.Values)
        {
            if (h.Query != IntPtr.Zero)
            {
                try { PdhCloseQuery(h.Query); } catch { }
            }
        }
        _pdhByLuid.Clear();
    }

    private static bool IsNvidiaAdapter(CachedGpuNode node) =>
        node.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
        node.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
        node.Name.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
        node.Name.Contains("Quadro", StringComparison.OrdinalIgnoreCase) ||
        node.Provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);

    private bool EnsureNvmlReadyLocked(out IntPtr deviceHandle)
    {
        deviceHandle = IntPtr.Zero;
        if (_disposed) return false;

        if (!_nvmlLoadAttempted)
        {
            _nvmlLoadAttempted = true;
            try
            {
                string nvmlPath = Path.Combine(Environment.SystemDirectory, "nvml.dll");
                string nvsmiPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
                if (!NativeLibrary.TryLoad(nvmlPath, out _nvmlLib))
                {
                    if (!File.Exists(nvsmiPath) || !NativeLibrary.TryLoad(nvsmiPath, out _nvmlLib))
                    {
                        _nvmlLib = IntPtr.Zero;
                        return false;
                    }
                }

                _nvmlInit = BindNvml<NvmlInitV2Fn>(_nvmlLib, "nvmlInit_v2");
                _nvmlShutdown = BindNvml<NvmlShutdownFn>(_nvmlLib, "nvmlShutdown");
                _nvmlGetCount = BindNvml<NvmlDeviceGetCountV2Fn>(_nvmlLib, "nvmlDeviceGetCount_v2");
                _nvmlGetHandle = BindNvml<NvmlDeviceGetHandleByIndexV2Fn>(_nvmlLib, "nvmlDeviceGetHandleByIndex_v2");
                _nvmlGetPowerUsage = BindNvml<NvmlDeviceGetPowerUsageFn>(_nvmlLib, "nvmlDeviceGetPowerUsage");
                _nvmlGetEnforcedLimit = BindNvml<NvmlDeviceGetEnforcedPowerLimitFn>(_nvmlLib, "nvmlDeviceGetEnforcedPowerLimit");
                _nvmlGetMgmtLimit = BindNvml<NvmlDeviceGetPowerManagementLimitFn>(_nvmlLib, "nvmlDeviceGetPowerManagementLimit");
                _nvmlGetTemperature = BindNvml<NvmlDeviceGetTemperatureFn>(_nvmlLib, "nvmlDeviceGetTemperature");
            }
            catch
            {
                _nvmlLib = IntPtr.Zero;
                return false;
            }
        }

        if (_nvmlLib == IntPtr.Zero || _nvmlInit is null || _nvmlGetCount is null || _nvmlGetHandle is null)
        {
            return false;
        }

        try
        {
            if (!_nvmlInitialized)
            {
                if (_nvmlInit() != 0)
                {
                    return false;
                }
                _nvmlInitialized = true;
            }

            if (_nvmlGetCount(out uint count) != 0 || count == 0)
            {
                CloseNvmlLocked();
                return false;
            }

            if (count == 1)
            {
                if (_nvmlGetHandle(0, out deviceHandle) != 0 || deviceHandle == IntPtr.Zero)
                {
                    CloseNvmlLocked();
                    return false;
                }
                return true;
            }
            // Do not enumerate handles to find a name match. Other GPUs may be asleep.
            CloseNvmlLocked();
            return false;
        }
        catch
        {
            CloseNvmlLocked();
            return false;
        }
    }

    private static T? BindNvml<T>(IntPtr lib, string exportName) where T : Delegate
    {
        return NativeLibrary.TryGetExport(lib, exportName, out IntPtr proc) && proc != IntPtr.Zero
            ? Marshal.GetDelegateForFunctionPointer<T>(proc)
            : null;
    }

    private (double? PowerW, double? LimitW, double? PowerPct, int? TempC) ReadNvmlPowerWhileAwake()
    {
        lock (_pdhLock)
        {
            if (!EnsureNvmlReadyLocked(out IntPtr nvmlDevice))
            {
                return (null, null, null, null);
            }

            double? powerW = null;
            double? limitW = null;
            double? powerPct = null;
            int? tempC = null;

            try
            {
                if (_nvmlGetPowerUsage is not null)
                {
                    int rc = _nvmlGetPowerUsage(nvmlDevice, out uint mw);
                    if (rc == 0)
                    {
                        powerW = Math.Round(mw / 1000.0, 1);
                    }
                    else if (rc is 15 /* GPU_IS_LOST */ or 13 /* UNINITIALIZED */)
                    {
                        CloseNvmlLocked();
                        return (null, null, null, null);
                    }
                }

                // Prefer enforced power limit first (on mobile RTX 4080 on USB-C this reports 50 W while management limit is N/A).
                if (_nvmlGetEnforcedLimit is not null && _nvmlGetEnforcedLimit(nvmlDevice, out uint enfMw) == 0 && enfMw > 0)
                {
                    limitW = Math.Round(enfMw / 1000.0, 1);
                }
                else if (_nvmlGetMgmtLimit is not null && _nvmlGetMgmtLimit(nvmlDevice, out uint mgmtMw) == 0 && mgmtMw > 0)
                {
                    limitW = Math.Round(mgmtMw / 1000.0, 1);
                }

                (powerW, powerPct) = GpuPowerSample.Validate(powerW, limitW);

                if (_nvmlGetTemperature is not null && _nvmlGetTemperature(nvmlDevice, 0 /* NVML_TEMPERATURE_GPU */, out uint tc) == 0 && tc is > 0 and < 150)
                {
                    tempC = (int)tc;
                }
            }
            catch
            {
                CloseNvmlLocked();
                return (null, null, null, null);
            }

            return (powerW, limitW, powerPct, tempC);
        }
    }

    private void CloseNvmlLocked()
    {
        if (_nvmlInitialized)
        {
            try { _nvmlShutdown?.Invoke(); } catch { }
            _nvmlInitialized = false;
        }
    }

    private static List<CachedGpuNode> DiscoverStaticGpuNodes()
    {
        var driverMetadata = ReadDriverMetadataByDesc();
        var nodes = new List<CachedGpuNode>();

        Guid displayClass = GuidDevClassDisplay;
        IntPtr devInfo = SetupDiGetClassDevs(ref displayClass, IntPtr.Zero, IntPtr.Zero, DigcfPresent);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
        {
            return nodes;
        }

        try
        {
            for (uint i = 0; ; i++)
            {
                var devData = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
                if (!SetupDiEnumDeviceInfo(devInfo, i, ref devData))
                {
                    break;
                }

                var sb = new System.Text.StringBuilder(512);
                if (!SetupDiGetDeviceInstanceId(devInfo, ref devData, sb, (uint)sb.Capacity, out _))
                {
                    continue;
                }

                string instanceId = sb.ToString();
                string name = ReadFriendlyName(instanceId) ?? instanceId;
                // Distinguish Intel Arc discrete cards (e.g. "Intel(R) Arc(TM) A770M") from integrated Intel Graphics (F29).
                bool isIntelArcDiscrete = name.Contains("Arc", StringComparison.OrdinalIgnoreCase) &&
                                          !name.Contains("Arc Graphics", StringComparison.OrdinalIgnoreCase);
                bool isDiscrete = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) ||
                                  isIntelArcDiscrete;
                bool isIntegrated = !isDiscrete && (
                                    name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("UHD", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Iris", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Arc Graphics", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Radeon", StringComparison.OrdinalIgnoreCase));

                string driverVer = "Unknown";
                string provider = "Unknown";
                if (driverMetadata.TryGetValue(name, out var meta))
                {
                    driverVer = meta.Version;
                    provider = meta.Provider;
                }

                nodes.Add(new CachedGpuNode(devData.DevInst, instanceId, name, driverVer, provider, isDiscrete, isIntegrated));
            }
        }
        catch
        {
            // Keep read-only safety.
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }

        return nodes;
    }

    public static (GpuPowerState State, bool ConfirmedHardwareD0) MapDevicePowerState(int mostRecentPowerState, bool displayRequired) =>
        GpuActivityClassifier.MapWin32DevicePowerState(mostRecentPowerState, displayRequired);

    private static GpuPowerState ReadDevicePowerState(uint devInst, bool displayRequired, out bool confirmedHardwareD0, out bool devNodeInvalid)
    {
        confirmedHardwareD0 = false;
        devNodeInvalid = false;
        try
        {
            DevPropKey key = DevpkeyDevicePowerData;
            uint bufLen = 0;
            uint probeRc = CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, null, ref bufLen, 0);
            // CR_NO_SUCH_DEVNODE = 13, CR_INVALID_DEVNODE = 5
            if (probeRc is 5 or 13)
            {
                devNodeInvalid = true;
                return GpuPowerState.Unknown;
            }
            if (bufLen < 8 || bufLen > 256)
            {
                return GpuPowerState.Unknown;
            }

            byte[] buffer = new byte[bufLen];
            uint rc = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buffer, ref bufLen, 0);
            if (rc is 5 or 13)
            {
                devNodeInvalid = true;
                return GpuPowerState.Unknown;
            }
            if (rc != 0 || propType != DevPropTypeBinary || bufLen < 8)
            {
                return GpuPowerState.Unknown;
            }

            // CM_POWER_DATA: offset 0 = PD_Size (ULONG), offset 4 = PD_MostRecentPowerState (DEVICE_POWER_STATE)
            int mostRecent = BitConverter.ToInt32(buffer, 4);
            (GpuPowerState state, confirmedHardwareD0) = MapDevicePowerState(mostRecent, displayRequired);
            return state;
        }
        catch
        {
            return GpuPowerState.Unknown;
        }
    }

    private static Dictionary<string, List<string>> ReadAttachedDisplaysByAdapter()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (uint i = 0; i < 16; i++)
            {
                var dd = new DisplayDevice { cb = (uint)Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevices(null, i, ref dd, 0))
                {
                    break;
                }

                if ((dd.StateFlags & DisplayDeviceAttachedToDesktop) == 0)
                {
                    continue;
                }

                var list = map.TryGetValue(dd.DeviceString, out var existing) ? existing : new List<string>();
                for (uint m = 0; m < 8; m++)
                {
                    var mon = new DisplayDevice { cb = (uint)Marshal.SizeOf<DisplayDevice>() };
                    if (!EnumDisplayDevices(dd.DeviceName, m, ref mon, 0))
                    {
                        break;
                    }
                    if ((mon.StateFlags & DisplayDeviceAttachedToDesktop) != 0)
                    {
                        list.Add($"{dd.DeviceName} ({mon.DeviceString})");
                    }
                }

                if (list.Count == 0)
                {
                    list.Add(dd.DeviceName);
                }

                map[dd.DeviceString] = list;
            }
        }
        catch
        {
            // Ignore enumeration failure.
        }
        return map;
    }

    private static string? ReadFriendlyName(string instanceId)
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}", writable: false);
            string? desc = key?.GetValue("DeviceDesc")?.ToString();
            if (string.IsNullOrWhiteSpace(desc))
            {
                return null;
            }
            int semi = desc.LastIndexOf(';');
            return semi >= 0 ? desc[(semi + 1)..] : desc;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, (string Version, string Provider)> ReadDriverMetadataByDesc()
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using RegistryKey? root = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", writable: false);
            if (root is null)
            {
                return map;
            }

            foreach (string child in root.GetSubKeyNames())
            {
                if (child.Length != 4 || !child.All(char.IsDigit))
                {
                    continue;
                }
                using RegistryKey? k = root.OpenSubKey(child, writable: false);
                string? desc = k?.GetValue("DriverDesc")?.ToString();
                if (!string.IsNullOrWhiteSpace(desc))
                {
                    map[desc] = (
                        k?.GetValue("DriverVersion")?.ToString() ?? "Unknown",
                        k?.GetValue("ProviderName")?.ToString() ?? "Unknown");
                }
            }
        }
        catch
        {
            // Ignore read failure.
        }
        return map;
    }

    public void Dispose()
    {
        lock (_pdhLock)
        {
            if (_disposed) return;
            _disposed = true;
            ClosePdhQueryLocked();
            CloseNvmlLocked();
            if (_nvmlLib != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_nvmlLib); } catch { }
                _nvmlLib = IntPtr.Zero;
            }
        }
    }
}
