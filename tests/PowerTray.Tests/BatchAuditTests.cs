using PowerTray.Core;
using PowerTray.Governor;
using PowerTray.Platform;
using PowerTray.Safety;
using PowerTray.Windows;

namespace PowerTray.Tests;

internal static partial class Program
{
    private static void RegisterBatch1Tests()
    {
        Run("[Audit Batch 1] Legacy non-cooling OEM journal records clear cleanly on cooling-only backend while enforcing fan Auto", TestBatch1LegacyNonCoolingRestoreReconciles);
        Run("[Audit Batch 1] Verbatim v1.2.3 JSON upgrade migration retires legacy records with Synapse advisory without trapping CrashGuard", TestBatch1VerbatimV123JsonUpgradeMigration);
        Run("[Audit Batch 1] AdaptiveGovernor records UsbPdLimited connection so 30s dwell applies after initial switch", TestBatch1UsbPdLimitedRespectsDwell);
        Run("[Audit Batch 1] AdaptiveGovernor detects USB-C PD low-input latch vs legitimate heavy load & low drain", TestBatch1UsbPdLowInputLatchDetection);
        Run("[Audit Batch 1] Non-hybrid CPUs without PERFEPP1 apply, backup, roll back, and restore cleanly", TestBatch1NonHybridWithoutEppClass1);
        Run("[Audit Batch 1] Bounded HID locks, fan rollback lock hardening, 90s battery trend & SUPPLY_WARN forensics", TestBatch1LockAndForensicInvariants);
    }

    private static void RegisterBatch2Tests()
    {
        Run("[Audit Batch 2] ProcessAnalytics XAML resources, resizable columns, debounce, pending-sample race & P/Invoke SetLastError", TestBatch2ProcessAnalyticsInvariants);
    }

    private static void RegisterBatch3Tests()
    {
        Run("[Audit Batch 3] Flyout a11y, High Contrast Performance, original branding, G3Border circles, frozen resources & toolchain hygiene", TestBatch3FlyoutCdoAndToolchainInvariants);
        Run("[v1.6.3] Signed in-app updater end-to-end staging, tamper rejection & Installed Apps DisplayVersion sync", TestSignedUpdaterEndToEndAndTamperRejection);
        Run("[v1.6.3] PowerShell ECDSA P-256 signing scripts cross-verify cleanly with .NET 10 ReleaseUpdateService", TestSigningScriptsCrossVerifyWithDotNet10);
        Run("[v1.6.5] ChargeDiagnostics ignores 80% charge-cap 15 mWh relaxation jitter and healthy-reconnect background polling", TestV165ChargeCapJitterAndHealthyReconnect);
        Run("[v1.6.5] ChargeDiagnostics survives transient EC class blinks (100W->null->100W) and 15 s idle polling cadence", TestV165EcBlinkContinuityAndIdleCadence);
        Run("[v1.6.5] iGPU-only latch warning, Sleep/unplug recovery copy, rotated log replay & PbExpander Battery UI invariants", TestV165IgpuLatchRecoveryCopyAndUiInvariants);
        Run("[v1.6.6] All profiles & drain constraints keep PCIe ASPM Off and heal legacy MaximumPowerSavings schemes", TestV166PcieAspmOffAndLegacyHeal);
        Run("[v1.6.6] PlugInSettlePolicy debounces Battery->AC for 5s without delaying unplugs, pins, or mandatory downgrades", TestV166PlugInSettlePolicyAndWiring);
        Run("[v1.6.7] Portable updater preserves unrelated files/folders, refuses missing manifest, rolls back without de/de nesting & keeps backup on error", TestV167PortableUpdaterSafetyAndRollback);
        Run("[v1.6.7] Inno updater preserves spaces in /DIR= path under Windows PowerShell 5.1", TestV167InnoUpdaterSpacedDirQuoting);
        Run("[v1.6.7] System32 DllImport search paths, crash/sleep fan Auto release & isolated CI release signing job", TestV167SecurityAndCiIsolationInvariants);
        Run("[Audit Wave 1 / F01] Foreign or missing-identity fan recovery records are quarantined with zero HID writes while local sessions still revert", TestAuditWave1F01ForeignFanObligationQuarantined);
        Run("[Audit Wave 1 / F21] Diagnostics export redacts SafeCore bare .exe names, private VRAM holders & custom power schemes", TestAuditWave1F21DiagnosticsExportRedactsBareExeVramAndCustomSchemes);
        Run("[Audit Wave 1 / F28] D3DKMTEnumAdapters2 closes every enumerated handle exactly once on early match, fallback, or exception", TestAuditWave1F28D3dkmtAdapterHandleLifecycle);
        Run("[Audit Wave 1 / F36+F38] Updater emits UTF-8 BOM for PowerShell 5.1 Unicode paths, refuses unowned helper adoption & uses GUID backups", TestAuditWave1F36F38UpdaterBomUnicodeAndOwnership);
        Run("[Audit Wave 2 / F04] Auto preserves existing Silent preset (P06), external Auto yields preset debt (P21) & failed manual rolls back to original preset", TestAuditWave2F04AutoPreservesPresetAndExternalHandoffReconciles);
        Run("[Audit Wave 2 / F05] Stalled manual fan write never blocks GetStatus, Auto recovery booking, or shutdown cancellation", TestAuditWave2F05StalledManualWriteDoesNotBlockStatusOrRecovery);
        Run("[Audit Wave 2 / F06] Empty {} journal is Corrupt (P11), PendingPlanBackup counts as pending & missing-identity restore is blocked (P23)", TestAuditWave2F06IncompleteJournalAndMissingIdentityBlocked);
        Run("[Audit Wave 2 / F07] Failed second display (P02) or GPU preference (P03) write preserves confirmed ownership & restores cleanly", TestAuditWave2F07FailedSecondDisplayAndGpuEditRemainRestorable);
        Run("[Audit Wave 2 / F08-F11] Overlay verifies Balanced (P01), rolls back to prior plan (P14), preserves external choices (P07) & tracks created GUID (P13)", TestAuditWave2F08F09F10F11WindowsPowerTransactionsAndExternalGuard);
        Run("[Audit Wave 2 / F12+F22+F24+F25+F35] Fingerprint save fails closed (P16), future config preserved (P12), CrashGuard keeps ActiveSession, migration receipt & retired outcome (P28)", TestAuditWave2F12F22F24F25F35PersistenceLifecycleAndMigrationReceipt);
        Run("[Audit Wave 3 / F13+F15] Governor detects DC slot change on pinned Balanced (P08), avoids BalancedWithOverlay churn & resets DrainMonitor on replug (P09)", TestAuditWave3F13F15GovernorDcPolicyOverlayAndGenerationReset);
        Run("[Audit Wave 3 / F14+F17] Profile apply is idempotent across retries when Hz unsupported (P20) & SafeCore enforces conflict + fresh-telemetry gates (P15)", TestAuditWave3F14F17IdempotentProfileApplyAndSafeCoreGates);
        Run("[Audit Wave 3 / F16] Hidden ChargeDiagnostics load sampling obeys hard 90s episode cap (P10) & BackgroundMinimal disables NVML", TestAuditWave3F16BoundedHiddenLoadSamplingAndNoHiddenNvml);
        Run("[Audit Wave 3 / F19+F20] CableComparisonSession enforces valid-sample/tie/checklist/reconnect/interrupt rules (P17-P18) & BatteryCapacityTrendAnalyzer detects reversals (P19)", TestAuditWave3F19F20CableComparisonAndBatteryTrendReversal);
        Run("[Audit Wave 3 / F27+F29+F30+F32+F39+F40+F46] Partial GPU opt unverified (P29), update body timeout bounded (P22) & native/UI/README invariants", TestAuditWave3F27F29F30F32F39F40F46HelpersTimeoutAndInvariants);
        Run("[Audit Wave 4 / F18] Display refresh binds physical MonitorDevicePath, refuses same-res panel swaps & restores when original returns", TestAuditWave4F18DisplayMonitorPathBindingAndTopologySwap);
        Run("[Audit Wave 4 / F26] RecoveryJournal cross-session file lock serializes independent sessions & active-console session guard wired", TestAuditWave4F26CrossSessionLockAndConsoleSessionGuard);
        Run("[Audit Wave 4 / F31] Typed PID+CreationTime VRAM attribution isolates same-name processes, rejects recycled PIDs & redacts exports", TestAuditWave4F31TypedProcessVramAttributionAndExportRedaction);
        Run("[Audit Wave 4 / F34] Batched bulk GPU preferences commit 100 entries in 4 flushes (P30) & recover cleanly on mid-batch failure", TestAuditWave4F34BatchedBulkGpuPreferencesO1FlushesAndRecovery);
        Run("[Audit Wave 4 / F37] Portable updater requires startup readiness (rejects 3s non-ready proc) & Recover-PowerTrayUpdate.ps1 runs idempotently", TestAuditWave4F37PortableUpdaterReadinessAndCrashRecovery);
        Run("[Audit Wave 4 / F33+F41+F42+F43+F44+F45] Startup safety order, bounded log tail, Inno per-user scope, 4-job release CI & CODEOWNERS", TestAuditWave4F33F42F43F44StartupScopeAndCiIsolation);
    }

