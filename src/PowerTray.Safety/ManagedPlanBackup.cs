using PowerTray.Core;

namespace PowerTray.Safety;

// Store the exact settings we write, including both CPU classes (when present) and both power sources.
// Plain values round-trip in the existing JSON recovery journal.
public sealed record PlanValues(byte Epp, byte? Epp1, CpuBoostMode Boost, byte BoostPolicy,
    byte Minimum, byte Maximum, PcieAspmMode Aspm)
{
    public ProfilePolicy AsPolicy() => ProfileCatalog.Get(ProfileId.Portable) with
    {
        EppPercent = new WindowsPercent(Epp), EppClass1Percent = new WindowsPercent(Epp1 ?? Epp),
        BoostMode = Boost, BoostPolicyPercent = new WindowsPercent(BoostPolicy),
        MinProcessorPercent = new WindowsPercent(Minimum), MaxProcessorPercent = new WindowsPercent(Maximum),
        PcieAspm = Aspm
    };

    public bool Valid => Epp <= 100 && (!Epp1.HasValue || Epp1.Value <= 100) && BoostPolicy <= 100 && Minimum <= Maximum &&
        Maximum <= 100 && Enum.IsDefined(Boost) && Enum.IsDefined(Aspm);
}

public sealed record ManagedPlanBackup(Guid Scheme, PlanValues Ac, PlanValues Dc)
{
    public static ManagedPlanBackup? Capture(PowerPlanSettingsSnapshot? s)
    {
        if (s is null || s.AcEpp is not { } ae || s.DcEpp is not { } de ||
            s.AcBoostMode is not { } ab || s.DcBoostMode is not { } db ||
            s.AcBoostPolicy is not { } ap || s.DcBoostPolicy is not { } dp ||
            s.AcMinProcessor is not { } amin || s.DcMinProcessor is not { } dmin ||
            s.AcMaxProcessor is not { } amax || s.DcMaxProcessor is not { } dmax ||
            s.AcPcieAspm is not { } aa || s.DcPcieAspm is not { } da) return null;
        bool hasEpp1 = s.AcEppClass1.HasValue && s.DcEppClass1.HasValue;
        bool noEpp1 = !s.AcEppClass1.HasValue && !s.DcEppClass1.HasValue;
        if (!hasEpp1 && !noEpp1) return null;
        return new(s.SchemeGuid,
            new(ae.Value, s.AcEppClass1?.Value, ab, ap.Value, amin.Value, amax.Value, aa),
            new(de.Value, s.DcEppClass1?.Value, db, dp.Value, dmin.Value, dmax.Value, da));
    }
}
