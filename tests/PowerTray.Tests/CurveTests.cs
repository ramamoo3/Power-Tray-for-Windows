using PowerTray.Core;
using PowerTray.Platform;
using PowerTray.Safety;

namespace PowerTray.Tests;

internal static partial class Program
{
    private static void TestCurveMath()
    {
        var curves = FanCurves.Default;
        Assert(curves.TargetRpm(1, 5) == 2000 && curves.TargetRpm(81, 77) == 5000, "Endpoints must be held.");
        Assert(curves.TargetRpm(55, 35) == 2400 && curves.TargetRpm(40, 50) == 2400, "Exact knots must match.");
        Assert(curves.TargetRpm(56, 35) == 2500 && curves.TargetRpm(45, 59) == 3100, "Round up to supported steps.");
        Assert(curves.TargetRpm(65, 69) == 4000 && curves.TargetRpm(73, 60) == 4000, "Take the higher demand.");
        Assert(curves.TargetRpm(82, 60) == null && curves.TargetRpm(42, 78) == null &&
            curves.TargetRpm(null, 40) == null && curves.TargetRpm(55, 0) == null, "Invalid or hot readings cannot drive a target.");
        for (int c = 1; c < 82; c++)
        for (int g = 1; g < 78; g++)
        {
            int? rpm = curves.TargetRpm(c, g);
            Assert(rpm is >= 2000 and <= 5000 && rpm % 100 == 0 &&
                (c == 1 || rpm >= curves.TargetRpm(c - 1, g)) && (g == 1 || rpm >= curves.TargetRpm(c, g - 1)),
                "Demand dropped or left supported range.");
        }
    }

