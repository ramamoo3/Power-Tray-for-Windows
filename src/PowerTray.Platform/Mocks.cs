using PowerTray.Core;

namespace PowerTray.Platform;

/// <summary>
/// Deterministic in-memory fake platform for unit, SafeCore invariant,
/// simulation, and telemetry-replay testing. Never touches the host OS.
/// </summary>
public sealed class MockClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan delta) => UtcNow += delta;
}

public sealed class MockMonotonicClock : IMonotonicClock
{
    public double ElapsedSeconds { get; set; }
    public void Advance(TimeSpan delta) => ElapsedSeconds += delta.TotalSeconds;
    public void AdvanceSeconds(double seconds) => ElapsedSeconds += seconds;
}

public sealed class MockSystemInfoReader : ISystemInfoReader
{
    public HardwareFingerprint Fingerprint { get; set; } = new(
        "Razer", "Blade 16 - RZ09-0483", "SO690", "2.02", "13th Gen Intel(R) Core(TM) i9-13950HX", 26300);
    public CpuTopologyInfo Topology { get; set; } = new(32, 24, 2, 8, 16, true);
    public List<RazerDeviceInfo> RazerDevices { get; set; } = new()
    {
        new("USB\\VID_1532&PID_029F", "1532", "029F", "Razer Blade 16 Internal HID"),
    };
    public bool Elevated { get; set; }

    public HardwareFingerprint ReadFingerprint() => Fingerprint;
    public CpuTopologyInfo ReadCpuTopology() => Topology;
    public IReadOnlyList<RazerDeviceInfo> ReadRazerUsbDevices() => RazerDevices;
    public string ReadBiosReleaseDate() => "09/19/2023";
    public string ReadWindowsDisplayVersion() => "26H2";
    public bool IsProcessElevated() => Elevated;
}

public sealed class MockBatteryReader : IBatteryReader
{
    public BatterySnapshot Snapshot { get; set; } = new(
        IsOnAcPower: Measurement<bool>.Ok(true, "Mock", MeasurementQuality.OperatingSystemReported),
        ChargePercent: Measurement<int>.Ok(78, "Mock", MeasurementQuality.OperatingSystemReported, "%"),
        VoltageMv: Measurement<int>.Ok(16400, "Mock", MeasurementQuality.OperatingSystemReported, "mV"),
        SignedRateMw: Measurement<long>.Ok(12000, "Mock", MeasurementQuality.OperatingSystemReported, "mW"),
        CurrentCapacityMwh: Measurement<uint>.Ok(71000, "Mock", MeasurementQuality.OperatingSystemReported, "mWh"),
        FullChargeCapacityMwh: Measurement<uint>.Ok(91000, "Mock", MeasurementQuality.OperatingSystemReported, "mWh"),
        DesignCapacityMwh: Measurement<uint>.Ok(95000, "Mock", MeasurementQuality.OperatingSystemReported, "mWh"),
        HealthPercent: Measurement<double>.Ok(95.8, "Mock", MeasurementQuality.Estimated, "%"),
        EstimatedRuntimeMinutes: Measurement<int>.Unavailable("Mock", "min"),
        IsCharging: true,
        IsDischarging: false,
        IsCritical: false,
        IsBatteryPresent: true,
        IsRelativeUnits: false);

    public BatterySnapshot ReadBattery() => Snapshot;
}

public sealed class MockThermalFanReader : IThermalFanReader
{
    public ThermalFanSnapshot Snapshot { get; set; } = new(
        CpuTempC: Measurement<int>.Ok(54, "Razer EC (CPU-side)", MeasurementQuality.FirmwareReported, "°C"),
        GpuTempC: Measurement<int>.Ok(44, "Razer EC (GPU)", MeasurementQuality.FirmwareReported, "°C"),
        Fan1Rpm: Measurement<int>.Ok(2000, "Razer EC Tach (Fan 1)", MeasurementQuality.FirmwareReported, "RPM"),
        Fan2Rpm: Measurement<int>.Ok(1800, "Razer EC Tach (Fan 2)", MeasurementQuality.FirmwareReported, "RPM"),
        EcFanMode: Measurement<string>.Ok("Auto", "Razer EC", MeasurementQuality.FirmwareReported),
        EcPerfMode: Measurement<string>.Ok("Balanced", "Razer EC", MeasurementQuality.FirmwareReported),
        EcChargerWatts: Measurement<int>.Ok(100, "Razer EC", MeasurementQuality.FirmwareReported, "W"),
        EcChargerKind: "usb-c",
        StatusNote: "Mock read-only EC sensors active.");

