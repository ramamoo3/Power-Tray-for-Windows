using PowerTray.Core;
using PowerTray.Safety;
using PowerTray.Platform;
using PowerTray.Governor;

namespace PowerTray.Tests;

// All state lives in a short-lived fixture. No Windows backend or system settings are used.
internal static class AuditRegression
{
    public static void Run()
    {
        var dir = Directory.CreateTempSubdirectory("PowerTray-Audit-");
        try
        {
            var ctx = new SafeCoreContext(AccessLevel.Level1WindowsSafe, true, true, false, true, true, true, true, false, PowerSourceKind.OemFullPower, true, true, true);
            Rig NewRig() => new(Path.Combine(dir.FullName, Guid.NewGuid() + ".json"));
            {
                var req = RazerEcProtocol.BuildRequestReport(RazerReadOnlyCommand.GetPerfAndFanMode, [0, 2, 0, 0]);
                var resp = RazerEcProtocol.BuildRequestReport(RazerReadOnlyCommand.GetPerfAndFanMode, [0, 1, 0, 0]); resp[1] = 2;
                Require(!RazerEcProtocol.TryValidateResponse(req, resp, out _, out _));
                Require(!RazerEcProtocol.TryParsePerfAndFanMode(resp.AsSpan(9), 2, out _, out _));
                bool accepted = RazerEcProtocol.TryValidateResponse(req, resp, out _, out var body) &&
                    RazerEcProtocol.TryParsePerfAndFanMode(body, 2, out _, out var mode) && mode == "Auto";
                Check("T12-current", accepted, $"wrong zone accepted by verifying parser={accepted}");
            }
            {
                var s = new MockSystemInfoReader(); var b = new MockBatteryReader().Snapshot;
                string path = @"D:\Clients\ExampleCorp\PrivateTool.exe";
                string raw = System.Text.Json.JsonSerializer.Serialize(new { ExecutablePath = path });
                string safe = DiagnosticsRedactor.RedactText(raw);
                Require(!safe.Contains("ExampleCorp") && !safe.Contains("PrivateTool"));
                using var parsed = System.Text.Json.JsonDocument.Parse(safe);
                Require(new AppConfig { AdaptiveEnabled = true, ManualPinnedProfile = ProfileId.Eco }
                    .SanitizeAndValidate().ManualPinnedProfile is null);
                var inv = new SystemInventory(DateTimeOffset.UtcNow, s.Fingerprint, "win", "x64", "date", s.Topology, [], [], [], [], [], null, [],
                    [new GpuPreferenceEntry(path, "PrivateTool", GpuPreferenceMode.PowerSavingIntegrated, true, true)], b, false);
                string export = DiagnosticsRedactor.SerializeSafeDiagnosticsExport("local", AccessLevel.Level0Monitoring, inv, [], JournalReadStatus.Valid, [path], false, false, true, null, []);
                bool leaked = export.Contains("PrivateTool") || export.Contains("ExampleCorp");
                Check("T17-current", leaked, $"private executable or directory in new export={leaked}");
                var gpu = new GpuAdapterInfo("test", "", "", "", true, false, GpuPowerState.DisplayRequired, true, [], 0, 700);
                var activity = WorkloadActivityClassifier.Evaluate(["ollama", "ollama"], "chrome", [gpu]);
                Check("R01", activity.HasActiveAi, $"0% GPU use, 700 MB allocated on display GPU, two Ollama processes, active AI={activity.HasActiveAi}");
                var hidden = WorkloadActivityClassifier.Evaluate(["llama-server"], "chrome", [gpu with { PowerState = GpuPowerState.AwakeD0Idle, UtilizationPercent = null, DedicatedVramUsedMb = null }]);
                Check("R02", hidden.HasActiveAi || !hidden.Hints.Any(h => h.Contains("unconfirmed")), $"background D0 with no GPU counters and llama-server, AI detected={hidden.HasActiveAi}");
                var gov = new AdaptiveGovernor();
                var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true, DeclaredExternalAdapter = UserDeclaredAdapter.Oem330W };
                var snap = new TelemetrySnapshot(DateTimeOffset.UtcNow, b, Measurement<double>.Unavailable("mock"), [], null, PowerSourceKind.OemFullPower, false, false, false, false, null, []);
                var decision = gov.Evaluate(snap, cfg, true, false);
                Check("T09-current", decision.TargetProfile == ProfileId.Eco, $"post-CLI pin-cleared state, target={decision.TargetProfile}");
            }
            {
                var t = NewRig(); t.O.Z2Manual = false;
                var clock = new MockClock(); var mono = new MockMonotonicClock();
                var sys = new GatedFingerprint(t.Sys);
                var executor = new SafeExecutor(new SafeCore(), t.J, t.P, t.D, t.G, sys, t.O);
                var coord = new FanControlCoordinator(executor, new OemThermalWatchdog(mono), clock, mono);
                // Force a suspend during fingerprint capture, before the manual device operation.
                // The two fake device calls do not overlap. Auto finishes its device write first.
                var manual = Task.Run(() => coord.RequestManualRpm(3000, ctx, 50, 0, 50, 0, true));
                Require(sys.Started.Wait(5000));
                var auto = Task.Run(() => coord.HandleSuspend());
                Require(t.O.AutoDone.Wait(5000));
                sys.Resume.Set();
                Require(Task.WaitAll([manual, auto], 10000));
                bool pending = t.J.Load().HasFanSafetyObligation;
                Check("R03", t.O.Z2Manual || pending || coord.IsSupervisionActive || !auto.Result!.Succeeded || manual.Result.Succeeded,
                    $"Auto returned={auto.Result?.Succeeded}, manual caller success={manual.Result.Succeeded}, device manual={t.O.Z2Manual}, supervised={coord.IsSupervisionActive}, journal obligation={pending}, state={coord.GetStatus().State}");
            }
            {
                var t = NewRig(); t.O.Z2Manual = false;
                Require(t.E.SetRefreshRate(60, ctx).Succeeded);
                t.Sys.Fingerprint = t.Sys.Fingerprint with { OsBuild = t.Sys.Fingerprint.OsBuild + 1 };
                var a = t.E.SetOemBatteryChargeLimit(80, ctx);
                var r = t.E.RestoreAllDetailed();
                Check("R04", a.Succeeded || r.IsComplete || t.O.Limit != 100, $"build changed with unresolved display, new limit accepted={a.Succeeded}, restored={r.IsComplete}, limit={t.O.Limit}");
            }
            {
                var t = NewRig(); t.O.Z2Manual = false; t.O.Original = "Custom";
                var a = t.E.SetOemPerfPreset(RazerSafePerfPreset.Silent, ctx);
                var r = t.E.RestoreAllDetailed();
                Check("R05", a.Succeeded || !r.IsComplete, $"Custom baseline -> Silent accepted={a.Succeeded}, complete={r.IsComplete}, outcome={r.Resources.First().Outcome}");
            }
            {
                var t = NewRig(); t.O.Z2Manual = false;
                Require(t.J.TrySave(new() { HardwareFingerprint = t.Sys.Fingerprint, OriginalOemPerfMode = "Performance", PowerTrayModifiedOemFan = true, PowerTrayModifiedOemFanManual = true }, out _));
                var a = t.E.SetOemFanAuto(ctx with { PowerSource = PowerSourceKind.Battery });
                Check("R06", a.Succeeded && !t.J.Load().PowerTrayModifiedOemFan && t.O.LastPreset == RazerSafePerfPreset.Balanced,
                     $"original Performance, applied={t.O.LastPreset}, preset still tracked={t.J.Load().PowerTrayModifiedOemFan}");
            }
            {
                var t = NewRig();
                Require(t.E.SetRefreshRate(60, ctx).Succeeded);
                t.D.DeviceName = "PanelB"; t.D.CurrentHz = 120;
                var a = t.E.SetRefreshRate(60, ctx);
                var r = t.E.RestoreAllDetailed();
                t.D.DeviceName = @"\\.\DISPLAY1"; t.D.CurrentHz = 60;
                var rr = t.E.RestoreAllDetailed();
                Check("R07", a.Succeeded || r.IsComplete || !rr.IsComplete || t.J.Load().HasAnyUnresolvedObligation,
                   $"B accepted={a.Succeeded}, B restore={r.IsComplete}, A restore={rr.IsComplete}, pending for B={t.J.Load().HasAnyUnresolvedObligation}");
            }
            {
                var t = NewRig();
                var a = t.E.ApplyProfile(ProfileCatalog.Get(ProfileId.Eco), PowerControlStrategy.BalancedWithOverlay, ctx, false);
                Require(a.Succeeded);
                t.P.FailReadDcOverlay = true;
                int writes = t.P.WriteCount;
                var second = t.E.ApplyProfile(ProfileCatalog.Get(ProfileId.Balanced), PowerControlStrategy.BalancedWithOverlay, ctx, false);
                Check("R08", t.P.WriteCount > writes, $"second apply, unreadable DC with stored baseline, writes={t.P.WriteCount - writes}, success={second.Succeeded}, pending={t.J.Load().PendingOverlay}");
            }
            {
                var t = NewRig(); var clock = new MockClock(); var mono = new MockMonotonicClock();
                var coord = new FanControlCoordinator(t.E, new OemThermalWatchdog(mono), clock, mono);
                t.O.Z2Manual = false; t.O.FailDual = true;
                var a = coord.RequestManualRpm(3000, ctx, 50, 0, 50, 0, true);
                bool pending = t.J.Load().HasFanSafetyObligation;
                Check("R09", pending || t.O.Ready.IsSet, $"baseline unavailable, actual manual calls={t.O.Ready.IsSet}, fan obligation={pending}, state={coord.GetStatus().State}");
            }
            {
                var t = NewRig(); t.O.FailAfterSet = true;
                Require(!t.E.SetOemBatteryChargeLimit(80, ctx).Succeeded);
                Require(t.J.Load().PendingBatteryLimit && t.O.Limit == 80);
                t.O.FailAfterSet = false; t.O.RejectBefore = true;
                Require(!t.E.SetOemBatteryChargeLimit(85, ctx).Succeeded);
                t.O.RejectBefore = false;
                var r = t.E.RestoreAllDetailed();
                Check("R10", r.IsVerifiedNoOp || !r.IsComplete || t.O.Limit != 100, $"first limit sent but unconfirmed, retry rejected before dispatch, restore no-op={r.IsVerifiedNoOp}, remaining limit={t.O.Limit}, original=100");
            }
            {
                var cfg = new AppConfig { BackgroundPollIntervalSeconds = 25, IdlePollIntervalSeconds = 15 }.SanitizeAndValidate();
                var monitor = new DrainMonitor(); int max = 0;
                var start = DateTimeOffset.UtcNow;
                for (int i = 0; i < 20; i++)
                {
                    var now = start.AddSeconds(i * cfg.BackgroundPollIntervalSeconds);
                    var sample = new MockBatteryReader().Snapshot with
                    {
                        IsOnAcPower = Measurement<bool>.Ok(true, "sim", MeasurementQuality.OperatingSystemReported, "", now),
                        SignedRateMw = Measurement<long>.Ok(-15000, "sim", MeasurementQuality.FirmwareReported, "mW", now),
                        IsCharging = false,
                        IsDischarging = true
                    };
                    max = Math.Max(max, monitor.RecordAndEvaluate(now, sample, cfg).RecommendedConstraintStep);
                }
                Check("R11", max == 0, $"background period={cfg.BackgroundPollIntervalSeconds}s, idle=15s, 20 samples 15W discharge, maxStep={max}");
            }
            {
                var t = NewRig(); var store = new ConfigStore(Path.Combine(dir.FullName, "future.json"));
                File.WriteAllText(Path.Combine(dir.FullName, "future.json"), """{"schemaVersion":999,"accessLevel":"Level1WindowsSafe","adaptiveEnabled":true}""");
                var (cfg, warn) = store.Load();
                Check("R12", cfg.AccessLevel == AccessLevel.Level1WindowsSafe || cfg.AdaptiveEnabled, $"schema=999, accepted level={cfg.AccessLevel}, adaptive={cfg.AdaptiveEnabled}, warning={warn != null}");
            }
            {
                var t = NewRig(); Require(t.E.SetRefreshRate(60, ctx).Succeeded);
                Require(t.E.RestoreAllDetailed().IsComplete);
                string oldClean = File.ReadAllText(t.J.BackupPath);
                Require(t.J.TrySave(new() { HardwareFingerprint = t.Sys.Fingerprint, PendingOemFanManual = true }, out _));
                // Model a failed backup refresh followed by loss of the primary in the same process.
                File.WriteAllText(t.J.BackupPath, oldClean);
                File.Move(t.J.JournalPath, t.J.JournalPath + ".aside");
                var result = t.E.RestoreAllDetailed();
                Check("R13", result.IsVerifiedNoOp || result.IsComplete, $"old clean backup, newer pending primary lost, complete={result.IsComplete}, no-op={result.IsVerifiedNoOp}");
            }
            {
                var b = new MockBatteryReader().Snapshot;
                var (kind, watts, _) = RazerEcProtocol.ParsePowerSourceDetailed([0x08]);
                var main = ThermalFanSnapshot.Empty() with { EcChargerKind = kind, EcChargerWatts = Measurement<int>.Ok(watts!.Value, "sim", MeasurementQuality.FirmwareReported, "W", b.IsOnAcPower.TimestampUtc) };
                var auto = AdaptiveGovernor.ClassifyPowerSource(b, UserDeclaredAdapter.AutoUnknown, false, main);
                var declared = AdaptiveGovernor.ClassifyPowerSource(b, UserDeclaredAdapter.Oem330W, false, main);
                Check("R14", declared == PowerSourceKind.OemFullPower, $"fresh {watts}W main, auto={auto}, saved 330W hint={declared}");
            }
            {
                var t = NewRig(); string path = @"C:\Apps\Editor.exe";
                Require(t.E.SetGpuPreference(path, GpuPreferenceMode.PowerSavingIntegrated, ctx).Succeeded);
                t.G.RawEntries[path] = "GpuPreference=2;ExternalChange=1;";
                t.G.FailRead = true; int before = t.G.WriteCount;
                var result = t.E.RestoreAllDetailed();
                Check("R15", t.G.WriteCount > before || !t.G.RawEntries.ContainsKey(path) || result.IsComplete, $"registry read failed during restore, writes={t.G.WriteCount - before}, external value preserved={t.G.RawEntries.ContainsKey(path)}, complete={result.IsComplete}");
                t.G.FailRead = false;
                Require(!t.E.RestoreAllDetailed().IsComplete && t.G.WriteCount == before);
            }
            {
                var store1 = new ConfigStore(Path.Combine(dir.FullName, "shared.json"));
                var store2 = new ConfigStore(Path.Combine(dir.FullName, "shared.json"));
                store1.Save(new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true });
                var tray = store1.Load().Config;
                var cli = store2.Load().Config;
                cli.AccessLevel = AccessLevel.Level0Monitoring; cli.AdaptiveEnabled = false; cli.ManualPinnedProfile = null; store2.Save(cli);
                tray.NotifyOnChange = !tray.NotifyOnChange; try { store1.Save(tray); } catch (IOException) { Require(tray.AccessLevel == AccessLevel.Level0Monitoring); }
                var after = store2.Load().Config;
                Check("R16", after.AdaptiveEnabled || after.AccessLevel == AccessLevel.Level1WindowsSafe, $"two stores, paused CLI config then unrelated tray save, persisted={after.AccessLevel}, adaptive={after.AdaptiveEnabled}");
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Regression fixture precondition failed.");
    }