    private static void TestCurveConfig()
    {
        var defaults = FanCurves.Default;
        var custom = defaults with { Cpu = defaults.Cpu.SetItem(1, new(54, 2700)), Gpu = defaults.Gpu.SetItem(2, new(58, 3300)) };
        foreach (var bad in new[] {
            custom with { Cpu = default }, custom with { Gpu = [] },
            custom with { Cpu = custom.Cpu.SetItem(1, new(40, 2200)) },
            custom with { Cpu = custom.Cpu.SetItem(1, new(54, 3500)) },
            custom with { Gpu = custom.Gpu.SetItem(2, new(55, 2850)) },
            custom with { Gpu = custom.Gpu.SetItem(4, new(78, 5100)) } })
        {
            Assert(bad.ValidationError() != null && bad.TargetRpm(50, 55) == null &&
                new AppConfig { CoolingCurves = bad }.SanitizeAndValidate().CoolingCurves == defaults,
                "Malformed curve must never drive the fans.");
        }
        string dir = NewTempDir();
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            store.Save(new AppConfig { CoolingCurves = custom });
            var (config, warning) = store.Load();
            Assert(warning == null && config.CoolingCurves.TargetRpm(54, 35) == 2700 &&
                config.CoolingCurves.TargetRpm(42, 58) == 3300 && !config.AllowAuditedOemHidControls,
                "Saved points must round trip independently of control permissions.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class CurveRig : IDisposable
    {
        private readonly string _dir = NewTempDir();
        public readonly ScriptedOemBackend Oem = new();
        public readonly MockMonotonicClock Mono = new();
        public readonly MockClock Clock = new();
        public readonly FanControlCoordinator Controller;
        public readonly RecoveryJournal Journal;
        public readonly SafeCoreContext Ctx = ValidLevel1Ctx() with {
            AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true,
            FirmwareTempsFresh = true, IsExplicitUserAction = true };
        public bool Enabled = true;
        public FanControlStatus Status => Controller.GetStatus();

        public CurveRig()
        {
            Journal = new RecoveryJournal(Path.Combine(_dir, "journal.json"));
            var exec = new SafeExecutor(new SafeCore(), Journal, new MockPowerBackend(), new MockDisplayBackend(),
                new MockGpuPreferenceStore(), new MockSystemInfoReader(), Oem);
            Controller = new FanControlCoordinator(exec, new OemThermalWatchdog(Mono), Clock, Mono);
            Assert(Controller.StartCurve(FanCurves.Default, Ctx, 55, 42, Mono.ElapsedSeconds, () => Enabled).Succeeded &&
                Status.CurveActive && Status.ConfirmedRpm == 2400, "Curve must engage with a verified initial target.");
        }

        public OperationResult? Poll(int? cpu, int? gpu, double after = 2, bool modesOk = true, int? setpoint = null,
            bool conflict = false, Func<SafeCoreContext>? context = null, double age = 0)
        {
            Mono.AdvanceSeconds(after);
            return Controller.UpdateCurve(cpu, gpu, Mono.ElapsedSeconds - age, modesOk, setpoint ?? Status.ConfirmedRpm,
                conflict, context ?? (() => Ctx));
        }

        public void CheckAuto()
        {
            Assert(!Status.CurveActive && Status.State == FanControlState.AutoConfirmed && Oem.FanMode == "Auto" &&
                !Journal.ReadDetailed().Data.HasFanSafetyObligation, "Both zones must return to Auto and end the curve.");
            int count = Oem.ManualWrites;
            Poll(70, 70);
            Assert(count == Oem.ManualWrites, "A new sample cannot restart a released curve.");
        }

        public void Dispose() => Directory.Delete(_dir, true);
    }

    private static void TestCurveTiming()
    {
        using var rig = new CurveRig();
        rig.Poll(55, 42);
        rig.Poll(40, 69);
        Assert(rig.Status.ConfirmedRpm == 4000 && rig.Oem.CurveWrites == 1, "GPU load should increase both fans.");
        rig.Poll(80, 45, after: 1);
        Assert(rig.Oem.CurveWrites == 1, "Rate limit automatic writes.");
        rig.Poll(80, 45, after: 1);
        Assert(rig.Status.ConfirmedRpm == 5000, "CPU demand must win promptly.");
        rig.Poll(45, 45);
        rig.Poll(45, 45);
        rig.Poll(80, 45);
        for (int i = 0; i < 3; i++) rig.Poll(40, 35);
        Assert(rig.Oem.CurveWrites == 2, "A spike must reset the downshift delay.");
        rig.Poll(40, 35);
        Assert(rig.Status.ConfirmedRpm == 4700 && rig.Journal.ReadDetailed().Data.RequestedManualFanRpm == 4700,
            "A sustained drop must ease speed down by at most 300 RPM per write.");
        double t = rig.Mono.ElapsedSeconds;
        Assert(rig.Controller.RequestManualRpm(2600, rig.Ctx, 40, t, 35, t, true).Succeeded, "Fixed override failed.");
        rig.Poll(70, 70);
        Assert(!rig.Status.CurveActive && rig.Status.ConfirmedRpm == 2600, "Fixed mode must supersede the curve.");
    }

    private static void TestCurveFaults()
    {
        foreach (var fault in new Action<CurveRig>[] {
            r => r.Poll(null, 42), r => r.Poll(55, null), r => r.Poll(82, 40), r => r.Poll(41, 78),
            r => r.Poll(55, 42, age: 3), r => r.Poll(55, 42, modesOk: false),
            r => r.Poll(55, 42, setpoint: 2600), r => r.Poll(55, 42, conflict: true),
            r => r.Controller.HandleSuspend(), r => r.Controller.RequestAutoRevert("User selected Auto"),
            r => r.Controller.ApplySafePerfPreset(RazerSafePerfPreset.Silent, r.Ctx) })
        {
            using var rig = new CurveRig();
            fault(rig);
            rig.CheckAuto();
        }
        using var external = new CurveRig();
        external.Oem.FanMode = "Auto";
        Assert(external.Controller.HandleExternalAutoOverride("OEM Auto"), "Should yield on verified external Auto.");
        external.CheckAuto();
        Assert(external.Oem.AutoWrites == 0, "External Auto must not provoke a competing write.");
    }

    private static void TestCurveCancellation()
    {
        using var queued = new CurveRig();
        long before = queued.Controller.ReleaseGeneration;
        queued.Controller.EvaluateTelemetryTick(null, null, 82, 0, 45, 0, true, queued.Clock.UtcNow);
        var late = queued.Controller.StartCurve(FanCurves.Default, queued.Ctx, 55, 45, 0,
            () => before == queued.Controller.ReleaseGeneration);
        Assert(!late.Succeeded && queued.Oem.ManualWrites == 1, "A queued Start must expire when the watchdog releases control.");
        queued.CheckAuto();

        using var revoked = new CurveRig();
        revoked.Enabled = false;
        revoked.Poll(65, 55);
        revoked.CheckAuto();

        using var blocked = new CurveRig();
        blocked.Mono.AdvanceSeconds(6);
        double t = blocked.Mono.ElapsedSeconds;
        blocked.Controller.EvaluateTelemetryTick(null, null, 55, t, 42, t, true, blocked.Clock.UtcNow);
        blocked.CheckAuto();

        using var stale = new CurveRig();
        stale.Poll(75, 45, context: () => { stale.Mono.AdvanceSeconds(3); return stale.Ctx; });
        stale.CheckAuto();
        Assert(stale.Oem.CurveWrites == 0, "A delayed context cannot authorize an old sample.");

        using var denied = new CurveRig();
        denied.Poll(75, 45, context: () => denied.Ctx with { TelemetryFresh = false });
        denied.CheckAuto();

        using var race = new CurveRig();
        race.Poll(75, 45, context: () => { race.Controller.RequestAutoRevert("Safety override"); return race.Ctx; });
        race.CheckAuto();
        Assert(race.Oem.CurveWrites == 0, "A superseded tick must never resume manual control.");
    }

    private static void TestCurveRecovery()
    {
        using var rig = new CurveRig();
        rig.Oem.FailManual = true;
        rig.Oem.AutoFailRemaining = 1;
        rig.Poll(75, 45);
        Assert(rig.Status.State == FanControlState.RecoveryPending && !rig.Status.CurveActive &&
            rig.Journal.ReadDetailed().Data.HasFanSafetyObligation, "Retain recovery when rollback fails.");
        rig.Mono.AdvanceSeconds(1.1);
        rig.Controller.EvaluateTelemetryTick(null, null, null, null, null, null, true, rig.Clock.UtcNow);
        rig.CheckAuto();
    }

    private static void TestCurveProtocol()
    {
        var ec = new FakeRazerHidExchange();
        Assert(RazerBlade16FanTransaction.SetFanManualRpm(ec, 2400).Succeeded, "Failed to prepare manual mode.");
        int writes = ec.WriteCalls;
        Assert(RazerBlade16FanTransaction.SetFanManualRpm(ec, 3100, 2400).Succeeded && ec.WriteCalls == writes + 2,
            "Only two target writes are needed for a confirmed curve update.");
        writes = ec.WriteCalls;
        Assert(!RazerBlade16FanTransaction.SetFanManualRpm(ec, 4200, 2400).Succeeded && ec.WriteCalls == writes,
            "A different target signals loss of ownership.");
        ec.Zone2Fan = "Auto";
        Assert(!RazerBlade16FanTransaction.SetFanManualRpm(ec, 4000, 3100).Succeeded && ec.WriteCalls == writes,
            "Do not force a zone that has returned to OEM Auto back into manual mode.");
    }
}