    public ThermalFanSnapshot ReadThermalAndFans(bool allowEcHid) =>
        allowEcHid ? Snapshot : ThermalFanSnapshot.Empty("Read-only EC sensors disabled.");

    public void Dispose() { }
}

public sealed class MockRazerOemControlBackend : IRazerOemControlBackend
{
    public bool IsVerifiedBlade16Available { get; set; } = true;
    public bool SupportsNonCoolingOemControls { get; set; } = true;
    public bool FailNextWrite { get; set; }
    public bool FailNextWriteBeforeSend { get; set; } = true;
    public bool FailBaselineRead { get; set; }
    public int WriteCount { get; private set; }
    public string CurrentFanMode { get; set; } = "Auto";
    public string? Zone2FanModeOverride { get; set; }
    public RazerSafePerfPreset? Zone2PerfPresetOverride { get; set; }
    public int? CurrentManualRpm { get; set; }
    public RazerSafePerfPreset CurrentPerfPreset { get; set; } = RazerSafePerfPreset.Balanced;
    public int BatteryChargeLimitPercent { get; set; } = 100;
    public int KeyboardBrightnessPercent { get; set; } = 80;
    public bool LidLogoOn { get; set; } = true;

    public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error)
    {
        if (FailNextWrite)
        {
            error = "Simulated OEM fan auto write failure.";
            return false;
        }

        WriteCount++;
        CurrentPerfPreset = perfPreset;
        CurrentFanMode = "Auto";
        Zone2FanModeOverride = null;
        Zone2PerfPresetOverride = null;
        CurrentManualRpm = null;
        error = string.Empty;
        return true;
    }

    public OemWriteOutcome SetFanAutoDetailed(RazerSafePerfPreset perfPreset, out string error)
    {
        if (TrySetFanAuto(perfPreset, out error))
        {
            return OemWriteOutcome.VerifiedApplied;
        }

        return FailNextWriteBeforeSend ? OemWriteOutcome.RejectedBeforeWrite : OemWriteOutcome.WriteSentUnconfirmed;
    }

    public OemWriteOutcome SetBatteryChargeLimitDetailed(int percent, out string error)
    {
        if (TrySetBatteryChargeLimit(percent, out error))
        {
            return OemWriteOutcome.VerifiedApplied;
        }

        return FailNextWriteBeforeSend ? OemWriteOutcome.RejectedBeforeWrite : OemWriteOutcome.WriteSentUnconfirmed;
    }

    public OemWriteOutcome SetKeyboardBrightnessDetailed(int percent, out string error)
    {
        if (TrySetKeyboardBrightness(percent, out error))
        {
            return OemWriteOutcome.VerifiedApplied;
        }

        return FailNextWriteBeforeSend ? OemWriteOutcome.RejectedBeforeWrite : OemWriteOutcome.WriteSentUnconfirmed;
    }

    public OemWriteOutcome SetLidLogoPowerDetailed(bool enabled, out string error)
    {
        if (TrySetLidLogoPower(enabled, out error))
        {
            return OemWriteOutcome.VerifiedApplied;
        }

        return FailNextWriteBeforeSend ? OemWriteOutcome.RejectedBeforeWrite : OemWriteOutcome.WriteSentUnconfirmed;
    }

    public bool TrySetFanManualRpm(int rpm, out string error)
    {
        if (FailNextWrite)
        {
            error = "Simulated OEM fan manual write failure.";
            return false;
        }

        if (rpm is < RazerEcProtocol.Blade16MinManualRpm or > RazerEcProtocol.Blade16MaxManualRpm ||
            rpm % RazerEcProtocol.Blade16RpmStep != 0)
        {
            error = $"Invalid manual RPM {rpm}.";
            return false;
        }

        WriteCount++;
        CurrentPerfPreset = RazerSafePerfPreset.Balanced;
        CurrentFanMode = "Manual";
        CurrentManualRpm = rpm;
        error = string.Empty;
        return true;
    }

    public bool TrySetBatteryChargeLimit(int percent, out string error)
    {
        if (FailNextWrite)
        {
            error = "Simulated battery care write failure.";
            return false;
        }

        if (percent is < RazerEcProtocol.BatteryCareMinPercent or > RazerEcProtocol.BatteryCareMaxPercent)
        {
            error = $"Invalid battery charge limit {percent}%.";
            return false;
        }

        WriteCount++;
        BatteryChargeLimitPercent = percent;
        error = string.Empty;
        return true;
    }

    public bool TrySetKeyboardBrightness(int percent, out string error)
    {
        if (FailNextWrite)
        {
            error = "Simulated keyboard brightness write failure.";
            return false;
        }

        if (percent is < 0 or > 100)
        {
            error = $"Invalid keyboard brightness {percent}%.";
            return false;
        }

        WriteCount++;
        KeyboardBrightnessPercent = percent;
        error = string.Empty;
        return true;
    }

    public bool TrySetLidLogoPower(bool enabled, out string error)
    {
        if (FailNextWrite)
        {
            error = "Simulated lid logo write failure.";
            return false;
        }

        WriteCount++;
        LidLogoOn = enabled;
        error = string.Empty;
        return true;
    }

    public bool TryReadBatteryChargeLimit(out int percent)
    {
        percent = BatteryChargeLimitPercent;
        return IsVerifiedBlade16Available && !FailBaselineRead;
    }

    public bool TryReadKeyboardBrightness(out int percent)
    {
        percent = KeyboardBrightnessPercent;
        return IsVerifiedBlade16Available && !FailBaselineRead;
    }

    public bool TryReadLidLogoPower(out bool enabled)
    {
        enabled = LidLogoOn;
        return IsVerifiedBlade16Available && !FailBaselineRead;
    }

    public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode)
    {
        if (!IsVerifiedBlade16Available || FailBaselineRead)
        {
            perfMode = null;
            fanMode = null;
            return false;
        }

        perfMode = CurrentPerfPreset.ToString();
        fanMode = CurrentFanMode;
        return true;
    }

    public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
    {
        if (!IsVerifiedBlade16Available || FailBaselineRead)
        {
            state = null;
            return false;
        }

        state = new RazerDualZoneFanModeState(
            Zone1PerfMode: CurrentPerfPreset.ToString(),
            Zone1FanMode: CurrentFanMode,
            Zone2PerfMode: (Zone2PerfPresetOverride ?? CurrentPerfPreset).ToString(),
            Zone2FanMode: Zone2FanModeOverride ?? CurrentFanMode);
        return true;
    }
}

