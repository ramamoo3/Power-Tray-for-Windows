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
                Summary: "Battery and low-power USB-C productivity. CPU boost disabled.",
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
                Summary: "100 W USB-C productivity. Starts at 35% boost policy and adjusts to sustained battery flow.",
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

            [ProfileId.Performance] = new(
                Id: ProfileId.Performance,
                DisplayName: "Performance",
                Summary: "100% Windows boost policy for AI, rendering and gaming on full OEM power.",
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
    /// - Performance (!AllowOnBattery) always keeps Eco on DC.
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
            "compute" => ProfileId.Performance, // Legacy command line alias.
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

        // Never increase boost or lower EPP for a policy that is already more restrictive.
        var (epp, policy) = step switch
        {
            1 => (65, 30),
            2 => (70, 25),
            3 => (80, 15),
            _ => (90, 0),
        };
        int newEpp = Math.Max(basePolicy.EppPercent.Value, epp);
        int newEpp1 = Math.Max(basePolicy.EppClass1Percent.Value, epp + 5);
        int newBoostPol = basePolicy.BoostMode == CpuBoostMode.Disabled
            ? 0 : Math.Min(policy, basePolicy.BoostPolicyPercent.Value);
        CpuBoostMode boost = newBoostPol == 0 ? CpuBoostMode.Disabled : CpuBoostMode.EfficientEnabled;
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