    private static void TestBatch3FlyoutCdoAndToolchainInvariants()
    {
        string root = FindRepoRoot();
        string appDir = Path.Combine(root, "src", "PowerTray.App");
        string flyoutXaml = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml"));
        string flyoutCs = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml.cs"));
        string flyoutTheme = File.ReadAllText(Path.Combine(appDir, "FlyoutTheme.xaml"));
        string chartCs = File.ReadAllText(Path.Combine(appDir, "InstrumentChart.cs"));
        string g3Cs = File.ReadAllText(Path.Combine(appDir, "G3Border.cs"));
        string dashXaml = File.ReadAllText(Path.Combine(appDir, "DashboardWindow.xaml"));
        string buildProps = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        string ciYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"));
        string relYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));

        Assert(!flyoutXaml.Contains("CapState", StringComparison.Ordinal) &&
               !flyoutXaml.Contains("LogoState", StringComparison.Ordinal) &&
               !flyoutXaml.Contains("SYS-1138", StringComparison.Ordinal) &&
               !flyoutXaml.Contains("#EDFAFC", StringComparison.Ordinal) &&
               flyoutXaml.Contains("VerticalScrollBarVisibility=\"Hidden\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"AdaptiveToggle\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("AutomationProperties.Name=\"Adaptive automatic profile switching\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("AutomationProperties.Name=\"Auto-switch display refresh rate\"", StringComparison.Ordinal),
            "QuickFlyoutWindow.xaml must remove dead placeholders & external IP, hide scrollbar, and expose toggle automation names.");

        Assert(flyoutTheme.Contains("x:Key=\"HotInk\"", StringComparison.Ordinal) &&
               flyoutTheme.Contains("Value=\"{DynamicResource HotInk}\"", StringComparison.Ordinal) &&
               flyoutTheme.Contains("TargetName=\"SliderFocus\"", StringComparison.Ordinal) &&
               flyoutTheme.Contains("TargetName=\"ComboFocus\"", StringComparison.Ordinal),
            "FlyoutTheme.xaml must define HotInk for High Contrast Performance and gold focus rings for Slider and ComboBox.");

        Assert(flyoutCs.Contains("\"HotInk\"", StringComparison.Ordinal) &&
               flyoutCs.Contains("RedTint.Freeze()", StringComparison.Ordinal),
            "QuickFlyoutWindow.xaml.cs must map HotInk in High Contrast and freeze static WPF resources.");

        Assert(!chartCs.Contains("S-FOIL", StringComparison.OrdinalIgnoreCase) &&
               chartCs.Contains("NET FLOW", StringComparison.Ordinal) &&
               chartCs.Contains("GridPen.Freeze()", StringComparison.Ordinal),
            "InstrumentChart.cs must use original NET FLOW caption and freeze static pens.");

        Assert(g3Cs.Contains("isCircularOrCapsule", StringComparison.Ordinal) &&
               g3Cs.Contains("_pen.Freeze()", StringComparison.Ordinal),
            "G3Border.cs must preserve circular icon buttons and freeze cached pens.");

        Assert(!dashXaml.Contains("BatCareCard", StringComparison.Ordinal) &&
               !dashXaml.Contains("SetOemLightingPanel", StringComparison.Ordinal),
            "DashboardWindow.xaml must remove dead collapsed BatCareCard and SetOemLightingPanel blocks.");

        Assert(File.Exists(Path.Combine(root, "global.json")) &&
               !buildProps.Contains("net6.0", StringComparison.Ordinal) &&
               buildProps.Contains("<AnalysisLevel>latest</AnalysisLevel>", StringComparison.Ordinal) &&
               ciYml.Contains("--roll-forward disable --force", StringComparison.Ordinal) &&
               relYml.Contains("--roll-forward disable --force", StringComparison.Ordinal),
            "Toolchain must pin global.json, drop EOL net6.0 fallback, enable AnalysisLevel=latest, and pass --force in CI/Release workflows.");
    }

    private static void TestSignedUpdaterEndToEndAndTamperRejection()
    {
        string dir = NewTempDir();
        string? stagedWorkRoot = null;
        try
        {
            File.WriteAllText(Path.Combine(dir, "PowerTray.exe"), "old-binary");
            File.WriteAllText(Path.Combine(dir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.6\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\"]}");

            // Create an in-memory valid portable update ZIP.
            byte[] zipBytes;
            using (var ms = new MemoryStream())
            {
                using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                {
                    var exeEntry = archive.CreateEntry("PowerTray.exe");
                    using (var sw = new StreamWriter(exeEntry.Open())) sw.Write("new-binary-9.9.9");
                    var cliEntry = archive.CreateEntry("PowerTray.Cli.exe");
                    using (var sw = new StreamWriter(cliEntry.Open())) sw.Write("new-cli-9.9.9");
                }
                zipBytes = ms.ToArray();
            }

            string zipName = ReleaseUpdateService.GetPortableZipFileName("9.9.9");
            string zipSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipBytes)).ToLowerInvariant();
            byte[] sumsBytes = System.Text.Encoding.UTF8.GetBytes($"{zipSha}  {zipName}\n");

            using var ecdsa = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            string pubPem = new string(System.Security.Cryptography.PemEncoding.Write("PUBLIC KEY", ecdsa.ExportSubjectPublicKeyInfo()));
            string validSig = Convert.ToBase64String(ecdsa.SignData(sumsBytes, System.Security.Cryptography.HashAlgorithmName.SHA256));
            string badSig = Convert.ToBase64String(ecdsa.SignData(System.Text.Encoding.UTF8.GetBytes("tampered"), System.Security.Cryptography.HashAlgorithmName.SHA256));

            string baseUrl = "https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v9.9.9/";
            var check = new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable, "1.6.7", "9.9.9", "notes", ReleaseUpdateService.ReleasesPageUrl,
                new ReleaseAssetInfo(zipName, baseUrl + zipName, zipBytes.Length),
                new ReleaseAssetInfo("SHA256SUMS.txt", baseUrl + "SHA256SUMS.txt", sumsBytes.Length),
                "Update available", DateTimeOffset.UtcNow,
                SignatureAsset: new ReleaseAssetInfo("SHA256SUMS.txt.sig", baseUrl + "SHA256SUMS.txt.sig", validSig.Length));

            // 1. Tampered signature must fail BEFORE downloading the ZIP!
            bool downloadedZipOnBadSig = false;
            using (var badHttp = new System.Net.Http.HttpClient(new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(sumsBytes) };
                if (url.EndsWith("SHA256SUMS.txt.sig", StringComparison.Ordinal))
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(badSig) };
                downloadedZipOnBadSig = true;
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(zipBytes) };
            })))
            using (var svc = new ReleaseUpdateService(badHttp))
            {
                var rejected = svc.DownloadAndStageUpdateAsync(check, dir, pinnedPublicKeyPemOverride: pubPem).GetAwaiter().GetResult();
                Assert(!rejected.Succeeded && rejected.Message.Contains("signature verification FAILED", StringComparison.OrdinalIgnoreCase),
                    $"Tampered signature must fail closed: {rejected.Message}");
                Assert(!downloadedZipOnBadSig, "Updater must NOT download executable/ZIP when signature fails.");
            }

            // 2. Valid signed release must verify ECDSA + SHA-256, stage files, and generate DisplayVersion-aware Apply-Update.ps1!
            using (var goodHttp = new System.Net.Http.HttpClient(new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(sumsBytes) };
                if (url.EndsWith("SHA256SUMS.txt.sig", StringComparison.Ordinal))
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(validSig) };
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.ByteArrayContent(zipBytes) };
            })))
            using (var svc = new ReleaseUpdateService(goodHttp))
            {
                var ok = svc.DownloadAndStageUpdateAsync(check, dir, pinnedPublicKeyPemOverride: pubPem).GetAwaiter().GetResult();
                Assert(ok.Succeeded && !string.IsNullOrWhiteSpace(ok.ScriptPath) && File.Exists(ok.ScriptPath),
                    $"Valid signed update staging failed: {ok.Message}");
                stagedWorkRoot = Path.GetDirectoryName(ok.ScriptPath);
                string psScript = File.ReadAllText(ok.ScriptPath!);
                Assert(psScript.Contains("DisplayVersion", StringComparison.Ordinal) &&
                       psScript.Contains("powertray-install-manifest.json", StringComparison.Ordinal),
                    "Apply-Update.ps1 must update both manifest and Installed Apps DisplayVersion.");
            }
        }
        finally
        {
            if (!string.IsNullOrEmpty(stagedWorkRoot) && Directory.Exists(stagedWorkRoot)) Directory.Delete(stagedWorkRoot, true);
            Directory.Delete(dir, true);
        }
    }

    private static void TestSigningScriptsCrossVerifyWithDotNet10()
    {
        if (!OperatingSystem.IsWindows()) return;
        string root = FindRepoRoot();
        string keygenScript = Path.Combine(root, "scripts", "New-ReleaseSigningKey.ps1");
        string signScript = Path.Combine(root, "scripts", "Sign-ReleaseChecksums.ps1");
        Assert(File.Exists(keygenScript) && File.Exists(signScript), "Release signing scripts must exist.");

        string dir = NewTempDir();
        try
        {
            string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            void RunPs(string scriptPath, params string[] extraArgs)
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = psExe,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-ExecutionPolicy");
                psi.ArgumentList.Add("Bypass");
                psi.ArgumentList.Add("-File");
                psi.ArgumentList.Add(scriptPath);
                foreach (string a in extraArgs) psi.ArgumentList.Add(a);
                using var p = System.Diagnostics.Process.Start(psi)!;
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                Assert(p.ExitCode == 0, $"{Path.GetFileName(scriptPath)} failed (exit {p.ExitCode}): {stdout} {stderr}");
            }

            RunPs(keygenScript, "-OutputDir", dir);
            string privPath = Path.Combine(dir, "release-signing-private.pem");
            string pubPath = Path.Combine(dir, "release-signing-public.pem");
            string sumsPath = Path.Combine(dir, "SHA256SUMS.txt");
            string sigPath = Path.Combine(dir, "SHA256SUMS.txt.sig");

            byte[] payload = System.Text.Encoding.UTF8.GetBytes("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  PowerTray-Setup-1.6.3-x64.exe\r\n");
            File.WriteAllBytes(sumsPath, payload);

            RunPs(signScript, "-ChecksumsPath", sumsPath, "-SignatureOutPath", sigPath, "-PrivateKeyPath", privPath, "-VerifyPublicKeyPath", pubPath);

            string pubPem = File.ReadAllText(pubPath);
            string sigB64 = File.ReadAllText(sigPath);
            Assert(ReleaseUpdateService.VerifyDetachedSignature(payload, sigB64, pubPem),
                "Signature produced by Sign-ReleaseChecksums.ps1 must verify in .NET 10 ReleaseUpdateService.VerifyDetachedSignature.");
            byte[] tampered = System.Text.Encoding.UTF8.GetBytes("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdee  PowerTray-Setup-1.6.3-x64.exe\r\n");
            Assert(!ReleaseUpdateService.VerifyDetachedSignature(tampered, sigB64, pubPem),
                "Tampered SHA256SUMS.txt must fail .NET 10 verification.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestV165ChargeCapJitterAndHealthyReconnect()
    {
        var cfg = new AppConfig { AdaptiveEnabled = true, AccessLevel = AccessLevel.Level1WindowsSafe };
        var diag = new ChargeDiagnostics();

        // 1. Healthy charging reconnect (+35 W) must NEVER enable hidden background SampleLoad polling.
        for (int t = 0; t <= 90; t += 5)
        {
            var s = Supply(t, 100, 35000);
            s = s with
            {
                Battery = s.Battery with
                {
                    CurrentCapacityMwh = Measurement<uint>.Ok((uint)(60000 + t * 10), "pack", MeasurementQuality.Measured, "mWh", s.CapturedAtUtc),
                },
            };
            ChargeReport r = diag.Observe(s, cfg);
            Assert(!r.SampleLoad && r.LossWatts is null, $"Healthy charging at t={t}s must not trigger SampleLoad or LossWatts.");
        }

        // 2. Replay live Blade 16 80% Battery Care cap relaxation trace (16:52-16:55 UTC: 63910 -> 63833 mWh, SignedRateMw = 0).
        (int Sec, uint Cap)[] capJitter =
        {
            (100, 63910), (110, 63895), (121, 63895), (126, 63895), (142, 63895),
            (152, 63879), (168, 63879), (178, 63864), (193, 63864), (208, 63848),
            (223, 63848), (244, 63848), (259, 63833), (281, 63833), (296, 63833),
        };
        int sustainedLossEvents = 0;
        foreach (var (sec, cap) in capJitter)
        {
            var s = Supply(sec, 100, 0);
            s = s with
            {
                Battery = s.Battery with
                {
                    CurrentCapacityMwh = Measurement<uint>.Ok(cap, "pack", MeasurementQuality.Measured, "mWh", s.CapturedAtUtc),
                },
            };
            ChargeReport r = diag.Observe(s, cfg);
            if (r.LossWatts is not null) sustainedLossEvents++;
            Assert(!r.SampleLoad, $"80% cap relaxation tick at t={sec}s ({cap} mWh) must not re-arm hidden NVML/RAPL SampleLoad.");
        }
        Assert(sustainedLossEvents == 0, $"80% charge-cap 15 mWh jitter must not emit Sustained loss (got {sustainedLossEvents}).");
    }

    private static void TestV165EcBlinkContinuityAndIdleCadence()
    {
        var cfg = new AppConfig { AdaptiveEnabled = true, AccessLevel = AccessLevel.Level1WindowsSafe, IdlePollIntervalSeconds = 15 };

        // 1. Live 04:49 UTC scenario: transient EC class blink (100 W -> null -> 100 W) during active -35 W latch
        // must NOT wipe the 60 s diagnostic window or zero the baseline!
        var diagBlink = new ChargeDiagnostics();
        ChargeReport lastBlink = ChargeReport.Empty;
        for (int t = 0; t <= 75; t += 5)
        {
            int ecClass = (t is 15 or 40) ? -1 : 100; // -1 => EcChargerWatts unavailable
            var s = Supply(t, ecClass > 0 ? ecClass : 100, -35000);
            if (ecClass < 0)
            {
                s = s with { ThermalOverride = s.Thermal with { EcChargerWatts = Measurement<int>.Unavailable("EC", "W") } };
            }
            s = s with
            {
                Battery = s.Battery with
                {
                    CurrentCapacityMwh = Measurement<uint>.Ok((uint)(50000 - t * 10), "pack", MeasurementQuality.Measured, "mWh", s.CapturedAtUtc),
                },
            };
            lastBlink = diagBlink.Observe(s, cfg);
        }
        Assert(lastBlink.LossWatts is >= 30.0,
            $"Transient EC class blink must preserve 60 s window and corroborate LossWatts (got {lastBlink.LossWatts}).");
        Assert(lastBlink.SampleLoad, "Active corroborated 100 W latch loss must enable bounded SampleLoad.");

        // 2. Idle 15 s polling cadence with one flat fuel-gauge tick mid-drain must still corroborate sustained loss.
        var diagIdle = new ChargeDiagnostics();
        uint[] idleCaps = { 50000, 49850, 49700, 49550, 49400, 49400 }; // t=0,15,30,45,60,75 s (steady at t=75 -> 15 s since last drop)
        ChargeReport lastIdle = ChargeReport.Empty;
        for (int i = 0; i < idleCaps.Length; i++)
        {
            int t = i * 15;
            var s = Supply(t, 100, -34000);
            s = s with
            {
                Battery = s.Battery with
                {
                    CurrentCapacityMwh = Measurement<uint>.Ok(idleCaps[i], "pack", MeasurementQuality.Measured, "mWh", s.CapturedAtUtc),
                },
            };
            lastIdle = diagIdle.Observe(s, cfg);
        }
        Assert(lastIdle.LossWatts is >= 20.0,
            $"15 s idle polling cadence with one flat tick must still preserve LossWatts (got {lastIdle.LossWatts}).");
    }

    private static void TestV165IgpuLatchRecoveryCopyAndUiInvariants()
    {
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            PowerStrategy = PowerControlStrategy.DuplicatedScheme,
            DrainAverageWindowSeconds = 30,
        };

        // 1. iGPU-only laptop (no discrete GPU in snapshot.Gpus) must still corroborate a 100 W USB-C latch!
        var gov = new AdaptiveGovernor();
        GovernorDecision dec = null!;
        for (int i = 0; i <= 18; i++)
        {
            TelemetrySnapshot baseSnap = Supply(i * 5, 100, -34000);
            TelemetrySnapshot snap = baseSnap with
            {
                Battery = baseSnap.Battery with
                {
                    CurrentCapacityMwh = Measurement<uint>.Ok((uint)(60000 - i * 5 * 34000 / 3600), "pack", MeasurementQuality.Measured, "mWh", baseSnap.CapturedAtUtc),
                },
                Gpus = Array.Empty<GpuAdapterInfo>(),
                CpuPowerOverride = new CpuPowerSnapshot(
                    Measurement<double>.Ok(16.0, "RAPL", MeasurementQuality.Measured, "W", baseSnap.CapturedAtUtc),
                    Measurement<double>.Unavailable("RAPL", "W"),
                    Measurement<double>.Unavailable("RAPL", "W")),
            };
            dec = gov.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
            if (dec.ShouldApply) gov.MarkApplied(dec.TargetProfile, dec.DrainConstraintStep, dec.TimestampUtc, cfg.PowerStrategy);
        }
        Assert(dec.SupplyWarning is not null &&
               dec.SupplyWarning.Contains("USB-C PD low-input latch", StringComparison.OrdinalIgnoreCase) &&
               dec.SupplyWarning.Contains("sleep ~60 s and wake", StringComparison.OrdinalIgnoreCase) &&
               dec.SupplyWarning.Contains("unplug the wall charger for 15 s", StringComparison.OrdinalIgnoreCase),
            $"iGPU-only latch must fire with Sleep + wall-cycle guidance, got: {dec.SupplyWarning}");

        // 2. UI / Log-rotation invariants.
        string root = FindRepoRoot();
        string appXaml = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml"));
        string dashXaml = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "DashboardWindow.xaml"));
        string dashCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "DashboardWindow.xaml.cs"));
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));

        Assert(appXaml.Contains("x:Key=\"PbExpander\"", StringComparison.Ordinal) &&
               appXaml.Contains("x:Name=\"HeaderSite\"", StringComparison.Ordinal) &&
               appXaml.Contains("Foreground=\"{TemplateBinding Foreground}\"", StringComparison.Ordinal),
            "App.xaml must define Fluent dark/light PbExpander style with inherited Foreground on HeaderSite.");
        Assert(dashXaml.Contains("Style=\"{StaticResource PbExpander}\"", StringComparison.Ordinal) &&
               dashXaml.Contains("x:Name=\"ChargeHistoryExpander\"", StringComparison.Ordinal) &&
               !dashXaml.Contains("VerticalScrollBarVisibility=\"Auto\">\r\n                                    <TextBlock x:Name=\"ChargeHistory\"", StringComparison.Ordinal) &&
               !dashXaml.Contains("VerticalScrollBarVisibility=\"Auto\">\n                                    <TextBlock x:Name=\"ChargeHistory\"", StringComparison.Ordinal) &&
               !dashXaml.Contains("FontSize=\"18\"", StringComparison.Ordinal),
            "DashboardWindow.xaml must style ChargeHistoryExpander with PbExpander, hide its scrollbar, and use PbFont* tokens.");
        Assert(dashCs.Contains("No charging transitions recorded yet.", StringComparison.Ordinal),
            "DashboardWindow.xaml.cs must display friendly empty state when ChargeEvents is empty.");
        Assert(ctrlCs.Contains("_logger.LogPath + \".1\"", StringComparison.Ordinal),
            "AppController.RecordChargeEvent must read rotated .1 log archive on startup.");
    }

    private static void TestV166PcieAspmOffAndLegacyHeal()
    {
        // 1. Every default profile keeps PCIe ASPM Off (matching stock Balanced on Thunderbolt 4 laptops).
        foreach (ProfilePolicy policy in ProfileCatalog.DefaultPolicies.Values)
        {
            Assert(policy.PcieAspm == PcieAspmMode.Off,
                $"Profile {policy.DisplayName} must keep PcieAspmMode.Off to avoid Thunderbolt RTD3 churn (got {policy.PcieAspm}).");
        }

        // 2. Drain constraints step 1..4 must preserve basePolicy.PcieAspm (Off) instead of re-enabling MaximumPowerSavings.
        foreach (ProfileId id in new[] { ProfileId.Eco, ProfileId.Portable, ProfileId.Balanced })
        {
            ProfilePolicy basePolicy = ProfileCatalog.Get(id);
            for (int step = 1; step <= 4; step++)
            {
                ProfilePolicy constrained = ProfileCatalog.ApplyDrainConstraint(basePolicy, step);
                Assert(constrained.PcieAspm == PcieAspmMode.Off,
                    $"ApplyDrainConstraint({id}, step={step}) must preserve PcieAspmMode.Off (got {constrained.PcieAspm}).");
            }
        }

        // 3. Upgrading from an older Power Tray managed scheme that had MaximumPowerSavings heals it to Off on next apply.
        string dir = NewTempDir();
        try
        {
            var power = new MockPowerBackend();
            var display = new MockDisplayBackend();
            var gpuPrefs = new MockGpuPreferenceStore();
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var sys = new MockSystemInfoReader();
            var executor = new SafeExecutor(new SafeCore(), journal, power, display, gpuPrefs, sys);

            SafeCoreContext ctx = ValidLevel1Ctx() with
            {
                IsExplicitUserAction = true,
                PowerSource = PowerSourceKind.UsbPdLimited,
            };

            // Seed a legacy v1.6.5-style managed scheme that still had MaximumPowerSavings written on AC & DC.
            Assert(power.TryGetOrCreateManagedScheme(WindowsPowerGuids.BalancedScheme, out Guid legacyGuid, out _), "Seed managed scheme.");
            ProfilePolicy legacyPortable = ProfileCatalog.Get(ProfileId.Portable) with { PcieAspm = PcieAspmMode.MaximumPowerSavings };
            Assert(power.TryApplyPolicyToScheme(legacyGuid, legacyPortable, out _, legacyPortable), "Seed legacy ASPM=2.");
            PowerPlanSettingsSnapshot? before = power.ReadSchemeSettings(legacyGuid);
            Assert(before is { AcPcieAspm: PcieAspmMode.MaximumPowerSavings, DcPcieAspm: PcieAspmMode.MaximumPowerSavings },
                "Precondition: legacy managed scheme has MaximumPowerSavings.");

            OperationResult applyRes = executor.ApplyProfile(
                ProfileCatalog.Get(ProfileId.Portable),
                PowerControlStrategy.DuplicatedScheme,
                ctx,
                alsoApplyPreferredRefreshRate: false,
                knownManagedSchemeGuid: legacyGuid);
            Assert(applyRes.Succeeded && applyRes.WasVerifiedByReadBack, $"Healed Portable apply must succeed: {applyRes.Message}");

            PowerPlanSettingsSnapshot? after = power.ReadSchemeSettings(legacyGuid);
            Assert(after is { AcPcieAspm: PcieAspmMode.Off, DcPcieAspm: PcieAspmMode.Off },
                $"Upgrading and re-applying Portable must heal ASPM to Off on AC & DC (got AC={after?.AcPcieAspm}, DC={after?.DcPcieAspm}).");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestV166PlugInSettlePolicyAndWiring()
    {
        DateTimeOffset t0 = new(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);

        // 1. Fresh Battery -> AC plug-in triggers 5 s (+ jitter margin) debounce; AC -> Battery unplug stays fast (750 ms).
        int plugInMs = PlugInSettlePolicy.ComputeStatusChangeDebounceMs(
            previousAcOnline: false, currentAcOnline: true, activePlugInUtc: null, nowUtc: t0);
        Assert(plugInMs == PlugInSettlePolicy.AcPlugInSettleMs + PlugInSettlePolicy.TimerJitterMarginMs,
            $"Battery->AC plug-in must debounce {PlugInSettlePolicy.AcPlugInSettleMs + PlugInSettlePolicy.TimerJitterMarginMs} ms (got {plugInMs}).");

        int unplugMs = PlugInSettlePolicy.ComputeStatusChangeDebounceMs(
            previousAcOnline: true, currentAcOnline: false, activePlugInUtc: t0, nowUtc: t0.AddSeconds(1));
        Assert(unplugMs == PlugInSettlePolicy.DefaultStatusDebounceMs,
            $"AC->Battery unplug must stay fast at 750 ms (got {unplugMs}).");

        // 2. Repeated USB-C PD bursts during 0..5 s count down cleanly without firing early or starving.
        int burstAt1s = PlugInSettlePolicy.ComputeStatusChangeDebounceMs(
            previousAcOnline: false, currentAcOnline: true, activePlugInUtc: t0, nowUtc: t0.AddSeconds(1));
        Assert(burstAt1s == 4000 + PlugInSettlePolicy.TimerJitterMarginMs,
            $"PD burst at t+1s must count down to remaining 4150 ms (got {burstAt1s}).");

        int burstAt4800ms = PlugInSettlePolicy.ComputeStatusChangeDebounceMs(
            previousAcOnline: true, currentAcOnline: true, activePlugInUtc: t0, nowUtc: t0.AddMilliseconds(4800));
        Assert(burstAt4800ms == PlugInSettlePolicy.DefaultStatusDebounceMs,
            $"PD burst near end of window must clamp to >= 750 ms (got {burstAt4800ms}).");

        // 3. Window boundary & clock-skew checks.
        Assert(PlugInSettlePolicy.IsWithinAcPlugInSettleWindow(t0, t0.AddMilliseconds(4999), isOnAcPower: true),
            "4999 ms must still be inside 5 s settle window.");
        Assert(!PlugInSettlePolicy.IsWithinAcPlugInSettleWindow(t0, t0.AddMilliseconds(5000), isOnAcPower: true),
            "5000 ms must exit 5 s settle window.");
        Assert(!PlugInSettlePolicy.IsWithinAcPlugInSettleWindow(t0, t0.AddSeconds(-1), isOnAcPower: true),
            "Negative clock skew must fail open (not stuck in settle).");
        Assert(!PlugInSettlePolicy.IsWithinAcPlugInSettleWindow(t0, t0.AddSeconds(1), isOnAcPower: false),
            "Unplugged battery state must never be inside AC settle window.");

        // 4. Adaptive apply deferral rules: defer Battery->AC upgrade only; never delay safety downgrades, pins, or unplugs.
        Assert(PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle(
            inPlugInSettleWindow: true, currentVerifiedProfile: ProfileId.Eco, targetSource: PowerSourceKind.UsbPdLimited, isManualPin: false),
            "Eco -> UsbPdLimited upgrade during 5 s settle window must defer.");
        Assert(PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle(
            inPlugInSettleWindow: true, currentVerifiedProfile: null, targetSource: PowerSourceKind.ExternalPowerUnknown, isManualPin: false),
            "First AC plug-in while settling must defer.");
        Assert(!PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle(
            inPlugInSettleWindow: true, currentVerifiedProfile: ProfileId.Performance, targetSource: PowerSourceKind.UsbPdLimited, isManualPin: false),
            "Mandatory safety downgrade (Performance on limited AC) must NEVER defer.");
        Assert(!PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle(
            inPlugInSettleWindow: true, currentVerifiedProfile: ProfileId.Eco, targetSource: PowerSourceKind.UsbPdLimited, isManualPin: true),
            "Manual pinned profile must NEVER defer.");
        Assert(!PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle(
            inPlugInSettleWindow: true, currentVerifiedProfile: ProfileId.Portable, targetSource: PowerSourceKind.Battery, isManualPin: false),
            "Battery transition must NEVER defer.");
        Assert(!PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle(
            inPlugInSettleWindow: false, currentVerifiedProfile: ProfileId.Eco, targetSource: PowerSourceKind.UsbPdLimited, isManualPin: false),
            "Once 5 s settle window elapses, Adaptive apply must proceed immediately.");

        // 5. Production wiring invariants across Windows host, EC reader, and AppController.
        string root = FindRepoRoot();
        string readerCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ThermalFanReader.cs"));
        string hostCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "WindowsPlatformHost.cs"));
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));

        Assert(readerCs.Contains("bool skipChargerQuery = false", StringComparison.Ordinal) &&
               readerCs.Contains("if (!skipChargerQuery)", StringComparison.Ordinal),
            "Win32ThermalFanReader must skip 0x078c charger query when skipChargerQuery is set.");
        Assert(hostCs.Contains("PlugInSettlePolicy.ComputeStatusChangeDebounceMs", StringComparison.Ordinal) &&
               hostCs.Contains("_lastQuickAc", StringComparison.Ordinal) &&
               hostCs.Contains("skipChargerQuery: inAcPlugInSettle", StringComparison.Ordinal),
            "WindowsPlatformHost must coordinate settle debounce (including fast unplug/replug) and skip 0x078c during AC plug-in settle.");
        Assert(ctrlCs.Contains("PlugInSettlePolicy.ShouldDeferAdaptiveApplyDuringPlugInSettle", StringComparison.Ordinal) &&
               ctrlCs.Contains("int debounceMs = _host.HandlePowerSourceChanged()", StringComparison.Ordinal),
            "AppController must wire dynamic plug-in settle debounce and apply deferral.");
    }

    private static void TestV167PortableUpdaterSafetyAndRollback()
    {
        // 1. Manifest validator must fail closed when manifest is missing, corrupt, has wrong appId, traversal, or wrong installDir.
        string noManifestDir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(noManifestDir, "PowerTray.exe"), "old-exe");
            File.WriteAllText(Path.Combine(noManifestDir, "thesis.docx"), "precious thesis");
            Assert(!ReleaseUpdateService.TryReadOwnedPortableManifest(noManifestDir, out _, out string missErr) &&
                   missErr.Contains(ReleaseUpdateService.ManifestFileName, StringComparison.Ordinal),
                $"Missing manifest must fail closed: {missErr}");

            // DownloadAndStageUpdateAsync must refuse BEFORE making any HTTP request when manifest is absent.
            bool httpCalled = false;
            using (var http = new System.Net.Http.HttpClient(new StubHttpMessageHandler(_ =>
            {
                httpCalled = true;
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK);
            })))
            using (var svc = new ReleaseUpdateService(http))
            {
                string zipName = ReleaseUpdateService.GetPortableZipFileName("9.9.9");
                string baseUrl = "https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v9.9.9/";
                var check = new UpdateCheckResult(
                    UpdateCheckStatus.UpdateAvailable, "1.6.7", "9.9.9", "notes", ReleaseUpdateService.ReleasesPageUrl,
                    new ReleaseAssetInfo(zipName, baseUrl + zipName, 100),
                    new ReleaseAssetInfo("SHA256SUMS.txt", baseUrl + "SHA256SUMS.txt", 100),
                    "Update", DateTimeOffset.UtcNow,
                    SignatureAsset: new ReleaseAssetInfo("SHA256SUMS.txt.sig", baseUrl + "SHA256SUMS.txt.sig", 100));
                var res = svc.DownloadAndStageUpdateAsync(check, noManifestDir).GetAwaiter().GetResult();
                Assert(!res.Succeeded && !httpCalled, "Missing manifest must abort portable update before any download.");
            }

            File.WriteAllText(Path.Combine(noManifestDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"files\":[\"PowerTray.exe\",\"..\\\\escape.txt\"]}");
            Assert(!ReleaseUpdateService.TryReadOwnedPortableManifest(noManifestDir, out _, out _), "Traversal entry in manifest must fail.");

            File.WriteAllText(Path.Combine(noManifestDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"OtherApp\",\"files\":[\"PowerTray.exe\"]}");
            Assert(!ReleaseUpdateService.TryReadOwnedPortableManifest(noManifestDir, out _, out _), "Wrong appId in manifest must fail.");

            File.WriteAllText(Path.Combine(noManifestDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"installDir\":\"C:\\\\SomewhereElse\\\\PowerTray\",\"files\":[\"PowerTray.exe\"]}");
            Assert(!ReleaseUpdateService.TryReadOwnedPortableManifest(noManifestDir, out _, out _), "Mismatched recorded installDir must fail.");
        }
        finally { Directory.Delete(noManifestDir, true); }

        if (!OperatingSystem.IsWindows()) return;
        string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

        (int ExitCode, string Stdout, string Stderr) RunPs(string scriptPath)
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = psExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            using var p = System.Diagnostics.Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            Assert(p.WaitForExit(20000), "Updater PowerShell test script timed out.");
            return (p.ExitCode, stdout, stderr);
        }

        // 2. Live PowerShell 5.1 SUCCESSFUL portable update inside a shared "Downloads" folder:
        //    thesis.docx & tax-records\2026.pdf MUST remain 100% untouched while Power Tray files update cleanly!
        string outerSuccess = NewTempDir();
        try
        {
            string downloadsDir = Path.Combine(outerSuccess, "Downloads");
            string workRoot = Path.Combine(outerSuccess, "work");
            string stagingDir = Path.Combine(workRoot, "staged");
            Directory.CreateDirectory(Path.Combine(downloadsDir, "de"));
            Directory.CreateDirectory(Path.Combine(downloadsDir, "tax-records"));
            Directory.CreateDirectory(Path.Combine(stagingDir, "de"));

            File.WriteAllText(Path.Combine(downloadsDir, "PowerTray.exe"), "old-exe");
            File.WriteAllText(Path.Combine(downloadsDir, "obsolete.dll"), "old-obsolete");
            File.WriteAllText(Path.Combine(downloadsDir, "de", "PowerTray.resources.dll"), "old-de");
            File.WriteAllText(Path.Combine(downloadsDir, "thesis.docx"), "DO NOT DELETE THESIS");
            File.WriteAllText(Path.Combine(downloadsDir, "tax-records", "2026.pdf"), "DO NOT DELETE TAXES");
            File.WriteAllText(Path.Combine(downloadsDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.6\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\",\"obsolete.dll\",\"de\\\\PowerTray.resources.dll\"]}");

            File.WriteAllText(Path.Combine(stagingDir, "PowerTray.exe"), "new-exe-9.9.9");
            File.WriteAllText(Path.Combine(stagingDir, "de", "PowerTray.resources.dll"), "new-de-9.9.9");

            string script = ReleaseUpdateService.BuildUpdaterScript(downloadsDir, stagingDir, workRoot, "9.9.9", "testuser_none");
            // Replace only the final GUI launch line with a short-lived hidden PowerShell stub that signals the readiness event end-to-end (F37).
            script = script.Replace(
                "$proc = Start-Process -FilePath $exePath -ArgumentList (\"--update-ready-event=$readyEventName\") -WorkingDirectory $rootFull -PassThru",
                "$proc = Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile','-Command',\"`$e=[System.Threading.EventWaitHandle]::OpenExisting('$readyEventName');`$e.Set();`$e.Dispose();Start-Sleep -Seconds 2\" -WindowStyle Hidden -PassThru",
                StringComparison.Ordinal);
            string scriptPath = Path.Combine(workRoot, "Apply-Update.ps1");
            File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(false));

            var (rc, _, err) = RunPs(scriptPath);
            Assert(rc == 0, $"Successful portable update exited {rc}: {err}");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "PowerTray.exe")) == "new-exe-9.9.9", "PowerTray.exe must update.");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "de", "PowerTray.resources.dll")) == "new-de-9.9.9", "Localized DLL must update.");
            Assert(!File.Exists(Path.Combine(downloadsDir, "obsolete.dll")), "Obsolete manifest-owned file must be removed.");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "thesis.docx")) == "DO NOT DELETE THESIS", "Unrelated thesis.docx MUST survive portable update!");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "tax-records", "2026.pdf")) == "DO NOT DELETE TAXES", "Unrelated tax-records/ MUST survive portable update!");
            Assert(ReleaseUpdateService.TryReadOwnedPortableManifest(downloadsDir, out var updatedOwned, out _) &&
                   updatedOwned.Count == 2, "Updated manifest must remain valid and list only Power Tray's new files.");
        }
        finally { Directory.Delete(outerSuccess, true); }

        // 3. Live PowerShell 5.1 ROLLBACK test: failed launch must restore de\PowerTray.resources.dll WITHOUT de\de nesting,
        //    keep thesis.docx untouched, and restore the original manifest.
        string outerRollback = NewTempDir();
        try
        {
            string downloadsDir = Path.Combine(outerRollback, "Downloads");
            string workRoot = Path.Combine(outerRollback, "work");
            string stagingDir = Path.Combine(workRoot, "staged");
            Directory.CreateDirectory(Path.Combine(downloadsDir, "de"));
            Directory.CreateDirectory(Path.Combine(downloadsDir, "tax-records"));
            Directory.CreateDirectory(Path.Combine(stagingDir, "de"));

            File.WriteAllText(Path.Combine(downloadsDir, "PowerTray.exe"), "old-exe");
            File.WriteAllText(Path.Combine(downloadsDir, "de", "PowerTray.resources.dll"), "old-de");
            File.WriteAllText(Path.Combine(downloadsDir, "thesis.docx"), "SAFE THESIS");
            File.WriteAllText(Path.Combine(downloadsDir, "tax-records", "2026.pdf"), "SAFE TAXES");
            string origManifestJson = "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.6\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\",\"de\\\\PowerTray.resources.dll\"]}";
            File.WriteAllText(Path.Combine(downloadsDir, ReleaseUpdateService.ManifestFileName), origManifestJson);

            // Text stub PowerTray.exe fails Start-Process, exercising the unmodified catch rollback path.
            File.WriteAllText(Path.Combine(stagingDir, "PowerTray.exe"), "corrupt-not-pe");
            File.WriteAllText(Path.Combine(stagingDir, "de", "PowerTray.resources.dll"), "new-de");

            string scriptPath = Path.Combine(workRoot, "Apply-Update.ps1");
            File.WriteAllText(scriptPath, ReleaseUpdateService.BuildUpdaterScript(downloadsDir, stagingDir, workRoot, "9.9.9", "testuser_none"), new System.Text.UTF8Encoding(false));

            var (rc, _, _) = RunPs(scriptPath);
            Assert(rc == 1, $"Failed launch rollback must exit 1 (got {rc}).");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "PowerTray.exe")) == "old-exe", "Rollback must restore old PowerTray.exe.");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "de", "PowerTray.resources.dll")) == "old-de", "Rollback must restore de\\PowerTray.resources.dll.");
            Assert(!Directory.Exists(Path.Combine(downloadsDir, "de", "de")), "Rollback must NEVER nest de\\de subfolders!");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "thesis.docx")) == "SAFE THESIS", "Rollback must leave thesis.docx untouched.");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, "tax-records", "2026.pdf")) == "SAFE TAXES", "Rollback must leave tax-records/ untouched.");
            Assert(File.ReadAllText(Path.Combine(downloadsDir, ReleaseUpdateService.ManifestFileName)).Contains("\"1.6.6\"", StringComparison.Ordinal),
                "Rollback must restore the original manifest.");
            Assert(Directory.GetDirectories(outerRollback, "PowerTray-backup-*").Length == 0,
                "Backup dir may be removed once all files are verified restored.");
        }
        finally { Directory.Delete(outerRollback, true); }

        // 4. Partial rollback failure MUST preserve $backupDir instead of deleting user's backup!
        string outerFailKeep = NewTempDir();
        try
        {
            string appDir = Path.Combine(outerFailKeep, "App");
            string workRoot = Path.Combine(outerFailKeep, "work");
            string stagingDir = Path.Combine(workRoot, "staged");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(stagingDir);

            File.WriteAllText(Path.Combine(appDir, "PowerTray.exe"), "old-exe");
            File.WriteAllText(Path.Combine(appDir, "PowerTray.Core.dll"), "old-core-must-survive");
            File.WriteAllText(Path.Combine(appDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.6\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\",\"PowerTray.Core.dll\"]}");
            File.WriteAllText(Path.Combine(stagingDir, "PowerTray.exe"), "corrupt-not-pe");
            File.WriteAllText(Path.Combine(stagingDir, "PowerTray.Core.dll"), "new-core");

            // Simulate a locked/unrestorable file during rollback by injecting a failing throw right before Move-Item in catch.
            string script = ReleaseUpdateService.BuildUpdaterScript(appDir, stagingDir, workRoot, "9.9.9", "testuser_none");
            script = script.Replace(
                "Move-Item -LiteralPath $m.Backup -Destination $m.From -Force",
                "if ($m.Rel -eq 'PowerTray.Core.dll') { throw 'Simulated restore lock' }; Move-Item -LiteralPath $m.Backup -Destination $m.From -Force",
                StringComparison.Ordinal);
            string scriptPath = Path.Combine(workRoot, "Apply-Update.ps1");
            File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(false));

            var (rc, _, _) = RunPs(scriptPath);
            Assert(rc == 1, $"Partial rollback failure must exit 1 (got {rc}).");
            string[] backups = Directory.GetDirectories(outerFailKeep, "PowerTray-backup-*");
            Assert(backups.Length == 1 && File.ReadAllText(Path.Combine(backups[0], "PowerTray.Core.dll")) == "old-core-must-survive",
                "Failed rollback MUST preserve PowerTray-backup-* directory on disk!");
        }
        finally { Directory.Delete(outerFailKeep, true); }
    }

    private static void TestV167InnoUpdaterSpacedDirQuoting()
    {
        if (!OperatingSystem.IsWindows()) return;
        string outer = NewTempDir();
        try
        {
            string spacedInstallDir = Path.Combine(outer, "John Smith", "Power Tray");
            string workRoot = Path.Combine(outer, "work");
            Directory.CreateDirectory(spacedInstallDir);
            Directory.CreateDirectory(workRoot);

            string argsLog = Path.Combine(outer, "captured-args.txt");
            string fakeSetup = Path.Combine(workRoot, "FakeSetup.cmd");
            File.WriteAllText(fakeSetup,
                $"@echo off\r\necho %*>\"{argsLog}\"\r\nexit /b 0\r\n",
                System.Text.Encoding.ASCII);

            string script = ReleaseUpdateService.BuildInnoUpdaterScript(spacedInstallDir, fakeSetup, workRoot, "1.6.7", "testuser_none");
            string scriptPath = Path.Combine(workRoot, "Apply-InnoUpdate.ps1");
            File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(false));

            string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = psExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            using var p = System.Diagnostics.Process.Start(psi)!;
            string stderr = p.StandardError.ReadToEnd();
            Assert(p.WaitForExit(15000) && p.ExitCode == 0, $"Inno updater script failed (rc={p.ExitCode}): {stderr}");

            string rawCmdLine = File.ReadAllText(argsLog).Trim();
            string expectedRaw = $"/SILENT /CLOSEAPPLICATIONS /DIR=\"{spacedInstallDir}\"";
            Assert(rawCmdLine == expectedRaw,
                $"Inno Setup command line must quote spaced /DIR= as '{expectedRaw}', got '{rawCmdLine}'.");
        }
        finally { Directory.Delete(outer, true); }
    }

    private static void TestV167SecurityAndCiIsolationInvariants()
    {
        string root = FindRepoRoot();

        // 1. DefaultDllImportSearchPaths(System32) enforced across Windows, App, and Cli assemblies.
        foreach (string proj in new[] { "PowerTray.Windows", "PowerTray.App", "PowerTray.Cli" })
        {
            string secFile = Path.Combine(root, "src", proj, "AssemblySecurity.cs");
            Assert(File.Exists(secFile) &&
                   File.ReadAllText(secFile).Contains("DefaultDllImportSearchPaths(DllImportSearchPath.System32)", StringComparison.Ordinal),
                $"{proj} must lock P/Invoke resolution with DefaultDllImportSearchPaths(DllImportSearchPath.System32).");
        }

        // 2. Unhandled UI/domain exceptions and Modern Standby suspend attempt bounded fan Auto release.
        string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));
        Assert(appCs.Contains("AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;", StringComparison.Ordinal) &&
               appCs.Contains("TryEmergencyReleaseFansBestEffort", StringComparison.Ordinal) &&
               ctrlCs.Contains("suspendTask.Wait(TimeSpan.FromMilliseconds(1500))", StringComparison.Ordinal),
            "App & AppController must wire bounded fan Auto release on unhandled exceptions and pre-sleep suspend.");

        // 3. Release workflow isolates build (read-only) -> sign (no candidate execution) -> verify-candidate (read-only, no secrets) -> publish (F43/F44).
        string relYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        int buildIdx = relYml.IndexOf("  build:", StringComparison.Ordinal);
        int signJobIdx = relYml.IndexOf("  sign:", StringComparison.Ordinal);
        int verifyJobIdx = relYml.IndexOf("  verify-candidate:", StringComparison.Ordinal);
        int publishJobIdx = relYml.IndexOf("  publish:", StringComparison.Ordinal);
        int secretIdx = relYml.IndexOf("secrets.RELEASE_SIGNING_KEY_PEM", StringComparison.Ordinal);
        Assert(buildIdx >= 0 && signJobIdx > buildIdx && verifyJobIdx > signJobIdx && publishJobIdx > verifyJobIdx &&
               secretIdx > signJobIdx && secretIdx < verifyJobIdx,
            "release.yml must isolate build -> sign (only job with signing secret) -> verify-candidate (read-only, zero secrets) -> publish.");
        Assert(relYml.Contains("PowerTray-$v-portable-win-x64.zip", StringComparison.Ordinal) &&
               relYml.Contains("powertray-install-manifest.json", StringComparison.Ordinal) &&
               relYml.Contains("needs: build", StringComparison.Ordinal) &&
               relYml.Contains("needs: [build, sign, verify-candidate]", StringComparison.Ordinal),
            "release.yml must package renamed portable ZIP containing powertray-install-manifest.json in isolated 4-job workflow.");
    }

    private static void TestBatch2ProcessAnalyticsInvariants()
    {
        string root = FindRepoRoot();
        string appDir = Path.Combine(root, "src", "PowerTray.App");
        string readerCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "ProcessActivityReader.cs"));
        string xaml = File.ReadAllText(Path.Combine(appDir, "ProcessAnalytics.xaml"));
        string cs = File.ReadAllText(Path.Combine(appDir, "ProcessAnalytics.xaml.cs"));
        string appXaml = File.ReadAllText(Path.Combine(appDir, "App.xaml"));

        Assert(readerCs.Contains("[DllImport(\"kernel32.dll\", SetLastError = true)]\r\n    private static extern SafeProcessHandle OpenProcess", StringComparison.Ordinal) ||
               readerCs.Contains("[DllImport(\"kernel32.dll\", SetLastError = true)]\n    private static extern SafeProcessHandle OpenProcess", StringComparison.Ordinal),
            "ProcessActivityReader P/Invokes must set SetLastError = true.");
        Assert(xaml.Contains("CanUserResizeColumns=\"True\"", StringComparison.Ordinal) &&
               xaml.Contains("x:Name=\"ColumnsButton\"", StringComparison.Ordinal) &&
               xaml.Contains("x:Name=\"ClearQueryButton\"", StringComparison.Ordinal),
            "ProcessAnalytics.xaml must allow column resizing and expose column toggle + filter clear button.");
        Assert(cs.Contains("_samplePending", StringComparison.Ordinal) &&
               cs.Contains("_filterDebounce", StringComparison.Ordinal) &&
               cs.Contains("ProcessActivity.SummarizeAll", StringComparison.Ordinal) &&
               cs.Contains("catch (Exception ex)", StringComparison.Ordinal),
            "ProcessAnalytics.xaml.cs must guard Pause->Resume races, debounce filtering, precompute frame totals, and catch unexpected Sample exceptions.");

        var definedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string src in new[] { appXaml, xaml })
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(src, @"x:Key=""([^""]+)"""))
            {
                definedKeys.Add(m.Groups[1].Value);
            }
        }
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(xaml, @"\{StaticResource\s+([^}\s,]+)"))
        {
            Assert(definedKeys.Contains(m.Groups[1].Value), $"ProcessAnalytics.xaml references undefined StaticResource '{m.Groups[1].Value}'.");
        }
    }

    private static void TestBatch1LegacyNonCoolingRestoreReconciles()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var sys = new MockSystemInfoReader();
            var oem = new MockRazerOemControlBackend
            {
                SupportsNonCoolingOemControls = false,
                CurrentFanMode = "Manual",
                Zone2FanModeOverride = "Manual",
            };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true };

            // Cooling-only backend must reject new non-cooling writes before touching journal.
            Assert(!exec.SetOemBatteryChargeLimit(80, ctx).Succeeded && oem.WriteCount == 0, "Cooling-only backend must reject Battery Care write.");
            Assert(!exec.SetOemKeyboardBrightness(50, ctx).Succeeded && oem.WriteCount == 0, "Cooling-only backend must reject keyboard write.");
            Assert(!exec.SetOemLidLogoPower(false, ctx).Succeeded && oem.WriteCount == 0, "Cooling-only backend must reject lid logo write.");
            Assert(!journal.ReadDetailed().Data.HasAnyUnresolvedObligation, "Rejected legacy writes must leave journal clean.");

            // Simulate upgrading from v1.3.x with recorded Battery Care + lighting + manual fan in journal.
            var legacy = new RecoveryJournalData
            {
                HardwareFingerprint = sys.ReadFingerprint(),
                DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(sys.ReadFingerprint()),
                PowerTrayModifiedBatteryLimit = true,
                PendingBatteryLimit = true,
                OriginalBatteryChargeLimitPercent = 100,
                PowerTrayModifiedKeyboardBrightness = true,
                OriginalKeyboardBrightnessPercent = 80,
                PowerTrayModifiedLidLogo = true,
                OriginalLidLogoOn = true,
                PowerTrayModifiedOemFanManual = true,
                PendingOemFanManual = true,
                OriginalOemPerfMode = "Balanced",
            };
            Assert(journal.TrySave(legacy, out _), "Seed legacy journal failed.");

            RestoreSummary summary = exec.RestoreAllDetailed();
            Assert(summary.IsComplete && summary.PendingCount == 0, $"Legacy cooling-only restore must complete (pending={summary.PendingCount}).");
            Assert(oem.CurrentFanMode == "Auto" && oem.WriteCount == 1, "Fan Auto must still be actively restored.");
            Assert(!journal.ReadDetailed().Data.HasAnyUnresolvedObligation, "All legacy obligations must be cleared.");
            Assert(summary.Resources.Any(r => r.ResourceId == "RestoreBatteryCare" && r.Outcome == RestoreResourceOutcome.RetiredUnsupported && r.Message.Contains("Razer Synapse", StringComparison.Ordinal)),
                "Battery Care reconciliation must report RetiredUnsupported (never AlreadyVerified) and advise checking Razer Synapse.");
            Assert(File.Exists(journal.MigrationReceiptPath) && File.ReadAllText(journal.MigrationReceiptPath).Contains("100%", StringComparison.Ordinal),
                "F35: Durable legacy migration receipt must be persisted before retiring legacy journal entries.");
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// Stand-in backend mirroring Win32ThermalFanReader.OemControls.cs on v1.4+:
    /// cooling-only, returning false for every legacy battery-limit and lighting call.
    /// </summary>
    private sealed class CoolingOnlyUpgradeBackend : IRazerOemControlBackend
    {
        public bool IsVerifiedBlade16Available => true;
        public bool SupportsNonCoolingOemControls => false;
        public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error) { error = string.Empty; return true; }
        public bool TrySetFanManualRpm(int rpm, out string error) { error = string.Empty; return true; }
        public bool TrySetBatteryChargeLimit(int percent, out string error) { error = "Not supported."; return false; }
        public bool TrySetKeyboardBrightness(int percent, out string error) { error = "Not supported."; return false; }
        public bool TrySetLidLogoPower(bool enabled, out string error) { error = "Not supported."; return false; }
        public bool TryReadBatteryChargeLimit(out int percent) { percent = 0; return false; }
        public bool TryReadKeyboardBrightness(out int percent) { percent = 0; return false; }
        public bool TryReadLidLogoPower(out bool enabled) { enabled = false; return false; }
        public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode) { perfMode = "Balanced"; fanMode = "Auto"; return true; }
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            state = new RazerDualZoneFanModeState("Balanced", "Auto", "Balanced", "Auto");
            return true;
        }
        public bool TryConfirmBothZonesFanAuto() => true;
    }

    private static void TestBatch1VerbatimV123JsonUpgradeMigration()
    {
        string dir = NewTempDir();
        try
        {
            var sys = new MockSystemInfoReader();
            HardwareFingerprint fp = sys.ReadFingerprint();
            string deviceKey = RecoveryJournalData.ComputeDeviceIdentityKey(fp);
            var power = new MockPowerBackend();
            Guid origGuid = power.ReadActiveSchemeSettings()!.SchemeGuid;

            // Path A: Verbatim v1.2.3 journal JSON containing ONLY legacy non-cooling records (no newer v1.4+ fields).
            string v123LegacyOnlyJson = $$"""
            {
              "schemaVersion": 2,
              "generation": 4,
              "operationId": "v123-battery-care-op",
              "deviceIdentityKey": "{{deviceKey}}",
              "completedClean": false,
              "updatedAtUtc": "2026-12-20T18:00:00+00:00",
              "originalGpuPreferenceRawValues": {},
              "hasPendingTransaction": false,
              "powerTrayModifiedScheme": false,
              "powerTrayModifiedOverlay": false,
              "powerTrayModifiedRefreshRate": false,
              "powerTrayModifiedOemFan": false,
              "powerTrayModifiedBatteryLimit": true,
              "originalBatteryChargeLimitPercent": 100,
              "powerTrayModifiedKeyboardBrightness": true,
              "originalKeyboardBrightnessPercent": 75,
              "powerTrayModifiedLidLogo": true,
              "originalLidLogoOn": true,
              "pendingScheme": false,
              "pendingOverlay": false,
              "pendingRefreshRate": false,
              "pendingGpuPreferences": false,
              "powerTrayModifiedOemFanManual": false,
              "pendingOemFanManual": false,
              "pendingOemPerfPreset": false,
              "pendingBatteryLimit": false,
              "pendingKeyboardBrightness": false,
              "pendingLidLogo": false,
              "hasLegacyAmbiguousPending": false,
              "retainedOnCleanExit": true
            }
            """;

            string pathA = Path.Combine(dir, "journal-a.json");
            File.WriteAllText(pathA, v123LegacyOnlyJson);
            var journalA = new RecoveryJournal(pathA);
            var oem = new CoolingOnlyUpgradeBackend();
            var execA = new SafeExecutor(new SafeCore(), journalA, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);

            Assert(execA.TryRetireLegacyNonCoolingRecords(out string? advisoryA) && advisoryA is not null,
                "Startup migration must retire verbatim v1.2.3 non-cooling records.");
            Assert(advisoryA!.Contains("100%", StringComparison.Ordinal) &&
                   advisoryA.Contains("75%", StringComparison.Ordinal) &&
                   advisoryA.Contains("On", StringComparison.Ordinal) &&
                   advisoryA.Contains("Razer Synapse", StringComparison.Ordinal),
                $"Startup migration advisory must surface original values and Synapse hint, got: {advisoryA}");
            JournalReadResult afterA = journalA.ReadDetailed();
            Assert(afterA.IsReadable && !afterA.Data.HasAnyUnresolvedObligation,
                "Journal with only legacy v1.2.3 non-cooling records must be completely clean after migration.");
            Assert(!execA.TryRetireLegacyNonCoolingRecords(out _), "Second migration call must be a no-op.");

            // Path B: Verbatim v1.2.3 journal JSON with legacy Battery Care PLUS active Windows scheme change.
            string v123MixedJson = $$"""
            {
              "schemaVersion": 2,
              "generation": 7,
              "operationId": "v123-mixed-op",
              "deviceIdentityKey": "{{deviceKey}}",
              "completedClean": false,
              "updatedAtUtc": "2026-12-20T19:00:00+00:00",
              "originalActiveSchemeGuid": "{{origGuid}}",
              "originalActiveSchemeName": "Balanced",
              "originalGpuPreferenceRawValues": {},
              "hasPendingTransaction": false,
              "powerTrayModifiedScheme": true,
              "powerTrayModifiedBatteryLimit": true,
              "originalBatteryChargeLimitPercent": 100,
              "retainedOnCleanExit": true
            }
            """;

            string pathB = Path.Combine(dir, "journal-b.json");
            File.WriteAllText(pathB, v123MixedJson);
            var journalB = new RecoveryJournal(pathB);
            var execB = new SafeExecutor(new SafeCore(), journalB, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);

            Assert(execB.TryRetireLegacyNonCoolingRecords(out string? advisoryB) && advisoryB is not null &&
                   advisoryB.Contains("100%", StringComparison.Ordinal),
                "Mixed v1.2.3 migration must retire Battery Care and report 100% baseline.");
            JournalReadResult afterB = journalB.ReadDetailed();
            Assert(afterB.IsReadable && afterB.Data.PowerTrayModifiedScheme && !afterB.Data.PowerTrayModifiedBatteryLimit,
                "Mixed migration must preserve active Windows power scheme obligation.");
            RestoreSummary restoreB = execB.RestoreAllDetailed();
            Assert(restoreB.IsComplete && restoreB.PendingCount == 0,
                $"Restore after mixed migration must complete cleanly (pending={restoreB.PendingCount}).");

            // Path C: Direct RestoreAllDetailed() on verbatim v1.2.3 JSON (e.g. CLI restore / uninstall) without startup migration first.
            string pathC = Path.Combine(dir, "journal-c.json");
            File.WriteAllText(pathC, v123LegacyOnlyJson);
            var execC = new SafeExecutor(new SafeCore(), new RecoveryJournal(pathC), power, new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            RestoreSummary restoreC = execC.RestoreAllDetailed();
            Assert(restoreC.IsComplete && restoreC.PendingCount == 0 &&
                   restoreC.Resources.All(r => r.IsResolved) &&
                   restoreC.Resources.Any(r => r.ResourceId == "RestoreBatteryCare" && r.Message.Contains("100%", StringComparison.Ordinal) && r.Message.Contains("Razer Synapse", StringComparison.Ordinal)),
                $"Direct RestoreAllDetailed on verbatim v1.2.3 JSON must complete cleanly without CrashGuard trap (pending={restoreC.PendingCount}).");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestBatch1UsbPdLimitedRespectsDwell()
    {
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            LimitedExternalProfile = ProfileId.Portable,
            MinimumProfileDwellSeconds = 30,
        };

        DateTimeOffset t0 = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
        gov.MarkApplied(ProfileId.Balanced, 0, t0, cfg.PowerStrategy);

        // First UsbPdLimited tick (+5s) -> sourceTransition bypasses 30s dwell immediately!
        TelemetrySnapshot s1 = Supply(5, 100, 0, 1) with { CapturedAtUtc = t0.AddSeconds(5) };
        s1 = s1 with
        {
            Battery = s1.Battery with
            {
                IsOnAcPower = s1.Battery.IsOnAcPower with { TimestampUtc = t0.AddSeconds(5) },
                SignedRateMw = s1.Battery.SignedRateMw with { TimestampUtc = t0.AddSeconds(5) },
            },
            ThermalOverride = s1.Thermal with
            {
                EcChargerWatts = s1.Thermal.EcChargerWatts with { TimestampUtc = t0.AddSeconds(5) },
            },
        };
        GovernorDecision d1 = gov.Evaluate(s1, cfg, fingerprintValid: true, hasConflict: false);
        Assert(d1.TargetProfile == ProfileId.Portable && d1.ShouldApply, "First UsbPdLimited tick must bypass dwell via sourceTransition.");
        gov.MarkApplied(ProfileId.Portable, 0, t0.AddSeconds(5), cfg.PowerStrategy);

        // 10s later (same connection gen=1, same UsbPdLimited): user changes LimitedExternalProfile to Balanced -> MUST wait for 30s dwell!
        cfg.LimitedExternalProfile = ProfileId.Balanced;
        TelemetrySnapshot s2 = s1 with
        {
            CapturedAtUtc = t0.AddSeconds(15),
            Battery = s1.Battery with
            {
                IsOnAcPower = s1.Battery.IsOnAcPower with { TimestampUtc = t0.AddSeconds(15) },
                SignedRateMw = s1.Battery.SignedRateMw with { TimestampUtc = t0.AddSeconds(15) },
            },
            ThermalOverride = s1.Thermal with
            {
                EcChargerWatts = s1.Thermal.EcChargerWatts with { TimestampUtc = t0.AddSeconds(15) },
            },
        };
        GovernorDecision d2 = gov.Evaluate(s2, cfg, fingerprintValid: true, hasConflict: false);
        Assert(d2.TargetProfile == ProfileId.Balanced && !d2.ShouldApply,
            "Subsequent UsbPdLimited tick within 30s dwell must NOT bypass dwell as a fake sourceTransition.");

        // After 30s dwell (+36s) -> now applies cleanly!
        TelemetrySnapshot s3 = s1 with
        {
            CapturedAtUtc = t0.AddSeconds(36),
            Battery = s1.Battery with
            {
                IsOnAcPower = s1.Battery.IsOnAcPower with { TimestampUtc = t0.AddSeconds(36) },
                SignedRateMw = s1.Battery.SignedRateMw with { TimestampUtc = t0.AddSeconds(36) },
            },
            ThermalOverride = s1.Thermal with
            {
                EcChargerWatts = s1.Thermal.EcChargerWatts with { TimestampUtc = t0.AddSeconds(36) },
            },
        };
        GovernorDecision d3 = gov.Evaluate(s3, cfg, fingerprintValid: true, hasConflict: false);
        Assert(d3.TargetProfile == ProfileId.Balanced && d3.ShouldApply,
            "After 30s dwell expires on UsbPdLimited, policy change should apply.");
    }

    private static void TestBatch1UsbPdLowInputLatchDetection()
    {
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            PowerStrategy = PowerControlStrategy.DuplicatedScheme,
            DrainAverageWindowSeconds = 30,
        };

        GovernorDecision RunScenario(int rateMw, double cpuW, GpuAdapterInfo dgpu)
        {
            var g = new AdaptiveGovernor();
            GovernorDecision d = null!;
            for (int i = 0; i <= 18; i++)
            {
                TelemetrySnapshot baseSnap = Supply(i * 5, 100, rateMw);
                TelemetrySnapshot snap = baseSnap with
                {
                    Battery = baseSnap.Battery with { CurrentCapacityMwh =
                        Measurement<uint>.Ok((uint)(60000 + rateMw * i * 5 / 3600), "pack", MeasurementQuality.Measured, "mWh", baseSnap.CapturedAtUtc) },
                    Gpus = new[] { dgpu },
                    CpuPowerOverride = new CpuPowerSnapshot(
                        Measurement<double>.Ok(cpuW, "RAPL", MeasurementQuality.Measured, "W", baseSnap.CapturedAtUtc),
                        Measurement<double>.Unavailable("RAPL", "W"),
                        Measurement<double>.Unavailable("RAPL", "W")),
                };
                d = g.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
                if (d.ShouldApply) g.MarkApplied(d.TargetProfile, d.DrainConstraintStep, d.TimestampUtc, cfg.PowerStrategy);
            }
            return d;
        }

        var dgpuSleep = new GpuAdapterInfo("RTX 4080", "1", "NVIDIA", "PCI\\1", true, false, GpuPowerState.SleepingD3, false, Array.Empty<string>());
        var dgpuAwakeLow = dgpuSleep with { PowerState = GpuPowerState.AwakeD0Idle, PowerWatts = 5.0 };
        var dgpuHeavy = dgpuSleep with { PowerState = GpuPowerState.AwakeD0Active, PowerWatts = 40.0, UtilizationPercent = 70.0 };

        // Case A: 34 W drain with 18 W CPU + sleeping dGPU -> PD low-input latch!
        GovernorDecision latchSleep = RunScenario(-34000, 18.0, dgpuSleep);
        Assert(latchSleep.SupplyWarning is not null &&
               latchSleep.SupplyWarning.Contains("USB-C PD low-input latch", StringComparison.OrdinalIgnoreCase) &&
               latchSleep.SupplyWarning.Contains("18.0 W", StringComparison.Ordinal) &&
               latchSleep.SupplyWarning.Contains("other USB-C port", StringComparison.OrdinalIgnoreCase),
            $"Expected PD latch diagnosis (asleep dGPU), got: {latchSleep.SupplyWarning}");

        // Case B: 34 W drain with 18 W CPU + 5 W awake dGPU (23 W <= 30 W) -> PD latch + awake dGPU hint!
        GovernorDecision latchAwake = RunScenario(-34000, 18.0, dgpuAwakeLow);
        Assert(latchAwake.SupplyWarning is not null &&
               latchAwake.SupplyWarning.Contains("USB-C PD low-input latch", StringComparison.OrdinalIgnoreCase) &&
               latchAwake.SupplyWarning.Contains("23.0 W", StringComparison.Ordinal) &&
               latchAwake.SupplyWarning.Contains("dGPU awake", StringComparison.OrdinalIgnoreCase),
            $"Expected PD latch diagnosis (awake dGPU), got: {latchAwake.SupplyWarning}");

        // Case C: 34 W drain with 25 W CPU + 40 W dGPU (65 W > 30 W) -> legitimate heavy load, NOT a latch!
        GovernorDecision heavyLoad = RunScenario(-34000, 25.0, dgpuHeavy);
        Assert(heavyLoad.SupplyWarning is not null &&
               !heavyLoad.SupplyWarning.Contains("low-input latch", StringComparison.OrdinalIgnoreCase) &&
               heavyLoad.SupplyWarning.Contains("Discrete GPU is awake", StringComparison.OrdinalIgnoreCase),
            $"Heavy 65 W load must not be mislabeled as PD latch: {heavyLoad.SupplyWarning}");

        // Case D: 12 W drain (< 20 W) with 15 W CPU -> ordinary supply warning, NOT a latch!
        GovernorDecision lightDrain = RunScenario(-12000, 15.0, dgpuSleep);
        Assert(lightDrain.SupplyWarning is not null &&
               !lightDrain.SupplyWarning.Contains("low-input latch", StringComparison.OrdinalIgnoreCase),
            $"12 W drain must not trigger PD latch diagnosis: {lightDrain.SupplyWarning}");
    }

    private static void TestBatch1NonHybridWithoutEppClass1()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var power = new MockPowerBackend { OmitEppClass1 = true };
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());

            // Non-hybrid system with both AcEppClass1 & DcEppClass1 null -> must apply, verify, roll back, and restore cleanly!
            OperationResult applyOk = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ValidLevel1Ctx(), alsoApplyPreferredRefreshRate: false);
            Assert(applyOk.Succeeded && applyOk.WasVerifiedByReadBack, $"Non-hybrid Portable apply failed: {applyOk.Message}");

            var before = power.ReadActiveSchemeSettings();
            var backup = ManagedPlanBackup.Capture(before);
            Assert(backup is not null && backup.Ac.Epp1 is null && backup.Dc.Epp1 is null && backup.Ac.Valid && backup.Dc.Valid,
                "ManagedPlanBackup must capture non-hybrid null Epp1 cleanly.");

            // Half-missing EppClass1 (AC present, DC null) must still be rejected by Capture!
            var halfSnapshot = before! with { AcEppClass1 = new WindowsPercent(50), DcEppClass1 = null };
            Assert(ManagedPlanBackup.Capture(halfSnapshot) is null, "Half-missing EppClass1 must be rejected by ManagedPlanBackup.Capture.");

            // Interrupted update on non-hybrid system rolls back cleanly.
            power.PartialPolicyFailures = 1;
            OperationResult failRes = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Eco), PowerControlStrategy.DuplicatedScheme, ValidLevel1Ctx(), alsoApplyPreferredRefreshRate: false);
            Assert(!failRes.Succeeded && failRes.RolledBack && power.ReadActiveSchemeSettings() == before,
                "Non-hybrid rollback must restore previous values cleanly.");

            RestoreSummary restored = exec.RestoreAllDetailed();
            Assert(restored.IsComplete, "Non-hybrid restore must complete.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestBatch1LockAndForensicInvariants()
    {
        string root = FindRepoRoot();
        string oemCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Safety", "SafeExecutor.OemControls.cs"));
        string tfCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ThermalFanReader.cs"));
        string tfOemCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ThermalFanReader.OemControls.cs"));
        string batCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32BatteryReader.cs"));
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));
        string pwrCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32PowerBackend.cs"));

        Assert(System.Text.RegularExpressions.Regex.Matches(oemCs, @"lock\s*\(_fanDispatchLock\)").Count >= 3,
            "SafeExecutor.OemControls must serialize manual writes AND both failure-rollback Auto writes under _fanDispatchLock.");
        Assert(tfCs.Contains("Monitor.TryEnter(_lock, TimeSpan.FromMilliseconds(400))", StringComparison.Ordinal) &&
               !tfCs.Contains("ReadThermalAndFans(bool allowEcHid, bool requireFresh)\r\n    {\r\n        lock (_lock)", StringComparison.Ordinal) &&
               !tfCs.Contains("ReadThermalAndFans(bool allowEcHid, bool requireFresh)\n    {\n        lock (_lock)", StringComparison.Ordinal),
            "Win32ThermalFanReader read paths must use bounded Monitor.TryEnter.");
        Assert(tfOemCs.Contains("public bool SupportsNonCoolingOemControls => false;", StringComparison.Ordinal) &&
               !tfOemCs.Contains("lock (_lock)", StringComparison.Ordinal),
            "Win32ThermalFanReader.OemControls must declare SupportsNonCoolingOemControls=false and use bounded Monitor.TryEnter.");
        Assert(batCs.Contains("TimeSpan.FromSeconds(90)", StringComparison.Ordinal),
            "Win32BatteryReader must retain 90-second rolling capacity history for coarse fuel gauges.");
        Assert(ctrlCs.Contains("\"SUPPLY_WARN\"", StringComparison.Ordinal) &&
               ctrlCs.Contains("ActivePowerSettings = _host.Power.ReadActiveSchemeSettings()", StringComparison.Ordinal),
            "AppController must log SUPPLY_WARN forensics and refresh ActivePowerSettings after verified Adaptive apply.");
        Assert(pwrCs.Contains("WriteOptionalAcDc(\"PERFEPP1\"", StringComparison.Ordinal) &&
               pwrCs.Contains("ErrorFileNotFound", StringComparison.Ordinal) &&
               pwrCs.Contains("ErrorNotFound", StringComparison.Ordinal),
            "Win32PowerBackend must tolerate missing PERFEPP1 on non-hybrid CPUs only on explicit NotFound error codes.");
    }

    private static void TestAuditWave1F01ForeignFanObligationQuarantined()
    {
        // Probe 05 replay: a foreign-device or missing-identity persisted fan obligation MUST be quarantined
        // with ZERO HID writes on watchdog ticks, suspend, resume, reconnect, shutdown, or RestoreAllDetailed.
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var foreignFp = new HardwareFingerprint("OtherVendor", "OtherLaptop", "OtherBoard", "1.0", "OtherCpu", 19045);
            var foreignData = new RecoveryJournalData
            {
                DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(foreignFp),
                HardwareFingerprint = foreignFp,
                PendingOemFanManual = true,
                PowerTrayModifiedOemFanManual = true,
                OriginalOemPerfMode = "Balanced",
            };
            Assert(journal.TrySave(foreignData, out string saveErr), $"Seed save failed: {saveErr}");

            var oem = new MockRazerOemControlBackend { CurrentFanMode = "Manual" };
            var sys = new MockSystemInfoReader();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);

            coord.SeedFromJournal(journal.ReadDetailed().Data);
            FanControlStatus st = coord.GetStatus();
            Assert(st.IsQuarantinedForeignObligation &&
                   st.RecoveryOwnership == FanRecoveryOwnership.ForeignOrMissingIdentity &&
                   st.BlocksManualRequests &&
                   !st.NeedsSupervision &&
                   st.State == FanControlState.RecoveryPending &&
                   oem.WriteCount == 0,
                $"Foreign journal must quarantine without writes (ownership={st.RecoveryOwnership}, needsSup={st.NeedsSupervision}, writes={oem.WriteCount}).");

            // Watchdog ticks (fresh, stale, high temp), suspend, resume, reconnect, and emergency Auto must emit ZERO writes!
            coord.EvaluateTelemetryTick(2400, 2400, 90, mono.ElapsedSeconds, 85, mono.ElapsedSeconds, ecSensorsEnabled: true, nowUtc: clock.UtcNow);
            mono.Advance(TimeSpan.FromSeconds(20));
            coord.EvaluateTelemetryTick(null, null, null, null, null, null, ecSensorsEnabled: false, nowUtc: clock.UtcNow);
            coord.HandleSuspend();
            coord.HandleResume();
            coord.NotifyDeviceReconnected();
            OperationResult emRes = coord.RequestAutoRevert("Shutdown attempt", RazerSafePerfPreset.Balanced, isEmergency: true);
            Assert(!emRes.Succeeded && oem.WriteCount == 0,
                $"Quarantined foreign record must refuse automatic HID writes (writes={oem.WriteCount}).");

            // Manual fan apply must stay blocked while quarantined.
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };
            OperationResult manRes = coord.RequestManualRpm(2600, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!manRes.Succeeded && oem.WriteCount == 0, "Manual RPM must remain blocked while foreign record is quarantined.");

            // RestoreAllDetailed must defer foreign record with zero writes and SyncAfterRestore must keep quarantine.
            RestoreSummary restore = exec.RestoreAllDetailed();
            Assert(!restore.IsComplete && oem.WriteCount == 0 && journal.ReadDetailed().Data.HasFanSafetyObligation,
                $"RestoreAllDetailed must defer foreign record with zero writes (writes={oem.WriteCount}).");
            coord.SyncAfterRestore(journal.ReadDetailed().Data, fanWasVerifiedAuto: false);
            Assert(coord.GetStatus().IsQuarantinedForeignObligation && oem.WriteCount == 0,
                "SyncAfterRestore must preserve quarantine on foreign journal.");

            // Missing-identity persisted record (null fingerprint & null DeviceIdentityKey) must also quarantine.
            string jPath2 = Path.Combine(dir, "journal-noid.json");
            var journal2 = new RecoveryJournal(jPath2);
            Assert(journal2.TrySave(new RecoveryJournalData { PendingOemFanManual = true, PowerTrayModifiedOemFanManual = true }, out _), "Save no-id journal.");
            var oem2 = new MockRazerOemControlBackend { CurrentFanMode = "Manual" };
            var exec2 = new SafeExecutor(new SafeCore(), journal2, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem2);
            var coord2 = new FanControlCoordinator(exec2, new OemThermalWatchdog(mono), clock, mono);
            coord2.SeedFromJournal(journal2.ReadDetailed().Data);
            coord2.HandleSuspend();
            Assert(coord2.GetStatus().IsQuarantinedForeignObligation && oem2.WriteCount == 0,
                "Persisted fan record with missing device identity must quarantine with zero writes.");

            // Positive controls: (a) MATCHING persisted obligation still auto-reverts on stale telemetry;
            // (b) LocalLiveSession still auto-reverts immediately on thermal threshold even if journal disappears.
            string jPath3 = Path.Combine(dir, "journal-match.json");
            var journal3 = new RecoveryJournal(jPath3);
            Assert(journal3.TrySave(new RecoveryJournalData
            {
                DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(sys.Fingerprint),
                HardwareFingerprint = sys.Fingerprint,
                PendingOemFanManual = true,
                PowerTrayModifiedOemFanManual = true,
            }, out _), "Save matching journal.");
            var oem3 = new MockRazerOemControlBackend { CurrentFanMode = "Manual" };
            var exec3 = new SafeExecutor(new SafeCore(), journal3, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem3);
            var coord3 = new FanControlCoordinator(exec3, new OemThermalWatchdog(mono), clock, mono);
            coord3.SeedFromJournal(journal3.ReadDetailed().Data);
            Assert(coord3.GetStatus().RecoveryOwnership == FanRecoveryOwnership.MatchedPersistedObligation && coord3.GetStatus().NeedsSupervision,
                "Matching persisted obligation must remain actively supervised.");
            OperationResult matchRevert = coord3.RequestAutoRevert("Matching shutdown", RazerSafePerfPreset.Balanced, isEmergency: true);
            Assert(matchRevert.Succeeded && oem3.CurrentFanMode == "Auto" && oem3.WriteCount > 0,
                $"Matching persisted obligation must revert to Auto cleanly: {matchRevert.Message}");

            // Active LocalLiveSession reverts cleanly even if primary journal is deleted mid-session.
            Assert(coord3.RequestManualRpm(2800, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true).Succeeded, "Local live manual apply.");
            Assert(coord3.GetStatus().RecoveryOwnership == FanRecoveryOwnership.LocalLiveSession, "Live apply must set LocalLiveSession ownership.");
            File.Delete(jPath3);
            coord3.EvaluateTelemetryTick(2800, 2800, 84, mono.ElapsedSeconds, 60, mono.ElapsedSeconds, ecSensorsEnabled: true, nowUtc: clock.UtcNow);
            Assert(oem3.CurrentFanMode == "Auto", "Active LocalLiveSession must still revert to Auto at >=82C even if journal is gone.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave1F21DiagnosticsExportRedactsBareExeVramAndCustomSchemes()
    {
        // Probe 04 replay + structural export redaction canaries.
        var safeCore = new SafeCore();
        var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true };
        SafeCoreDecision dec = safeCore.Validate(
            SafeOperationId.SetUserGpuPreferenceHkcu,
            ctx,
            gpuPrefExePath: @"C:\Apps\PrivateProject.exe",
            gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated);
        Assert(dec.Approved, "SafeCore should approve valid local exe path.");

        IReadOnlyList<string> auditEntries = safeCore.GetRecentAuditEntries(50);
        Assert(auditEntries.All(line => !line.Contains("PrivateProject", StringComparison.OrdinalIgnoreCase)),
            $"SafeCore audit trail must not record raw private basename: {string.Join(" | ", auditEntries)}");

        Guid customSchemeGuid = new("11111111-2222-3333-4444-555555555555");
        var inv = new SystemInventory(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            Fingerprint: new MockSystemInfoReader().Fingerprint,
            WindowsDisplayVersion: "26H2",
            OsArchitecture: "X64",
            BiosReleaseDate: "09/19/2023",
            CpuTopology: new MockSystemInfoReader().Topology,
            Gpus: new[]
            {
                new GpuAdapterInfo(
                    "NVIDIA GeForce RTX 4080 Laptop GPU", "560.0", "NVIDIA", "PCI\\VEN_10DE",
                    IsDiscrete: true, IsIntegrated: false, PowerState: GpuPowerState.AwakeD0Active,
                    HasAttachedDisplay: false, AttachedDisplays: Array.Empty<string>(),
                    UtilizationPercent: 18.0, DedicatedVramUsedMb: 900.0, DedicatedVramTotalMb: 12282.0,
                    ActiveVramProcesses: new[] { "SecretVramApp (512 MB)", "chrome (240 MB)", "dwm (80 MB)" }),
            },
            CurrentDisplayModes: Array.Empty<DisplayModeInfo>(),
            AvailablePrimaryRefreshRates: Array.Empty<DisplayModeInfo>(),
            RazerUsbDevices: Array.Empty<RazerDeviceInfo>(),
            PowerSchemes: new[]
            {
                new PowerSchemeInfo(WindowsPowerGuids.BalancedScheme, "Balanced", false, false),
                new PowerSchemeInfo(customSchemeGuid, "Acme Confidential Render Plan", true, false),
            },
            ActivePowerSettings: new PowerPlanSettingsSnapshot(
                customSchemeGuid, "Acme Confidential Render Plan",
                new WindowsPercent(50), new WindowsPercent(50), null, null,
                CpuBoostMode.EfficientEnabled, CpuBoostMode.EfficientEnabled,
                new WindowsPercent(5), new WindowsPercent(5),
                new WindowsPercent(100), new WindowsPercent(100),
                PcieAspmMode.Off, PcieAspmMode.Off,
                WindowsPowerModeOverlay.Balanced, WindowsPowerModeOverlay.Balanced),
            Conflicts: Array.Empty<ConflictEntry>(),
            GpuPreferences: new[]
            {
                new GpuPreferenceEntry(@"C:\Apps\PrivateProject.exe", "PrivateProject", GpuPreferenceMode.PowerSavingIntegrated, true, false),
                new GpuPreferenceEntry(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome", GpuPreferenceMode.PowerSavingIntegrated, true, true),
            },
            Battery: new MockBatteryReader().Snapshot,
            IsElevatedProcess: false);

        var auditWithBareLegacy = auditEntries.Concat(new[] { "Legacy entry mentioned PrivateLegacyTool.exe directly." }).ToList();
        var decision = new GovernorDecision(
            TimestampUtc: DateTimeOffset.UtcNow,
            State: GovernorState.Portable,
            TargetProfile: ProfileId.Portable,
            EffectivePolicy: ProfileCatalog.Get(ProfileId.Portable),
            ClassifiedSource: PowerSourceKind.UsbPdLimited,
            DrainConstraintStep: 0,
            ShouldApply: false,
            Headline: "Checking TopSecretWorker.exe",
            Reasons: new[] { "Seen chrome.exe and InternalDaemon.exe" },
            Warnings: new[] { "Custom app MySecretTool.exe awake" });

        string exported = DiagnosticsRedactor.SerializeSafeDiagnosticsExport(
            version: AppVersionInfo.Current,
            accessLevel: AccessLevel.Level1WindowsSafe,
            inventory: inv,
            capabilities: Array.Empty<CapabilityEntry>(),
            journalStatus: JournalReadStatus.Valid,
            journalOriginalGpuPreferenceKeys: new[] { @"C:\Apps\PrivateProject.exe" },
            journalHasPending: false,
            journalHasFanObligation: false,
            journalHasRecordedChanges: true,
            journalOriginalSchemeName: "Acme Confidential Render Plan",
            safeCoreAudit: auditWithBareLegacy,
            recentDecision: decision,
            userName: "alice",
            machineName: "ALICE-PC");

        // Export must remain strictly valid JSON after redaction.
        using (var doc = System.Text.Json.JsonDocument.Parse(exported))
        {
            Assert(doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object, "Export must parse as JSON object.");
        }

        foreach (string forbidden in new[]
        {
            "PrivateProject", "PrivateLegacyTool", "SecretVramApp",
            "Confidential Render", "TopSecretWorker", "InternalDaemon", "MySecretTool"
        })
        {
            Assert(!exported.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                $"F21: Diagnostics export leaked '{forbidden}': {exported}");
        }

        Assert(exported.Contains("chrome.exe", StringComparison.OrdinalIgnoreCase) &&
               exported.Contains("chrome (240 MB)", StringComparison.OrdinalIgnoreCase) &&
               exported.Contains("\"Balanced\"", StringComparison.Ordinal) &&
               exported.Contains("[REDACTED_PROC#", StringComparison.Ordinal) &&
               exported.Contains("[CUSTOM_SCHEME#", StringComparison.Ordinal),
            "F21: Allowlisted apps, Balanced scheme, and hashed redaction tokens must be preserved.");
    }

    private static void TestAuditWave1F28D3dkmtAdapterHandleLifecycle()
    {
        var adapters = new[]
        {
            new EnumeratedD3dkmtAdapter(101, 0, 0x1001),
            new EnumeratedD3dkmtAdapter(102, 0, 0x1002),
            new EnumeratedD3dkmtAdapter(103, 0, 0x1003),
        };

        // Case A: Exact match on index 0 (early return) -> ALL 3 handles MUST close exactly once!
        var closedA = new List<uint>();
        var resA = D3dkmtAdapterSelection.DiscoverDiscreteAdapterLuid(
            adapters,
            "RTX 4080",
            h => h switch
            {
                101 => ("NVIDIA GeForce RTX 4080 Laptop GPU", 12UL * 1024 * 1024 * 1024),
                102 => ("Intel(R) UHD Graphics", 128UL * 1024 * 1024),
                _ => ("Microsoft Basic Render Driver", 0UL),
            },
            h => closedA.Add(h));
        Assert(resA.LuidTag == "luid_0x00000000_0x00001001" && resA.DedicatedVramMb == 12288,
            $"Expected index-0 LUID match, got {resA}.");
        Assert(closedA.Count == 3 && closedA.SequenceEqual(new uint[] { 101, 102, 103 }),
            $"F28: Early match on index 0 must still close all 3 adapter handles once (closed=[{string.Join(",", closedA)}]).");

        // Case B: Exact match on index 1 -> ALL 3 handles closed once.
        var closedB = new List<uint>();
        var resB = D3dkmtAdapterSelection.DiscoverDiscreteAdapterLuid(
            adapters,
            "RTX 4080",
            h => h switch
            {
                101 => ("Intel(R) UHD Graphics", 128UL * 1024 * 1024),
                102 => ("NVIDIA GeForce RTX 4080 Laptop GPU", 12UL * 1024 * 1024 * 1024),
                _ => ("Microsoft Basic Render Driver", 0UL),
            },
            h => closedB.Add(h));
        Assert(resB.LuidTag == "luid_0x00000000_0x00001002" && closedB.Count == 3 && closedB.SequenceEqual(new uint[] { 101, 102, 103 }),
            $"F28: Index-1 match must close all 3 handles once (closed=[{string.Join(",", closedB)}]).");

        // Case C: Fallback match (no exact name) -> vendor fallback chosen and all 3 closed once.
        var closedC = new List<uint>();
        var resC = D3dkmtAdapterSelection.DiscoverDiscreteAdapterLuid(
            adapters,
            "Unknown GPU",
            h => h switch
            {
                101 => ("Intel(R) UHD Graphics", 128UL * 1024 * 1024),
                102 => ("AMD Radeon RX 7900M", 16UL * 1024 * 1024 * 1024),
                _ => ("Microsoft Basic Render Driver", 0UL),
            },
            h => closedC.Add(h));
        Assert(resC.LuidTag == "luid_0x00000000_0x00001002" && closedC.Count == 3,
            $"F28: Fallback path must close all 3 handles once (closed=[{string.Join(",", closedC)}]).");

        // Case D: Exception thrown mid-loop -> ALL 3 handles STILL closed once!
        var closedD = new List<uint>();
        bool threw = false;
        try
        {
            D3dkmtAdapterSelection.DiscoverDiscreteAdapterLuid(
                adapters,
                "RTX 4080",
                h => h == 102 ? throw new InvalidOperationException("Simulated query failure") : ("Intel", 0UL),
                h => closedD.Add(h));
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Assert(threw && closedD.Count == 3 && closedD.SequenceEqual(new uint[] { 101, 102, 103 }),
            $"F28: Exception mid-loop must still close all 3 handles once (threw={threw}, closed=[{string.Join(",", closedD)}]).");

        // Case E: One close failure must not prevent remaining handles from closing!
        var closedE = new List<uint>();
        D3dkmtAdapterSelection.DiscoverDiscreteAdapterLuid(
            adapters,
            "RTX 4080",
            _ => ("None", 0UL),
            h =>
            {
                closedE.Add(h);
                if (h == 101) throw new InvalidOperationException("Simulated close failure");
            });
        Assert(closedE.Count == 3 && closedE.SequenceEqual(new uint[] { 101, 102, 103 }),
            $"F28: Failing close on handle 101 must not leak handles 102 & 103 (closed=[{string.Join(",", closedE)}]).");
    }

    private static void TestAuditWave1F36F38UpdaterBomUnicodeAndOwnership()
    {
        // 1. F36: IsInnoSetupInstall rejects directories that contain a contradictory portable/script manifest.
        string conflictDir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(conflictDir, "unins000.exe"), "stub-unins");
            Assert(ReleaseUpdateService.IsInnoSetupInstall(conflictDir), "Pure Inno install with unins000.exe must return true.");
            File.WriteAllText(Path.Combine(conflictDir, ReleaseUpdateService.ManifestFileName), "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"files\":[\"PowerTray.exe\"]}");
            Assert(!ReleaseUpdateService.IsInnoSetupInstall(conflictDir),
                "F36: Contradictory directory with both unins000.exe and powertray-install-manifest.json must NOT be treated as an Inno install.");
        }
        finally { Directory.Delete(conflictDir, true); }

        // 2. F38 (Probe 27): Stage both Portable and Inno scripts into a Unicode path (Ω中 + spaces/brackets) via
        //    DownloadAndStageUpdateAsync and verify UTF-8 BOM + exact Windows PowerShell 5.1 AST string recovery!
        string uniOuter = NewTempDir();
        string? portableStageRoot = null;
        string? innoStageRoot = null;
        try
        {
            string uniPortableDir = Path.Combine(uniOuter, "Ω中 Portable [Test]");
            string uniInnoDir = Path.Combine(uniOuter, "Ω中 Inno [Test]");
            Directory.CreateDirectory(uniPortableDir);
            Directory.CreateDirectory(uniInnoDir);
            File.WriteAllText(Path.Combine(uniPortableDir, "PowerTray.exe"), "old");
            File.WriteAllText(Path.Combine(uniPortableDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.7\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\"]}");
            File.WriteAllText(Path.Combine(uniInnoDir, "PowerTray.exe"), "old");
            File.WriteAllText(Path.Combine(uniInnoDir, "unins000.exe"), "inno-unins");

            byte[] zipBytes;
            using (var ms = new MemoryStream())
            {
                using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var sw = new StreamWriter(archive.CreateEntry("PowerTray.exe").Open());
                    sw.Write("new-9.9.9");
                }
                zipBytes = ms.ToArray();
            }
            byte[] setupBytes = System.Text.Encoding.UTF8.GetBytes("fake-setup-exe-9.9.9");

            string zipName = ReleaseUpdateService.GetPortableZipFileName("9.9.9");
            string setupName = ReleaseUpdateService.GetSetupExeFileName("9.9.9");
            string zipSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(zipBytes)).ToLowerInvariant();
            string setupSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(setupBytes)).ToLowerInvariant();
            byte[] sumsBytes = System.Text.Encoding.UTF8.GetBytes($"{zipSha}  {zipName}\n{setupSha}  {setupName}\n");

            using var ecdsa = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            string pubPem = new string(System.Security.Cryptography.PemEncoding.Write("PUBLIC KEY", ecdsa.ExportSubjectPublicKeyInfo()));
            string sigText = Convert.ToBase64String(ecdsa.SignData(sumsBytes, System.Security.Cryptography.HashAlgorithmName.SHA256));

            string baseUrl = "https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v9.9.9/";
            var responses = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                [baseUrl + ReleaseUpdateService.ChecksumsFileName] = sumsBytes,
                [baseUrl + ReleaseUpdateService.SignatureFileName] = System.Text.Encoding.UTF8.GetBytes(sigText),
                [baseUrl + zipName] = zipBytes,
                [baseUrl + setupName] = setupBytes,
            };
            using var http = new System.Net.Http.HttpClient(new StubHttpMessageHandler(req =>
            {
                string url = req.RequestUri!.AbsoluteUri;
                byte[] body = responses[url];
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.ByteArrayContent(body),
                };
            }));
            using var svc = new ReleaseUpdateService(http);

            var check = new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable, "1.6.7", "9.9.9", "notes", ReleaseUpdateService.ReleasesPageUrl,
                new ReleaseAssetInfo(zipName, baseUrl + zipName, zipBytes.Length),
                new ReleaseAssetInfo(ReleaseUpdateService.ChecksumsFileName, baseUrl + ReleaseUpdateService.ChecksumsFileName, sumsBytes.Length),
                "ok", DateTimeOffset.UtcNow,
                new ReleaseAssetInfo(setupName, baseUrl + setupName, setupBytes.Length),
                new ReleaseAssetInfo(ReleaseUpdateService.SignatureFileName, baseUrl + ReleaseUpdateService.SignatureFileName, sigText.Length));

            var (okPort, portScriptPath, portStaging, portMsg) = svc.DownloadAndStageUpdateAsync(check, uniPortableDir, pinnedPublicKeyPemOverride: pubPem).GetAwaiter().GetResult();
            Assert(okPort && portScriptPath is not null, $"Unicode portable staging failed: {portMsg}");
            portableStageRoot = Path.GetDirectoryName(portScriptPath);

            var (okInno, innoScriptPath, innoRoot, innoMsg) = svc.DownloadAndStageUpdateAsync(check, uniInnoDir, pinnedPublicKeyPemOverride: pubPem).GetAwaiter().GetResult();
            Assert(okInno && innoScriptPath is not null, $"Unicode Inno staging failed: {innoMsg}");
            innoStageRoot = innoRoot;

            // Both scripts MUST start with UTF-8 BOM (EF BB BF) for PowerShell 5.1.
            foreach (string sp in new[] { portScriptPath!, innoScriptPath! })
            {
                byte[] raw = File.ReadAllBytes(sp);
                Assert(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF,
                    $"F38: Staged PowerShell script '{Path.GetFileName(sp)}' MUST carry UTF-8 BOM.");
            }

            if (OperatingSystem.IsWindows())
            {
                string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                void VerifyPs51ParsesExactInstallDir(string psScriptPath, string expectedInstallDir)
                {
                    string checkOut = Path.Combine(uniOuter, "ast-" + Guid.NewGuid().ToString("N") + ".txt");
                    string probePs = Path.Combine(uniOuter, "probe-" + Guid.NewGuid().ToString("N") + ".ps1");
                    string probeCode = $@"
$tokens = $null; $errs = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile('{psScriptPath.Replace("'", "''")}', [ref]$tokens, [ref]$errs)
if ($errs.Count -gt 0) {{ throw ('Parse errors: ' + ($errs | Out-String)) }}
$assign = $ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -and $n.Left.Extent.Text -eq '$installDir' }}, $true) | Select-Object -First 1
$val = $assign.Right.Expression.Value
if ([string]::IsNullOrEmpty($val)) {{ throw 'Could not extract $installDir AST string value.' }}
[System.IO.File]::WriteAllText('{checkOut.Replace("'", "''")}', $val, (New-Object System.Text.UTF8Encoding($false)))
";
                    File.WriteAllText(probePs, probeCode, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = psExe,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                    };
                    psi.ArgumentList.Add("-NoProfile");
                    psi.ArgumentList.Add("-ExecutionPolicy");
                    psi.ArgumentList.Add("Bypass");
                    psi.ArgumentList.Add("-File");
                    psi.ArgumentList.Add(probePs);
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    string stderr = p.StandardError.ReadToEnd();
                    Assert(p.WaitForExit(15000) && p.ExitCode == 0, $"PS5.1 AST probe failed: {stderr}");
                    string parsedDir = File.ReadAllText(checkOut, System.Text.Encoding.UTF8);
                    Assert(parsedDir == expectedInstallDir,
                        $"F38: PowerShell 5.1 mangled Unicode installDir! Expected '{expectedInstallDir}', got '{parsedDir}'.");
                }

                VerifyPs51ParsesExactInstallDir(portScriptPath!, uniPortableDir);
                VerifyPs51ParsesExactInstallDir(innoScriptPath!, uniInnoDir);

                // 3. F36 live PowerShell 5.1 portable update:
                //    - Unowned Uninstall-PowerTray.ps1 / unins000.exe NOT in original manifest MUST NOT be adopted into new manifest.
                //    - Pre-existing sibling PowerTray-backup-12345 folder MUST NOT be touched (GUID $opId + marker used instead of $PID).
                string f36Outer = NewTempDir();
                try
                {
                    string appDir = Path.Combine(f36Outer, "SharedΩ");
                    string siblingBak = Path.Combine(f36Outer, "PowerTray-backup-12345");
                    string workRoot = Path.Combine(f36Outer, "work");
                    string stagingDir = Path.Combine(workRoot, "staged");
                    Directory.CreateDirectory(appDir);
                    Directory.CreateDirectory(siblingBak);
                    Directory.CreateDirectory(stagingDir);

                    File.WriteAllText(Path.Combine(siblingBak, "keep.txt"), "OTHER_USER_BACKUP");
                    File.WriteAllText(Path.Combine(appDir, "PowerTray.exe"), "old-exe");
                    File.WriteAllText(Path.Combine(appDir, "Uninstall-PowerTray.ps1"), "# user unrelated helper");
                    File.WriteAllText(Path.Combine(appDir, "unins000.exe"), "unrelated-uninstaller");
                    File.WriteAllText(Path.Combine(appDir, ReleaseUpdateService.ManifestFileName),
                        "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.7\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\"]}");
                    File.WriteAllText(Path.Combine(stagingDir, "PowerTray.exe"), "new-exe-9.9.9");

                    string script = ReleaseUpdateService.BuildUpdaterScript(appDir, stagingDir, workRoot, "9.9.9", "testuser_none");
                    Assert(!script.Contains("'PowerTray-backup-' + $PID", StringComparison.Ordinal) &&
                           script.Contains(".powertray-backup-", StringComparison.Ordinal),
                        "F36: Portable updater must use GUID backup directory + ownership marker instead of $PID.");
                    script = script.Replace(
                        "$proc = Start-Process -FilePath $exePath -ArgumentList (\"--update-ready-event=$readyEventName\") -WorkingDirectory $rootFull -PassThru",
                        "$proc = Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile','-Command',\"`$e=[System.Threading.EventWaitHandle]::OpenExisting('$readyEventName');`$e.Set();`$e.Dispose();Start-Sleep -Seconds 2\" -WindowStyle Hidden -PassThru",
                        StringComparison.Ordinal);
                    string sp = Path.Combine(workRoot, "Apply-Update.ps1");
                    File.WriteAllText(sp, script, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = psExe,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                    };
                    psi.ArgumentList.Add("-NoProfile");
                    psi.ArgumentList.Add("-ExecutionPolicy");
                    psi.ArgumentList.Add("Bypass");
                    psi.ArgumentList.Add("-File");
                    psi.ArgumentList.Add(sp);
                    using var p = System.Diagnostics.Process.Start(psi)!;
                    string stderr = p.StandardError.ReadToEnd();
                    Assert(p.WaitForExit(20000) && p.ExitCode == 0, $"F36 live portable update failed (rc={p.ExitCode}): {stderr}");

                    Assert(ReleaseUpdateService.TryReadOwnedPortableManifest(appDir, out var ownedAfter, out _), "Updated manifest must be valid.");
                    Assert(ownedAfter.Count == 1 && ownedAfter[0].Equals("PowerTray.exe", StringComparison.OrdinalIgnoreCase),
                        $"F36: Unowned helper files must NOT be adopted into updated manifest (got [{string.Join(", ", ownedAfter)}]).");
                    Assert(File.ReadAllText(Path.Combine(appDir, "Uninstall-PowerTray.ps1")) == "# user unrelated helper",
                        "F36: Unowned Uninstall-PowerTray.ps1 must stay untouched.");
                    Assert(File.ReadAllText(Path.Combine(siblingBak, "keep.txt")) == "OTHER_USER_BACKUP",
                        "F36: Pre-existing sibling PowerTray-backup-* folder must stay untouched.");
                }
                finally { Directory.Delete(f36Outer, true); }
            }
        }
        finally
        {
            if (portableStageRoot is not null && Directory.Exists(portableStageRoot)) Directory.Delete(portableStageRoot, true);
            if (innoStageRoot is not null && Directory.Exists(innoStageRoot)) Directory.Delete(innoStageRoot, true);
            Directory.Delete(uniOuter, true);
        }
    }

    private static void TestAuditWave2F04AutoPreservesPresetAndExternalHandoffReconciles()
    {
        string dir = NewTempDir();
        try
        {
            // Probe 06: Already in OEM Auto + Silent with missing journal -> RequestAutoRevert MUST be a zero-write no-op preserving Silent!
            var j1 = new RecoveryJournal(Path.Combine(dir, "p06.json"));
            var oem1 = new MockRazerOemControlBackend { CurrentFanMode = "Auto", CurrentPerfPreset = RazerSafePerfPreset.Silent };
            var exec1 = new SafeExecutor(new SafeCore(), j1, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem1);
            var coord1 = new FanControlCoordinator(exec1, new OemThermalWatchdog(), new MockClock(), new MockMonotonicClock());
            OperationResult autoRes = coord1.RequestAutoRevert("Auto button");
            Assert(autoRes.Succeeded && autoRes.WasVerifiedByReadBack &&
                   oem1.CurrentPerfPreset == RazerSafePerfPreset.Silent &&
                   oem1.WriteCount == 0 &&
                   j1.ReadDetailed().Status == JournalReadStatus.Missing,
                $"F04/P06: Auto button while already Auto+Silent must preserve Silent with 0 writes (preset={oem1.CurrentPerfPreset}, writes={oem1.WriteCount}).");

            // Probe 21: Manual RPM -> external controller switches to Auto + Silent -> TryClearVerifiedExternalFanAutoObligation
            // MUST yield preset ownership so RestoreAllDetailed leaves Silent intact!
            var j2 = new RecoveryJournal(Path.Combine(dir, "p21.json"));
            var oem2 = new MockRazerOemControlBackend { CurrentFanMode = "Auto", CurrentPerfPreset = RazerSafePerfPreset.Balanced };
            var exec2 = new SafeExecutor(new SafeCore(), j2, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem2);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };
            Assert(exec2.SetOemFanManualRpm(3000, ctx, 45, 44).Succeeded, "Manual apply failed.");
            oem2.CurrentFanMode = "Auto";
            oem2.CurrentPerfPreset = RazerSafePerfPreset.Silent;
            int writesBeforeClear = oem2.WriteCount;
            Assert(exec2.TryClearVerifiedExternalFanAutoObligation(out string clearErr), $"External Auto clear failed: {clearErr}");
            Assert(!j2.ReadDetailed().Data.PowerTrayModifiedOemFan && !j2.ReadDetailed().Data.HasFanSafetyObligation,
                "F04/P21: Verified external Auto + Silent must clear both manual and preset debt.");
            RestoreSummary r21 = exec2.RestoreAllDetailed();
            Assert(r21.IsComplete && r21.IsVerifiedNoOp &&
                   oem2.CurrentPerfPreset == RazerSafePerfPreset.Silent &&
                   oem2.WriteCount == writesBeforeClear,
                $"F04/P21: Restore after external Auto+Silent must preserve Silent with zero writes (preset={oem2.CurrentPerfPreset}).");

            // Failed first manual write from Silent (where rollback Auto succeeds) must roll back to Silent!
            var j3 = new RecoveryJournal(Path.Combine(dir, "silent-fail.json"));
            var oem3 = new FailManualOnlyOemBackend { CurrentPerfPreset = RazerSafePerfPreset.Silent };
            var exec3 = new SafeExecutor(new SafeCore(), j3, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem3);
            OperationResult failMan = exec3.SetOemFanManualRpm(3000, ctx, 45, 44);
            Assert(!failMan.Succeeded && failMan.RolledBack && oem3.CurrentPerfPreset == RazerSafePerfPreset.Silent && oem3.CurrentFanMode == "Auto" && !j3.ReadDetailed().Data.PowerTrayModifiedOemFan,
                $"F04: Failed first manual write from Silent must roll back to Auto+Silent (rolledBack={failMan.RolledBack}, preset={oem3.CurrentPerfPreset}, mode={oem3.CurrentFanMode}).");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class FailManualOnlyOemBackend : IRazerOemControlBackend
    {
        public RazerSafePerfPreset CurrentPerfPreset { get; set; } = RazerSafePerfPreset.Silent;
        public string CurrentFanMode { get; set; } = "Auto";
        public bool IsVerifiedBlade16Available => true;
        public bool TrySetFanManualRpm(int rpm, out string error)
        {
            CurrentFanMode = "Manual";
            error = "Simulated RPM read-back failure after entering Manual";
            return false;
        }
        public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error)
        {
            CurrentPerfPreset = perfPreset;
            CurrentFanMode = "Auto";
            error = string.Empty;
            return true;
        }
        public bool TrySetBatteryChargeLimit(int percent, out string error) { error = ""; return false; }
        public bool TrySetKeyboardBrightness(int percent, out string error) { error = ""; return false; }
        public bool TrySetLidLogoPower(bool enabled, out string error) { error = ""; return false; }
        public bool TryReadBatteryChargeLimit(out int percent) { percent = 0; return false; }
        public bool TryReadKeyboardBrightness(out int percent) { percent = 0; return false; }
        public bool TryReadLidLogoPower(out bool enabled) { enabled = false; return false; }
        public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode) { perfMode = CurrentPerfPreset.ToString(); fanMode = CurrentFanMode; return true; }
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            state = new RazerDualZoneFanModeState(CurrentPerfPreset.ToString(), CurrentFanMode, CurrentPerfPreset.ToString(), CurrentFanMode);
            return true;
        }
    }

    private sealed class BarrierManualOemBackend : IRazerOemControlBackend
    {
        public readonly ManualResetEventSlim ManualEntered = new(false);
        public readonly ManualResetEventSlim ReleaseManual = new(false);
        private int _inFlight;
        public int MaxConcurrentOps;
        public int AutoWrites;
        public string CurrentMode = "Auto";
        public bool IsVerifiedBlade16Available => true;

        private void EnterOp()
        {
            int cur = Interlocked.Increment(ref _inFlight);
            int prev;
            do { prev = MaxConcurrentOps; if (cur <= prev) break; }
            while (Interlocked.CompareExchange(ref MaxConcurrentOps, cur, prev) != prev);
        }

        public bool TrySetFanManualRpm(int rpm, out string error)
        {
            EnterOp();
            try
            {
                ManualEntered.Set();
                ReleaseManual.Wait(TimeSpan.FromSeconds(10));
                CurrentMode = "Manual";
                error = string.Empty;
                return true;
            }
            finally { Interlocked.Decrement(ref _inFlight); }
        }

        public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error)
        {
            EnterOp();
            try
            {
                AutoWrites++;
                CurrentMode = "Auto";
                error = string.Empty;
                return true;
            }
            finally { Interlocked.Decrement(ref _inFlight); }
        }

        public bool TrySetBatteryChargeLimit(int percent, out string error) { error = ""; return false; }
        public bool TrySetKeyboardBrightness(int percent, out string error) { error = ""; return false; }
        public bool TrySetLidLogoPower(bool enabled, out string error) { error = ""; return false; }
        public bool TryReadBatteryChargeLimit(out int percent) { percent = 0; return false; }
        public bool TryReadKeyboardBrightness(out int percent) { percent = 0; return false; }
        public bool TryReadLidLogoPower(out bool enabled) { enabled = false; return false; }
        public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode) { perfMode = "Balanced"; fanMode = CurrentMode; return true; }
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            state = new RazerDualZoneFanModeState("Balanced", CurrentMode, "Balanced", CurrentMode);
            return true;
        }
    }

    private static void TestAuditWave2F05StalledManualWriteDoesNotBlockStatusOrRecovery()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "f05.json"));
            var oem = new BarrierManualOemBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var mono = new MockMonotonicClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), new MockClock(), mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            var manualTask = Task.Run(() => coord.RequestManualRpm(3000, ctx, 50, 0, 48, 0, true));
            Assert(oem.ManualEntered.Wait(TimeSpan.FromSeconds(5)), "Manual write did not reach barrier.");
            try
            {
                // 1. GetStatus must return immediately while manual HID write is stalled!
                var swStatus = System.Diagnostics.Stopwatch.StartNew();
                FanControlStatus st1 = coord.GetStatus();
                swStatus.Stop();
                Assert(swStatus.ElapsedMilliseconds < 500 && st1.State == FanControlState.Applying,
                    $"F05: GetStatus must stay responsive during stalled manual write (ms={swStatus.ElapsedMilliseconds}, state={st1.State}).");

                // 2. RequestAutoRevert must time out boundedly (~500ms), transition to RecoveryPending,
                //    persist obligation OUTSIDE _stateLock, and NEVER deadlock on _txLock!
                var swAuto = System.Diagnostics.Stopwatch.StartNew();
                OperationResult autoAttempt = coord.RequestAutoRevert("Watchdog timeout");
                swAuto.Stop();
                Assert(!autoAttempt.Succeeded && swAuto.ElapsedMilliseconds < 4000,
                    $"F05: Emergency Auto during stalled HID op must bound wait cleanly (ms={swAuto.ElapsedMilliseconds}).");
                Assert(coord.GetStatus().State == FanControlState.RecoveryPending && journal.ReadDetailed().Data.PendingOemFanManual,
                    "F05: Failed Auto attempt must leave RecoveryPending and durable PendingOemFanManual without blocking.");

                // 3. Shutdown cancel/resume must remain instantaneous while manual write is still stalled!
                var swCancel = System.Diagnostics.Stopwatch.StartNew();
                coord.ResumeAfterCancelledShutdown();
                swCancel.Stop();
                Assert(swCancel.ElapsedMilliseconds < 500, $"F05: ResumeAfterCancelledShutdown stalled ({swCancel.ElapsedMilliseconds}ms).");
            }
            finally
            {
                oem.ReleaseManual.Set();
            }

            Assert(manualTask.Wait(TimeSpan.FromSeconds(5)), "Manual task did not finish after barrier release.");
            Assert(!manualTask.Result.Succeeded && oem.CurrentMode == "Auto" && oem.AutoWrites >= 1,
                $"F05: Late manual completion must revert immediately to Auto and never resurrect manual mode (mode={oem.CurrentMode}).");
            Assert(oem.MaxConcurrentOps <= 1, $"F05: At most 1 device op may be in flight at once (observed={oem.MaxConcurrentOps}).");
            Assert(coord.GetStatus().State != FanControlState.ManualConfirmed, "F05: Late callback must never resurrect ManualConfirmed.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave2F06IncompleteJournalAndMissingIdentityBlocked()
    {
        string dir = NewTempDir();
        try
        {
            // Probe 11: {} and unknown-field-only JSON must be rejected as Corrupt (NOT Valid verified no-op)!
            string p11 = Path.Combine(dir, "empty-obj.json");
            File.WriteAllText(p11, "{}");
            var j11 = new RecoveryJournal(p11);
            var exec11 = new SafeExecutor(new SafeCore(), j11, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            Assert(j11.ReadDetailed().Status == JournalReadStatus.Corrupt, "F06/P11: '{}' must parse as Corrupt.");
            RestoreSummary r11 = exec11.RestoreAllDetailed();
            Assert(!r11.IsComplete && !r11.IsVerifiedNoOp, "F06/P11: '{}' must NOT produce complete verified no-op.");

            string pUnk = Path.Combine(dir, "unknown-only.json");
            File.WriteAllText(pUnk, "{\"bogus\":123}");
            Assert(new RecoveryJournal(pUnk).ReadDetailed().Status == JournalReadStatus.Corrupt, "F06: Unknown-only JSON must parse as Corrupt.");

            // Standalone PendingPlanBackup counts as unresolved pending resource.
            var backupOnly = new RecoveryJournalData
            {
                PendingPlanBackup = ManagedPlanBackup.Capture(new MockPowerBackend().ReadActiveSchemeSettings()),
            };
            Assert(backupOnly.HasAnyPendingResource && backupOnly.HasAnyUnresolvedObligation,
                "F06: Standalone PendingPlanBackup must count as an unresolved obligation.");

            // Probe 23: Scheme obligation WITHOUT captured device identity MUST defer without switching plans!
            string p23 = Path.Combine(dir, "missing-id.json");
            var j23 = new RecoveryJournal(p23);
            var power23 = new MockPowerBackend();
            Guid currentActive = Guid.NewGuid();
            power23.ActiveSchemeGuid = currentActive;
            Assert(j23.TrySave(new RecoveryJournalData
            {
                PowerTrayModifiedScheme = true,
                OriginalActiveSchemeGuid = WindowsPowerGuids.BalancedScheme,
            }, out _), "Save missing-id journal.");
            var exec23 = new SafeExecutor(new SafeCore(), j23, power23, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            RestoreSummary r23 = exec23.RestoreAllDetailed();
            Assert(!r23.IsComplete && power23.ActiveSchemeGuid == currentActive &&
                   r23.Resources.Any(r => r.ResourceId == "RestorePowerScheme" && r.Outcome == RestoreResourceOutcome.Deferred),
                $"F06/P23: Missing-identity scheme obligation must defer without switching active plan (complete={r23.IsComplete}).");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave2F07FailedSecondDisplayAndGpuEditRemainRestorable()
    {
        string dir = NewTempDir();
        try
        {
            var ctx = ValidLevel1Ctx() with { AutoSwitchRefreshRate = true, AllowRegistryGpuPreferences = true };

            // Probe 02: 240Hz -> set 60Hz (OK) -> set 120Hz (Fail) -> Restore MUST revert 60Hz -> 240Hz!
            var jDisp = new RecoveryJournal(Path.Combine(dir, "p02.json"));
            var disp = new MockDisplayBackend { CurrentHz = 240 };
            var execDisp = new SafeExecutor(new SafeCore(), jDisp, new MockPowerBackend(), disp, new MockGpuPreferenceStore(), new MockSystemInfoReader());
            Assert(execDisp.SetRefreshRate(60, ctx).Succeeded, "P02: First 60Hz apply failed.");
            disp.FailSet = true;
            OperationResult fail120 = execDisp.SetRefreshRate(120, ctx);
            Assert(!fail120.Succeeded && disp.CurrentHz == 60, "P02: Second 120Hz apply should fail cleanly.");
            Assert(jDisp.ReadDetailed().Data.LastDisplayRefreshHz == 60 && jDisp.ReadDetailed().Data.PendingDisplayRefreshHz is null,
                $"F07/P02: Confirmed LastDisplayRefreshHz must stay 60 after failed 120Hz (got {jDisp.ReadDetailed().Data.LastDisplayRefreshHz}).");
            disp.FailSet = false;
            RestoreSummary rDisp = execDisp.RestoreAllDetailed();
            Assert(rDisp.IsComplete && disp.CurrentHz == 240, $"F07/P02: Restore must return display to 240Hz (complete={rDisp.IsComplete}, hz={disp.CurrentHz}).");
            RestoreSummary rDisp2 = execDisp.RestoreAllDetailed();
            Assert(rDisp2.IsComplete && rDisp2.IsVerifiedNoOp, "F07/P02: Second restore must be a clean no-op.");

            // Probe 03: Absent -> App A Integrated (OK) -> App A HighPerf (Fail) -> Restore MUST delete App A cleanly!
            var jGpu = new RecoveryJournal(Path.Combine(dir, "p03.json"));
            var innerGpu = new MockGpuPreferenceStore();
            var gpu = new FaultingGpuPrefWrapper(innerGpu);
            var execGpu = new SafeExecutor(new SafeCore(), jGpu, new MockPowerBackend(), new MockDisplayBackend(), gpu, new MockSystemInfoReader());
            string appA = @"C:\Apps\AppA.exe";
            string appB = @"C:\Apps\AppB.exe";
            Assert(execGpu.SetGpuPreference(appA, GpuPreferenceMode.PowerSavingIntegrated, ctx).Succeeded, "P03: First GPU pref failed.");
            gpu.FailSet = true;
            OperationResult fail2 = execGpu.SetGpuPreference(appA, GpuPreferenceMode.HighPerformanceDiscrete, ctx);
            Assert(!fail2.Succeeded, "P03: Second GPU pref should fail.");
            Assert(jGpu.ReadDetailed().Data.LastGpuPreferenceWrites[appA] == "GpuPreference=1;",
                $"F07/P03: Confirmed LastGpuPreferenceWrites must stay GpuPreference=1; (got {jGpu.ReadDetailed().Data.LastGpuPreferenceWrites.GetValueOrDefault(appA)}).");
            gpu.FailSet = false;
            RestoreSummary rGpu = execGpu.RestoreAllDetailed();
            Assert(rGpu.IsComplete && !innerGpu.RawEntries.ContainsKey(appA),
                $"F07/P03: Restore must revert AppA back to absent (complete={rGpu.IsComplete}).");

            // Aggregate PendingGpuPreferences must stay true for AppA even after AppB succeeds!
            Assert(execGpu.SetGpuPreference(appA, GpuPreferenceMode.PowerSavingIntegrated, ctx).Succeeded, "Seed AppA.");
            var dMut = jGpu.ReadDetailed().Data;
            dMut.PendingGpuPreferenceWrites[appA] = "GpuPreference=2;";
            dMut.PendingGpuPreferences = true;
            Assert(jGpu.TrySave(dMut, out _), "Persist pending AppA.");
            Assert(execGpu.SetGpuPreference(appB, GpuPreferenceMode.PowerSavingIntegrated, ctx).Succeeded, "AppB succeeds.");
            Assert(jGpu.ReadDetailed().Data.PendingGpuPreferences && jGpu.ReadDetailed().Data.PendingGpuPreferenceWrites.ContainsKey(appA),
                "F07: Success on AppB must NOT clear pending state on AppA.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class FaultingGpuPrefWrapper(MockGpuPreferenceStore inner) : IGpuPreferenceStore
    {
        public bool FailSet { get; set; }
        public IReadOnlyList<GpuPreferenceEntry> ReadKnownPreferences() => inner.ReadKnownPreferences();
        public GpuPreferenceMode ReadPreference(string executablePath) => inner.ReadPreference(executablePath);
        public string? ReadRawPreferenceValue(string executablePath) => inner.ReadRawPreferenceValue(executablePath);
        public bool TryReadRawPreferenceValue(string executablePath, out string? rawValue, out string error) =>
            inner.TryReadRawPreferenceValue(executablePath, out rawValue, out error);
        public bool TrySetPreference(string executablePath, GpuPreferenceMode mode, out string error)
        {
            if (FailSet) { error = "Simulated pre-write failure"; return false; }
            return inner.TrySetPreference(executablePath, mode, out error);
        }
        public bool TrySetRawPreferenceValue(string executablePath, string? rawValue, out string error) =>
            inner.TrySetRawPreferenceValue(executablePath, rawValue, out error);
        public bool TryRemovePreference(string executablePath, out string error) => inner.TryRemovePreference(executablePath, out error);
        public void OpenWindowsGraphicsSettings() => inner.OpenWindowsGraphicsSettings();
    }

    private static void TestAuditWave2F08F09F10F11WindowsPowerTransactionsAndExternalGuard()
    {
        string dir = NewTempDir();
        try
        {
            var ctx = ValidLevel1Ctx();
            var eco = ProfileCatalog.Get(ProfileId.Eco);

            // Probe 01 (F08): BalancedWithOverlay on silent activation no-op MUST NOT report verified or write overlays!
            var j01 = new RecoveryJournal(Path.Combine(dir, "p01.json"));
            var p01 = new MockPowerBackend();
            Guid otherGuid = Guid.NewGuid();
            p01.ActiveSchemeGuid = otherGuid;
            p01.SimulateSilentActivateNoOp = true;
            var e01 = new SafeExecutor(new SafeCore(), j01, p01, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            int overlayWritesBefore = p01.WriteCount;
            OperationResult r01 = e01.ApplyProfile(eco, PowerControlStrategy.BalancedWithOverlay, ctx, false);
            Assert(!r01.Succeeded && !r01.WasVerifiedByReadBack && p01.ActiveSchemeGuid == otherGuid && p01.WriteCount == overlayWritesBefore,
                $"F08/P01: Silent Balanced activation no-op must fail before writing overlays (ok={r01.Succeeded}, writes={p01.WriteCount - overlayWritesBefore}).");

            // Probe 14 (F09): Original -> DuplicatedScheme (OK) -> failed BalancedWithOverlay MUST roll back to prior managed scheme, NOT Original!
            var j14 = new RecoveryJournal(Path.Combine(dir, "p14.json"));
            var p14 = new MockPowerBackend();
            Guid userOrig = Guid.NewGuid();
            p14.ActiveSchemeGuid = userOrig;
            var e14 = new SafeExecutor(new SafeCore(), j14, p14, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            Assert(e14.ApplyProfile(eco, PowerControlStrategy.DuplicatedScheme, ctx, false).Succeeded, "P14: Initial DuplicatedScheme apply failed.");
            Guid managedActiveBefore = p14.ActiveSchemeGuid;
            Assert(managedActiveBefore != userOrig, "Precondition: managed scheme is active.");
            p14.SimulatePartialOverlayFailure = true;
            OperationResult r14 = e14.ApplyProfile(eco, PowerControlStrategy.BalancedWithOverlay, ctx, false);
            Assert(!r14.Succeeded && p14.ActiveSchemeGuid == managedActiveBefore && j14.ReadDetailed().Data.OriginalActiveSchemeGuid == userOrig,
                $"F09/P14: Failed overlay strategy switch must roll back to prior managed scheme (live={p14.ActiveSchemeGuid}, expected={managedActiveBefore}).");
            p14.SimulatePartialOverlayFailure = false;
            RestoreSummary restore14 = e14.RestoreAllDetailed();
            Assert(restore14.IsComplete && p14.ActiveSchemeGuid == userOrig,
                "F09/P14: Subsequent Restore must still return to user's original scheme.");

            // Probe 07 (F10): External Windows power scheme choice must be preserved during routine Restore (and overridden only on explicit force)!
            var j07 = new RecoveryJournal(Path.Combine(dir, "p07.json"));
            var p07 = new MockPowerBackend();
            var e07 = new SafeExecutor(new SafeCore(), j07, p07, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            Assert(e07.ApplyProfile(eco, PowerControlStrategy.DuplicatedScheme, ctx, false).Succeeded, "P07: Initial apply failed.");
            Guid externalPlan = Guid.NewGuid();
            p07.ActiveSchemeGuid = externalPlan;
            RestoreSummary r07 = e07.RestoreAllDetailed();
            Assert(!r07.IsComplete && p07.ActiveSchemeGuid == externalPlan &&
                   r07.Resources.Any(r => r.ResourceId == "RestorePowerScheme" && r.Outcome == RestoreResourceOutcome.Deferred),
                $"F10/P07: Routine restore must preserve newer external power scheme (complete={r07.IsComplete}, retained={p07.ActiveSchemeGuid == externalPlan}).");
            RestoreSummary r07Force = e07.RestoreAllDetailed(includeRoutineCleanup: true, forceOverwriteExternal: true);
            Assert(r07Force.IsComplete && p07.ActiveSchemeGuid == WindowsPowerGuids.BalancedScheme,
                "F10: Explicit forceOverwriteExternal=true must restore original plan.");

            // Probe 13 (F11): Managed scheme created before capability check failure MUST be recorded in journal (zero orphan schemes)!
            var j13 = new RecoveryJournal(Path.Combine(dir, "p13.json"));
            var p13 = new MockPowerBackend { OmitBoostPolicy = true };
            var e13 = new SafeExecutor(new SafeCore(), j13, p13, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            OperationResult r13 = e13.ApplyProfile(eco, PowerControlStrategy.DuplicatedScheme, ctx, false);
            RecoveryJournalData d13 = j13.ReadDetailed().Data;
            Assert(!r13.Succeeded && p13.HasManagedScheme && d13.ManagedSchemeGuid.HasValue && !d13.HasAnyUnresolvedObligation,
                $"F11/P13: Newly created managed scheme must be tracked in journal even on capability failure (guid={d13.ManagedSchemeGuid}, unresolved={d13.HasAnyUnresolvedObligation}).");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave2F12F22F24F25F35PersistenceLifecycleAndMigrationReceipt()
    {
        string dir = NewTempDir();
        try
        {
            var sys = new MockSystemInfoReader();

            // Probe 16 (F12): FingerprintCache targeting a directory MUST fail closed (never accept without persistence)!
            var badFpDir = Path.Combine(dir, "fp-as-dir");
            Directory.CreateDirectory(badFpDir);
            var badCache = new FingerprintCache(badFpDir);
            var detailed = badCache.VerifyOrInitializeDetailed(sys.Fingerprint);
            Assert(!detailed.IsValid && detailed.Status == FingerprintVerificationStatus.UnavailableOrCorrupt && detailed.Cached is null,
                $"F12/P16: Directory target must return UnavailableOrCorrupt/IsValid=false (status={detailed.Status}, valid={detailed.IsValid}).");
            Assert(!badCache.VerifyOrInitialize(sys.Fingerprint).MatchesOrInitialized,
                "F12/P16: VerifyOrInitialize must return false when cache cannot be persisted.");
            Assert(!badCache.TryApproveCurrent(sys.Fingerprint, out _),
                "F12/P16: TryApproveCurrent must return false when cache cannot be persisted.");

            // Probe 12 (F22): Unsupported future schemaVersion 2 config must NEVER be overwritten by Save!
            string futureCfgPath = Path.Combine(dir, "future-config.json");
            const string futureJson = "{\"schemaVersion\":2,\"futureSetting\":1}";
            File.WriteAllText(futureCfgPath, futureJson);
            var store = new ConfigStore(futureCfgPath);
            var (loadedCfg, loadWarn) = store.Load();
            Assert(loadWarn is not null && loadedCfg.IsUnsupportedSchema, "F22/P12: Schema 2 must warn and mark IsUnsupportedSchema=true.");
            bool threwOnSave = false;
            try { store.Save(loadedCfg); }
            catch (IOException) { threwOnSave = true; }
            Assert(threwOnSave && File.ReadAllText(futureCfgPath) == futureJson && !File.Exists(futureCfgPath + ".bak"),
                "F22/P12: Save must refuse to overwrite unsupported schema and preserve original bytes untouched.");

            // F24: CrashGuard.ClearUncleanExitStreakKeepingActiveSession resets streak while keeping ActiveSession=true!
            string cgPath = Path.Combine(dir, "crash-guard.json");
            var cg = new CrashGuard(cgPath);
            cg.MarkSessionStart();
            cg.MarkSessionStart(); // simulated crash #1 -> streak=1
            Assert(cg.Load().ConsecutiveUncleanExits == 1, "Precondition: streak is 1.");
            cg.ClearUncleanExitStreakKeepingActiveSession();
            CrashGuardState afterInAppRestore = cg.Load();
            Assert(afterInAppRestore.ConsecutiveUncleanExits == 0 && afterInAppRestore.ActiveSession,
                "F24: In-app restore must clear streak while keeping ActiveSession=true.");
            CrashGuardState afterNextCrash = cg.MarkSessionStart();
            Assert(afterNextCrash.ConsecutiveUncleanExits == 1,
                "F24: Process death after in-app restore must still be detected as an unclean exit.");

            // Probe 28 (F35): Retired legacy non-cooling record writes durable receipt and reports RetiredUnsupported (NEVER AlreadyVerified)!
            string p28Path = Path.Combine(dir, "p28.json");
            var j28 = new RecoveryJournal(p28Path);
            var oem28 = new MockRazerOemControlBackend { SupportsNonCoolingOemControls = false, BatteryChargeLimitPercent = 80 };
            var e28 = new SafeExecutor(new SafeCore(), j28, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem28);
            Assert(j28.TrySave(new RecoveryJournalData
            {
                HardwareFingerprint = sys.Fingerprint,
                PowerTrayModifiedBatteryLimit = true,
                OriginalBatteryChargeLimitPercent = 100,
            }, out _), "Seed P28 journal.");
            RestoreSummary r28 = e28.RestoreAllDetailed();
            Assert(r28.IsComplete &&
                   r28.Resources.Any(r => r.ResourceId == "RestoreBatteryCare" && r.Outcome == RestoreResourceOutcome.RetiredUnsupported) &&
                   !r28.Resources.Any(r => r.Outcome == RestoreResourceOutcome.AlreadyVerified) &&
                   File.Exists(j28.MigrationReceiptPath) &&
                   File.ReadAllText(j28.MigrationReceiptPath).Contains("100%", StringComparison.Ordinal) &&
                   oem28.BatteryChargeLimitPercent == 80,
                "F35/P28: Legacy non-cooling record must write durable receipt, report RetiredUnsupported (never AlreadyVerified), and emit zero non-cooling writes.");

            // F23 & F25 lifecycle invariants in AppController / App.xaml.cs.
            string root = FindRepoRoot();
            string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));
            string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));
            Assert(ctrlCs.Contains("DrainCommandQueue", StringComparison.Ordinal) &&
                   ctrlCs.Contains("TrySaveConfigOrRollback", StringComparison.Ordinal) &&
                   ctrlCs.Contains("SetAdaptiveWithPowerControl", StringComparison.Ordinal) &&
                   ctrlCs.Contains("ClearUncleanExitStreakKeepingActiveSession", StringComparison.Ordinal) &&
                   ctrlCs.Contains("TryApproveCurrent(fp, out string err)", StringComparison.Ordinal),
                "F12/F23/F24: AppController must use FIFO command queue, rollback failed config saves, atomic Adaptive toggle, active-session CrashGuard reset, and checked fingerprint approval.");
            Assert(appCs.Contains("SetAdaptiveWithPowerControl(turnOn)", StringComparison.Ordinal) &&
                   ctrlCs.Contains("Refused exit due to busy work lock must release temporary shutdown quiesce", StringComparison.Ordinal),
                "F23/F25: Tray menu must use atomic SetAdaptiveWithPowerControl and refused exits must release shutdown-only quiesce.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave3F13F15GovernorDcPolicyOverlayAndGenerationReset()
    {
        var t0 = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        TelemetrySnapshot MakeSnap(DateTimeOffset ts, bool isAc, long gen, long rateMw, int? ecWatts = 100, string? ecKind = "USB-C PD")
        {
            var bat = new BatterySnapshot(
                IsOnAcPower: Measurement<bool>.Ok(isAc, "Test", MeasurementQuality.OperatingSystemReported, timestampUtc: ts),
                ChargePercent: Measurement<int>.Ok(70, "Test", MeasurementQuality.OperatingSystemReported, "%", ts),
                VoltageMv: Measurement<int>.Ok(15400, "Test", MeasurementQuality.FirmwareReported, "mV", ts),
                SignedRateMw: Measurement<long>.Ok(rateMw, "Test", MeasurementQuality.FirmwareReported, "mW", ts),
                CurrentCapacityMwh: Measurement<uint>.Ok(60000, "Test", MeasurementQuality.FirmwareReported, "mWh", ts),
                FullChargeCapacityMwh: Measurement<uint>.Ok(90000, "Test", MeasurementQuality.FirmwareReported, "mWh", ts),
                DesignCapacityMwh: Measurement<uint>.Ok(95000, "Test", MeasurementQuality.FirmwareReported, "mWh", ts),
                HealthPercent: Measurement<double>.Ok(94.7, "Test", MeasurementQuality.Estimated, "%", ts),
                EstimatedRuntimeMinutes: Measurement<int>.Unavailable("Test", "min"),
                IsCharging: rateMw > 0,
                IsDischarging: rateMw < 0,
                IsCritical: false,
                IsBatteryPresent: true,
                IsRelativeUnits: false,
                HasCapacityTrend: true);
            var th = ecWatts.HasValue
                ? ThermalFanSnapshot.Empty() with
                {
                    EcChargerWatts = Measurement<int>.Ok(ecWatts.Value, "RazerEC", MeasurementQuality.FirmwareReported, "W", ts),
                    EcChargerKind = ecKind,
                }
                : ThermalFanSnapshot.Empty();
            PowerSourceKind src = !isAc
                ? PowerSourceKind.Battery
                : ecWatts is >= 200
                    ? PowerSourceKind.OemFullPower
                    : ecWatts is >= 65
                        ? PowerSourceKind.UsbPdLimited
                        : PowerSourceKind.ExternalPowerUnknown;
            return new TelemetrySnapshot(ts, bat, Measurement<double>.Ok(10, "Test", MeasurementQuality.OperatingSystemReported, "%", ts),
                Array.Empty<GpuAdapterInfo>(), null, src, false, false, false, false, null, Array.Empty<string>(),
                ThermalOverride: th, ConnectionGeneration: gen);
        }

        // Probe 08 (F13): Pinned Balanced on AC (DC=Portable) -> Battery (DC=Balanced) MUST detect DC slot change!
        var govP08 = new AdaptiveGovernor();
        var cfgP08 = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = false,
            ManualPinnedProfile = ProfileId.Balanced,
            PowerStrategy = PowerControlStrategy.DuplicatedScheme,
        };
        GovernorDecision dAc = govP08.Evaluate(MakeSnap(t0, isAc: true, gen: 1, rateMw: 15000, ecWatts: 330, ecKind: "OEM AC"), cfgP08, true, false);
        Assert(dAc.TargetProfile == ProfileId.Balanced && dAc.ShouldApply, "P08: Initial AC pinned Balanced should apply.");
        govP08.MarkApplied(dAc.TargetProfile, dAc.DrainConstraintStep, t0, cfgP08.PowerStrategy);

        GovernorDecision dBat = govP08.Evaluate(MakeSnap(t0.AddSeconds(5), isAc: false, gen: 2, rateMw: -12000, ecWatts: null), cfgP08, true, false);
        Assert(dBat.TargetProfile == ProfileId.Balanced && !dBat.TargetVerified && dBat.ShouldApply,
            $"F13/P08: Switching pinned Balanced from AC to Battery must mark TargetVerified=false and ShouldApply=true for DC slot update (verified={dBat.TargetVerified}, shouldApply={dBat.ShouldApply}).");
        govP08.MarkApplied(dBat.TargetProfile, dBat.DrainConstraintStep, t0.AddSeconds(5), cfgP08.PowerStrategy);
        GovernorDecision dBatSteady = govP08.Evaluate(MakeSnap(t0.AddSeconds(10), isAc: false, gen: 2, rateMw: -12000, ecWatts: null), cfgP08, true, false);
        Assert(dBatSteady.TargetVerified && !dBatSteady.ShouldApply, "P08: Steady battery tick after MarkApplied must verify cleanly.");

        // Returning to AC must likewise trigger DC slot update back to Portable!
        GovernorDecision dBackAc = govP08.Evaluate(MakeSnap(t0.AddSeconds(15), isAc: true, gen: 3, rateMw: 15000, ecWatts: 330, ecKind: "OEM AC"), cfgP08, true, false);
        Assert(!dBackAc.TargetVerified && dBackAc.ShouldApply, "F13/P08: Returning pinned Balanced from Battery to AC must re-verify DC slot.");

        // F13: BalancedWithOverlay must not churn across steps 1..2 when OverlayMode is unchanged!
        var govOv = new AdaptiveGovernor();
        var cfgOv = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            PowerStrategy = PowerControlStrategy.BalancedWithOverlay,
            DrainAverageWindowSeconds = 20,
            DrainInvestigateWatts = 3.0,
            DrainConstrainWatts = 5.0,
        };
        GovernorDecision ov0 = govOv.Evaluate(MakeSnap(t0, isAc: true, gen: 1, rateMw: 0, ecWatts: 100), cfgOv, true, false);
        govOv.MarkApplied(ov0.TargetProfile, ov0.DrainConstraintStep, t0, cfgOv.PowerStrategy);
        // Feed sustained drain to advance to step 1 (same BetterBattery overlay as Portable step 0!)
        GovernorDecision ov1 = ov0;
        for (int s = 5; s <= 35; s += 5)
        {
            ov1 = govOv.Evaluate(MakeSnap(t0.AddSeconds(s), isAc: true, gen: 1, rateMw: -15000, ecWatts: 100), cfgOv, true, false);
        }
        Assert(ov1.DrainConstraintStep >= 1 && !ov1.ShouldApply,
            $"F13: BalancedWithOverlay must not churn when drain step changes but OverlayMode stays identical (step={ov1.DrainConstraintStep}, shouldApply={ov1.ShouldApply}).");

        // Probe 09 (F15): Step 4 history on USB-C PD gen 1 MUST reset when replugged on gen 2 (same 100W class)!
        var govP09 = new AdaptiveGovernor();
        var cfgP09 = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            PowerStrategy = PowerControlStrategy.DuplicatedScheme,
            DrainAverageWindowSeconds = 20,
            DrainInvestigateWatts = 3.0,
            DrainConstrainWatts = 5.0,
        };
        GovernorDecision dDrain = govP09.Evaluate(MakeSnap(t0, isAc: true, gen: 1, rateMw: -18000, ecWatts: 100), cfgP09, true, false);
        for (int s = 5; s <= 120; s += 5)
        {
            dDrain = govP09.Evaluate(MakeSnap(t0.AddSeconds(s), isAc: true, gen: 1, rateMw: -18000, ecWatts: 100), cfgP09, true, false);
        }
        Assert(dDrain.DrainConstraintStep == 4, $"P09 precondition: expected step 4 on gen 1, got {dDrain.DrainConstraintStep}.");

        // Transient unknown EC on SAME generation 1 must NOT lose step 4 history!
        GovernorDecision dSameGenBlink = govP09.Evaluate(MakeSnap(t0.AddSeconds(125), isAc: true, gen: 1, rateMw: -18000, ecWatts: null), cfgP09, true, false);
        Assert(dSameGenBlink.DrainConstraintStep == 4, $"F15: Same-generation EC blink must retain step 4 (got {dSameGenBlink.DrainConstraintStep}).");

        // Physical replug (gen 2, same 100W class, neutral 0 W) MUST reset DrainMonitor to step 0!
        GovernorDecision dReplug = govP09.Evaluate(MakeSnap(t0.AddSeconds(130), isAc: true, gen: 2, rateMw: 0, ecWatts: 100), cfgP09, true, false);
        Assert(dReplug.DrainConstraintStep == 0,
            $"F15/P09: Replug on new ConnectionGeneration must reset drain step to 0 (got {dReplug.DrainConstraintStep}).");
    }

    private static void TestAuditWave3F14F17IdempotentProfileApplyAndSafeCoreGates()
    {
        string dir = NewTempDir();
        try
        {
            // Probe 20 (F14): Panel without 60 Hz -> first Eco apply writes power plan (verified=false because 60Hz unsupported);
            // repeat Eco apply MUST emit ZERO additional Windows power writes!
            var j20 = new RecoveryJournal(Path.Combine(dir, "p20.json"));
            var p20 = new MockPowerBackend();
            var d20 = new MockDisplayBackend { CurrentHz = 240, SupportedHz = new[] { 120, 240 } };
            var e20 = new SafeExecutor(new SafeCore(), j20, p20, d20, new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AutoSwitchRefreshRate = true };
            var eco = ProfileCatalog.Get(ProfileId.Eco);

            OperationResult first = e20.ApplyProfile(eco, PowerControlStrategy.DuplicatedScheme, ctx, alsoApplyPreferredRefreshRate: true);
            Assert(first.Succeeded && !first.WasVerifiedByReadBack && p20.WriteCount > 0,
                $"P20: First apply must succeed with verified=false when 60Hz unsupported (ok={first.Succeeded}, ver={first.WasVerifiedByReadBack}, writes={p20.WriteCount}).");
            int writesAfterFirst = p20.WriteCount;
            OperationResult second = e20.ApplyProfile(eco, PowerControlStrategy.DuplicatedScheme, ctx, alsoApplyPreferredRefreshRate: true);
            Assert(second.Succeeded && !second.WasVerifiedByReadBack && p20.WriteCount == writesAfterFirst,
                $"F14/P20: Repeat DuplicatedScheme apply when already active & verified must emit ZERO power writes (delta={p20.WriteCount - writesAfterFirst}).");

            // Same idempotence check for BalancedWithOverlay!
            var j20Ov = new RecoveryJournal(Path.Combine(dir, "p20-ov.json"));
            var p20Ov = new MockPowerBackend();
            var e20Ov = new SafeExecutor(new SafeCore(), j20Ov, p20Ov, d20, new MockGpuPreferenceStore(), new MockSystemInfoReader());
            OperationResult ovFirst = e20Ov.ApplyProfile(eco, PowerControlStrategy.BalancedWithOverlay, ctx, alsoApplyPreferredRefreshRate: true);
            Assert(ovFirst.Succeeded && !ovFirst.WasVerifiedByReadBack && p20Ov.WriteCount > 0, "P20 overlay first apply.");
            int ovWritesAfterFirst = p20Ov.WriteCount;
            OperationResult ovSecond = e20Ov.ApplyProfile(eco, PowerControlStrategy.BalancedWithOverlay, ctx, alsoApplyPreferredRefreshRate: true);
            Assert(ovSecond.Succeeded && !ovSecond.WasVerifiedByReadBack && p20Ov.WriteCount == ovWritesAfterFirst,
                $"F14/P20: Repeat BalancedWithOverlay apply must emit ZERO overlay writes (delta={p20Ov.WriteCount - ovWritesAfterFirst}).");

            // Probe 15 (F17): SafeCore must enforce HasActivePowerConflict on display/GPU writes AND fresh telemetry on explicit Performance!
            var core = new SafeCore();
            var conflictCtx = ValidLevel1Ctx() with { HasActivePowerConflict = true, AllowRegistryGpuPreferences = true, IsExplicitUserAction = true };
            SafeCoreDecision dispConflict = core.Validate(
                SafeOperationId.SetDisplayRefreshRate,
                conflictCtx,
                requestedRefreshHz: 120,
                supportedModes: d20.GetPrimaryAvailableModes());
            Assert(!dispConflict.Approved && dispConflict.PolicyRule == "Conflict-Deny",
                $"F17/P15: SetDisplayRefreshRate must deny on active conflict (approved={dispConflict.Approved}, rule={dispConflict.PolicyRule}).");

            SafeCoreDecision gpuConflict = core.Validate(
                SafeOperationId.SetUserGpuPreferenceHkcu,
                conflictCtx,
                gpuPrefExePath: @"C:\Apps\Browser.exe",
                gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated);
            Assert(!gpuConflict.Approved && gpuConflict.PolicyRule == "Conflict-Deny",
                $"F17/P15: SetUserGpuPreferenceHkcu must deny on active conflict (approved={gpuConflict.Approved}, rule={gpuConflict.PolicyRule}).");

            var staleExplicitCtx = ValidLevel1Ctx() with { IsExplicitUserAction = true, TelemetryFresh = false, PowerSource = PowerSourceKind.OemFullPower };
            SafeCoreDecision perfStale = core.Validate(
                SafeOperationId.ApplyWindowsPowerSchemePolicy,
                staleExplicitCtx,
                policy: ProfileCatalog.Get(ProfileId.Performance));
            Assert(!perfStale.Approved && perfStale.PolicyRule == "StaleTelemetry-Deny",
                $"F17/P15: Explicit Performance must deny when telemetry is stale (approved={perfStale.Approved}, rule={perfStale.PolicyRule}).");

            // Non-restricted Eco explicit apply still succeeds on stale telemetry (safe direction).
            SafeCoreDecision ecoStale = core.Validate(
                SafeOperationId.ApplyWindowsPowerSchemePolicy,
                staleExplicitCtx,
                policy: eco);
            Assert(ecoStale.Approved, $"F17: Explicit Eco should still be allowed on stale telemetry (reason={ecoStale.Reason}).");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave3F16BoundedHiddenLoadSamplingAndNoHiddenNvml()
    {
        // Probe 10 (F16): Sustained 21.6 W loss on 100 W USB-C PD must NOT hold SampleLoad=true past 90 s episode budget!
        var diag = new ChargeDiagnostics();
        var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true };
        var t0 = new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero);

        TelemetrySnapshot MakeLossSnap(DateTimeOffset ts, long gen, long rateMw, uint capMwh)
        {
            var bat = new BatterySnapshot(
                IsOnAcPower: Measurement<bool>.Ok(true, "Test", MeasurementQuality.OperatingSystemReported, timestampUtc: ts),
                ChargePercent: Measurement<int>.Ok(70, "Test", MeasurementQuality.OperatingSystemReported, "%", ts),
                VoltageMv: Measurement<int>.Ok(15400, "Test", MeasurementQuality.FirmwareReported, "mV", ts),
                SignedRateMw: Measurement<long>.Ok(rateMw, "Test", MeasurementQuality.FirmwareReported, "mW", ts),
                CurrentCapacityMwh: Measurement<uint>.Ok(capMwh, "Test", MeasurementQuality.FirmwareReported, "mWh", ts),
                FullChargeCapacityMwh: Measurement<uint>.Ok(90000, "Test", MeasurementQuality.FirmwareReported, "mWh", ts),
                DesignCapacityMwh: Measurement<uint>.Ok(95000, "Test", MeasurementQuality.FirmwareReported, "mWh", ts),
                HealthPercent: Measurement<double>.Ok(94.7, "Test", MeasurementQuality.Estimated, "%", ts),
                EstimatedRuntimeMinutes: Measurement<int>.Unavailable("Test", "min"),
                IsCharging: rateMw > 0,
                IsDischarging: rateMw < 0,
                IsCritical: false,
                IsBatteryPresent: true,
                IsRelativeUnits: false,
                HasCapacityTrend: true);
            var th = ThermalFanSnapshot.Empty() with
            {
                EcChargerWatts = Measurement<int>.Ok(100, "RazerEC", MeasurementQuality.FirmwareReported, "W", ts),
                EcChargerKind = "USB-C PD",
            };
            return new TelemetrySnapshot(ts, bat, Measurement<double>.Ok(15, "Test", MeasurementQuality.OperatingSystemReported, "%", ts),
                Array.Empty<GpuAdapterInfo>(), null, PowerSourceKind.UsbPdLimited, false, false, false, false, null, Array.Empty<string>(),
                ThermalOverride: th, ConnectionGeneration: gen);
        }

        bool sawSampleLoadTrue = false;
        ChargeReport lastObs = ChargeReport.Empty;
        uint cap = 65000;
        for (int s = 0; s <= 240; s += 15)
        {
            cap = (uint)Math.Max(10000, (int)cap - 90);
            lastObs = diag.Observe(MakeLossSnap(t0.AddSeconds(s), gen: 1, rateMw: -21600, capMwh: cap), cfg);
            if (lastObs.SampleLoad) sawSampleLoadTrue = true;
            if (s >= 180)
            {
                Assert(!lastObs.SampleLoad,
                    $"F16/P10: Hidden SampleLoad must be exhausted and false by {s}s (was true).");
            }
        }
        Assert(sawSampleLoadTrue && !lastObs.SampleLoad && lastObs.LossWatts.HasValue,
            $"F16/P10: SampleLoad must activate briefly and then expire cleanly while loss stays visible (sawTrue={sawSampleLoadTrue}, final={lastObs.SampleLoad}, loss={lastObs.LossWatts}).");

        // New physical connection generation resets the episode budget cleanly.
        bool sawNewGenSample = false;
        for (int s = 255; s <= 315; s += 15)
        {
            cap = (uint)Math.Max(10000, (int)cap - 90);
            var obs2 = diag.Observe(MakeLossSnap(t0.AddSeconds(s), gen: 2, rateMw: -21600, capMwh: cap), cfg);
            if (obs2.SampleLoad) sawNewGenSample = true;
        }
        Assert(sawNewGenSample, "F16: Fresh ConnectionGeneration must reset the SampleLoad episode budget.");

        // Structural check: WindowsPlatformHost BackgroundMinimal never calls NVML.
        string root = FindRepoRoot();
        string hostCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "WindowsPlatformHost.cs"));
        Assert(hostCs.Contains("allowNvml: false", StringComparison.Ordinal),
            "F16: WindowsPlatformHost must pass allowNvml: false during BackgroundMinimal polling.");
    }

    private static void TestAuditWave3F19F20CableComparisonAndBatteryTrendReversal()
    {
        var t0 = new DateTimeOffset(2026, 12, 22, 14, 0, 0, TimeSpan.Zero);

        CableRunSample MakeSample(DateTimeOffset ts, long gen, int? ecW, bool? onAc = true) =>
            new(ts, gen, ecW.HasValue ? "USB-C PD" : null, ecW, ecW.HasValue ? (byte)0x07 : null,
                10.0, true, 75, null, "Portable", false, onAc);

        // Probe 17 (F19): Sparse run (1 known + 2 nulls), unchecked checklist, NO generation change -> inconclusive!
        var sess17 = new CableComparisonSession(settleSeconds: 0, captureSeconds: 3);
        sess17.Start("Power Tray EC class", "100 W", "", checklistConfirmed: false, t0, currentConnectionGeneration: 1);
        sess17.RecordSample(MakeSample(t0.AddSeconds(1), 1, 60), t0.AddSeconds(1));
        sess17.RecordSample(MakeSample(t0.AddSeconds(2), 1, null), t0.AddSeconds(2));
        sess17.RecordSample(MakeSample(t0.AddSeconds(3), 1, null), t0.AddSeconds(3));
        Assert(sess17.Stage == CableComparisonStage.WaitForCableB, "P17: Should advance to WaitForCableB.");
        sess17.ConfirmReconnected(t0.AddSeconds(4), currentConnectionGeneration: 1); // same generation!
        sess17.RecordSample(MakeSample(t0.AddSeconds(5), 1, 100), t0.AddSeconds(5));
        sess17.RecordSample(MakeSample(t0.AddSeconds(6), 1, null), t0.AddSeconds(6));
        sess17.RecordSample(MakeSample(t0.AddSeconds(7), 1, null), t0.AddSeconds(7));
        sess17.ConfirmReconnected(t0.AddSeconds(8), currentConnectionGeneration: 1); // same generation!
        sess17.RecordSample(MakeSample(t0.AddSeconds(9), 1, 60), t0.AddSeconds(9));
        sess17.RecordSample(MakeSample(t0.AddSeconds(10), 1, null), t0.AddSeconds(10));
        sess17.RecordSample(MakeSample(t0.AddSeconds(11), 1, null), t0.AddSeconds(11));
        Assert(sess17.Stage == CableComparisonStage.Completed, "P17: Should reach Completed.");
        CableComparisonReport rep17 = sess17.BuildReport();
        Assert(rep17.RunA1.ValidSampleCount == 1 && rep17.RunB.ValidSampleCount == 1 && rep17.RunA2.ValidSampleCount == 1 &&
               rep17.IsInconclusive &&
               rep17.Caveats.Any(c => c.Contains("checklist", StringComparison.OrdinalIgnoreCase)) &&
               rep17.Caveats.Any(c => c.Contains("generation", StringComparison.OrdinalIgnoreCase)),
            $"F19/P17: Sparse/unchecked/no-reconnect session must report ValidSampleCount=1 and IsInconclusive=true (validA1={rep17.RunA1.ValidSampleCount}, inc={rep17.IsInconclusive}).");

        // Tie rejection test: 2x60W + 2x100W -> DominantClassWatts == null -> IsInconclusive!
        var sessTie = new CableComparisonSession(settleSeconds: 0, captureSeconds: 4);
        sessTie.Start("Power Tray EC class", "100 W", "", checklistConfirmed: true, t0, currentConnectionGeneration: 1);
        sessTie.RecordSample(MakeSample(t0.AddSeconds(1), 1, 60), t0.AddSeconds(1));
        sessTie.RecordSample(MakeSample(t0.AddSeconds(2), 1, 100), t0.AddSeconds(2));
        sessTie.RecordSample(MakeSample(t0.AddSeconds(3), 1, 60), t0.AddSeconds(3));
        sessTie.RecordSample(MakeSample(t0.AddSeconds(4), 1, 100), t0.AddSeconds(4));
        CableComparisonReport repTie = sessTie.BuildReport();
        Assert(repTie.RunA1.DominantClassWatts is null && repTie.IsInconclusive,
            $"F19: Tied dominant class must be null & inconclusive (got {repTie.RunA1.DominantClassWatts}).");

        // Probe 18 (F19): Mid-run disconnect/generation change MUST leave RunA1Capturing and enter Interrupted!
        var sess18 = new CableComparisonSession(settleSeconds: 0, captureSeconds: 60);
        sess18.Start("Power Tray EC class", "100 W", "", checklistConfirmed: true, t0, currentConnectionGeneration: 1);
        sess18.RecordSample(MakeSample(t0.AddSeconds(1), 1, 100), t0.AddSeconds(1));
        sess18.RecordSample(MakeSample(t0.AddSeconds(2), 2, 100), t0.AddSeconds(2)); // gen changed mid-run!
        Assert(sess18.Stage == CableComparisonStage.Interrupted && sess18.BuildReport().IsInconclusive,
            $"F19/P18: Mid-run generation change must transition to Interrupted (stage={sess18.Stage}).");

        // Probe 19 (F20): Discharge (-200 mWh over 60s) followed by genuine charging (+30 mWh over 10s)
        // MUST NOT invert the +25,000 mW charging reading negative!
        var trend1Hz = new BatteryCapacityTrendAnalyzer(TimeSpan.FromSeconds(90));
        uint mwh = 60000;
        for (int s = 0; s <= 60; s++)
        {
            if (s > 0 && s % 3 == 0) mwh -= 10; // -200 mWh over 60 s
            trend1Hz.RecordAndMeasure(t0.AddSeconds(s), mwh, ac: true);
        }
        (long? fullD, long? recentD, double span) = (null, null, 0.0);
        for (int s = 61; s <= 70; s++)
        {
            mwh += 3; // +30 mWh over 10 s
            (fullD, recentD, span) = trend1Hz.RecordAndMeasure(t0.AddSeconds(s), mwh, ac: true);
        }
        Assert(fullD is < -100 && recentD is >= 2 && span >= 60,
            $"F20/P19: Analyzer must expose both negative 90s delta ({fullD}) and positive recent delta ({recentD}).");
        var resCharge = BatteryRateSignResolver.Resolve(
            rawRateMw: 25000, isOnAcPower: true,
            ioctlCharging: true, ioctlDischarging: false,
            ntCharging: true, ntDischarging: false,
            observedCapacityDeltaMwh: fullD,
            recentCapacityDeltaMwh: recentD);
        Assert(resCharge.SignedRateMw == 25000 && resCharge.IsCharging && !resCharge.IsDischarging && !resCharge.WasSignCorrected,
            $"F20/P19: Post-load charging with positive recent slope must stay +25000 mW (got {resCharge.SignedRateMw}, chg={resCharge.IsCharging}).");

        // Opposite reversal (charging +200 mWh -> sudden drain -20 mWh on Blade 16 Chg=1, Dischg=0) MUST flip negative!
        var resDrainRev = BatteryRateSignResolver.Resolve(
            rawRateMw: 25000, isOnAcPower: true,
            ioctlCharging: true, ioctlDischarging: false,
            ntCharging: true, ntDischarging: false,
            observedCapacityDeltaMwh: 180,
            recentCapacityDeltaMwh: -20);
        Assert(resDrainRev.SignedRateMw == -25000 && resDrainRev.IsDischarging && resDrainRev.WasSignCorrected,
            $"F20: Charge->discharge reversal must still sign-correct to -25000 mW (got {resDrainRev.SignedRateMw}).");

        // Coarse fuel gauge sustained drop (Razer Blade 16 latch: 10000 -> 9980 -> 9980) MUST STILL flip negative!
        var trendCoarse = new BatteryCapacityTrendAnalyzer(TimeSpan.FromSeconds(90));
        trendCoarse.RecordAndMeasure(t0, 10000, ac: true);
        trendCoarse.RecordAndMeasure(t0.AddSeconds(30), 9980, ac: true);
        var (coarseFull, coarseRecent, _) = trendCoarse.RecordAndMeasure(t0.AddSeconds(45), 9980, ac: true);
        var resCoarse = BatteryRateSignResolver.Resolve(
            rawRateMw: 25000, isOnAcPower: true,
            ioctlCharging: true, ioctlDischarging: false,
            ntCharging: true, ntDischarging: false,
            observedCapacityDeltaMwh: coarseFull,
            recentCapacityDeltaMwh: coarseRecent);
        Assert(resCoarse.SignedRateMw == -25000 && resCoarse.IsDischarging && resCoarse.WasSignCorrected,
            $"F20: Coarse-gauge sustained drain must retain Blade 16 sign correction (full={coarseFull}, recent={coarseRecent}, signed={resCoarse.SignedRateMw}).");
    }

    private sealed class SlowBodyHttpHandler(int bodyDelayMs) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var resp = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new DelayedByteContent(bodyDelayMs),
            };
            return Task.FromResult(resp);
        }

        private sealed class DelayedByteContent(int delayMs) : System.Net.Http.HttpContent
        {
            protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
            {
                await Task.Delay(delayMs).ConfigureAwait(false);
            }

            protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
            {
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                return new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{}"));
            }

            protected override bool TryComputeLength(out long length)
            {
                length = 2;
                return true;
            }
        }
    }

    private static void TestAuditWave3F27F29F30F32F39F40F46HelpersTimeoutAndInvariants()
    {
        string dir = NewTempDir();
        try
        {
            // Probe 29 (F27): Partial OptimizeRecommendedIntegratedGpuApps failure MUST return verified=false!
            var j29 = new RecoveryJournal(Path.Combine(dir, "p29.json"));
            var exec29 = new SafeExecutor(new SafeCore(), j29, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true, IsExplicitUserAction = true };
            var entries = new[]
            {
                new GpuPreferenceEntry(@"C:\Apps\chrome.exe", "chrome", GpuPreferenceMode.LetWindowsDecide, true, true),
                new GpuPreferenceEntry(@"\\evil-server\share\chrome.exe", "chrome", GpuPreferenceMode.LetWindowsDecide, true, true),
            };
            OperationResult optRes = exec29.OptimizeRecommendedIntegratedGpuApps(entries, ctx);
            Assert(optRes.Succeeded && !optRes.WasVerifiedByReadBack && optRes.Message.Contains("Skipped 1", StringComparison.OrdinalIgnoreCase),
                $"F27/P29: Partial GPU optimization with skipped/failed entries must return WasVerifiedByReadBack=false (ok={optRes.Succeeded}, ver={optRes.WasVerifiedByReadBack}, msg={optRes.Message}).");

            // Probe 22 (F40): Slow body streaming MUST be aborted by the whole-operation timeout derived from HttpClient.Timeout!
            using var slowClient = new System.Net.Http.HttpClient(new SlowBodyHttpHandler(bodyDelayMs: 600))
            {
                Timeout = TimeSpan.FromMilliseconds(120),
            };
            var svc = new ReleaseUpdateService(slowClient);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            UpdateCheckResult timeoutRes = svc.CheckForUpdatesAsync("1.6.7").GetAwaiter().GetResult();
            sw.Stop();
            Assert(timeoutRes.Status == UpdateCheckStatus.Error && sw.ElapsedMilliseconds < 450,
                $"F40/P22: Slow response body must abort via whole-operation timeout (status={timeoutRes.Status}, elapsed={sw.ElapsedMilliseconds}ms).");

            // F40: ValidateZipEntriesNoSlip must reject duplicate normalized destinations!
            string dupZip = Path.Combine(dir, "dup.zip");
            using (var z = System.IO.Compression.ZipFile.Open(dupZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var s = z.CreateEntry("PowerTray.exe").Open()) s.WriteByte(1);
                using (var s = z.CreateEntry("sub/file.dll").Open()) s.WriteByte(2);
                using (var s = z.CreateEntry(@"sub\file.dll").Open()) s.WriteByte(3);
            }
            using (var zr = System.IO.Compression.ZipFile.OpenRead(dupZip))
            {
                bool okDup = ReleaseUpdateService.ValidateZipEntriesNoSlip(zr, Path.Combine(dir, "out"), out string dupErr);
                Assert(!okDup && dupErr.Contains("duplicate", StringComparison.OrdinalIgnoreCase),
                    $"F40: Duplicate normalized zip destinations must be rejected (ok={okDup}, err={dupErr}).");
            }

            // Structural invariants for native Windows adapters, WPF focus/lock gating, F39 pre-launch journal & F46 README.
            string root = FindRepoRoot();
            string gpuPrefCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32GpuPreferenceStore.cs"));
            string gpuMonCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32GpuMonitor.cs"));
            string sysTelCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32SystemTelemetry.cs"));
            string thermCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ThermalFanReader.cs"));
            string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));
            string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));
            string readme = File.ReadAllText(Path.Combine(root, "README.md"));

            Assert(gpuPrefCs.Contains("IsStrictLocalDrivePath", StringComparison.Ordinal) &&
                   gpuPrefCs.Contains("RegistryValueOptions.DoNotExpandEnvironmentNames", StringComparison.Ordinal) &&
                   gpuPrefCs.Contains("RegistryValueKind.String", StringComparison.Ordinal) &&
                   gpuPrefCs.Contains("ExactRecommendedIntegratedExes", StringComparison.Ordinal),
                "F27: Win32GpuPreferenceStore must enforce strict local path, REG_SZ/DoNotExpand, and exact exe allowlist.");
            Assert(gpuMonCs.Contains("Arc Graphics", StringComparison.Ordinal) &&
                   gpuMonCs.Contains("ExtractEngineKey", StringComparison.Ordinal) &&
                   gpuMonCs.Contains("IsValidPdhStatus", StringComparison.Ordinal) &&
                   gpuMonCs.Contains("cStatus is 0 or 1", StringComparison.Ordinal),
                "F29/F30: Win32GpuMonitor must classify discrete Intel Arc, sum per-engine ordinals, and accept PDH status 0 or 1.");
            Assert(sysTelCs.Contains("PdhFmtNoCap100", StringComparison.Ordinal) &&
                   sysTelCs.Contains("CStatus is not (0 or 1)", StringComparison.Ordinal) &&
                   thermCs.Contains("CStatus is 0 or 1", StringComparison.Ordinal),
                "F30: PDH readers must use PDH_FMT_NOCAP100 for Processor Performance and accept CStatus 0 or 1.");
            Assert(appCs.Contains("WindowState.Minimized", StringComparison.Ordinal) &&
                   ctrlCs.Contains("_isUiVisible && !_isSessionLocked", StringComparison.Ordinal),
                "F32: Minimized windows and locked sessions must not trigger FullUiVisible live polling.");
            Assert(ctrlCs.Contains("JournalReadResult preLaunchJournal = _host.Journal.ReadDetailed()", StringComparison.Ordinal) &&
                   ctrlCs.Contains("proc.WaitForExit(14000)", StringComparison.Ordinal) &&
                   ctrlCs.Contains("TryDeleteStagedUpdateDirectory", StringComparison.Ordinal),
                "F39: ApplyAvailableUpdateAsync must re-read live journal before helper launch, clean staged dir on refusal, and detect early helper exit.");
            Assert(readme.Contains("Restore changes", StringComparison.Ordinal) &&
                   readme.Contains("Return to Auto", StringComparison.Ordinal) &&
                   readme.Contains("dist/stage-app", StringComparison.Ordinal) &&
                   readme.Contains("dist/stage-cli", StringComparison.Ordinal),
                "F46: README must use exact tray menu wording and isolated local publish staging directories.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave4F18DisplayMonitorPathBindingAndTopologySwap()
    {
        string dir = NewTempDir();
        try
        {
            const string panelA = @"\\?\DISPLAY#RZR0001#PANEL_A";
            const string panelB = @"\\?\DISPLAY#DEL9999#PANEL_B";
            var j = new RecoveryJournal(Path.Combine(dir, "f18.json"));
            var disp = new MockDisplayBackend
            {
                DeviceName = @"\\.\DISPLAY1",
                MonitorDevicePath = panelA,
                Width = 2560,
                Height = 1600,
                CurrentHz = 240,
                SupportedHz = new[] { 60, 120, 240 },
            };
            var exec = new SafeExecutor(new SafeCore(), j, new MockPowerBackend(), disp, new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AutoSwitchRefreshRate = true, IsExplicitUserAction = true };

            // 1. Set 60 Hz on Panel A -> captures OriginalDisplayTargetPath = panelA.
            OperationResult r1 = exec.SetRefreshRate(60, ctx);
            Assert(r1.Succeeded && disp.CurrentHz == 60 &&
                   j.ReadDetailed().Data.OriginalDisplayTargetPath == panelA,
                $"F18: First refresh switch must capture MonitorDevicePath (got {j.ReadDetailed().Data.OriginalDisplayTargetPath}).");
            int changesBeforeSwap = disp.ChangeCount;

            // 2. Swap to Panel B with IDENTICAL DeviceName (\\.\DISPLAY1) and IDENTICAL 2560x1600 resolution!
            disp.MonitorDevicePath = panelB;
            disp.CurrentHz = 60;
            OperationResult wrongPanelWrite = exec.SetRefreshRate(120, ctx);
            Assert(!wrongPanelWrite.Succeeded && disp.ChangeCount == changesBeforeSwap,
                $"F18: Swapped same-resolution monitor must block refresh writes with zero changes (ok={wrongPanelWrite.Succeeded}, delta={disp.ChangeCount - changesBeforeSwap}).");

            // 3. Restore while Panel B is primary MUST defer with ZERO writes to Panel B!
            RestoreSummary defRes = exec.RestoreAllDetailed();
            Assert(!defRes.IsComplete && disp.ChangeCount == changesBeforeSwap &&
                   defRes.Resources.Any(r => r.ResourceId == "RestoreRefreshRate" && r.Outcome == RestoreResourceOutcome.Deferred),
                "F18: Restore must defer when a different physical monitor sits on the same GDI display name & resolution.");

            // 4. Temporarily missing primary (HidePrimary = true) MUST return null and emit zero writes.
            disp.HidePrimary = true;
            Assert(disp.GetPrimaryCurrentMode() is null, "F18: Missing primary must return null (never fallback to arbitrary panel).");
            Assert(!exec.SetRefreshRate(120, ctx).Succeeded && disp.ChangeCount == changesBeforeSwap,
                "F18: Missing primary must fail cleanly with zero writes.");

            // 5. Original Panel A returns -> RestoreAllDetailed restores 240 Hz and clears OriginalDisplayTargetPath!
            disp.HidePrimary = false;
            disp.MonitorDevicePath = panelA;
            disp.CurrentHz = 60;
            RestoreSummary okRes = exec.RestoreAllDetailed();
            Assert(okRes.IsComplete && disp.CurrentHz == 240 && j.ReadDetailed().Data.OriginalDisplayTargetPath is null,
                $"F18: Returning original monitor must restore 240 Hz cleanly (complete={okRes.IsComplete}, hz={disp.CurrentHz}).");

            // Structural check on Win32DisplayBackend CCD integration.
            string root = FindRepoRoot();
            string dispCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32DisplayBackend.cs"));
            Assert(dispCs.Contains("QueryDisplayConfig", StringComparison.Ordinal) &&
                   dispCs.Contains("DisplayConfigGetDeviceInfo", StringComparison.Ordinal) &&
                   dispCs.Contains("TrySetRefreshRateForTarget", StringComparison.Ordinal) &&
                   !dispCs.Contains("?? GetCurrentModes().FirstOrDefault()", StringComparison.Ordinal),
                "F18: Win32DisplayBackend must query CCD monitor device paths, bind targets, and never fall back to non-primary displays.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave4F26CrossSessionLockAndConsoleSessionGuard()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "f26.json");
            var journal = new RecoveryJournal(jPath);

            // Simulate another Windows session holding the unprivileged cross-session <journal>.lock file exclusively.
            using (var externalSessionLock = new FileStream(jPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                bool acquired = journal.TryAcquireTransactionScope(TimeSpan.FromMilliseconds(120), out IDisposable? scope, out string err, out _);
                scope?.Dispose();
                Assert(!acquired && err.Contains("session", StringComparison.OrdinalIgnoreCase),
                    $"F26: External session holding journal lock file must block conflicting session cleanly (acquired={acquired}, err={err}).");
            }

            // Once released, acquiring transaction scope succeeds immediately.
            bool acquiredAfter = journal.TryAcquireTransactionScope(TimeSpan.FromMilliseconds(250), out IDisposable? okScope, out string okErr, out _);
            Assert(acquiredAfter && okScope is not null, $"F26: Journal lock must acquire once released (err={okErr}).");
            okScope?.Dispose();

            string root = FindRepoRoot();
            string guardCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32SessionGuard.cs"));
            string hostCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "WindowsPlatformHost.cs"));
            string thermCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ThermalFanReader.cs"));
            Assert(guardCs.Contains("WTSGetActiveConsoleSessionId", StringComparison.Ordinal) &&
                   guardCs.Contains("ProcessIdToSessionId", StringComparison.Ordinal) &&
                   hostCs.Contains("Win32SessionGuard.IsActiveConsoleSession", StringComparison.Ordinal) &&
                   thermCs.Contains(".razer-ec-hid.lock", StringComparison.Ordinal),
                "F26: Active console session guard and cross-session Razer EC HID lock file must be wired.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave4F31TypedProcessVramAttributionAndExportRedaction()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var records = new[]
        {
            new GpuProcessVramRecord(1001, "chrome", 450.0, now, StartTimeUtcTicks: 50000L, AdapterInstanceId: "PCI\\VEN_10DE"),
            new GpuProcessVramRecord(2002, "SecretTool", 1536.0, now, StartTimeUtcTicks: 88888L, AdapterInstanceId: "PCI\\VEN_10DE"),
        };
        var gpuAwake = new GpuAdapterInfo(
            "NVIDIA GeForce RTX 4080 Laptop GPU", "560.0", "NVIDIA", "PCI\\VEN_10DE",
            IsDiscrete: true, IsIntegrated: false, PowerState: GpuPowerState.AwakeD0Active,
            HasAttachedDisplay: false, AttachedDisplays: Array.Empty<string>(),
            UtilizationPercent: 14.0, DedicatedVramUsedMb: 1986.0, DedicatedVramTotalMb: 12282.0,
            ActiveVramProcesses: new[] { "SecretTool (1.5 GB)", "chrome (450 MB)" },
            ActiveVramRecords: records);

        var byPid = ProcessActivity.BuildTypedVramMap(gpuAwake);
        Assert(byPid.Count == 2, $"F31: Expected 2 typed VRAM records, got {byPid.Count}.");

        // Two chrome.exe processes: PID 1001 gets 450 MB, PID 1002 (same executable name!) gets "—" (ZERO cross-attribution!).
        var chromeGpu = new ProcessSample(1001, "chrome", 50000L, 10, 10, 100, 100, 100, 4, 20, 1, 8, null, null, null, null);
        var chromeIdle = new ProcessSample(1002, "chrome", 50001L, 10, 10, 100, 100, 100, 4, 20, 1, 8, null, null, null, null);
        var recycledPid = new ProcessSample(2002, "notepad", 99999L, 10, 10, 100, 100, 100, 2, 10, 1, 8, null, null, null, null);
        var matchingPid = new ProcessSample(2002, "SecretTool", 88888L, 10, 10, 100, 100, 100, 2, 10, 1, 8, null, null, null, null);

        Assert(ProcessActivity.FormatTypedVramForProcess(chromeGpu, byPid) == "450 MB", "F31: PID 1001 must receive 450 MB.");
        Assert(ProcessActivity.FormatTypedVramForProcess(chromeIdle, byPid) == "—", "F31: Same-name PID 1002 must NOT inherit PID 1001 VRAM.");
        Assert(ProcessActivity.FormatTypedVramForProcess(recycledPid, byPid) == "—", "F31: Recycled PID with different CreationTime must NOT inherit stale VRAM.");
        Assert(ProcessActivity.FormatTypedVramForProcess(matchingPid, byPid) == "1.5 GB", "F31: Matching PID+CreationTime must format 1.5 GB.");

        // Unknown, SleepingD3, and null GPU must return an empty map (never stale data or false awake!).
        Assert(ProcessActivity.BuildTypedVramMap(gpuAwake with { PowerState = GpuPowerState.Unknown }).Count == 0,
            "F31: Unknown GPU state must clear typed VRAM attribution.");
        Assert(ProcessActivity.BuildTypedVramMap(gpuAwake with { PowerState = GpuPowerState.SleepingD3 }).Count == 0,
            "F31: SleepingD3 GPU state must clear typed VRAM attribution.");
        Assert(ProcessActivity.BuildTypedVramMap(null).Count == 0,
            "F31: Missing GPU adapter must clear typed VRAM attribution.");

        // Export redaction guard (F21 + F31 + F18): ActiveVramRecords and MonitorDevicePath must never leak private names or EDID paths!
        var inv = new SystemInventory(
            now, new MockSystemInfoReader().Fingerprint, "26H2", "X64", "2023",
            new MockSystemInfoReader().Topology, new[] { gpuAwake },
            new[] { new DisplayModeInfo(@"\\.\DISPLAY1", 2560, 1600, 32, 240, true, true, @"\\?\DISPLAY#SECRET_EDID_SERIAL") },
            new[] { new DisplayModeInfo(@"\\.\DISPLAY1", 2560, 1600, 32, 240, true, true, @"\\?\DISPLAY#SECRET_EDID_SERIAL") },
            Array.Empty<RazerDeviceInfo>(), Array.Empty<PowerSchemeInfo>(), null,
            Array.Empty<ConflictEntry>(), Array.Empty<GpuPreferenceEntry>(), new MockBatteryReader().Snapshot, false);
        string exported = DiagnosticsRedactor.SerializeSafeDiagnosticsExport(
            "1.6.7", AccessLevel.Level0Monitoring, inv, Array.Empty<CapabilityEntry>(),
            JournalReadStatus.Missing, Array.Empty<string>(), false, false, false, null, Array.Empty<string>());
        Assert(!exported.Contains("SecretTool", StringComparison.OrdinalIgnoreCase) &&
               !exported.Contains("SECRET_EDID_SERIAL", StringComparison.OrdinalIgnoreCase),
            "F31/F18/F21: Diagnostics export must redact ActiveVramRecords process names and strip MonitorDevicePath.");
    }

    private sealed class CountingJournalFileOps(IJournalFileOps inner) : IJournalFileOps
    {
        public int AtomicWriteCount { get; private set; }
        public bool Exists(string path) => inner.Exists(path);
        public string ReadAllText(string path) => inner.ReadAllText(path);
        public void EnsureDirectory(string filePath) => inner.EnsureDirectory(filePath);
        public void WriteAtomicFlushed(string path, string content)
        {
            AtomicWriteCount++;
            inner.WriteAtomicFlushed(path, content);
        }
        public void DeleteQuietly(string path) => inner.DeleteQuietly(path);
        public bool ProbeWrite(string targetPath) => inner.ProbeWrite(targetPath);
    }

    private sealed class MidBatchFaultingGpuStore(MockGpuPreferenceStore inner, int failOnCallIndex) : IGpuPreferenceStore
    {
        private int _calls;
        public IReadOnlyList<GpuPreferenceEntry> ReadKnownPreferences() => inner.ReadKnownPreferences();
        public GpuPreferenceMode ReadPreference(string executablePath) => inner.ReadPreference(executablePath);
        public string? ReadRawPreferenceValue(string executablePath) => inner.ReadRawPreferenceValue(executablePath);
        public bool TryReadRawPreferenceValue(string executablePath, out string? rawValue, out string error) =>
            inner.TryReadRawPreferenceValue(executablePath, out rawValue, out error);
        public bool TrySetPreference(string executablePath, GpuPreferenceMode mode, out string error)
        {
            _calls++;
            if (_calls == failOnCallIndex)
            {
                error = "Simulated mid-batch registry write failure.";
                return false;
            }
            return inner.TrySetPreference(executablePath, mode, out error);
        }
        public bool TrySetRawPreferenceValue(string executablePath, string? rawValue, out string error) =>
            inner.TrySetRawPreferenceValue(executablePath, rawValue, out error);
        public bool TryRemovePreference(string executablePath, out string error) => inner.TryRemovePreference(executablePath, out error);
        public void OpenWindowsGraphicsSettings() => inner.OpenWindowsGraphicsSettings();
    }

    private static void TestAuditWave4F34BatchedBulkGpuPreferencesO1FlushesAndRecovery()
    {
        string dir = NewTempDir();
        try
        {
            // Probe 30 (F34): 100 eligible everyday apps MUST complete in O(1) disk flushes (2 TrySave = 4 atomic writes, NOT 400)!
            var countingFs = new CountingJournalFileOps(DiskJournalFileOps.Instance);
            var j100 = new RecoveryJournal(Path.Combine(dir, "p30-100.json"), countingFs);
            var gpu100 = new MockGpuPreferenceStore();
            var exec100 = new SafeExecutor(new SafeCore(), j100, new MockPowerBackend(), new MockDisplayBackend(), gpu100, new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true, IsExplicitUserAction = true };

            var entries100 = Enumerable.Range(1, 100)
                .Select(i => new GpuPreferenceEntry($@"C:\Apps\App{i:D3}\chrome.exe", $"chrome{i:D3}", GpuPreferenceMode.LetWindowsDecide, true, true))
                .ToList();

            OperationResult batchRes = exec100.OptimizeRecommendedIntegratedGpuApps(entries100, ctx);
            Assert(batchRes.Succeeded && batchRes.WasVerifiedByReadBack &&
                   gpu100.RawEntries.Count == 100 &&
                   countingFs.AtomicWriteCount == 4,
                $"F34/P30: 100-entry batch must succeed with exactly 4 atomic journal writes (2 saves x primary+bak), got writes={countingFs.AtomicWriteCount}, ok={batchRes.Succeeded}, ver={batchRes.WasVerifiedByReadBack}.");

            // Mid-batch failure on entry #5 -> entries 1..4 & 6..10 commit, entry #5 fails cleanly, verified=false, and Restore reverts ALL 9 modified entries!
            var jMid = new RecoveryJournal(Path.Combine(dir, "p30-mid.json"));
            var innerMid = new MockGpuPreferenceStore();
            var faultMid = new MidBatchFaultingGpuStore(innerMid, failOnCallIndex: 5);
            var execMid = new SafeExecutor(new SafeCore(), jMid, new MockPowerBackend(), new MockDisplayBackend(), faultMid, new MockSystemInfoReader());
            var entries10 = Enumerable.Range(1, 10)
                .Select(i => new GpuPreferenceEntry($@"C:\Apps\Mid{i:D2}\msedge.exe", $"msedge{i:D2}", GpuPreferenceMode.LetWindowsDecide, true, true))
                .ToList();

            OperationResult midRes = execMid.OptimizeRecommendedIntegratedGpuApps(entries10, ctx);
            Assert(midRes.Succeeded && !midRes.WasVerifiedByReadBack && innerMid.RawEntries.Count == 9,
                $"F34: Mid-batch failure must report verified=false and apply remaining 9 entries (count={innerMid.RawEntries.Count}, ver={midRes.WasVerifiedByReadBack}).");

            RestoreSummary restoreMid = execMid.RestoreAllDetailed();
            Assert(restoreMid.IsComplete && innerMid.RawEntries.Count == 0,
                $"F34: Restore after partial batch must revert all 9 written entries losslessly (complete={restoreMid.IsComplete}, remaining={innerMid.RawEntries.Count}).");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestAuditWave4F37PortableUpdaterReadinessAndCrashRecovery()
    {
        if (!OperatingSystem.IsWindows()) return;
        string psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

        (int Code, string StdOut, string StdErr) RunPs(string scriptPath)
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = psExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            using var p = System.Diagnostics.Process.Start(psi)!;
            string o = p.StandardOutput.ReadToEnd();
            string e = p.StandardError.ReadToEnd();
            Assert(p.WaitForExit(30000), $"PowerShell timed out on {scriptPath}");
            return (p.ExitCode, o, e);
        }

        // 1. Process that stays alive 3 seconds WITHOUT signaling startup readiness MUST fail readiness & roll back cleanly!
        string outerNoReady = NewTempDir();
        try
        {
            string appDir = Path.Combine(outerNoReady, "App");
            string workRoot = Path.Combine(outerNoReady, "work");
            string stagingDir = Path.Combine(workRoot, "staged");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(stagingDir);

            File.WriteAllText(Path.Combine(appDir, "PowerTray.exe"), "old-v167");
            File.WriteAllText(Path.Combine(appDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.7\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\"]}");
            File.WriteAllText(Path.Combine(stagingDir, "PowerTray.exe"), "new-v999-hangs-before-ready");

            string script = ReleaseUpdateService.BuildUpdaterScript(appDir, stagingDir, workRoot, "9.9.9", "testuser_none");
            // Stub launches a process that sleeps 3s then exits WITHOUT signaling $readyEventName (shortening wait to 4s for fast test).
            script = script.Replace(
                "$proc = Start-Process -FilePath $exePath -ArgumentList (\"--update-ready-event=$readyEventName\") -WorkingDirectory $rootFull -PassThru",
                "$proc = Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 3' -WindowStyle Hidden -PassThru",
                StringComparison.Ordinal);
            script = script.Replace(".AddSeconds(12)", ".AddSeconds(4)", StringComparison.Ordinal);
            string scriptPath = Path.Combine(workRoot, "Apply-Update.ps1");
            File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(true));

            var (rc, _, _) = RunPs(scriptPath);
            Assert(rc == 1 &&
                   File.ReadAllText(Path.Combine(appDir, "PowerTray.exe")) == "old-v167" &&
                   File.ReadAllText(Path.Combine(appDir, ReleaseUpdateService.ManifestFileName)).Contains("\"1.6.7\"", StringComparison.Ordinal),
                $"F37: A process living 3s without signaling startup readiness must roll back to old-v167 (rc={rc}).");
        }
        finally { Directory.Delete(outerNoReady, true); }

        // 2. Interrupted mid-copy crash -> standalone Recover-PowerTrayUpdate.ps1 restores coherent previous version & is idempotent when run twice!
        string outerCrash = NewTempDir();
        try
        {
            string appDir = Path.Combine(outerCrash, "App");
            string workRoot = Path.Combine(outerCrash, "work");
            string stagingDir = Path.Combine(workRoot, "staged");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(stagingDir);

            File.WriteAllText(Path.Combine(appDir, "PowerTray.exe"), "old-exe-before-crash");
            File.WriteAllText(Path.Combine(appDir, "PowerTray.Core.dll"), "old-core-before-crash");
            File.WriteAllText(Path.Combine(appDir, "personal.txt"), "USER_PERSONAL_KEEP");
            File.WriteAllText(Path.Combine(appDir, ReleaseUpdateService.ManifestFileName),
                "{\"schemaVersion\":1,\"appId\":\"PowerTray\",\"version\":\"1.6.7\",\"installDir\":\"\",\"files\":[\"PowerTray.exe\",\"PowerTray.Core.dll\"]}");
            File.WriteAllText(Path.Combine(stagingDir, "PowerTray.exe"), "new-exe-partial");
            File.WriteAllText(Path.Combine(stagingDir, "PowerTray.Core.dll"), "new-core-partial");
            File.WriteAllText(Path.Combine(stagingDir, "extra-new.dll"), "extra-new-file");

            // Simulate abrupt termination right after copying new files (bypassing catch block completely via Environment::Exit).
            string script = ReleaseUpdateService.BuildUpdaterScript(appDir, stagingDir, workRoot, "9.9.9", "testuser_none");
            script = script.Replace(
                "Save-UpdateTxn 'awaiting_ready'",
                "[Environment]::Exit(99) # Simulated power loss mid-update; Save-UpdateTxn 'awaiting_ready'",
                StringComparison.Ordinal);
            string scriptPath = Path.Combine(workRoot, "Apply-Update.ps1");
            File.WriteAllText(scriptPath, script, new System.Text.UTF8Encoding(true));

            var (crashRc, _, _) = RunPs(scriptPath);
            Assert(crashRc == 99, $"Expected simulated crash exit 99, got {crashRc}.");

            string[] backups = Directory.GetDirectories(outerCrash, "PowerTray-backup-*");
            Assert(backups.Length == 1, "Interrupted update must leave backup directory on disk.");
            string recScript = Path.Combine(backups[0], "Recover-PowerTrayUpdate.ps1");
            Assert(File.Exists(recScript) && File.Exists(Path.Combine(backups[0], "update-txn.json")),
                "F37: Interrupted update must leave durable update-txn.json and standalone Recover-PowerTrayUpdate.ps1.");

            // Run standalone recovery helper TWICE to prove coherent restoration and idempotence!
            var (rec1, _, err1) = RunPs(recScript);
            Assert(rec1 == 0, $"First Recover-PowerTrayUpdate.ps1 run failed (rc={rec1}): {err1}");
            Assert(File.ReadAllText(Path.Combine(appDir, "PowerTray.exe")) == "old-exe-before-crash" &&
                   File.ReadAllText(Path.Combine(appDir, "PowerTray.Core.dll")) == "old-core-before-crash" &&
                   !File.Exists(Path.Combine(appDir, "extra-new.dll")) &&
                   File.ReadAllText(Path.Combine(appDir, "personal.txt")) == "USER_PERSONAL_KEEP" &&
                   File.ReadAllText(Path.Combine(appDir, ReleaseUpdateService.ManifestFileName)).Contains("\"1.6.7\"", StringComparison.Ordinal),
                "F37: Standalone recovery helper must restore original files/manifest, delete partial new files, and keep personal files.");

            var (rec2, _, err2) = RunPs(recScript);
            Assert(rec2 == 0 && File.ReadAllText(Path.Combine(appDir, "PowerTray.exe")) == "old-exe-before-crash",
                $"F37: Second Recover-PowerTrayUpdate.ps1 run must be a clean idempotent no-op (rc={rec2}): {err2}");
        }
        finally { Directory.Delete(outerCrash, true); }
    }

    private static void TestAuditWave4F33F42F43F44StartupScopeAndCiIsolation()
    {
        string root = FindRepoRoot();
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));
        string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));
        string iss = File.ReadAllText(Path.Combine(root, "installer", "PowerTray.iss"));
        string relYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        string codeowners = File.ReadAllText(Path.Combine(root, ".github", "CODEOWNERS"));

        // F33: Startup recovery runs BEFORE CollectInventory(), log tail is bounded, UI hide doesn't evict working set.
        int restoreIdx = ctrlCs.IndexOf("RestoreSummary startupRestore = _host.Executor.RestoreAllDetailed", StringComparison.Ordinal);
        int invIdx = ctrlCs.IndexOf("Inventory = _host.CollectInventory();", StringComparison.Ordinal);
        Assert(restoreIdx > 0 && invIdx > restoreIdx,
            "F33: AppController constructor must execute startup recovery BEFORE full CollectInventory().");
        Assert(ctrlCs.Contains("ReadBoundedLogTailLines(path, maxBytes: 64 * 1024)", StringComparison.Ordinal) &&
               ctrlCs.Contains("_uiVisibilityGen", StringComparison.Ordinal) &&
               !appCs.Contains("SetProcessWorkingSetSize", StringComparison.Ordinal) &&
               !appCs.Contains("GC.Collect(2", StringComparison.Ordinal),
            "F33: Bounded 64 KiB log-tail read, off-UI visibility-tagged handle release, and zero forced working-set eviction.");

        // F37: App.xaml.cs wires --update-ready-event= signaling after tray initialization.
        Assert(appCs.Contains("--update-ready-event=", StringComparison.Ordinal) &&
               appCs.Contains(@"Local\\PowerTray.UpdateReady.", StringComparison.Ordinal),
            "F37: App.xaml.cs must signal --update-ready-event after full startup initialization.");

        // F42: Inno Setup enforces per-user scope, Windows 11 minimum, and path-verified Run key removal.
        Assert(!iss.Contains("PrivilegesRequiredOverridesAllowed", StringComparison.Ordinal) &&
               iss.Contains("MinVersion=10.0.22000", StringComparison.Ordinal) &&
               !iss.Contains("Flags: uninsdeletevalue", StringComparison.Ordinal) &&
               iss.Contains("procedure CurUninstallStepChanged", StringComparison.Ordinal),
            "F42: PowerTray.iss must lock per-user scope, set MinVersion=10.0.22000, and verify Run target path before removal.");

        // F43/F44: 4-job release workflow with commit/tag binding, target_commitish, concurrency, silent-replace guard & CODEOWNERS.
        Assert(relYml.Contains("persist-credentials: false", StringComparison.Ordinal) &&
               relYml.Contains("REHEARSAL_SIGNING_KEY_PEM", StringComparison.Ordinal) &&
               relYml.Contains("target_commitish:", StringComparison.Ordinal) &&
               relYml.Contains("release-publish-", StringComparison.Ordinal) &&
               relYml.Contains("Refusing silent asset replacement", StringComparison.Ordinal),
            "F43/F44: release.yml must enforce non-production rehearsal keys, target_commitish, concurrency, and silent-replace guard.");
        Assert(codeowners.Contains("/src/PowerTray.Windows/", StringComparison.Ordinal) &&
               codeowners.Contains("/installer/", StringComparison.Ordinal) &&
               codeowners.Contains("/scripts/", StringComparison.Ordinal) &&
               codeowners.Contains("/tests/PowerTray.Tests/", StringComparison.Ordinal),
            "F43: CODEOWNERS must cover Windows adapters, installer, scripts, and verifier tests.");
    }
}
