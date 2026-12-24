using PowerTray.Core;
using PowerTray.Governor;
using PowerTray.Platform;
using PowerTray.Safety;

namespace PowerTray.Tests;

internal static partial class Program
{
    private static void RegisterReliabilityTests()
    {
        var cfg = new AppConfig { AdaptiveEnabled = true, AccessLevel = AccessLevel.Level1WindowsSafe };
        Run("100 W startup suppresses false charging in labels, history and governor", () =>
        {
            var s = Supply(0, 100, 43442);
            var h = new TelemetryHistoryBuffer();
            h.Add(s);
            var d = new AdaptiveGovernor().Evaluate(s, cfg, true, false);
            var pp = PowerPresentationBuilder.Build(s, cfg, d, s.CapturedAtUtc, null, true);
            Assert(pp.FlowDirection == BatteryFlowDirection.Uncertain && pp.SignedBatteryWatts == null &&
                h.GetSamples().Single().SignedBatteryWatts == null, "Unconfirmed charging escaped");
            var negative = Supply(0,100,-51049);
            Assert((negative.Battery with { AwaitingAcDirection = true }).DirectionUncertain,
                "A negative first reading may also have the wrong sign.");
            Assert(!d.TargetVerified && d.EffectivePolicy.BoostPolicyPercent.Value == 35, "Default Portable");
        });
        Run("100 W repeated bursts, stuck meter and critical reserve receive protection", () =>
        {
            foreach (var (rate, period, loss, critical, min) in new[] {
                (-36000,3,0,false,4), (-18000,3,0,false,3), (0,1,15,false,4), (-1800,1,0,true,4) })
            {
                var g = new AdaptiveGovernor();
                GovernorDecision d = null!;
                for (int i = 0; i <= 36; i++)
                {
                    var s = Supply(i*5,100, period == 1 || i%period == 1 ? rate : 0);
                    var b = s.Battery with { IsCritical = critical, CurrentCapacityMwh =
                        Measurement<uint>.Ok((uint)(60000 - loss*i), "sim", MeasurementQuality.Measured, "mWh", s.CapturedAtUtc) };
                    d = g.Evaluate(s with { Battery = b }, cfg, true, false);
                    if (d.ShouldApply) g.MarkApplied(d.TargetProfile,d.DrainConstraintStep,d.TimestampUtc,cfg.PowerStrategy);
                }
                Assert(d.DrainConstraintStep >= min, $"Rate {rate} remained at step {d.DrainConstraintStep}");
                if (min == 4) Assert(d.SupplyWarning != null, "Persistent deficit needs a supply warning");
            }
        });
        Run("100 W one spike never triggers protection and bursts recover after real neutrality", () =>
        {
            foreach (bool recurring in new[] {false, true})
            {
                var g = new AdaptiveGovernor();
                int peak = 0, step = 0;
                for (int i = 0; i <= 60; i++)
                {
                    bool spike = recurring ? i < 24 && i%3 == 1 : i == 9;
                    var d = g.Evaluate(Supply(i*5,100,spike ? -36000 : 0),cfg,true,false);
                    peak = Math.Max(peak, step = d.DrainConstraintStep);
                }
                Assert(step == 0 && peak == (recurring ? 4 : 0), $"Unexpected peak {peak}, end {step}");
            }
        });
        Run("100 W burst protection survives active, background and idle polling at each phase", () =>
        {
            foreach (var cadence in new[] {3,5,15})
            foreach (var phase in new[] {0,1,2})
            foreach (var watts in new[] {18,36,0})
            {
                var g = new AdaptiveGovernor();
                for (int i = 0; i <= 36; i++)
                {
                    int rate = watts == 0 ? (i == 5 ? -55000 : 0) : (i%3 == phase ? -1000*watts : 0);
                    var d = g.Evaluate(Supply(i*cadence,100,rate),cfg,true,false);
                    int expected = watts == 0 ? 0 : watts == 18 ? 3 : 4;
                    if (watts == 0 || i*cadence >= Math.Max(105, 12*cadence))
                        Assert(d.DrainConstraintStep == expected, $"Cadence {cadence}s phase {phase} rate {watts} step {d.DrainConstraintStep}");
                    if (d.ShouldApply) g.MarkApplied(d.TargetProfile,d.DrainConstraintStep,d.TimestampUtc,cfg.PowerStrategy);
                }
            }
        });
        Run("100 W repeated status notifications and unknown EC retain the discharge window", () =>
        {
            var g = new AdaptiveGovernor();
            for (int i = 0; i <= 20; i++)
            {
                var s = Supply(i*5,100,-12000,i/3);
                if (i == 9) s = s with { ThermalOverride = ThermalFanSnapshot.Empty() };
                var d = g.Evaluate(s,cfg,true,false);
                if (i >= 3) Assert(d.DrainConstraintStep == 4, $"Protection cleared on tick {i}");
            }
        });
        Run("A saved OEM hint cannot confirm Performance while EC data is missing", () =>
        {
            var g = new AdaptiveGovernor();
            var pin = new AppConfig { ManualPinnedProfile = ProfileId.Performance, AccessLevel = AccessLevel.Level1WindowsSafe,
                DeclaredExternalAdapter = UserDeclaredAdapter.Oem330W };
            var s = Supply(0,100,-12000) with { ThermalOverride = ThermalFanSnapshot.Empty() };
            var d = g.Evaluate(s,pin,true,false);
            Assert(d.TargetProfile == ProfileId.Portable && d.ClassifiedSource == PowerSourceKind.ExternalPowerUnknown,
                "Missing charger upgraded a hint");
            Assert(g.Evaluate(Supply(5,330,0),pin,true,false).TargetProfile == ProfileId.Performance, "Confirmed OEM blocked");
        });
        Run("A denied 100 W switch is pending until acknowledged", () =>
        {
            var g = new AdaptiveGovernor();
            g.MarkApplied(ProfileId.Balanced,0,DateTimeOffset.UnixEpoch,cfg.PowerStrategy);
            g.Evaluate(Supply(5,100,0),cfg,true,false);
            var d = g.Evaluate(Supply(10,100,0),cfg,true,false);
            Assert(!d.TargetVerified && d.VerifiedProfile == ProfileId.Balanced && !d.Headline.Contains("active"), "Premature confirmation");
            g.MarkApplied(ProfileId.Portable,0,d.TimestampUtc,cfg.PowerStrategy);
            Assert(g.Evaluate(Supply(15,100,0),cfg,true,false).TargetVerified, "Read-back acknowledgment missing");
        });
        Run("Interrupted active plan, rollback failure, durable recovery and unsupported policy", () =>
        {
            string dir = NewTempDir();
            try
            {
                var journal = new RecoveryJournal(Path.Combine(dir,"journal.json"));
                var power = new MockPowerBackend();
                var exec = new SafeExecutor(new SafeCore(),journal,power,new MockDisplayBackend(),
                    new MockGpuPreferenceStore(),new MockSystemInfoReader());
                OperationResult Apply(ProfileId id) => exec.ApplyProfile(ProfileCatalog.Get(id),
                    PowerControlStrategy.DuplicatedScheme,ValidLevel1Ctx(),false);
                Assert(Apply(ProfileId.Portable).WasVerifiedByReadBack, "Initial Portable");
                var before = power.ReadActiveSchemeSettings();
                power.PartialPolicyFailures = 1;
                var failure = Apply(ProfileId.Eco);
                Assert(!failure.Succeeded && failure.RolledBack && power.ReadActiveSchemeSettings() == before &&
                    !journal.Load().PendingScheme, "Exact rollback failed");
                power.PartialPolicyFailures = 2;
                failure = Apply(ProfileId.Eco);
                Assert(!failure.RolledBack && journal.Load().PendingPlanBackup != null && journal.Load().PendingScheme &&
                    !Apply(ProfileId.Eco).Succeeded, "Recovery lost or overwritten");
                Assert(exec.RestoreAll().All(r => r.Succeeded) && !journal.Load().PendingScheme &&
                    power.ReadSchemeSettings(power.ManagedSchemeGuid) == before, "Durable repair failed");
                power.OmitBoostPolicy = true;
                int writes = power.WriteCount;
                Assert(!Apply(ProfileId.Portable).Succeeded && power.WriteCount == writes, "Blind write");
            }
            finally { Directory.Delete(dir,true); }
        });
    }
}
