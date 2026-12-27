using PowerTray.Core;
using PowerTray.Governor;
using PowerTray.Platform;
using PowerTray.Safety;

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
            // Replace only the final GUI launch line with a short-lived hidden PowerShell sleep so we test the real success path end-to-end.
            script = script.Replace(
                "$proc = Start-Process -FilePath $exePath -WorkingDirectory $rootFull -PassThru",
                "$proc = Start-Process -FilePath 'powershell.exe' -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 4' -WindowStyle Hidden -PassThru",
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

        // 3. Release workflow isolates build (read-only, no secrets) from sign-and-publish (environment: release) and ships manifest in renamed ZIP.
        string relYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        int buildIdx = relYml.IndexOf("  build:", StringComparison.Ordinal);
        int signJobIdx = relYml.IndexOf("  sign-and-publish:", StringComparison.Ordinal);
        int secretIdx = relYml.IndexOf("secrets.RELEASE_SIGNING_KEY_PEM", StringComparison.Ordinal);
        Assert(buildIdx >= 0 && signJobIdx > buildIdx && secretIdx > signJobIdx,
            "release.yml must isolate build (zero signing secrets) from sign-and-publish job.");
        Assert(relYml.Contains("PowerTray-$v-portable-win-x64.zip", StringComparison.Ordinal) &&
               relYml.Contains("powertray-install-manifest.json", StringComparison.Ordinal) &&
               relYml.Contains("needs: build", StringComparison.Ordinal),
            "release.yml must package renamed portable ZIP containing powertray-install-manifest.json in isolated 2-job workflow.");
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
            Assert(summary.Resources.Any(r => r.ResourceId == "RestoreBatteryCare" && r.Outcome == RestoreResourceOutcome.AlreadyVerified && r.Message.Contains("Razer Synapse", StringComparison.Ordinal)),
                "Battery Care reconciliation must advise checking Razer Synapse.");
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
}
