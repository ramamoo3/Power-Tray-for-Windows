using System.Text.Json;
using PowerTray.Core;
using PowerTray.Governor;

namespace PowerTray.Tests;

internal static partial class Program
{
    private static TelemetrySnapshot Supply(int seconds, int watts, long? rate, long generation = 0)
    {
        var at = DateTimeOffset.UnixEpoch.AddSeconds(seconds);
        var thermal = ThermalFanSnapshot.Empty() with
        {
            EcChargerWatts = Measurement<int>.Ok(watts, "EC", MeasurementQuality.FirmwareReported, "W", at),
            EcChargerKind = watts == 330 ? "main" : "usb-c"
        };
        return MakeSnapshot(at, true, rate) with { ThermalOverride = thermal, ConnectionGeneration = generation };
    }

    private static void RegisterAdaptivePowerTests()
    {
        RegisterReliabilityTests();
        Run("Four profiles and migration from legacy Compute names and numeric IDs", () =>
        {
            Assert(ProfileCatalog.DefaultPolicies.Count == 4 && Enum.GetValues<ProfileId>().Length == 4, "Profile count");
            foreach (string old in new[] { "\"Compute\"", "3", "\"compute\"", "\"Performance\"", "4" })
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>("{\"manualPinnedProfile\":" + old + "}", JsonDefaults.Options)!;
                Assert(cfg.ManualPinnedProfile == ProfileId.Performance, $"Legacy value {old}");
                Assert(JsonSerializer.Serialize(cfg.ManualPinnedProfile, JsonDefaults.Options) == "\"Performance\"", "Canonical save");
            }
            Assert(ProfileCatalog.TryParse("compute") == ProfileId.Performance, "CLI backward compatibility");
        });
        Run("Adaptive hot swaps 100 → 60 → 100 → 330 W without waiting on profile dwell", () =>
        {
            var gov = new AdaptiveGovernor();
            var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true };
            foreach (var (time, watts, target, boost) in new[]
            {
                (0,100,ProfileId.Portable,35), (3,60,ProfileId.Eco,0),
                (6,100,ProfileId.Portable,35), (9,330,ProfileId.Balanced,60)
            })
            {
                var d = gov.Evaluate(Supply(time, watts, -60000), cfg, true, false);
                Assert(d.TargetProfile == target && d.ShouldApply && d.EffectivePolicy.BoostPolicyPercent.Value == boost,
                    $"{watts} W: {d}");
                gov.MarkApplied(d.TargetProfile, d.DrainConstraintStep, d.TimestampUtc);
            }
            cfg.DeclaredExternalAdapter = UserDeclaredAdapter.UsbPdLower;
            Assert(gov.Evaluate(Supply(12, 330, 0), cfg, true, false).TargetProfile == ProfileId.Eco, "Declared lower supply");
        });
        Run("Pinned Performance uses 100%, falls back safely, and returns without inheriting USB limits", () =>
        {
            var gov = new AdaptiveGovernor();
            var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, ManualPinnedProfile = ProfileId.Performance };
            foreach (int watts in new[] { 330, 60, 100, 330 })
            {
                GovernorDecision d = null!;
                for (int t = 0; t <= 60; t += 3)
                    d = gov.Evaluate(Supply(t, watts, -14000), cfg, true, false);
                if (watts == 330)
                    Assert(d.TargetProfile == ProfileId.Performance && d.EffectivePolicy.BoostPolicyPercent.Value == 100 &&
                        d.DrainConstraintStep == 0 && d.EffectivePolicy.MaxProcessorPercent.Value == 100, "OEM policy");
                else Assert(d.TargetProfile == (watts == 60 ? ProfileId.Eco : ProfileId.Portable) &&
                        d.EffectivePolicy.BoostMode == CpuBoostMode.Disabled, "USB policy");
            }
        });
        Run("All five Portable bands, gradual tightening and neutral recovery", () =>
        {
            var gov = new AdaptiveGovernor();
            var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true };
            var levels = new List<int>();
            for (int t = 0; t <= 180; t += 3)
            {
                var d = gov.Evaluate(Supply(t, 100, t < 60 ? -6000 : t < 90 ? -14000 : 0), cfg, true, false);
                if (!d.ShouldApply) continue;
                levels.Add(d.EffectivePolicy.BoostPolicyPercent.Value);
                gov.MarkApplied(d.TargetProfile, d.DrainConstraintStep, d.TimestampUtc, cfg.PowerStrategy);
            }
            Assert(levels.SequenceEqual(new[] { 35,30,25,15,0,15,25,30,35 }), string.Join(",", levels));
        });
        Run("One severe spike, jitter and signed replenishment cannot masquerade as sustained drain", () =>
        {
            foreach (long[] rates in new[] { new long[] { -70000, 0, 0 }, new long[] { -1900, -1900, -1900 },
                new long[] { -9000, 10000, -9000 } })
            {
                var m = new DrainMonitor();
                for (int i = 0; i < rates.Length; i++)
                {
                    var s = Supply(10*i, 100, rates[i]);
                    Assert(m.RecordAndEvaluate(s.CapturedAtUtc, s.Battery, new AppConfig()).RecommendedConstraintStep == 0,
                        "Isolated burst or no sustained signed deficit");
                }
            }
        });
        Run("Missing flow and status noise hold the restriction until a measured disconnect", () =>
        {
            var g = new AdaptiveGovernor();
            var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true };
            for (int i = 0; i <= 30; i += 5) g.Evaluate(Supply(i,100,-14000), cfg, true, false);
            var missing = g.Evaluate(Supply(36,100,null), cfg, true, false);
            Assert(missing.DrainConstraintStep == 4, "Missing data must not restore boost");
            // Same-connection neutral status tick (same ConnectionGeneration = 0) cannot clear protection;
            // a new ConnectionGeneration (replug, gen = 2) or disconnect resets it cleanly (F15 / Probe 09).
            var next = g.Evaluate(Supply(38,100,0,0), cfg, true, false);
            Assert(next.DrainConstraintStep == 4, "One status event cannot clear protection.");
            g.Evaluate(MakeSnapshot(DateTimeOffset.UnixEpoch.AddSeconds(40), false, -20000), cfg, true, false);
            Assert(g.Evaluate(Supply(45,100,0,2), cfg, true, false).DrainConstraintStep == 0, "True disconnect resets it.");
        });
        Run("Battery trend is signed, time weighted, bounded to connection and skips unknown GPU states", () =>
        {
            var h = new TelemetryHistoryBuffer();
            void Add(int second, double? flow, bool? awake, long generation = 0) =>
                h.AddSample(new TelemetryHistorySample(DateTimeOffset.UnixEpoch.AddSeconds(second),
                    flow, null, null, null, awake, Generation: generation));
            Add(0, -4, false); Add(15, -4, true); Add(20, 4, null); Add(22, 0, true);
            var trend = h.RecentTrend();
            Assert(trend.GpuSeconds == 15 && trend.SleepPercent == 100 && trend.FlowSeconds == 22 &&
                Math.Abs(trend.NetWatts!.Value + 56.0/22) < 0.001, "Intervals are weighted, unknown residency excluded");
            Add(23,0,false,1);
            Assert(h.RecentTrend().NetWatts == null, "Generation boundary");
            Add(90,0,true,1);
            Assert(h.RecentTrend().SleepPercent == null, "No residency extrapolated across sleep");
        });
    }
}