    private static void Check(string id, bool failure, string state)
    {
        if (failure) throw new InvalidOperationException($"{id} failed. {state}");
    }

    private sealed class GatedFingerprint(MockSystemInfoReader sys) : ISystemInfoReader
    {
        public ManualResetEventSlim Started = new(), Resume = new();
        public HardwareFingerprint ReadFingerprint() { Started.Set(); if (!Resume.Wait(8000)) throw new TimeoutException(); return sys.Fingerprint; }
        public CpuTopologyInfo ReadCpuTopology() => sys.Topology;
        public IReadOnlyList<RazerDeviceInfo> ReadRazerUsbDevices() => [];
        public string ReadBiosReleaseDate() => "test";
        public string ReadWindowsDisplayVersion() => "test";
        public bool IsProcessElevated() => false;
    }

    private sealed class Rig
    {
        public MockPowerBackend P = new(); public MockSystemInfoReader Sys = new();
        public MockDisplayBackend D = new(); public MockGpuPreferenceStore G = new();
        public FakeOem O = new(); public RecoveryJournal J; public SafeExecutor E;
        public Rig(string path) { J = new(path); E = new(new SafeCore(), J, P, D, G, Sys, O); }
    }
    private sealed class FakeOem : IRazerOemControlBackend
    {
        public int Limit = 100, DoubleChecks, AutoWrites; public bool Z2Manual = true, FailAfterSet, ReadOk = true;
        public bool IsVerifiedBlade16Available => true;
        public bool TryConfirmBothZonesFanAuto() { DoubleChecks++; return !Z2Manual; }
        public bool TryReadPerfAndFanMode(out string? perf, out string? fan) { perf = "Balanced"; fan = "Auto"; return true; }
        public RazerSafePerfPreset? LastPreset;
        public ManualResetEventSlim Ready = new(), AutoDone = new();
        public bool RejectBefore;
        public OemWriteOutcome SetBatteryChargeLimitDetailed(int p, out string e)
        {
            if (RejectBefore) { e = "transport unavailable"; return OemWriteOutcome.RejectedBeforeWrite; }
            return TrySetBatteryChargeLimit(p, out e) ? OemWriteOutcome.VerifiedApplied : OemWriteOutcome.WriteSentUnconfirmed;
        }
        public string Original = "Balanced";
        public bool FailDual;
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            DoubleChecks++; state = FailDual ? null : new(LastPreset?.ToString() ?? Original, "Auto", LastPreset?.ToString() ?? Original, Z2Manual ? "Manual" : "Auto"); return !FailDual;
        }
        public bool TrySetFanAuto(RazerSafePerfPreset p, out string e) { e = ""; LastPreset = p; AutoWrites++; Z2Manual = false; AutoDone.Set(); return true; }
        public bool TryReadBatteryChargeLimit(out int p) { p = Limit; return ReadOk; }
        public bool TrySetBatteryChargeLimit(int p, out string e) { Limit = p; e = FailAfterSet ? "unconfirmed read-back" : ""; return !FailAfterSet; }
        public bool TrySetFanManualRpm(int p, out string e) { Ready.Set(); Z2Manual = true; e = ""; return true; }
        public bool TryReadKeyboardBrightness(out int p) => throw new NotSupportedException();
        public bool TryReadLidLogoPower(out bool p) => throw new NotSupportedException();
        public bool TrySetKeyboardBrightness(int p, out string e) => throw new NotSupportedException();
        public bool TrySetLidLogoPower(bool p, out string e) => throw new NotSupportedException();
    }
}