public sealed class MockPowerBackend : IPowerBackend
{
    public Guid OriginalSchemeGuid { get; set; } = WindowsPowerGuids.BalancedScheme;
    public string OriginalSchemeName { get; set; } = "Balanced";
    public Guid ManagedSchemeGuid { get; set; } = new("11111111-2222-3333-4444-555555555555");
    public Guid? ForeignSameNameSchemeGuid { get; set; }
    public Guid ActiveSchemeGuid { get; set; } = WindowsPowerGuids.BalancedScheme;
    public bool HasManagedScheme { get; set; }
    public bool FailNextWrite { get; set; }
    public bool FailVerify { get; set; }
    public int PartialPolicyFailures { get; set; }
    public bool OmitBoostPolicy { get; set; }
    public bool OmitEppClass1 { get; set; }
    public bool SimulateSilentActivateNoOp { get; set; }
    public bool SimulateSilentOverlayNoOp { get; set; }
    public bool SimulatePartialOverlayFailure { get; set; }
    public bool FailReadAcOverlay { get; set; }
    public bool FailReadDcOverlay { get; set; }
    public int WriteCount { get; private set; }
    public ProfilePolicy? LastAppliedPolicy { get; private set; }
    public ProfilePolicy? LastAppliedDcPolicy { get; private set; }
    public WindowsPowerModeOverlay? AcOverlay { get; set; } = WindowsPowerModeOverlay.Balanced;
    public WindowsPowerModeOverlay? DcOverlay { get; set; } = WindowsPowerModeOverlay.Balanced;

