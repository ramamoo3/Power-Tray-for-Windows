namespace PowerTray.Core;

/// <summary>
/// Safe Level 1 operating policy definition.
/// Intentionally contains NO voltage, undervolt, overclock, MSR, fan curve,
/// or unverified CPU/GPU wattage fields.
/// </summary>
public sealed record ProfilePolicy(
    ProfileId Id,
    string DisplayName,
    string Summary,
    WindowsPercent EppPercent,
    WindowsPercent EppClass1Percent,
    CpuBoostMode BoostMode,
    WindowsPercent BoostPolicyPercent,
    WindowsPercent MinProcessorPercent,
    WindowsPercent MaxProcessorPercent,
    PcieAspmMode PcieAspm,
    WindowsPowerModeOverlay OverlayMode,
    int? PreferredRefreshHz,
    bool PreferIntegratedGpu,
    bool AllowOnBattery,
    bool AllowOnLimitedExternal);

public static class ProfileCatalog
{
    public const string ManagedSchemeName = "Power Tray";
    public const string ManagedSchemeDescription = "Safe, reversible Windows power plan created by Power Tray. Original schemes remain untouched.";

    public static readonly IReadOnlyDictionary<ProfileId, ProfilePolicy> DefaultPolicies =
        new Dictionary<ProfileId, ProfilePolicy>
        {
            [ProfileId.Eco] = new(
                Id: ProfileId.Eco,
                DisplayName: "Eco",
                Summary: "Maximum battery endurance and minimal heat. Disables aggressive boosting and keeps GPU sleep friendly.",
                EppPercent: new WindowsPercent(85),
                EppClass1Percent: new WindowsPercent(85),
                BoostMode: CpuBoostMode.Disabled,
                BoostPolicyPercent: new WindowsPercent(0),
                MinProcessorPercent: new WindowsPercent(5),
                MaxProcessorPercent: new WindowsPercent(100),
                PcieAspm: PcieAspmMode.MaximumPowerSavings,
                OverlayMode: WindowsPowerModeOverlay.BestPowerEfficiency,
                PreferredRefreshHz: 60,
                PreferIntegratedGpu: true,
                AllowOnBattery: true,
                AllowOnLimitedExternal: true),

            [ProfileId.Portable] = new(
                Id: ProfileId.Portable,
                DisplayName: "Portable",
                Summary: "Flagship 100W USB-C productivity mode. Responsive browsing and coding agents with efficient boosting and cool chassis.",
                EppPercent: new WindowsPercent(60),
                EppClass1Percent: new WindowsPercent(65),
                BoostMode: CpuBoostMode.EfficientEnabled,
                BoostPolicyPercent: new WindowsPercent(35),
                MinProcessorPercent: new WindowsPercent(5),
                MaxProcessorPercent: new WindowsPercent(100),
                PcieAspm: PcieAspmMode.MaximumPowerSavings,
                OverlayMode: WindowsPowerModeOverlay.BestPowerEfficiency,
                PreferredRefreshHz: 60,
                PreferIntegratedGpu: true,
                AllowOnBattery: true,
                AllowOnLimitedExternal: true),

            [ProfileId.Balanced] = new(
                Id: ProfileId.Balanced,
                DisplayName: "Balanced",
                Summary: "Quiet, snappy everyday productivity when full power is connected.",
                EppPercent: new WindowsPercent(35),
                EppClass1Percent: new WindowsPercent(40),
                BoostMode: CpuBoostMode.EfficientEnabled,
                BoostPolicyPercent: new WindowsPercent(60),
                MinProcessorPercent: new WindowsPercent(5),
                MaxProcessorPercent: new WindowsPercent(100),
                PcieAspm: PcieAspmMode.ModeratePowerSavings,
                OverlayMode: WindowsPowerModeOverlay.Balanced,
                PreferredRefreshHz: null,
                PreferIntegratedGpu: false,
                AllowOnBattery: true,
                AllowOnLimitedExternal: true),

            [ProfileId.Compute] = new(
                Id: ProfileId.Compute,
                DisplayName: "Compute",
                Summary: "Local LLM inference and heavy compute. Allows full CPU/GPU responsiveness via OEM controls without overclocking.",
                EppPercent: new WindowsPercent(15),
                EppClass1Percent: new WindowsPercent(20),
                BoostMode: CpuBoostMode.Enabled,
                BoostPolicyPercent: new WindowsPercent(85),
                MinProcessorPercent: new WindowsPercent(5),
                MaxProcessorPercent: new WindowsPercent(100),
                PcieAspm: PcieAspmMode.Off,
                OverlayMode: WindowsPowerModeOverlay.Balanced,
                PreferredRefreshHz: null,
                PreferIntegratedGpu: false,
                AllowOnBattery: false,
                AllowOnLimitedExternal: false),

            [ProfileId.Performance] = new(
                Id: ProfileId.Performance,
                DisplayName: "Performance",
                Summary: "Unrestricted OEM performance policy for rendering or gaming on your full-power AC adapter. Zero overclocking.",
                EppPercent: new WindowsPercent(0),
                EppClass1Percent: new WindowsPercent(0),
                BoostMode: CpuBoostMode.Aggressive,
                BoostPolicyPercent: new WindowsPercent(100),
                MinProcessorPercent: new WindowsPercent(5),
                MaxProcessorPercent: new WindowsPercent(100),
                PcieAspm: PcieAspmMode.Off,
                OverlayMode: WindowsPowerModeOverlay.BestPerformance,
                PreferredRefreshHz: null,
                PreferIntegratedGpu: false,
                AllowOnBattery: false,
                AllowOnLimitedExternal: false),
        };

