using System.Runtime.InteropServices;
using System.Text;
using PowerTray.Core;
using PowerTray.Platform;

namespace PowerTray.Windows;

/// <summary>
/// Documented Win32 Power Management API backend (powrprof.dll).
/// Operates exclusively on a duplicated "Power Tray" scheme (or Windows 11 Power Mode overlays).
/// Never deletes or destructively edits existing user/OEM power schemes.
/// </summary>
public sealed class Win32PowerBackend : IPowerBackend
{
    private const uint AccessScheme = 16;
    private const uint ErrorSuccess = 0;
    private const uint ErrorNoMoreItems = 259;

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(
        IntPtr rootPowerKey,
        IntPtr schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        uint accessFlags,
        uint index,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        IntPtr buffer,
        ref uint bufferSize);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    private static extern uint PowerWriteFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        byte[] buffer,
        uint bufferSize);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    private static extern uint PowerWriteDescription(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        byte[] buffer,
        uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerDuplicateScheme(
        IntPtr rootPowerKey,
        ref Guid sourceSchemeGuid,
        ref IntPtr destinationSchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid settingGuid,
        out uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid settingGuid,
        out uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid settingGuid,
        uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        ref Guid subGroupGuid,
        ref Guid settingGuid,
        uint dcValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetUserConfiguredACPowerMode(out Guid powerModeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetUserConfiguredACPowerMode(ref Guid powerModeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid powerModeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid powerModeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public IReadOnlyList<PowerSchemeInfo> ListSchemes()
    {
        var result = new List<PowerSchemeInfo>();
        Guid? activeGuid = ReadActiveSchemeGuid();

        for (uint index = 0; index < 256; index++)
        {
            uint size = (uint)Marshal.SizeOf<Guid>();
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                uint rc = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buf, ref size);
                if (rc == ErrorNoMoreItems)
                {
                    break;
                }
                if (rc != ErrorSuccess)
                {
                    break;
                }

                Guid guid = Marshal.PtrToStructure<Guid>(buf);
                string name = ReadSchemeFriendlyName(guid) ?? guid.ToString();
                bool isManaged = string.Equals(name, ProfileCatalog.ManagedSchemeName, StringComparison.OrdinalIgnoreCase);
                result.Add(new PowerSchemeInfo(guid, name, activeGuid == guid, isManaged));
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        return result;
    }

    public PowerPlanSettingsSnapshot? ReadActiveSchemeSettings()
    {
        Guid? active = ReadActiveSchemeGuid();
        return active.HasValue ? ReadSchemeSettings(active.Value) : null;
    }

    public PowerPlanSettingsSnapshot? ReadSchemeSettings(Guid schemeGuid)
    {
        string name = ReadSchemeFriendlyName(schemeGuid) ?? schemeGuid.ToString();
        TryReadPowerModeOverlays(out WindowsPowerModeOverlay? acOverlay, out WindowsPowerModeOverlay? dcOverlay);

        return new PowerPlanSettingsSnapshot(
            SchemeGuid: schemeGuid,
            SchemeName: name,
            AcEpp: ReadAcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfEpp),
            DcEpp: ReadDcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfEpp),
            AcEppClass1: ReadAcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfEppClass1),
            DcEppClass1: ReadDcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfEppClass1),
            AcBoostMode: ReadAcEnum<CpuBoostMode>(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfBoostMode),
            DcBoostMode: ReadDcEnum<CpuBoostMode>(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfBoostMode),
            AcMinProcessor: ReadAcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.ProcThrottleMin),
            DcMinProcessor: ReadDcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.ProcThrottleMin),
            AcMaxProcessor: ReadAcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.ProcThrottleMax),
            DcMaxProcessor: ReadDcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.ProcThrottleMax),
            AcPcieAspm: ReadAcEnum<PcieAspmMode>(schemeGuid, WindowsPowerGuids.SubPciExpress, WindowsPowerGuids.PcieAspm),
            DcPcieAspm: ReadDcEnum<PcieAspmMode>(schemeGuid, WindowsPowerGuids.SubPciExpress, WindowsPowerGuids.PcieAspm),
            AcOverlay: acOverlay,
            DcOverlay: dcOverlay,
            AcBoostPolicy: ReadAcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfBoostPolicy),
            DcBoostPolicy: ReadDcPercent(schemeGuid, WindowsPowerGuids.SubProcessor, WindowsPowerGuids.PerfBoostPolicy));
    }

    public bool TryGetOrCreateManagedScheme(Guid baseSchemeGuid, out Guid managedSchemeGuid, out string error)
    {
        PowerSchemeInfo? existing = ListSchemes().FirstOrDefault(s => s.IsPowerTrayManaged);
        if (existing is not null)
        {
            managedSchemeGuid = existing.Guid;
            error = string.Empty;
            return true;
        }

        Guid source = baseSchemeGuid == Guid.Empty ? WindowsPowerGuids.BalancedScheme : baseSchemeGuid;
        // CRITICAL: DestinationSchemeGuid MUST be initialized to IntPtr.Zero (NULL) on entry
        // so PowerDuplicateScheme allocates a fresh GUID instead of dereferencing stack garbage.
        IntPtr newGuidPtr = IntPtr.Zero;
        uint rc = PowerDuplicateScheme(IntPtr.Zero, ref source, ref newGuidPtr);
        if (rc != ErrorSuccess || newGuidPtr == IntPtr.Zero)
        {
            managedSchemeGuid = Guid.Empty;
            error = $"PowerDuplicateScheme failed (Win32 error {rc}).";
            return false;
        }

        try
        {
            managedSchemeGuid = Marshal.PtrToStructure<Guid>(newGuidPtr);
        }
        finally
        {
            LocalFree(newGuidPtr);
        }

        byte[] nameBytes = Encoding.Unicode.GetBytes(ProfileCatalog.ManagedSchemeName + "\0");
        uint nameRc = PowerWriteFriendlyName(IntPtr.Zero, ref managedSchemeGuid, IntPtr.Zero, IntPtr.Zero, nameBytes, (uint)nameBytes.Length);
        if (nameRc != ErrorSuccess)
        {
            error = $"Created duplicated scheme, but PowerWriteFriendlyName failed (Win32 error {nameRc}).";
            return false;
        }

        byte[] descBytes = Encoding.Unicode.GetBytes(ProfileCatalog.ManagedSchemeDescription + "\0");
        PowerWriteDescription(IntPtr.Zero, ref managedSchemeGuid, IntPtr.Zero, IntPtr.Zero, descBytes, (uint)descBytes.Length);

        error = string.Empty;
        return true;
    }

    public bool TryApplyPolicyToScheme(Guid schemeGuid, ProfilePolicy policy, out string error, ProfilePolicy? dcPolicy = null)
    {
        ProfilePolicy dc = dcPolicy ?? policy;
        var failures = new List<string>();
        Guid subProc = WindowsPowerGuids.SubProcessor;
        Guid subPcie = WindowsPowerGuids.SubPciExpress;

        WriteAcDc("PERFEPP", schemeGuid, subProc, WindowsPowerGuids.PerfEpp, policy.EppPercent.Value, dc.EppPercent.Value, failures);
        WriteAcDc("PERFEPP1", schemeGuid, subProc, WindowsPowerGuids.PerfEppClass1, policy.EppClass1Percent.Value, dc.EppClass1Percent.Value, failures);
        WriteAcDc("PERFBOOSTMODE", schemeGuid, subProc, WindowsPowerGuids.PerfBoostMode, (uint)policy.BoostMode, (uint)dc.BoostMode, failures);
        WriteAcDc("PERFBOOSTPOL", schemeGuid, subProc, WindowsPowerGuids.PerfBoostPolicy, policy.BoostPolicyPercent.Value, dc.BoostPolicyPercent.Value, failures);
        WriteAcDc("PROCTHROTTLEMIN", schemeGuid, subProc, WindowsPowerGuids.ProcThrottleMin, policy.MinProcessorPercent.Value, dc.MinProcessorPercent.Value, failures);
        WriteAcDc("PROCTHROTTLEMAX", schemeGuid, subProc, WindowsPowerGuids.ProcThrottleMax, policy.MaxProcessorPercent.Value, dc.MaxProcessorPercent.Value, failures);
        WriteAcDc("PCIE_ASPM", schemeGuid, subPcie, WindowsPowerGuids.PcieAspm, (uint)policy.PcieAspm, (uint)dc.PcieAspm, failures);

        if (failures.Count == 0)
        {
            error = string.Empty;
            return true;
        }

        // Only fail if core EPP or boost failed; some OEM plans hide secondary keys.
        bool criticalFailed = failures.Any(f => f.StartsWith("PERFEPP:", StringComparison.Ordinal) || f.StartsWith("PERFBOOSTMODE:", StringComparison.Ordinal));
        error = string.Join("; ", failures);
        return !criticalFailed;
    }

    public bool TryActivateScheme(Guid schemeGuid, out string error)
    {
        uint rc = PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
        if (rc != ErrorSuccess)
        {
            error = $"PowerSetActiveScheme failed (Win32 error {rc}).";
            return false;
        }
        error = string.Empty;
        return true;
    }

    public bool TrySetPowerModeOverlays(WindowsPowerModeOverlay acOverlay, WindowsPowerModeOverlay dcOverlay, out string error)
    {
        try
        {
            Guid acGuid = OverlayToGuid(acOverlay);
            Guid dcGuid = OverlayToGuid(dcOverlay);
            uint rcAc = PowerSetUserConfiguredACPowerMode(ref acGuid);
            uint rcDc = PowerSetUserConfiguredDCPowerMode(ref dcGuid);
            if (rcAc != ErrorSuccess || rcDc != ErrorSuccess)
            {
                error = $"PowerSetUserConfiguredPowerMode failed (AC={rcAc}, DC={rcDc}).";
                return false;
            }
            error = string.Empty;
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            error = "This Windows build does not expose PowerSetUserConfiguredACPowerMode.";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool TryReadPowerModeOverlays(out WindowsPowerModeOverlay? acOverlay, out WindowsPowerModeOverlay? dcOverlay)
    {
        acOverlay = null;
        dcOverlay = null;
        try
        {
            if (PowerGetUserConfiguredACPowerMode(out Guid acGuid) == ErrorSuccess)
            {
                acOverlay = GuidToOverlay(acGuid);
            }
            if (PowerGetUserConfiguredDCPowerMode(out Guid dcGuid) == ErrorSuccess)
            {
                dcOverlay = GuidToOverlay(dcGuid);
            }
            return acOverlay.HasValue || dcOverlay.HasValue;
        }
        catch
        {
            return false;
        }
    }

    public bool VerifyPolicyApplied(Guid schemeGuid, ProfilePolicy expectedPolicy, out string details, ProfilePolicy? expectedDcPolicy = null)
    {
        ProfilePolicy dcExpected = expectedDcPolicy ?? expectedPolicy;
        Guid? active = ReadActiveSchemeGuid();
        if (active != schemeGuid)
        {
            details = $"Active scheme ({active}) did not match expected Power Tray scheme ({schemeGuid}).";
            return false;
        }

        PowerPlanSettingsSnapshot? snap = ReadSchemeSettings(schemeGuid);
        if (snap is null)
        {
            details = "Could not read back managed scheme settings.";
            return false;
        }

        var mismatches = new List<string>();
        if (!snap.AcEpp.HasValue || snap.AcEpp.Value.Value != expectedPolicy.EppPercent.Value)
        {
            mismatches.Add($"AC EPP read={snap.AcEpp?.ToString() ?? "null"} expected={expectedPolicy.EppPercent}");
        }
        if (!snap.DcEpp.HasValue || snap.DcEpp.Value.Value != dcExpected.EppPercent.Value)
        {
            mismatches.Add($"DC EPP read={snap.DcEpp?.ToString() ?? "null"} expected={dcExpected.EppPercent}");
        }
        if (!snap.AcBoostMode.HasValue || snap.AcBoostMode.Value != expectedPolicy.BoostMode)
        {
            mismatches.Add($"AC Boost read={snap.AcBoostMode?.ToString() ?? "null"} expected={expectedPolicy.BoostMode}");
        }
        if (!snap.DcBoostMode.HasValue || snap.DcBoostMode.Value != dcExpected.BoostMode)
        {
            mismatches.Add($"DC Boost read={snap.DcBoostMode?.ToString() ?? "null"} expected={dcExpected.BoostMode}");
        }
        if (snap.AcBoostPolicy.HasValue && snap.AcBoostPolicy.Value.Value != expectedPolicy.BoostPolicyPercent.Value)
        {
            mismatches.Add($"AC BoostPolicy read={snap.AcBoostPolicy.Value} expected={expectedPolicy.BoostPolicyPercent}");
        }
        if (snap.DcBoostPolicy.HasValue && snap.DcBoostPolicy.Value.Value != dcExpected.BoostPolicyPercent.Value)
        {
            mismatches.Add($"DC BoostPolicy read={snap.DcBoostPolicy.Value} expected={dcExpected.BoostPolicyPercent}");
        }

        details = mismatches.Count == 0 ? "AC and DC EPP/Boost/BoostPolicy read-back verified." : string.Join("; ", mismatches);
        return mismatches.Count == 0;
    }

    private static void WriteAcDc(string label, Guid scheme, Guid sub, Guid setting, uint acValue, uint dcValue, List<string> failures)
    {
        uint rcAc = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, acValue);
        uint rcDc = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, dcValue);
        if (rcAc != ErrorSuccess || rcDc != ErrorSuccess)
        {
            failures.Add($"{label}: AC={rcAc}, DC={rcDc}");
        }
    }

    private static Guid? ReadActiveSchemeGuid()
    {
        uint rc = PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr);
        if (rc != ErrorSuccess || ptr == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    private static string? ReadSchemeFriendlyName(Guid schemeGuid)
    {
        uint size = 0;
        PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
        if (size == 0 || size > 4096)
        {
            return null;
        }

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            uint rc = PowerReadFriendlyName(IntPtr.Zero, ref schemeGuid, IntPtr.Zero, IntPtr.Zero, buf, ref size);
            return rc == ErrorSuccess ? Marshal.PtrToStringUni(buf) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static WindowsPercent? ReadAcPercent(Guid scheme, Guid sub, Guid setting)
    {
        if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint val) == ErrorSuccess && val <= 100)
        {
            return new WindowsPercent((int)val);
        }
        return null;
    }

    private static WindowsPercent? ReadDcPercent(Guid scheme, Guid sub, Guid setting)
    {
        if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint val) == ErrorSuccess && val <= 100)
        {
            return new WindowsPercent((int)val);
        }
        return null;
    }

    private static T? ReadAcEnum<T>(Guid scheme, Guid sub, Guid setting) where T : struct, Enum
    {
        if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint val) == ErrorSuccess)
        {
            T candidate = (T)Enum.ToObject(typeof(T), val);
            if (Enum.IsDefined(typeof(T), candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static T? ReadDcEnum<T>(Guid scheme, Guid sub, Guid setting) where T : struct, Enum
    {
        if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint val) == ErrorSuccess)
        {
            T candidate = (T)Enum.ToObject(typeof(T), val);
            if (Enum.IsDefined(typeof(T), candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static Guid OverlayToGuid(WindowsPowerModeOverlay overlay) => overlay switch
    {
        WindowsPowerModeOverlay.BestPowerEfficiency => WindowsPowerGuids.PowerModeOverlayBestEfficiency,
        WindowsPowerModeOverlay.BestPerformance => WindowsPowerGuids.PowerModeOverlayBestPerformance,
        _ => WindowsPowerGuids.PowerModeOverlayBalanced,
    };

    private static WindowsPowerModeOverlay GuidToOverlay(Guid guid)
    {
        if (guid == WindowsPowerGuids.PowerModeOverlayBestEfficiency) return WindowsPowerModeOverlay.BestPowerEfficiency;
        if (guid == WindowsPowerGuids.PowerModeOverlayBestPerformance) return WindowsPowerModeOverlay.BestPerformance;
        return WindowsPowerModeOverlay.Balanced;
    }
}