    public IReadOnlyList<PowerSchemeInfo> ListSchemes()
    {
        var list = new List<PowerSchemeInfo>
        {
            new(OriginalSchemeGuid, OriginalSchemeName, ActiveSchemeGuid == OriginalSchemeGuid, false),
        };
        if (ForeignSameNameSchemeGuid.HasValue)
        {
            list.Add(new(ForeignSameNameSchemeGuid.Value, ProfileCatalog.ManagedSchemeName, ActiveSchemeGuid == ForeignSameNameSchemeGuid.Value, false));
        }
        if (HasManagedScheme)
        {
            list.Add(new(ManagedSchemeGuid, ProfileCatalog.ManagedSchemeName, ActiveSchemeGuid == ManagedSchemeGuid, true));
        }
        return list;
    }

    public PowerPlanSettingsSnapshot? ReadActiveSchemeSettings() => ReadSchemeSettings(ActiveSchemeGuid);

    public PowerPlanSettingsSnapshot? ReadSchemeSettings(Guid schemeGuid)
    {
        bool isManaged = schemeGuid == ManagedSchemeGuid && LastAppliedPolicy is not null;
        string name = schemeGuid == ManagedSchemeGuid
            ? ProfileCatalog.ManagedSchemeName
            : schemeGuid == ForeignSameNameSchemeGuid
                ? ProfileCatalog.ManagedSchemeName
                : OriginalSchemeName;
        return new PowerPlanSettingsSnapshot(
            schemeGuid,
            name,
            isManaged ? LastAppliedPolicy!.EppPercent : new WindowsPercent(50),
            isManaged ? (LastAppliedDcPolicy ?? LastAppliedPolicy)!.EppPercent : new WindowsPercent(60),
            OmitEppClass1 ? null : isManaged ? LastAppliedPolicy!.EppClass1Percent : new WindowsPercent(50),
            OmitEppClass1 ? null : isManaged ? (LastAppliedDcPolicy ?? LastAppliedPolicy)!.EppClass1Percent : new WindowsPercent(60),
            isManaged ? LastAppliedPolicy!.BoostMode : CpuBoostMode.Aggressive,
            isManaged ? (LastAppliedDcPolicy ?? LastAppliedPolicy)!.BoostMode : CpuBoostMode.EfficientEnabled,
            new WindowsPercent(5),
            new WindowsPercent(5),
            new WindowsPercent(100),
            new WindowsPercent(100),
            isManaged ? LastAppliedPolicy!.PcieAspm : PcieAspmMode.ModeratePowerSavings,
            isManaged ? (LastAppliedDcPolicy ?? LastAppliedPolicy)!.PcieAspm : PcieAspmMode.MaximumPowerSavings,
            AcOverlay,
            DcOverlay,
            OmitBoostPolicy ? null : isManaged ? LastAppliedPolicy!.BoostPolicyPercent : new WindowsPercent(60),
            isManaged ? (LastAppliedDcPolicy ?? LastAppliedPolicy)!.BoostPolicyPercent : new WindowsPercent(40));
    }

    public bool TryGetOrCreateManagedScheme(Guid baseSchemeGuid, out Guid managedSchemeGuid, out string error, Guid? knownManagedSchemeGuid = null)
    {
        if (FailNextWrite)
        {
            managedSchemeGuid = Guid.Empty;
            error = "Simulated duplicate failure.";
            return false;
        }
        if (knownManagedSchemeGuid.HasValue && HasManagedScheme && knownManagedSchemeGuid.Value == ManagedSchemeGuid)
        {
            managedSchemeGuid = ManagedSchemeGuid;
            error = string.Empty;
            return true;
        }
        HasManagedScheme = true;
        managedSchemeGuid = ManagedSchemeGuid;
        error = string.Empty;
        return true;
    }