    public static ProfilePolicy Get(ProfileId id) => DefaultPolicies[id];

    /// <summary>
    /// Resolves the battery (DC) side policy written into the Power Tray scheme so AC-only or
    /// higher-power profiles never bleed aggressive settings onto battery power if unplugged.
    /// - Compute / Performance (!AllowOnBattery) ALWAYS keep Eco on DC.
    /// - Balanced applied while on AC keeps Portable on DC (cool, efficient unplug transition).
    /// - Explicit Eco / Portable / Balanced selected while on battery writes that profile to DC.
    /// </summary>
    public static ProfilePolicy ResolveDcPolicy(ProfilePolicy acPolicy, bool isOnBattery)
    {
        if (!acPolicy.AllowOnBattery)
        {
            return DefaultPolicies[ProfileId.Eco];
        }

        if (!isOnBattery && acPolicy.Id == ProfileId.Balanced)
        {
            return DefaultPolicies[ProfileId.Portable];
        }

        return acPolicy;
    }

    public static ProfileId? TryParse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "eco" => ProfileId.Eco,
            "portable" => ProfileId.Portable,
            "balanced" => ProfileId.Balanced,
            "compute" => ProfileId.Compute,
            "performance" or "perf" => ProfileId.Performance,
            _ => null,
        };
    }

    /// <summary>
    /// Returns a conservative constrained copy of a profile (used when sustained battery drain occurs on limited AC).
    /// </summary>
    public static ProfilePolicy ApplyDrainConstraint(ProfilePolicy basePolicy, int step)
    {
        if (step <= 0)
        {
            return basePolicy;
        }

        int newEpp = Math.Min(100, basePolicy.EppPercent.Value + (step * 15));
        int newEpp1 = Math.Min(100, basePolicy.EppClass1Percent.Value + (step * 15));
        // Never relax boost when applying a drain constraint (e.g., Eco is already Disabled).
        CpuBoostMode boost = (basePolicy.BoostMode == CpuBoostMode.Disabled || step >= 2)
            ? CpuBoostMode.Disabled
            : CpuBoostMode.EfficientEnabled;
        int newBoostPol = boost == CpuBoostMode.Disabled
            ? 0
            : Math.Max(0, basePolicy.BoostPolicyPercent.Value - (step * 20));
        PcieAspmMode aspm = PcieAspmMode.MaximumPowerSavings;
        WindowsPowerModeOverlay overlay = WindowsPowerModeOverlay.BestPowerEfficiency;

        return basePolicy with
        {
            EppPercent = new WindowsPercent(newEpp),
            EppClass1Percent = new WindowsPercent(newEpp1),
            BoostMode = boost,
            BoostPolicyPercent = new WindowsPercent(newBoostPol),
            PcieAspm = aspm,
            OverlayMode = overlay,
            PreferredRefreshHz = basePolicy.PreferredRefreshHz ?? 60,
        };
    }
}
