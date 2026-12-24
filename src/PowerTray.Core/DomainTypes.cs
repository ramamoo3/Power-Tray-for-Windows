namespace PowerTray.Core;

/// <summary>
/// Strictly enforced hardware-access permission tiers.
/// Level 3 (direct register/MSR/voltage/OC/undervolt/BIOS/EC-flash/kernel driver)
/// is permanently absent and cannot be represented or unlocked.
/// </summary>
public enum AccessLevel
{
    /// <summary>Read-only discovery, monitoring, diagnostics, and conflict detection.</summary>
    Level0Monitoring = 0,

    /// <summary>Documented Windows user-mode power, display, and opt-in HKCU preference controls.</summary>
    Level1WindowsSafe = 1,

    /// <summary>Reserved boundary for future audited OEM controls. Rejected by SafeCore in v1.0.</summary>
    Level2OemReservedDisabled = 2,
}

public enum ProfileId
{
    Eco = 0,
    Portable = 1,
    Balanced = 2,
    // Value 3 was Compute. Preserve the serialized Performance ID.
    Performance = 4,
}

/// <summary>
/// Microsoft Processor Performance Boost Mode values (PERFBOOSTMODE GUID be337238-...).
/// </summary>
public enum CpuBoostMode : uint
{
    Disabled = 0,
    Enabled = 1,
    Aggressive = 2,
    EfficientEnabled = 3,
    EfficientAggressive = 4,
    AggressiveAtGuaranteed = 5,
    EfficientAggressiveAtGuaranteed = 6,
}

/// <summary>
/// Microsoft PCI Express Link State Power Management values (ASPM GUID ee12f906-...).
/// </summary>
public enum PcieAspmMode : uint
{
    Off = 0,
    ModeratePowerSavings = 1,
    MaximumPowerSavings = 2,
}

public enum PowerSourceKind
{
    Unknown = 0,
    Battery = 1,
    UsbPdLimited = 2,
    OemFullPower = 3,
    ExternalPowerUnknown = 4,
    ExternalPowerInsufficient = 5,
    Transitioning = 6,
    UsbPdLowPower = 7,
}

public enum UserDeclaredAdapter
{
    AutoUnknown = 0,
    UsbPd100W = 1,
    UsbPdLower = 2,
    Oem330W = 3,
}

public enum GpuPowerState
{
    Unknown = 0,
    SleepingD3 = 1,
    AwakeD0Idle = 2,
    AwakeD0Active = 3,
    DisplayRequired = 4,
}

public enum GpuPreferenceMode
{
    LetWindowsDecide = 0,
    PowerSavingIntegrated = 1,
    HighPerformanceDiscrete = 2,
}

public enum CapabilityState
{
    Unknown = 0,
    SupportedVerified = 1,
    SupportedUnverified = 2,
    ReadOnly = 3,
    Unavailable = 4,
    DisabledBySafetyPolicy = 5,
    RestrictedByPowerSource = 6,
    ConflictingSoftwareDetected = 7,
    RequiresUserApproval = 8,
}

public enum MeasurementQuality
{
    Unknown = 0,
    Measured = 1,
    FirmwareReported = 2,
    OperatingSystemReported = 3,
    Estimated = 4,
    Inferred = 5,
    Stale = 6,
}

public enum MeasurementStatus
{
    Unavailable = 0,
    Available = 1,
    Stale = 2,
    Error = 3,
    NotApplicable = 4,
}

public enum GovernorState
{
    Initializing = 0,
    ReadOnly = 1,
    Eco = 2,
    Portable = 3,
    Balanced = 4,
    Performance = 6,
    PowerConstrained = 7,
    Recovery = 8,
    Suspended = 9,
}

public enum WindowsPowerModeOverlay
{
    Balanced = 0,
    BestPowerEfficiency = 1,
    BestPerformance = 2,
}

public enum PowerControlStrategy
{
    /// <summary>Create and activate a separate duplicated "Power Tray" power scheme (default — never edits original).</summary>
    DuplicatedScheme = 0,

    /// <summary>Use Windows 11 built-in Balanced power plan + AC/DC Power Mode overlays.</summary>
    BalancedWithOverlay = 1,
}

public readonly record struct WindowsPercent
{
    public byte Value { get; }

    public WindowsPercent(int value)
    {
        if (value is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "WindowsPercent must be within 0..100.");
        }

        Value = (byte)value;
    }

    public static bool TryCreate(int value, out WindowsPercent result)
    {
        if (value is < 0 or > 100)
        {
            result = default;
            return false;
        }

        result = new WindowsPercent(value);
        return true;
    }

    /// <summary>Converts to Intel hardware EPP scale (0..255) strictly for display/transparency.</summary>
    public byte ToHardwareEppApprox() => (byte)((Value * 255) / 100);

    public override string ToString() => $"{Value}%";
}

public sealed record Measurement<T>(
    T? Value,
    string Source,
    DateTimeOffset TimestampUtc,
    MeasurementQuality Quality,
    MeasurementStatus Status,
    string Unit = "")
{
    public static Measurement<T> Unavailable(string source, string unit = "", DateTimeOffset? timestampUtc = null) =>
        new(default, source, timestampUtc ?? DateTimeOffset.UtcNow, MeasurementQuality.Unknown, MeasurementStatus.Unavailable, unit);

    public static Measurement<T> Ok(T value, string source, MeasurementQuality quality, string unit = "", DateTimeOffset? timestampUtc = null) =>
        new(value, source, timestampUtc ?? DateTimeOffset.UtcNow, quality, MeasurementStatus.Available, unit);

    public bool IsAvailable => Status == MeasurementStatus.Available;

    public bool IsFresh(DateTimeOffset nowUtc, TimeSpan maxAge) =>
        Status == MeasurementStatus.Available &&
        (nowUtc - TimestampUtc) <= maxAge &&
        (nowUtc - TimestampUtc) >= TimeSpan.FromSeconds(-5);
}

public static class WindowsPowerGuids
{
    public static readonly Guid BalancedScheme = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid PowerModeOverlayBalanced = Guid.Empty;
    public static readonly Guid PowerModeOverlayBestEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid PowerModeOverlayBestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid ProcThrottleMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    public static readonly Guid ProcThrottleMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    public static readonly Guid PerfBoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    public static readonly Guid PerfBoostPolicy = new("45bcc044-d885-43e2-8605-ee0ec6e96b59");
    public static readonly Guid PerfEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    public static readonly Guid PerfEppClass1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");

    public static readonly Guid SubPciExpress = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    public static readonly Guid PcieAspm = new("ee12f906-d277-404b-b6da-e5fa1a576df5");
}