    public bool TryApplyPolicyToScheme(Guid schemeGuid, ProfilePolicy policy, out string error, ProfilePolicy? dcPolicy = null)
    {
        if (FailNextWrite)
        {
            error = "Simulated policy write failure.";
            return false;
        }
        WriteCount++;
        if (PartialPolicyFailures > 0)
        {
            PartialPolicyFailures--;
            LastAppliedPolicy = policy;
            error = "Simulated interruption before DC settings";
            return false;
        }
        LastAppliedPolicy = policy;
        LastAppliedDcPolicy = dcPolicy ?? policy;
        error = string.Empty;
        return true;
    }

    public bool TryActivateScheme(Guid schemeGuid, out string error)
    {
        if (FailNextWrite)
        {
            error = "Simulated activate failure.";
            return false;
        }
        if (!SimulateSilentActivateNoOp)
        {
            ActiveSchemeGuid = schemeGuid;
        }
        error = string.Empty;
        return true;
    }

    public bool TrySetPowerModeOverlays(WindowsPowerModeOverlay acOverlay, WindowsPowerModeOverlay dcOverlay, out string error)
    {
        if (FailNextWrite)
        {
            error = "Simulated overlay write failure.";
            return false;
        }
        if (SimulatePartialOverlayFailure)
        {
            // Simulate AC write succeeding while DC write fails (F07 / T04)!
            AcOverlay = acOverlay;
            WriteCount++;
            error = "Simulated partial overlay write failure (AC written, DC failed).";
            return false;
        }
        WriteCount++;
        if (!SimulateSilentOverlayNoOp)
        {
            AcOverlay = acOverlay;
            DcOverlay = dcOverlay;
        }
        error = string.Empty;
        return true;
    }

    public bool TryReadPowerModeOverlays(out WindowsPowerModeOverlay? acOverlay, out WindowsPowerModeOverlay? dcOverlay)
    {
        acOverlay = FailReadAcOverlay ? null : AcOverlay;
        dcOverlay = FailReadDcOverlay ? null : DcOverlay;
        return acOverlay.HasValue && dcOverlay.HasValue;
    }

    public bool VerifyPolicyApplied(Guid schemeGuid, ProfilePolicy expectedPolicy, out string details, ProfilePolicy? expectedDcPolicy = null)
    {
        if (FailVerify)
        {
            details = "Simulated read-back mismatch.";
            return false;
        }
        ProfilePolicy dcExpected = expectedDcPolicy ?? expectedPolicy;
        bool ok = LastAppliedPolicy == expectedPolicy && (LastAppliedDcPolicy ?? LastAppliedPolicy) == dcExpected;
        details = ok ? "Verified by read-back." : "Policy mismatch.";
        return ok;
    }
}

public sealed class MockDisplayBackend : IDisplayBackend
{
    public string DeviceName { get; set; } = @"\\.\DISPLAY1";
    public string? MonitorDevicePath { get; set; } = @"\\?\DISPLAY#MOCK_PANEL_1";
    public int Width { get; set; } = 2560;
    public int Height { get; set; } = 1600;
    public int CurrentHz { get; set; } = 240;
    public int[] SupportedHz { get; set; } = { 60, 120, 240 };
    public bool HidePrimary { get; set; }
    public bool FailSet { get; set; }
    public bool SimulateSilentNoOp { get; set; }
    public int ChangeCount { get; private set; }

    public IReadOnlyList<DisplayModeInfo> GetCurrentModes() =>
        HidePrimary ? Array.Empty<DisplayModeInfo>() : new[] { GetPrimaryCurrentMode()! };

    public IReadOnlyList<DisplayModeInfo> GetPrimaryAvailableModes() =>
        HidePrimary
            ? Array.Empty<DisplayModeInfo>()
            : SupportedHz.Select(hz => new DisplayModeInfo(DeviceName, Width, Height, 32, hz, true, hz == CurrentHz, MonitorDevicePath)).ToList();

    public DisplayModeInfo? GetPrimaryCurrentMode() =>
        HidePrimary
            ? null
            : new DisplayModeInfo(DeviceName, Width, Height, 32, CurrentHz, true, true, MonitorDevicePath);

    public bool TryValidateRefreshRate(int refreshHz, out string error)
    {
        if (SupportedHz.Contains(refreshHz))
        {
            error = string.Empty;
            return true;
        }
        error = $"Refresh rate {refreshHz} Hz is not supported.";
        return false;
    }

    public bool TrySetRefreshRate(int refreshHz, out string error)
    {
        if (FailSet || !SupportedHz.Contains(refreshHz))
        {
            error = "Simulated display switch rejection.";
            return false;
        }
        if (!SimulateSilentNoOp)
        {
            CurrentHz = refreshHz;
        }
        ChangeCount++;
        error = string.Empty;
        return true;
    }
}

public sealed class MockGpuPreferenceStore : IGpuPreferenceStore
{
    public Dictionary<string, string> RawEntries { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int WriteCount { get; private set; }
    public bool OpenedSettings { get; private set; }

    public IReadOnlyList<GpuPreferenceEntry> ReadKnownPreferences() =>
        RawEntries.Select(kv => new GpuPreferenceEntry(kv.Key, Path.GetFileNameWithoutExtension(kv.Key), Parse(kv.Value), true, true)).ToList();

    public GpuPreferenceMode ReadPreference(string executablePath) =>
        RawEntries.TryGetValue(executablePath, out string? raw) ? Parse(raw) : GpuPreferenceMode.LetWindowsDecide;

    public bool FailRead { get; set; }
    public bool SimulateSilentRawWriteNoOp { get; set; }

    public string? ReadRawPreferenceValue(string executablePath) =>
        RawEntries.TryGetValue(executablePath, out string? raw) ? raw : null;

    public bool TryReadRawPreferenceValue(string executablePath, out string? rawValue, out string error)
    {
        if (FailRead)
        {
            rawValue = null;
            error = "Simulated HKCU registry read error.";
            return false;
        }

        rawValue = RawEntries.TryGetValue(executablePath, out string? raw) ? raw : null;
        error = string.Empty;
        return true;
    }

    public bool TrySetPreference(string executablePath, GpuPreferenceMode mode, out string error)
    {
        string existing = RawEntries.TryGetValue(executablePath, out string? raw) ? raw : string.Empty;
        var parts = existing
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        parts.Insert(0, $"GpuPreference={(int)mode}");
        RawEntries[executablePath] = string.Join(";", parts) + ";";
        WriteCount++;
        error = string.Empty;
        return true;
    }

    public bool TrySetRawPreferenceValue(string executablePath, string? rawValue, out string error)
    {
        if (!SimulateSilentRawWriteNoOp)
        {
            if (rawValue is null)
            {
                RawEntries.Remove(executablePath);
            }
            else
            {
                RawEntries[executablePath] = rawValue;
            }
        }
        WriteCount++;
        error = string.Empty;
        return true;
    }

    public bool TryRemovePreference(string executablePath, out string error)
    {
        RawEntries.Remove(executablePath);
        WriteCount++;
        error = string.Empty;
        return true;
    }

    public void OpenWindowsGraphicsSettings() => OpenedSettings = true;

    private static GpuPreferenceMode Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return GpuPreferenceMode.LetWindowsDecide;
        if (raw.Contains("GpuPreference=1", StringComparison.OrdinalIgnoreCase)) return GpuPreferenceMode.PowerSavingIntegrated;
        if (raw.Contains("GpuPreference=2", StringComparison.OrdinalIgnoreCase)) return GpuPreferenceMode.HighPerformanceDiscrete;
        return GpuPreferenceMode.LetWindowsDecide;
    }
}
