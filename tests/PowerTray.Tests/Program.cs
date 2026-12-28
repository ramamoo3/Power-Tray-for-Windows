using System.IO.Compression;
using PowerTray.Core;
using PowerTray.Governor;
using PowerTray.Platform;
using PowerTray.Safety;

namespace PowerTray.Tests;

internal static partial class Program
{
    private static int _passed;
    private static int _failed;

    // Run after signing, outside the step that has access to the private key.
    private static int VerifyRelease(string directory)
    {
        string manifest = Path.Combine(directory, ReleaseUpdateService.ChecksumsFileName);
        byte[] bytes = File.ReadAllBytes(manifest);
        string signature = File.ReadAllText(Path.Combine(directory, ReleaseUpdateService.SignatureFileName));
        if (!ReleaseUpdateService.VerifyDetachedSignature(bytes, signature, ReleaseUpdateService.PinnedReleaseSigningPublicKeyPem ?? string.Empty))
            throw new InvalidDataException("Updater rejected the release signature.");

        string sums = System.Text.Encoding.UTF8.GetString(bytes);
        string version = AppVersionInfo.Current;
        foreach (string name in new[] { ReleaseUpdateService.GetSetupExeFileName(version), ReleaseUpdateService.GetPortableZipFileName(version) })
        {
            if (!ReleaseUpdateService.ParseSha256Sums(sums, name, out string hash) ||
                !ReleaseUpdateService.VerifyFileSha256(Path.Combine(directory, name), hash))
                throw new InvalidDataException($"Updater rejected {name}.");
            Console.WriteLine($"Updater verified {name}");
        }
        return 0;
    }

    private static int Main(string[] args)
    {
        if (args is ["--verify-release", var directory]) return VerifyRelease(directory);
        if (args.Length != 0) throw new ArgumentException("Unknown test runner arguments.");
        Console.WriteLine("Power Tray Automated Test Suite (Zero External Dependencies)");
        Console.WriteLine(new string('=', 64));

        Run("NVML power outlier, normal load, transient overshoot and unavailable telemetry", () =>
        {
            Assert(PowerTray.Windows.GpuPowerSample.Validate(588.2, 55) == (null, null), "Reject extreme mismatch");
            Assert(PowerTray.Windows.GpuPowerSample.Validate(6.1, 53) == (6.1, 11.5), "Recover immediately");
            Assert(PowerTray.Windows.GpuPowerSample.Validate(65, 55) == (65, 100), "Preserve transient");
            Assert(PowerTray.Windows.GpuPowerSample.Validate(588, 600) == (588, 98), "Preserve high-power cards");
            Assert(PowerTray.Windows.GpuPowerSample.Validate(12, null) == (12, null), "No invented limit");
            Assert(PowerTray.Windows.GpuPowerSample.Validate(double.NaN, 55).Watts == null, "Non-finite");
        });

        ProcessActivityTests();

        // 1. Core unit & boundary tests
        Run("WindowsPercent bounds validation (0..100 enforced)", TestWindowsPercentBounds);
        Run("Config sanitization clamps Level 2/unknown back to Level 0", TestConfigSanitization);
        Run("Config corruption falls back to backup or safe Level 0 defaults", TestConfigCorruptionRecovery);
        Run("DiagnosticsRedactor strips usernames, paths, hosts, and serials", TestDiagnosticsRedactor);
        Run("AccessLevel enum contains NO Level 3", TestNoLevel3EnumExists);

        // 2. SafeCore default-deny invariant tests
        Run("SafeCore blocks ALL writes in Level 0 Monitoring", TestSafeCoreBlocksLevel0Writes);
        Run("SafeCore blocks Level 2 OEM reserved access", TestSafeCoreBlocksLevel2);
        Run("SafeCore blocks writes on hardware/BIOS fingerprint mismatch", TestSafeCoreBlocksFingerprintMismatch);
        Run("SafeCore blocks writes when recovery journal unwritable", TestSafeCoreBlocksUnwritableJournal);
        Run("SafeCore blocks automatic writes on stale telemetry", TestSafeCoreBlocksStaleTelemetry);
        Run("SafeCore blocks writes when active power conflict detected", TestSafeCoreBlocksConflict);
        Run("SafeCore blocks Performance on battery & unknown/USB-PD AC", TestSafeCoreBlocksHighPowerOnLimitedSource);
        Run("SafeCore blocks unapproved HKCU GPU preference writes", TestSafeCoreBlocksGpuPrefWithoutOptIn);
        Run("SafeCore blocks unsupported display refresh rates", TestSafeCoreBlocksUnsupportedRefreshRate);
        Run("SafeCore always permits emergency restore", TestSafeCoreAllowsEmergencyRestore);
        Run("SafeCore property fuzz (2,000 random contexts never bypass invariants)", TestSafeCorePropertyFuzz);

        // 3. RecoveryJournal, CrashGuard & SafeExecutor rollback tests
        Run("SafeExecutor duplicates scheme without touching original & restores cleanly", TestExecutorApplyAndRestore);
        Run("SafeExecutor rolls back on read-back verification mismatch", TestExecutorRollbackOnVerifyFailure);
        Run("SafeExecutor validates & rolls back display refresh rate", TestExecutorRefreshRateValidation);
        Run("SafeExecutor journals & restores HKCU GPU preferences", TestExecutorGpuPreferencesRoundTrip);
        Run("CrashGuard triggers Level 0 Safe Mode after 3 consecutive unclean exits", TestCrashGuardSafeMode);
        Run("FingerprintCache detects BIOS update mismatch", TestFingerprintMismatch);

        RegisterAdaptivePowerTests();

        // 4. AdaptiveGovernor, DrainMonitor & Simulation tests
        Run("Governor stays read-only in Level 0", TestGovernorLevel0ReadOnly);
        Run("Governor does NOT promote Performance for idle Ollama on sleeping dGPU", TestGovernorIgnoresIdleOllama);
        Run("Governor constrains CPU boost on sustained 100W USB-C battery drain", TestGovernorSustainedDrainSimulation);
        Run("Governor ignores momentary 2-second drain spikes", TestGovernorIgnoresMomentarySpike);
        Run("Governor handles unknown/missing battery rate without crashing or fabricating zero", TestGovernorUnknownBatteryRate);
        Run("Governor respects minimum dwell time (no rapid flapping)", TestGovernorDwellAntiFlapping);
        Run("Governor pauses cleanly when system is suspended (S0ix)", TestGovernorSuspendedState);
        Run("Governor blocks manual Performance pin on limited USB-C", TestGovernorClampsPerformanceOnUsbC);

        // 5. CTO Audit Regression Tests (Batches 1-4)
        Run("[Reg B1] SafeCore blocks Performance on Unknown & Transitioning power", TestSafeCoreBlocksUnknownAndTransitioning);
        Run("[Reg B1] SafeCore blocks CreateManagedPowerScheme when power conflict active", TestSafeCoreBlocksSchemeCreationOnConflict);
        Run("[Reg B1] SafeCore rejects UNC paths, traversal (..), and semicolons in GPU prefs", TestSafeCoreRejectsUnsafeExePaths);
        Run("[Reg B1] Config sanitization replaces NaN/Infinity thresholds safely", TestConfigHandlesNaNAndInfinity);
        Run("[Reg B1] ApplyDrainConstraint never upgrades Eco Disabled boost to EfficientEnabled", TestEcoDrainConstraintNeverRelaxesBoost);
        Run("[Reg B1] DiagnosticsRedactor respects word boundaries for short usernames", TestRedactorWordBoundaries);
        Run("[Reg B1] SafeExecutor preserves AutoHDREnable=0; and restores lossless HKCU raw value", TestGpuPrefPreservesExtraFlagsLossless);
        Run("[Reg B1] BalancedWithOverlay activates Balanced, verifies read-back & rolls back on mismatch", TestBalancedWithOverlayVerifyAndRollback);
        Run("[Reg B1] SafeExecutor never weakens caller JournalWritable=false", TestExecutorRespectsCallerJournalFalse);
        Run("[Reg B1] FingerprintCache.VerifyReadOnly writes zero files on disk", TestFingerprintVerifyReadOnlyZeroDisk);
        Run("[Reg B2] Governor does not commit state until MarkApplied (retries after preview/failure)", TestGovernorRequiresMarkApplied);
        Run("[Reg B2] Governor clamps Unknown/Transitioning source (never falls through to 330W)", TestGovernorClampsUnknownSource);
        Run("[Reg B2] DrainMonitor asymmetric hysteresis, AC-disconnect clear, and long.MinValue guard", TestDrainMonitorHysteresisAndOverflow);
        Run("[Reg B2] Governor holds Performance for 60s between AI prompts (independent hysteresis)", TestGovernorHoldsPerformanceBetweenPrompts);
        Run("[Reg B2] Governor does not auto-apply in Level 1 before user picks mode or enables Adaptive", TestGovernorNoSilentApplyWhenIdleLevel1);

        // 6. UI & Analytics Telemetry Regression Tests (Batch A-E)
        Run("[Analytics] TelemetryHistoryBuffer enforces ring capacity and preserves chronological order", TestHistoryBufferCapacityAndOrder);
        Run("[Analytics] TelemetryHistoryBuffer computes exact Avg/Min/Max watts & GPU sleep residency", TestHistoryBufferSummaryStats);
        Run("[Analytics] TelemetryHistoryBuffer handles empty/null sensors safely without fabricating zero", TestHistoryBufferNullSafety);
        Run("[Analytics] AppConfig.NotifyOnChange defaults true and round-trips through JSON store", TestConfigNotifyOnChangeRoundTrip);
        Run("[Analytics] TelemetrySnapshot Memory & CpuFrequency defaults are safely unavailable", TestMemoryAndCpuFreqDefaults);

        // 7. Option A Read-Only Thermal & Fan EC Protocol Tests (0x029F)
        Run("[Option A] RazerEcProtocol enforces strict read-only GET allowlist (rejects ALL SET opcodes)", TestRazerEcProtocolStrictGetOnly);
        Run("[Option A] RazerEcProtocol 91-byte wire layout & XOR CRC matches 0x029F spec", TestRazerEcWireLayoutAndCrc);
        Run("[Option A] RazerEcProtocol validates 0x029F reply headers, remaining_packets & status codes", TestRazerEcResponseValidation);
        Run("[Option A] RazerEcProtocol parses 0x0d85 EC temperatures & drops sentinel bytes", TestRazerEcTemperaturesParsing);
        Run("[Option A] RazerEcProtocol parses 0x0d88 fan RPM & filters single-zone sparse glitch", TestRazerEcFanRpmAndGlitchFilter);
        Run("[Option A] RazerEcProtocol parses 0x078c charger watts & 0x0d82 OEM modes", TestRazerEcChargerAndModes);
        Run("[Option A] TelemetryHistoryBuffer.GetThermalSummary computes avg/peak temps & fan RPM", TestHistoryThermalSummary);
        Run("[Option A] Independent EC telemetry opt-in", TestConfigEcSensorsRoundTrip);

        // 8. Coexistence, Auto EC Charger Detection & Zero-Frequency-Cap Tests
        Run("[Coexist] Governor auto-classifies 100W USB-C from EC 0x078c -> Portable", TestGovernorAutoEcUsbC100W);
        Run("[Coexist] Governor auto-classifies 330W main from EC 0x078c -> Balanced & unlocks Performance", TestGovernorAutoEcMain330W);
        Run("[Coexist] Manual charger override and unplugged Battery state take priority over EC code", TestGovernorChargerOverrideAndBatteryPriority);
        Run("[Coexist] All 5 operating profiles keep MaxProcessorPercent = 100% (zero clock cap)", TestAllProfilesKeepUncappedMaxProcessorState);
        Run("[Analytics] TelemetryHistoryBuffer tracks BatteryPercent & computes session delta", TestHistoryBatteryPercentSummary);

        // 9. Razer Blade 16 ACPI Battery Sign-Inversion Regression Tests
        Run("[BatSign] Corrects positive unsigned mW when SBS reports Chg=1 + Dischg=1 (Razer 60W USB-C quirk)", TestBatterySignRazerUsbCQuirk);
        Run("[BatSign] Physical mWh capacity drop forces negative rate regardless of BIOS flags", TestBatterySignCapacityDropOverridesFlags);
        Run("[BatSign] Physical mWh capacity gain forces positive rate even with ambiguous flags", TestBatterySignCapacityGainOverridesFlags);
        Run("[BatSign] Unplugged battery always negates positive rate; 0 mW stays steady", TestBatterySignUnpluggedAndZero);

        // 10. Live RAPL CPU Package Power & Verified Min Charger Draw Tests
        Run("[RAPL] ComputeVerifiedMinChargerDrawWatts computes exact lower bound when charging or steady on AC", TestVerifiedMinChargerDraw);
        Run("[RAPL] ComputeVerifiedMinChargerDrawWatts returns null when discharging or unplugged", TestVerifiedMinChargerDrawNullCases);
        Run("[RAPL] TelemetryHistoryBuffer.GetCpuPowerSummary computes avg & peak CPU watts", TestHistoryCpuPowerSummary);

        // 11. CTO Audit Batch 1 Regression Tests (v1.0.8)
        Run("[CTO B1] Auto-switch refresh rate restores 240 Hz when returning from Portable -> Balanced", TestAutoRefreshRestoresHighHz);
        Run("[CTO B1] Auto-switch refresh rate honors explicit PreferredHighRefreshHz preference", TestAutoRefreshHonorsPreferredHighHz);
        Run("[CTO B1] AC/DC policy separation never writes Performance to Battery (DC) slot", TestAcDcPolicySeparation);
        Run("[CTO B1] BatteryRateSignResolver catches light -2 mWh trickle drain cleanly", TestBatterySignTighterTrickleThreshold);
        Run("[CTO B1] AppConfig.PreferredHighRefreshHz sanitizes invalid Hz and round-trips", TestConfigPreferredHighHzSanitization);
        Run("[CTO B1] AppVersionInfo.Current reports live assembly version (no stale alpha string)", TestAppVersionInfoNotStaleAlpha);

        // 12. CTO Audit Batch 2 Regression Tests (v1.0.9)
        Run("[CTO B2] PERFBOOSTPOL monotonic scaling & drain constraint tightening (all clocks 100% uncapped)", TestBoostPolicyProfilesAndDrainConstraint);
        Run("[CTO B2] GpuActivityClassifier refines D0 idle vs active without ever overriding SleepingD3", TestGpuActivityClassifierWakeSafety);
        Run("[CTO B2] Governor names exact VRAM-holding process when RTX 4080 is awake & idle", TestGovernorNamesGpuVramHolder);
        Run("[CTO B2] SafeExecutor.OptimizeRecommendedIntegratedGpuApps updates everyday apps & restores losslessly", TestOptimizeEverydayGpuAppsAndRestore);
        Run("[CTO B2] SafeExecutor.OptimizeRecommendedIntegratedGpuApps respects SafeCore opt-in gate", TestOptimizeEverydayGpuAppsRespectsSafeCore);

        // 13. CTO Audit Batch 3 Regression Tests (v1.1.0)
        Run("[CTO B3] DiagnosticLogger redacts username, machine name & paths on every line", TestDiagnosticLoggerRedaction);
        Run("[CTO B3] DiagnosticLogger rotates cleanly when exceeding MaxBytes cap", TestDiagnosticLoggerRotation);
        Run("[CTO B3] DiagnosticLogger writes zero bytes when PersistDiagnosticLogs is false", TestDiagnosticLoggerRespectsDisabledFlag);
        Run("[CTO B3] AppVersionInfo reports production v1.0.0 cleanly", TestAppVersionInfoIsReleaseSemVer);

        // 14. v1.1.0 Safe Audited OEM HID Controls & Thermal Watchdog Tests
        Run("[v1.1.0] RazerEcProtocol audited write allowlist & argument bounds reject unsafe opcodes/RPM/caps", TestRazerEcAuditedWriteAllowlistAndBounds);
        Run("[v1.1.0] RazerEcProtocol Battery Care 50..100% wire encoding & 0xE4 decode round-trip", TestRazerEcBatteryCareWireRoundTrip);
        Run("[v1.1.0] RazerEcProtocol parses 0x0383 keyboard brightness, 0x0380 lid logo & 0x0d81 fan setpoint", TestRazerEcKeyboardAndLogoParsing);
        Run("[v1.1.0] SafeCore enforces default-deny, opt-in, thermal & AC guards on OEM HID writes", TestSafeCoreOemControlsDefaultDenyAndGuards);
        Run("[v1.1.0] OemThermalWatchdog triggers auto-revert at >=82C CPU, >=78C GPU, disabled or >=10s stale", TestThermalWatchdogAutoRevertConditions);
        Run("[v1.1.0] SafeExecutor records OEM journal originals & RestoreAll reverts fan/cap/kbd/logo losslessly", TestSafeExecutorOemJournalAndRestore);
        Run("[v1.1.0] EmergencyRevertFanToAuto succeeds even when AllowAuditedOemHidControls is disabled", TestEmergencyRevertFanToAutoWorksEvenWhenOptInDisabled);
        Run("[v1.1.0] AppConfig v1.1.0 fields default safely & Level 2 remains clamped", TestConfigSanitizesNewV110Fields);

        // 15. Slice A — Durable Recovery Journal & Per-Resource Reconciliation Tests
        Run("[Slice A] RestoreAllDetailed keeps OEM-only journal when backend unavailable & recovers on reconnect", TestSliceAOemUnavailableThenReconnect);
        Run("[Slice A] RestoreAllDetailed persists mixed Windows success while retaining OEM failure & avoids replay", TestSliceAMixedWindowsOkOemFailIdempotent);
        Run("[Slice A] RestoreAllDetailed reports MissingOriginal when required originals are absent", TestSliceAMissingOriginalStaysOutstanding);
        Run("[Slice A] RestoreAllDetailed refuses writes to mismatched device identity", TestSliceAWrongDeviceRefusesWrites);
        Run("[Slice A] RecoveryJournal typed read handles corrupt, truncated, empty, unsupported schema & I/O error untouched", TestSliceACorruptEmptyUnsupportedIoErrors);
        Run("[Slice A] RecoveryJournal TrySave/TryClear finalization failure retains durable obligation", TestSliceAFinalWriteFailureRetainsObligation);
        Run("[Slice A] RecoveryJournal backup validation rejects stale, completed-clean & wrong-device backups", TestSliceABackupValidation);
        Run("[Slice A] RecoveryJournal migrates legacy v1.1 fixture & flags ambiguous generic pending", TestSliceALegacyV11Migration);
        Run("[Slice A] RecoveryJournal cross-process mutex reports busy & handles abandoned mutex", TestSliceACrossProcessMutexAndAbandoned);
        Run("[Slice A] EmergencyRevertFanToAuto preserves unrelated pending/modified resource flags", TestSliceAEmergencyAutoPreservesUnrelatedFlags);
        Run("[Slice A] Interrupted PendingOemFanManual recovers to Auto even on unreadable journal live check", TestSliceAInterruptedFanAndUnreadableLiveEmergency);
        Run("[Slice A] SafeExecutor refuses inventing Balanced overlay when TryReadPowerModeOverlays fails", TestSliceANoInventedOverlayOriginal);

        // 16. Slice B — Supervised Fan Coordinator & Verified Both-Zone HID Transaction Tests
        Run("[Slice B] RazerBlade16FanTransaction rejects failure at every zone write/read-back & allows EC-raised Zone 1", TestSliceBFanTransactionEveryStage);
        Run("[Slice B] FanControlCoordinator sends zero manual writes when pre-write journal fails", TestSliceBZeroWritesOnJournalFail);
        Run("[Slice B] FanControlCoordinator reports Failed even on rolled-back write & enters RecoveryPending when Auto fails", TestSliceBFailWithRollbackAndRecoveryPending);
        Run("[Slice B] FanControlCoordinator bounded backoff 1,2,4,8,15s & exact notification dedup (2 fails then success)", TestSliceBBackoffAndNotificationDedup);
        Run("[Slice B] OemThermalWatchdog monotonic bounds: CPU 81/82, GPU 77/78, stale 9.9/10s, single missing sensor & cached repaint", TestSliceBMonotonicWatchdogBoundaries);
        Run("[Slice B] FanControlCoordinator suspend/resume invalidates samples, blocks manual during recovery & quiesces cleanly", TestSliceBSuspendResumeAndQuiesce);
        Run("[Slice B] FanControlCoordinator preserves supervision on failed replacement & failed preset change", TestSliceBFailedReplacementAndPresetKeepsSupervision);
        Run("[Slice B] SafeExecutor.SetOemFanManualRpm triggers Auto rollback when post-write journal commit fails", TestSliceBCommitFailureTriggersAuto);
        Run("[Slice B] FanControlCoordinator rejects stale manual completion after emergency Auto", TestSliceBStaleCompletionCannotOverwriteAuto);

        // 17. Slice D — Unified Power Interpretation, Whitelist & Guided A/B/A Cable Comparison Tests
        Run("[Slice D] RazerEcProtocol.ParsePowerSourceDetailed whitelists known codes & returns unknown for 0x10/0xFF/empty", TestSliceDPowerSourceWhitelist);
        Run("[Slice D] AdaptiveGovernor never lets Oem330W user hint override fresh USB-C or unknown EC code", TestSliceDGovernorRespectsFreshEcOverOemHint);
        Run("[Slice D] PowerPresentation fixtures: EC 60+12, EC 100+60, unknown EC, AC -9W, Direction uncertain, cap vs idle zero & no-EC", TestSliceDPowerPresentationFixtures);
        Run("[Slice D] PowerClassMismatchTracker requires >=15s and >=3 distinct fresh observations", TestSliceDSustainedMismatchTracker);
        Run("[Slice D] CableComparisonSession A/B/A 60/100/60, 60/60/60, meter discrepancy, duplicate timestamps & redaction", TestSliceDCableComparisonSession);

        // 18. Slice E — Shared Tray View State Tests
        Run("[Slice E] TrayViewStateBuilder handles monitoring, mismatch, battery, drain, recovery precedence & 63-char tooltip", TestSliceETrayViewState);

        // 19. Batch 1 — Safety-Critical CTO Audit Fixes
        Run("[Batch 1] SafeCore rejects null CPU/GPU temps and non-fresh firmware temps even when TelemetryFresh=true", TestBatch1SafeCoreRejectsNullOrNonFirmwareTemps);
        Run("[Batch 1] OemThermalWatchdog rejects ACPI/OS fallback, estimated, missing GPU & stale temps", TestBatch1FirmwareOnlyTempHelperRejectsAcpiAndStale);
        Run("[Batch 1] Poll interval hard-capped at <=2s whenever fan supervision is active (even locked/idle)", TestBatch1SupervisedPollIntervalCappedAt2Seconds);
        Run("[Batch 1] Watchdog-only EvaluateTelemetryTick(updateFanTach: false) preserves live fan tach readings", TestBatch1WatchdogTickPreservesFanTachometer);
        Run("[Batch 1] DiagnosticLogger.AppendCappedLine rotates crash.log to .1 at size cap", TestBatch1CrashLogRotationCap);
        Run("[Batch 1] Static safety audit catches Directory.Packages.props & .targets bypasses", TestBatch1StaticSafetyAuditCatchesBypasses);

        // 20. Batch 2 — Accessibility, Contrast, Focus & XAML Resource Integrity
        Run("[Batch 2] ContrastMath guarantees WCAG >=4.5:1 on shipped light/dark tokens and arbitrary Windows accents", TestBatch2ContrastMathEnforcesWcagAA);
        Run("[Batch 2] All StaticResource references across XAML windows exist in App.xaml & mode selector uses RadioButtons", TestBatch2XamlResourcesAndA11yInvariants);

        // 21. Pre-Install Audit Fixes — Lock Order, Shutdown Re-entry, Badges & Version Sync
        Run("[Audit] RecoveryJournal lock order (OS mutex -> _lock) prevents AB-BA deadlock under contention", TestPreInstallJournalLockOrderNoDeadlock);
        Run("[Audit] FanControlCoordinator.ResumeAfterCancelledShutdown keeps RecoveryPending safe & restores OEM presets", TestPreInstallCancelShutdownAllowsPresetsAgain);
        Run("[Audit] Sidebar icon badges meet WCAG >=4.5:1 in dark/light mode & external EC Manual badges stay honest", TestPreInstallDarkSidebarBadgeContrastAndExternalManual);
        Run("[Audit] Version 1.6.8 synced across Directory.Build.props, PowerTray.iss, Install-PowerTray.ps1 & assembly", TestReleaseVersionSynced);
        Run("[Audit] Shutdown re-entry guard, journal status sync & flyout Escape button label reset", TestPreInstallShutdownAndEscapeGuards);
        Run("[Audit] Dashboard RecoveryPending fan button gating & Flyout external EC Manual Auto chip fix", TestFinalAuditFanButtonAndAutoChipStates);
        Run("[Audit] CHANGELOG & README document v1.6.8 release notes accurately", TestFinalAuditReleaseNotesSynced);

        // 22. Version Badge & Allowlisted SHA-256 GitHub Releases Updater
        Run("[Updater] TryParseSemVer & URL allowlists enforce strict HTTPS repo/redirect rules", TestUpdaterSemVerAndAllowlists);
        Run("[Updater] ParseReleaseJson handles draft, prerelease, up-to-date, assets & untrusted URLs", TestUpdaterParseReleaseJson);
        Run("[Updater] ParseSha256Sums & VerifyFileSha256 validate exact 64-hex digests", TestUpdaterSha256Verification);
        Run("[Updater] ValidateZipEntriesNoSlip blocks traversal, rooted paths & missing PowerTray.exe", TestUpdaterZipSlipProtection);
        Run("[Updater] BuildUpdaterScript escapes quotes, preserves uninstaller & avoids Force kill", TestUpdaterScriptSafety);
        Run("[Updater] AutoCheckForUpdates defaults false & round-trips; UI wires version badges & safety gate", TestUpdaterConfigAndUiInvariants);

        // 23. v1.2.4 — Power Breakdown, Quick Refresh Tiers, GPU/VRAM History & Wake-Safe NVML Invariants
        Run("[v1.2.4] PowerPresentationBuilder.BuildFlowBreakdown computes honest Use/In across battery, AC charge, drain & stale", TestV124PowerFlowBreakdown);
        Run("[v1.2.4] DisplayRefreshSelector.SelectQuickRefreshRates picks [60,120,240] with clean non-Blade fallback", TestV124QuickRefreshRateSelector);
        Run("[v1.2.4] TelemetryHistoryBuffer records dGPU usage/power/VRAM% when awake & zeroes cleanly in SleepingD3", TestV124GpuVramHistoryRecording);
        Run("[v1.2.4] Flyout/Dashboard XAML invariants & Win32GpuMonitor D0-only NVML shutdown guards", TestV124UiAndNvmlWakeSafetyInvariants);

        // 24. v1.3.0 — External Audit Hardening (Updater Signing, Inno, Rate Limits, Dual-EC, CI & Docs)
        Run("[v1.3.0] Updater ECDSA P-256 signature verification passes valid bytes, rejects tampering & fails closed when unsigned", TestV130UpdaterEcdsaSignatureAndFailClosed);
        Run("[v1.3.0] Updater ETag 304 reuse, 403 redirect fallback, Setup EXE parsing & Inno install detection", TestV130UpdaterInnoDetectionEtagAndRateLimitFallback);
        Run("[v1.3.0] Dual-EC coexistence advisory & FanControlCoordinator.HandleExternalAutoOverride yield cleanly", TestV130DualEcArbitrationAndExternalAutoYield);
        Run("[v1.3.0] ExitApplicationCore top-level try/catch cleanup & CLI restore --timeout-seconds watchdog", TestV130ShutdownGuardAndCliRestoreTimeout);
        Run("[v1.3.0] Workflows use .NET 10 LTS without run-block expression injection & docs reconcile with code", TestV130WorkflowSecurityNet10AndDocsReconciled);

        // 25. v1.3.1 — Post-Audit Bugfix Pass (NVML Release, Both-Zone Auto Yield, Inno /DIR & Shutdown Signal)
        Run("[v1.3.1] NVML/PDH handles release when hidden/minimized & nvml.dll omits bare search-order fallback", TestV131NvmlReleaseWhenHiddenAndStrictSystemPath);
        Run("[v1.3.1] External Auto yield requires both EC zones Auto & clears RecoveryJournal fan obligation atomically", TestV131ExternalAutoYieldRequiresBothZonesAndClearsJournal);
        Run("[v1.3.1] BuildInnoUpdaterScript passes /DIR & relaunches on fail, shutdown catch signals listener & CLI flushes stderr", TestV131InnoUpdaterDirRecoveryShutdownSignalAndCliFlush);

        // 26. Wave 1 — Adversarial CTO Architecture Audit Probes (F01, F03, F04, F05, F09, F10, F11, F13, F14, F15, F20)
        Run("[Wave 1 / F01] T01+T12: Restore rejects single-zone Auto when Zone 2 is Manual & protocol rejects swapped zone reply", TestWave1F01DualZoneRestoreAndZoneByteValidation);
        Run("[Wave 1 / F03] T05: Missing primary journal with active backup refuses no-op & reverts live Manual fan", TestWave1F03MissingPrimaryWithActiveBackupRefusesNoOp);
        Run("[Wave 1 / F04] T02+T03: Unconfirmed OEM write preserves rollback pending & missing baseline blocks write", TestWave1F04UnconfirmedOemWriteAndRequiredBaseline);
        Run("[Wave 1 / F05] T06: Clean journal clears stale DeviceIdentityKey so OS/BIOS update does not block future Restore", TestWave1F05CleanJournalClearsStaleDeviceIdentity);
        Run("[Wave 1 / F09] D0 gate maps D1/D2 to SleepingD3, never polls on failed CM_POWER_DATA & skips FullUiVisible when --minimized", TestWave1F09StrictGpuD0GateAndMinimizedStartup);
        Run("[Wave 1 / F10] T08+T10: Stale 330W EC charger never unlocks OemFullPower & mandatory downgrades bypass 30s dwell", TestWave1F10StaleChargerAndImmediateSafetyDowngrade);
        Run("[Wave 1 / F11] T13: Sustained AC drain at 15.1s idle poll spacing triggers constraint reliably", TestWave1F11IdleDrainMonitorCadenceMath);
        Run("[Wave 1 / F13] T14: Corrupt config backup fallback strips all write-consent permissions back to Level 0", TestWave1F13ConfigBackupStripsWriteConsent);
        Run("[Wave 1 / F14] T15: SetOemFanAuto with arbitrary Performance preset is rejected under Level 0, opt-out & battery", TestWave1F14SetOemFanAutoPresetEnforcesSafeCore);
        Run("[Wave 1 / F15] T07: Journal GPU preference dictionary stays case-insensitive across JSON reload & rejects unreadable registry", TestWave1F15GpuPrefCaseInsensitivityAndTriStateRead);
        Run("[Wave 1 / F20] T17: Allowlisted diagnostics export strips non-profile local paths and internal app names", TestWave1F20DiagnosticsExportRedactsLocalAppPaths);

        // 27. Wave 2 — Windows Ownership, Overlay Baselines, Verified Restores, Lifecycle & Workload Tests
        Run("[Wave 2 / F06] Managed power plan ownership uses persisted GUID and never hijacks foreign same-name plan", TestWave2F06GuidBasedPlanOwnership);
        Run("[Wave 2 / F07] T04: Balanced overlay rejects half-baseline, refuses unknown GUIDs & retains pending on partial write", TestWave2F07OverlayFullBaselineAndPartialWrite);
        Run("[Wave 2 / F08] T16: Windows restores verify read-back & display restore defers cleanly on dock/monitor switch", TestWave2F08VerifiedWindowsRestoresAndDisplayIdentity);
        Run("[Wave 2 / F12] T09: CLI adaptive enable clears pin, CLI restore pauses Level 1 & Inno coordinates --stop-tray", TestWave2F12CliAndInstallerCoordination);
        Run("[Wave 2 / F16] T11: Partial profile apply reports verified=false & strategy changes trigger governor re-apply", TestWave2F16PartialApplyAndStrategyDrift);
        Run("[Wave 2 / F17] Unclean crash restores routine changes & CancelShutdown aborts late host teardown", TestWave2F17UncleanCrashAndCancelShutdownSafety);
        Run("[Wave 2 / F18] Win32BatteryReader guards relative units and multi-battery pack mixing", TestWave2F18BatteryUnitAndMultiPackGuards);
        Run("[Wave 2 / F19] WorkloadActivityClassifier ignores idle DisplayRequired & idle 2-process Ollama", TestWave2F19WorkloadActivityPrecision);

        // 28. Wave 3 — Watchdog Isolation, Handle Recovery, Attended Disclosure & Modularity (F02)
        Run("Curve interpolation, bounds and competing sensors", TestCurveMath);
        Run("Curve settings round trip and invalid drafts", TestCurveConfig);
        Run("Curve hysteresis, timing, shared targets and fixed override", TestCurveTiming);
        Run("Curve missing, hot, mismatched and stale inputs return to Auto", TestCurveFaults);
        Run("Curve cancellation, context rejection and stalled worker", TestCurveCancellation);
        Run("Curve write failure and failed Auto retry", TestCurveRecovery);
        Run("Curve setpoint updates cannot reassert manual mode", TestCurveProtocol);
        Run("Auto releases the responsive zone and requires both confirmations on retry", TestCoolingZoneRecovery);
        Run("Independent watchdog releases manual speed on missing GPU, hot GPU or revoked sensors", TestCoolingGuard);
        Run("[Regression] Razer cooling policy, recovery ordering and ownership", AuditRegression.Run);
        Run("[Wave 3 / F02] Simulated emergency dispatch and production Razer cooling boundary", TestWave3F02WatchdogIsolationHandleRecoveryAndDisclosure);

        // 29. Post-v1.6.1 CTO/CDO Audit Batch Fixes
        RegisterBatch1Tests();
        RegisterBatch2Tests();
        RegisterBatch3Tests();

        Console.WriteLine(new string('-', 64));
        Console.WriteLine($"TOTAL: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}\n       {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PowerTrayTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static SafeCoreContext ValidLevel1Ctx(PowerSourceKind source = PowerSourceKind.UsbPdLimited) =>
        new(AccessLevel.Level1WindowsSafe, true, true, false, true, false, false, false, false, source);

    private static TelemetrySnapshot MakeSnapshot(
        DateTimeOffset now,
        bool? onAc,
        long? rateMw,
        GpuPowerState dgpuState = GpuPowerState.SleepingD3,
        bool aiActive = false,
        bool heavyActive = false,
        bool suspended = false,
        bool hasExternalDisplay = false, bool verifiedFlow = false, bool confirmedMain = false)
    {
        var bat = new BatterySnapshot(
            onAc.HasValue ? Measurement<bool>.Ok(onAc.Value, "Sim", MeasurementQuality.OperatingSystemReported, "", now) : Measurement<bool>.Unavailable("Sim", "", now),
            Measurement<int>.Ok(70, "Sim", MeasurementQuality.OperatingSystemReported, "%", now),
            Measurement<int>.Ok(16000, "Sim", MeasurementQuality.FirmwareReported, "mV", now),
            rateMw.HasValue ? Measurement<long>.Ok(rateMw.Value, "Sim", MeasurementQuality.FirmwareReported, "mW", now) : Measurement<long>.Unavailable("Sim", "mW", now),
            Measurement<uint>.Ok(65000, "Sim", MeasurementQuality.FirmwareReported, "mWh", now),
            Measurement<uint>.Ok(92000, "Sim", MeasurementQuality.FirmwareReported, "mWh", now),
            Measurement<uint>.Ok(95000, "Sim", MeasurementQuality.FirmwareReported, "mWh", now),
            Measurement<double>.Ok(96.8, "Sim", MeasurementQuality.Estimated, "%", now),
            Measurement<int>.Unavailable("Sim", "min", now),
            rateMw is > 0, rateMw is < 0, false, true, false, HasCapacityTrend: verifiedFlow);

        return new TelemetrySnapshot(
            now, bat,
            Measurement<double>.Ok(12.0, "Sim", MeasurementQuality.OperatingSystemReported, "%"),
            new[] { new GpuAdapterInfo("NVIDIA GeForce RTX 4080 Laptop GPU", "32.0", "NVIDIA", "PCI\\VEN_10DE", true, false, dgpuState, hasExternalDisplay, Array.Empty<string>()) },
            new DisplayModeInfo(@"\\.\DISPLAY1", 2560, 1600, 32, 60, true, true),
            onAc == false ? PowerSourceKind.Battery : PowerSourceKind.UsbPdLimited,
            suspended, false, heavyActive, aiActive, "chrome", Array.Empty<string>(),
            ThermalOverride: confirmedMain ? ThermalFanSnapshot.Empty() with
            {
                EcChargerWatts = Measurement<int>.Ok(330, "EC", MeasurementQuality.FirmwareReported, "W", now),
                EcChargerKind = "main"
            } : null);
    }

    private static void TestWindowsPercentBounds()
    {
        Assert(new WindowsPercent(0).ToHardwareEppApprox() == 0, "0% must map to 0.");
        Assert(new WindowsPercent(100).ToHardwareEppApprox() == 255, "100% must map to 255.");
        Assert(!WindowsPercent.TryCreate(-1, out _), "-1% must be rejected.");
        Assert(!WindowsPercent.TryCreate(101, out _), "101% must be rejected.");
        Assert(!WindowsPercent.TryCreate(128, out _), "Hardware scale 128 must be rejected as WindowsPercent.");
    }

    private static void TestConfigSanitization()
    {
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level2OemReservedDisabled,
            ActivePollIntervalSeconds = 0,
            DrainConstrainWatts = 1.0,
            DrainInvestigateWatts = 10.0,
        }.SanitizeAndValidate();

        Assert(cfg.AccessLevel == AccessLevel.Level0Monitoring, "Level 2 must clamp to Level 0.");
        Assert(cfg.ActivePollIntervalSeconds >= 2, "Poll interval must clamp >= 2s.");
        Assert(cfg.DrainConstrainWatts >= cfg.DrainInvestigateWatts, "Constrain threshold must be >= investigate threshold.");
        Assert(!new AppConfig().StartWithWindows, "StartWithWindows must default to false.");
        Assert(new AppConfig().AccessLevel == AccessLevel.Level0Monitoring, "Default access level must be Level 0.");
    }

    private static void TestConfigCorruptionRecovery()
    {
        string dir = NewTempDir();
        try
        {
            string path = Path.Combine(dir, "config.json");
            var store = new ConfigStore(path);
            store.Save(new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true, UseWindowsAccentColor = false });
            store.Save(new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = false, UseWindowsAccentColor = false }); // populates .bak

            File.WriteAllText(path, "{ broken json !!!");
            var (recovered, warn) = store.Load();
            Assert(warn is not null, "Warning should be returned on corruption.");
            Assert(recovered.AccessLevel == AccessLevel.Level0Monitoring && !recovered.AdaptiveEnabled && !recovered.UseWindowsAccentColor,
                "Backup recovery must strip write permissions to Level 0 while preserving UI preferences.");

            File.WriteAllText(path + ".bak", "also broken");
            var (fallback, warn2) = store.Load();
            Assert(warn2 is not null && fallback.AccessLevel == AccessLevel.Level0Monitoring, "Should fall back to safe Level 0.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestDiagnosticsRedactor()
    {
        string input = "{\"path\":\"C:\\\\Users\\\\AliceSmith\\\\AppData\\\\Local\\\\PowerTray\",\"plain\":\"C:\\Users\\AliceSmith\\file\",\"host\":\"BLADE16-PC\",\"serial\":\"RZ99991234\"}";
        string output = DiagnosticsRedactor.RedactText(input, "AliceSmith", "BLADE16-PC");
        Assert(!output.Contains("AliceSmith", StringComparison.OrdinalIgnoreCase), "Username leaked.");
        Assert(!output.Contains("BLADE16-PC", StringComparison.OrdinalIgnoreCase), "Hostname leaked.");
        Assert(!output.Contains("RZ99991234", StringComparison.OrdinalIgnoreCase), "Serial leaked.");
        Assert(output.Contains("<REDACTED>", StringComparison.Ordinal), "Expected redaction marker.");
    }

    private static void TestNoLevel3EnumExists()
    {
        var values = Enum.GetValues<AccessLevel>().Select(v => (int)v).ToList();
        Assert(!values.Contains(3), "AccessLevel must NOT contain Level 3.");
        Assert(!Enum.IsDefined(typeof(AccessLevel), 3), "Value 3 must remain undefined.");
    }

    private static void TestSafeCoreBlocksLevel0Writes()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { ConfiguredAccessLevel = AccessLevel.Level0Monitoring };
        Assert(sc.Validate(SafeOperationId.ReadTelemetry, ctx).Approved, "ReadTelemetry allowed in Level 0.");

        foreach (SafeOperationId op in Enum.GetValues<SafeOperationId>().Where(o => o != SafeOperationId.ReadTelemetry))
        {
            var dec = sc.Validate(op, ctx, ProfileCatalog.Get(ProfileId.Portable), 60,
                new[] { new DisplayModeInfo("D1", 2560, 1600, 32, 60, true, true) },
                @"C:\Program Files\Google\Chrome\Application\chrome.exe", GpuPreferenceMode.PowerSavingIntegrated);
            Assert(!dec.Approved, $"SafeCore must block {op} in Level 0.");
        }
    }

    private static void TestSafeCoreBlocksLevel2()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { ConfiguredAccessLevel = AccessLevel.Level2OemReservedDisabled };
        Assert(!sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ctx, ProfileCatalog.Get(ProfileId.Portable)).Approved,
            "Level 2 reserved must be blocked.");
    }

    private static void TestSafeCoreBlocksFingerprintMismatch()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { FingerprintValid = false };
        Assert(!sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ctx, ProfileCatalog.Get(ProfileId.Portable)).Approved,
            "Fingerprint mismatch must block writes.");
    }

    private static void TestSafeCoreBlocksUnwritableJournal()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { JournalWritable = false };
        Assert(!sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ctx, ProfileCatalog.Get(ProfileId.Portable)).Approved,
            "Unwritable journal must block writes.");
    }

    private static void TestSafeCoreBlocksStaleTelemetry()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { TelemetryFresh = false, IsExplicitUserAction = false };
        Assert(!sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ctx, ProfileCatalog.Get(ProfileId.Portable)).Approved,
            "Stale telemetry must block automatic writes.");
    }

    private static void TestSafeCoreBlocksConflict()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { HasActivePowerConflict = true };
        Assert(!sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ctx, ProfileCatalog.Get(ProfileId.Portable)).Approved,
            "Active conflict must block writes.");
    }

    private static void TestSafeCoreBlocksHighPowerOnLimitedSource()
    {
        var sc = new SafeCore();
        foreach (PowerSourceKind src in new[] { PowerSourceKind.Battery, PowerSourceKind.UsbPdLimited, PowerSourceKind.ExternalPowerUnknown, PowerSourceKind.ExternalPowerInsufficient })
        {
            var ctx = ValidLevel1Ctx(src);
            Assert(!sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ctx, ProfileCatalog.Get(ProfileId.Performance)).Approved,
                $"Performance must be blocked on {src}.");
        }
        Assert(sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ValidLevel1Ctx(PowerSourceKind.OemFullPower), ProfileCatalog.Get(ProfileId.Performance)).Approved,
            "Performance should be permitted on confirmed OEM 330W full power.");
    }

    private static void TestSafeCoreBlocksGpuPrefWithoutOptIn()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = false };
        Assert(!sc.Validate(SafeOperationId.SetUserGpuPreferenceHkcu, ctx, gpuPrefExePath: @"C:\a.exe", gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated).Approved,
            "HKCU GPU pref must require opt-in.");
        var optIn = ctx with { AllowRegistryGpuPreferences = true };
        Assert(!sc.Validate(SafeOperationId.SetUserGpuPreferenceHkcu, optIn, gpuPrefExePath: "relative.exe", gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated).Approved,
            "Relative exe paths must be rejected.");
        Assert(!sc.Validate(SafeOperationId.SetUserGpuPreferenceHkcu, optIn, gpuPrefExePath: @"C:\foo.bat", gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated).Approved,
            "Non-.exe targets must be rejected.");
    }

    private static void TestSafeCoreBlocksUnsupportedRefreshRate()
    {
        var sc = new SafeCore();
        var modes = new[] { new DisplayModeInfo("D1", 2560, 1600, 32, 60, true, false), new DisplayModeInfo("D1", 2560, 1600, 32, 240, true, true) };
        var ctx = ValidLevel1Ctx() with { IsExplicitUserAction = true };
        Assert(!sc.Validate(SafeOperationId.SetDisplayRefreshRate, ctx, requestedRefreshHz: 144, supportedModes: modes).Approved,
            "Unsupported 144 Hz must be rejected.");
        Assert(sc.Validate(SafeOperationId.SetDisplayRefreshRate, ctx, requestedRefreshHz: 60, supportedModes: modes).Approved,
            "Supported 60 Hz must be approved.");
    }

    private static void TestSafeCoreAllowsEmergencyRestore()
    {
        var sc = new SafeCore();
        var ctx = new SafeCoreContext(AccessLevel.Level0Monitoring, false, false, true, false, false, false, true, true, PowerSourceKind.Unknown);
        Assert(sc.Validate(SafeOperationId.RestoreOriginalPowerScheme, ctx).Approved, "Emergency restore must always be approved.");
    }

    private static void TestSafeCorePropertyFuzz()
    {
        var rng = new Random(42);
        var sc = new SafeCore();
        var ops = Enum.GetValues<SafeOperationId>();
        var levels = Enum.GetValues<AccessLevel>();
        var sources = Enum.GetValues<PowerSourceKind>();
        var policies = ProfileCatalog.DefaultPolicies.Values.ToArray();

        for (int i = 0; i < 2000; i++)
        {
            var op = ops[rng.Next(ops.Length)];
            var ctx = new SafeCoreContext(
                levels[rng.Next(levels.Length)],
                rng.Next(2) == 0,
                rng.Next(2) == 0,
                rng.Next(2) == 0,
                rng.Next(2) == 0,
                rng.Next(2) == 0,
                rng.Next(2) == 0,
                rng.Next(2) == 0,
                rng.Next(10) == 0,
                sources[rng.Next(sources.Length)]);
            var policy = policies[rng.Next(policies.Length)];
            var dec = sc.Validate(op, ctx, policy, rng.Next(0, 600), null, @"C:\test.exe", GpuPreferenceMode.PowerSavingIntegrated);

            if (dec.Approved && op != SafeOperationId.ReadTelemetry && !ctx.IsEmergencyRestore)
            {
                Assert(ctx.ConfiguredAccessLevel == AccessLevel.Level1WindowsSafe, "Invariant violated: approved outside Level 1.");
                Assert(ctx.FingerprintValid, "Invariant violated: approved with invalid fingerprint.");
                Assert(ctx.JournalWritable, "Invariant violated: approved without writable journal.");
            }
        }
    }

    private static void TestExecutorApplyAndRestore()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var power = new MockPowerBackend();
            var display = new MockDisplayBackend();
            var prefs = new MockGpuPreferenceStore();
            var exec = new SafeExecutor(new SafeCore(), journal, power, display, prefs, new MockSystemInfoReader());

            var res = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ValidLevel1Ctx(), alsoApplyPreferredRefreshRate: false);
            Assert(res.Succeeded && res.WasVerifiedByReadBack, "Apply should succeed and verify.");
            Assert(power.ActiveSchemeGuid == power.ManagedSchemeGuid, "Managed scheme should be active.");
            Assert(power.OriginalSchemeGuid == WindowsPowerGuids.BalancedScheme, "Original Balanced GUID must stay untouched.");

            var restore = exec.RestoreAll();
            Assert(restore.All(r => r.Succeeded), "Restore must succeed.");
            Assert(power.ActiveSchemeGuid == power.OriginalSchemeGuid, "Original scheme must be restored.");
            Assert(!journal.Load().HasAnyRecordedChanges, "Journal must be cleared after full restore.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestExecutorRollbackOnVerifyFailure()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var power = new MockPowerBackend { FailVerify = true };
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());

            var res = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ValidLevel1Ctx(), false);
            Assert(!res.Succeeded && res.RolledBack, "Verification failure must trigger rollback.");
            Assert(power.ActiveSchemeGuid == power.OriginalSchemeGuid, "Active scheme must revert to original.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestExecutorRefreshRateValidation()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var display = new MockDisplayBackend { CurrentHz = 240 };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), display, new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { IsExplicitUserAction = true };

            var bad = exec.SetRefreshRate(144, ctx);
            Assert(!bad.Succeeded && display.CurrentHz == 240, "Unsupported Hz must fail safely.");

            var ok = exec.SetRefreshRate(60, ctx);
            Assert(ok.Succeeded && display.CurrentHz == 60, "Supported 60 Hz should apply.");

            exec.RestoreAll();
            Assert(display.CurrentHz == 240, "Restore must return display to 240 Hz.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestExecutorGpuPreferencesRoundTrip()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var prefs = new MockGpuPreferenceStore();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), prefs, new MockSystemInfoReader());
            string exe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true, IsExplicitUserAction = true };

            var res = exec.SetGpuPreference(exe, GpuPreferenceMode.PowerSavingIntegrated, ctx);
            Assert(res.Succeeded && prefs.ReadPreference(exe) == GpuPreferenceMode.PowerSavingIntegrated, "GPU preference should save.");

            exec.RestoreAll();
            Assert(prefs.ReadPreference(exe) == GpuPreferenceMode.LetWindowsDecide, "Restore must revert GPU preference.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestCrashGuardSafeMode()
    {
        string dir = NewTempDir();
        try
        {
            var guard = new CrashGuard(Path.Combine(dir, "crash.json"));
            Assert(!guard.MarkSessionStart().SafeModeTriggered, "Start 1 normal.");
            Assert(!guard.MarkSessionStart().SafeModeTriggered, "Unclean 1 not yet safe mode.");
            Assert(!guard.MarkSessionStart().SafeModeTriggered, "Unclean 2 not yet safe mode.");
            Assert(guard.MarkSessionStart().SafeModeTriggered, "Unclean 3 MUST trigger Level 0 safe mode.");
            guard.MarkCleanExit();
            Assert(!guard.MarkSessionStart().SafeModeTriggered, "Clean exit resets counter.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestFingerprintMismatch()
    {
        string dir = NewTempDir();
        try
        {
            var cache = new FingerprintCache(Path.Combine(dir, "fp.json"));
            var orig = new HardwareFingerprint("Razer", "Blade 16 - RZ09-0483", "SO690", "2.02", "i9-13950HX", 26300);
            var biosUpdated = orig with { BiosVersion = "2.03" };
            Assert(cache.VerifyOrInitialize(orig).MatchesOrInitialized, "First run initializes.");
            Assert(cache.VerifyOrInitialize(orig).MatchesOrInitialized, "Same hardware matches.");
            Assert(!cache.VerifyOrInitialize(biosUpdated).MatchesOrInitialized, "BIOS update must invalidate cache.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestGovernorLevel0ReadOnly()
    {
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig { AccessLevel = AccessLevel.Level0Monitoring, AdaptiveEnabled = true };
        var dec = gov.Evaluate(MakeSnapshot(DateTimeOffset.UtcNow, true, 10000), cfg, true, false);
        Assert(dec.State == GovernorState.ReadOnly && !dec.ShouldApply, "Level 0 must never emit ShouldApply=true.");
    }

    private static void TestGovernorIgnoresIdleOllama()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            AutoDetectAiWorkloads = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.Oem330W,
        };
        var dec = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 5000, GpuPowerState.SleepingD3, aiActive: false, confirmedMain: true), cfg, true, false);
        Assert(dec.TargetProfile == ProfileId.Balanced, "Idle Ollama with sleeping dGPU must stay Balanced, not Performance.");
    }

    private static void TestGovernorSustainedDrainSimulation()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.UsbPd100W,
            DrainAverageWindowSeconds = 30,
            DrainConstrainWatts = 8.0,
        };

        GovernorDecision last = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, -14000), cfg, true, false);
        for (int i = 0; i < 10; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(3));
            last = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, -14000), cfg, true, false);
        }

        Assert(last.State == GovernorState.PowerConstrained, "Sustained 14W drain on AC must enter PowerConstrained.");
        Assert(last.DrainConstraintStep >= 2 && last.EffectivePolicy.BoostMode == CpuBoostMode.Disabled,
            "Severe sustained drain should disable boost via Windows policy.");
    }

    private static void TestGovernorIgnoresMomentarySpike()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.UsbPd100W,
        };

        gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 12000), cfg, true, false);
        clock.Advance(TimeSpan.FromSeconds(3));
        gov.Evaluate(MakeSnapshot(clock.UtcNow, true, -15000), cfg, true, false); // single spike
        clock.Advance(TimeSpan.FromSeconds(3));
        var dec = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 11000), cfg, true, false);
        Assert(dec.DrainConstraintStep == 0, "Momentary single spike must NOT trigger constraint.");
    }

    private static void TestGovernorUnknownBatteryRate()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true };
        var dec = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, rateMw: null), cfg, true, false);
        Assert(dec.DrainConstraintStep == 0 && dec.ClassifiedSource == PowerSourceKind.ExternalPowerUnknown,
            "Missing battery rate must be treated as unknown, never as drain.");
    }

    private static void TestGovernorDwellAntiFlapping()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            MinimumProfileDwellSeconds = 30,
            DeclaredExternalAdapter = UserDeclaredAdapter.UsbPd100W,
        };

        var d1 = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 10000), cfg, true, false);
        Assert(d1.ShouldApply && d1.TargetProfile == ProfileId.Portable, "Initial switch should apply.");
        gov.MarkApplied(d1.TargetProfile, d1.DrainConstraintStep, clock.UtcNow);

        clock.Advance(TimeSpan.FromSeconds(5));
        var d2 = gov.Evaluate(MakeSnapshot(clock.UtcNow, false, -18000), cfg, true, false);
        Assert(!d2.ShouldApply, "Rapid switch within dwell window must be held back to avoid flapping.");

        clock.Advance(TimeSpan.FromSeconds(35));
        var d3 = gov.Evaluate(MakeSnapshot(clock.UtcNow, false, -18000), cfg, true, false);
        Assert(d3.ShouldApply && d3.TargetProfile == ProfileId.Eco, "After dwell expires, switch to Eco should apply.");
    }

    private static void TestGovernorSuspendedState()
    {
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true };
        var dec = gov.Evaluate(MakeSnapshot(DateTimeOffset.UtcNow, true, -20000, suspended: true), cfg, true, false);
        Assert(dec.State == GovernorState.Suspended && !dec.ShouldApply, "Suspended state must pause all actions.");
    }

    private static void TestGovernorClampsPerformanceOnUsbC()
    {
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            ManualPinnedProfile = ProfileId.Performance,
            DeclaredExternalAdapter = UserDeclaredAdapter.UsbPd100W,
        };
        var dec = gov.Evaluate(MakeSnapshot(DateTimeOffset.UtcNow, true, 5000), cfg, true, false);
        Assert(dec.TargetProfile == ProfileId.Portable, "Manual Performance pin must be clamped to Portable on 100W USB-C.");
        Assert(dec.Warnings.Any(w => w.Contains("full-power OEM AC", StringComparison.OrdinalIgnoreCase)), "Warning must explain why Performance was clamped.");
    }

    private static void TestSafeCoreBlocksUnknownAndTransitioning()
    {
        var sc = new SafeCore();
        foreach (PowerSourceKind src in new[] { PowerSourceKind.Unknown, PowerSourceKind.Transitioning })
        {
            var ctx = ValidLevel1Ctx(src);
            Assert(!sc.Validate(SafeOperationId.ApplyWindowsPowerSchemePolicy, ctx, ProfileCatalog.Get(ProfileId.Performance)).Approved,
                $"Performance must be blocked when source is {src}.");
        }
    }

    private static void TestSafeCoreBlocksSchemeCreationOnConflict()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { HasActivePowerConflict = true };
        Assert(!sc.Validate(SafeOperationId.CreateManagedPowerScheme, ctx).Approved,
            "Creating managed power scheme must be denied when a competing controller is active.");
    }

    private static void TestSafeCoreRejectsUnsafeExePaths()
    {
        var sc = new SafeCore();
        var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true, IsExplicitUserAction = true };
        foreach (string bad in new[] { @"\\evil\share\app.exe", @"C:\Apps\..\Windows\app.exe", @"C:\Apps\app.exe;GpuPreference=2", "C:\\Apps\\app\0.exe" })
        {
            Assert(!sc.Validate(SafeOperationId.SetUserGpuPreferenceHkcu, ctx, gpuPrefExePath: bad, gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated).Approved,
                $"Unsafe path '{bad}' must be rejected.");
        }
        Assert(sc.Validate(SafeOperationId.SetUserGpuPreferenceHkcu, ctx, gpuPrefExePath: @"C:\Program Files\Google\Chrome\Application\chrome.exe", gpuPrefMode: GpuPreferenceMode.PowerSavingIntegrated).Approved,
            "Canonical local .exe path should be approved.");
    }

    private static void TestConfigHandlesNaNAndInfinity()
    {
        var cfg = new AppConfig
        {
            DrainInvestigateWatts = double.NaN,
            DrainConstrainWatts = double.PositiveInfinity,
            TelemetryStaleSeconds = double.NegativeInfinity,
        }.SanitizeAndValidate();

        Assert(double.IsFinite(cfg.DrainInvestigateWatts) && cfg.DrainInvestigateWatts == 3.0, "NaN investigate threshold must reset to finite default.");
        Assert(double.IsFinite(cfg.DrainConstrainWatts) && cfg.DrainConstrainWatts == 8.0, "Infinity constrain threshold must reset to finite default.");
        Assert(double.IsFinite(cfg.TelemetryStaleSeconds) && cfg.TelemetryStaleSeconds == 30.0, "Negative infinity stale threshold must reset to finite default.");
    }

    private static void TestEcoDrainConstraintNeverRelaxesBoost()
    {
        ProfilePolicy eco = ProfileCatalog.Get(ProfileId.Eco);
        Assert(eco.BoostMode == CpuBoostMode.Disabled, "Eco baseline boost must be Disabled.");
        ProfilePolicy step1 = ProfileCatalog.ApplyDrainConstraint(eco, 1);
        Assert(step1.BoostMode == CpuBoostMode.Disabled, "Drain step 1 must NEVER upgrade Eco boost from Disabled to EfficientEnabled.");
        Assert(step1.EppPercent.Value >= eco.EppPercent.Value, "Drain step 1 must not lower Eco EPP.");
    }

    private static void TestRedactorWordBoundaries()
    {
        string input = "{\"device\":\"Razer Blade 16\",\"owner\":\"dev\",\"path\":\"C:\\\\Users\\\\dev\\\\file\"}";
        string output = DiagnosticsRedactor.RedactText(input, "dev", "pc1");
        Assert(output.Contains("\"device\"", StringComparison.Ordinal), "Word 'device' must NOT be mangled by username 'dev'.");
        Assert(output.Contains("\"<USER>\"", StringComparison.Ordinal), "Exact username 'dev' must still be redacted.");
    }

    private static void TestGpuPrefPreservesExtraFlagsLossless()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var prefs = new MockGpuPreferenceStore();
            string exe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            prefs.RawEntries[exe] = "AutoHDREnable=0;GpuPreference=2;";

            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), prefs, new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true, IsExplicitUserAction = true };

            var res1 = exec.SetGpuPreference(exe, GpuPreferenceMode.PowerSavingIntegrated, ctx);
            Assert(res1.Succeeded, "Set iGPU should succeed.");
            Assert(prefs.ReadRawPreferenceValue(exe)!.Contains("AutoHDREnable=0", StringComparison.Ordinal), "AutoHDREnable flag must be preserved.");

            var res2 = exec.SetGpuPreference(exe, GpuPreferenceMode.LetWindowsDecide, ctx);
            Assert(res2.Succeeded, "Set default should succeed.");
            Assert(prefs.ReadRawPreferenceValue(exe)!.Contains("AutoHDREnable=0", StringComparison.Ordinal), "Switching to default must NOT wipe AutoHDREnable.");

            exec.RestoreAll();
            Assert(prefs.ReadRawPreferenceValue(exe) == "AutoHDREnable=0;GpuPreference=2;", "Restore must restore exact original raw string.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestBalancedWithOverlayVerifyAndRollback()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var power = new MockPowerBackend { ActiveSchemeGuid = new Guid("11111111-2222-3333-4444-555555555555"), HasManagedScheme = true };
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());

            var ok = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.BalancedWithOverlay, ValidLevel1Ctx(), false);
            Assert(ok.Succeeded && ok.WasVerifiedByReadBack, "BalancedWithOverlay should succeed and verify.");
            Assert(power.ActiveSchemeGuid == WindowsPowerGuids.BalancedScheme, "Balanced base scheme must be activated for Windows 11 overlays.");
            Assert(power.AcOverlay == WindowsPowerModeOverlay.BestPowerEfficiency, "AC overlay should match Portable.");

            var restored = exec.RestoreAll();
            Assert(restored.All(r => r.Succeeded), "Restore should succeed.");
            Assert(power.AcOverlay == WindowsPowerModeOverlay.Balanced, "Original overlay must be restored.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestExecutorRespectsCallerJournalFalse()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { JournalWritable = false };
            var res = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, false);
            Assert(!res.Succeeded && res.WasRejectedBySafeCore, "Caller JournalWritable=false must not be weakened.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestFingerprintVerifyReadOnlyZeroDisk()
    {
        string dir = NewTempDir();
        try
        {
            string fpPath = Path.Combine(dir, "sub", "fp.json");
            var cache = new FingerprintCache(fpPath);
            var fp = new HardwareFingerprint("Razer", "Blade 16 - RZ09-0483", "SO690", "2.02", "i9-13950HX", 26300);
            var (valid, cached, initialized) = cache.VerifyReadOnly(fp);
            Assert(valid && cached is null && !initialized, "VerifyReadOnly should return Valid=true, IsInitialized=false.");
            Assert(!File.Exists(fpPath) && !Directory.Exists(Path.GetDirectoryName(fpPath)), "VerifyReadOnly must create ZERO files or folders.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestGovernorRequiresMarkApplied()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.UsbPd100W,
        };

        var d1 = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 10000), cfg, true, false);
        Assert(d1.ShouldApply, "First tick should request apply.");

        // Simulate preview-only or failed apply (MarkApplied NOT called): next tick MUST still retry!
        clock.Advance(TimeSpan.FromSeconds(3));
        var d2 = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 10000), cfg, true, false);
        Assert(d2.ShouldApply, "Without MarkApplied, governor must retry on next tick.");

        gov.MarkApplied(d2.TargetProfile, d2.DrainConstraintStep, clock.UtcNow);
        clock.Advance(TimeSpan.FromSeconds(3));
        var d3 = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 10000), cfg, true, false);
        Assert(!d3.ShouldApply, "After MarkApplied, unchanged state should not rewrite.");
    }

    private static void TestGovernorClampsUnknownSource()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            AutoDetectAiWorkloads = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.Oem330W,
        };
        var snap = MakeSnapshot(clock.UtcNow, onAc: null, rateMw: null, aiActive: true);
        var dec = gov.Evaluate(snap, cfg, true, false);
        Assert(dec.ClassifiedSource == PowerSourceKind.Unknown, "Missing AC status must classify as Unknown.");
        Assert(dec.TargetProfile == ProfileId.Portable, "Unknown source must stay conservative Portable, never full-power Performance.");
    }

    private static void TestDrainMonitorHysteresisAndOverflow()
    {
        var clock = new MockClock();
        var monitor = new DrainMonitor();
        var cfg = new AppConfig { DrainAverageWindowSeconds = 30, DrainInvestigateWatts = 3.0, DrainConstrainWatts = 8.0 };

        // Escalate to Step 1 at 3W sustained
        int step = 0;
        for (int i = 0; i < 8; i++)
        {
            var snap = MakeSnapshot(clock.UtcNow, true, -3000);
            (_, _, step) = monitor.RecordAndEvaluate(clock.UtcNow, snap.Battery, cfg);
            clock.Advance(TimeSpan.FromSeconds(3));
        }
        Assert(step == 1, "Sustained 3W drain should escalate to step 1.");

        // Drop slightly to 1.5W (between 1W and 2W): hysteresis MUST hold step 1, not oscillate back to 0!
        for (int i = 0; i < 12; i++)
        {
            var snap = MakeSnapshot(clock.UtcNow, true, -1500);
            (_, _, step) = monitor.RecordAndEvaluate(clock.UtcNow, snap.Battery, cfg);
            clock.Advance(TimeSpan.FromSeconds(3));
        }
        Assert(step == 1, "1.5W drain must stay at step 1 via hysteresis.");

        // Unplugging AC must clear drain step cleanly
        var unplugged = MakeSnapshot(clock.UtcNow, false, -15000);
        (_, _, step) = monitor.RecordAndEvaluate(clock.UtcNow, unplugged.Battery, cfg);
        Assert(step == 0, "Unplugging AC must reset AC-drain step to 0.");

        // Guard long.MinValue overflow
        var extreme = MakeSnapshot(clock.UtcNow, true, long.MinValue);
        monitor.RecordAndEvaluate(clock.UtcNow, extreme.Battery, cfg);
    }

    private static void TestGovernorHoldsPerformanceBetweenPrompts()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            AutoDetectAiWorkloads = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.Oem330W,
        };

        // Confirm AI workload over 6 seconds
        gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 0, GpuPowerState.AwakeD0Active, aiActive: true, confirmedMain: true), cfg, true, false);
        clock.Advance(TimeSpan.FromSeconds(6));
        var active = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 0, GpuPowerState.AwakeD0Active, aiActive: true, confirmedMain: true), cfg, true, false);
        Assert(active.TargetProfile == ProfileId.Performance, "Confirmed AI workload on 330W should select Performance.");

        // Pause 20s between prompts (aiActive=false): Performance MUST hold open (< 60s de-escalation delay)
        clock.Advance(TimeSpan.FromSeconds(20));
        var between = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 0, GpuPowerState.AwakeD0Idle, aiActive: false, confirmedMain: true), cfg, true, false);
        Assert(between.TargetProfile == ProfileId.Performance, "Performance must hold open for 60s between prompts.");

        // After 65s more idle: de-escalates back to Balanced
        clock.Advance(TimeSpan.FromSeconds(65));
        var idle = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 0, GpuPowerState.SleepingD3, aiActive: false, confirmedMain: true), cfg, true, false);
        Assert(idle.TargetProfile == ProfileId.Balanced, "After 60s idle, governor must de-escalate back to Balanced.");
    }

    private static void TestGovernorNoSilentApplyWhenIdleLevel1()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = false,
            ManualPinnedProfile = null,
        };
        var dec = gov.Evaluate(MakeSnapshot(clock.UtcNow, true, 5000), cfg, true, false);
        Assert(!dec.ShouldApply, "Enabling Level 1 with Adaptive=false and no pinned mode must NOT silently modify Windows.");
    }

    private static void TestHistoryBufferCapacityAndOrder()
    {
        // Capacity below minimum (10) clamps safely to 10; adding 14 samples must retain newest 10 (4..13).
        var buf = new TelemetryHistoryBuffer(capacity: 5);
        DateTimeOffset t0 = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        for (int i = 0; i < 14; i++)
        {
            var snap = MakeSnapshot(t0.AddSeconds(i * 2), onAc: true, rateMw: i * 1000L, verifiedFlow: true);
            buf.Add(snap);
        }
        var samples = buf.GetSamples();
        Assert(samples.Count == 10, $"Expected clamped capacity 10 retained samples, got {samples.Count}.");
        Assert(Math.Abs(samples[0].SignedBatteryWatts!.Value - 4.0) < 0.01, "Oldest retained sample should be index 4 (+4W).");
        Assert(Math.Abs(samples[^1].SignedBatteryWatts!.Value - 13.0) < 0.01, "Newest retained sample should be index 13 (+13W).");

        buf.Clear();
        Assert(buf.GetSamples().Count == 0, "Clear must empty buffer.");
    }

    private static void TestHistoryBufferSummaryStats()
    {
        var buf = new TelemetryHistoryBuffer(capacity: 10);
        DateTimeOffset t0 = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        buf.Add(MakeSnapshot(t0, onAc: true, rateMw: 20000, dgpuState: GpuPowerState.SleepingD3, verifiedFlow: true));
        buf.Add(MakeSnapshot(t0.AddSeconds(2), onAc: true, rateMw: -10000, dgpuState: GpuPowerState.AwakeD0Idle));
        buf.Add(MakeSnapshot(t0.AddSeconds(4), onAc: true, rateMw: 5000, dgpuState: GpuPowerState.SleepingD3, verifiedFlow: true));
        buf.Add(MakeSnapshot(t0.AddSeconds(6), onAc: true, rateMw: 5000, dgpuState: GpuPowerState.SleepingD3, verifiedFlow: true));

        var (avgW, minW, maxW, sleepPct) = buf.GetSummary();
        Assert(avgW.HasValue && Math.Abs(avgW.Value - 5.0) < 0.01, $"Expected Avg +5.0W, got {avgW}.");
        Assert(minW.HasValue && Math.Abs(minW.Value - (-10.0)) < 0.01, $"Expected Min -10.0W, got {minW}.");
        Assert(maxW.HasValue && Math.Abs(maxW.Value - 20.0) < 0.01, $"Expected Max +20.0W, got {maxW}.");
        Assert(sleepPct.HasValue && Math.Abs(sleepPct.Value - 75.0) < 0.01, $"Expected 75% sleep residency (3/4), got {sleepPct}.");
    }

    private static void TestHistoryBufferNullSafety()
    {
        var buf = new TelemetryHistoryBuffer(capacity: 10);
        DateTimeOffset t0 = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        buf.Add(MakeSnapshot(t0, onAc: null, rateMw: null, dgpuState: GpuPowerState.Unknown));

        var (avgW, minW, maxW, sleepPct) = buf.GetSummary();
        Assert(!avgW.HasValue && !minW.HasValue && !maxW.HasValue, "Missing power sensors must yield null summary, never fabricated 0W.");
        Assert(!sleepPct.HasValue, "Unknown dGPU state must yield null residency, never fabricated 0% or 100%.");
    }

    private static void TestConfigNotifyOnChangeRoundTrip()
    {
        string dir = NewTempDir();
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            var (initial, _) = store.Load();
            Assert(initial.NotifyOnChange, "NotifyOnChange should default to true.");

            initial.NotifyOnChange = false;
            store.Save(initial);

            var (reloaded, warning) = store.Load();
            Assert(warning is null, $"Unexpected reload warning: {warning}");
            Assert(!reloaded.NotifyOnChange, "NotifyOnChange=false must persist across save/load.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestMemoryAndCpuFreqDefaults()
    {
        var mem = MemorySnapshot.Empty();
        Assert(!mem.LoadPercent.IsAvailable && !mem.UsedGb.IsAvailable && !mem.TotalGb.IsAvailable,
            "MemorySnapshot.Empty() must mark all measurements unavailable.");

        var freq = CpuFrequencySnapshot.Empty();
        Assert(!freq.EffectiveGhz.IsAvailable && !freq.BaseMaxGhz.IsAvailable && !freq.IsTurboActive,
            "CpuFrequencySnapshot.Empty() must mark all measurements unavailable and IsTurboActive=false.");
    }

    private static void TestRazerEcProtocolStrictGetOnly()
    {
        foreach (RazerReadOnlyCommand cmd in Enum.GetValues<RazerReadOnlyCommand>())
        {
            Assert(((ushort)cmd & 0x0080) == 0x0080, $"Every enum command must have GET bit 0x80 set: {cmd}");
            Assert(RazerEcProtocol.IsAllowedReadOnlyCommand(cmd), $"Enum value {cmd} must be allowed.");
        }

        // Forged SET commands (set_fan_rpm 0x0d01, set_perf_mode 0x0d02, set_battery_care 0x0712, set_device_mode 0x0004) MUST throw!
        ushort[] forbiddenWrites = { 0x0d01, 0x0d02, 0x0d07, 0x070f, 0x0712, 0x0300, 0x0303, 0x0004, 0x0f02 };
        foreach (ushort bad in forbiddenWrites)
        {
            var cast = (RazerReadOnlyCommand)bad;
            Assert(!RazerEcProtocol.IsAllowedReadOnlyCommand(cast), $"Write command 0x{bad:X4} must NEVER be allowed.");
            bool threw = false;
            try { RazerEcProtocol.BuildRequestReport(cast, new byte[] { 0, 1, 20 }); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, $"BuildRequestReport must throw on write command 0x{bad:X4}.");
        }
    }

    private static void TestRazerEcWireLayoutAndCrc()
    {
        byte[] rep = RazerEcProtocol.BuildRequestReport(RazerReadOnlyCommand.GetEcTemperatures, new byte[] { 0, 0, 0 });
        Assert(rep.Length == 91, $"Expected 91-byte HID Feature Report, got {rep.Length}.");
        Assert(rep[0] == 0x00, "Byte 0 must be Report ID 0x00.");
        Assert(rep[1] == 0x00, "Byte 1 must be Status New (0x00).");
        Assert(rep[2] == 0x1F, "Byte 2 must be Transaction ID 0x1F.");
        Assert(rep[6] == 3, "Byte 6 must be data_size = 3.");
        Assert(rep[7] == 0x0D && rep[8] == 0x85, "Bytes 7..8 must be 0x0D 0x85.");

        byte expectedCrc = 0;
        for (int i = 3; i < 89; i++) expectedCrc ^= rep[i];
        Assert(rep[89] == expectedCrc, $"CRC mismatch: expected 0x{expectedCrc:X2}, got 0x{rep[89]:X2}.");
        Assert(rep[89] != 0x00, "Non-trivial packet must carry non-zero XOR CRC.");
        Assert(rep[90] == 0x00, "Byte 90 reserved must be 0x00.");
    }

    private static void TestRazerEcResponseValidation()
    {
        // Hardware-verified 0x029F quirk: 0x0d85 replies with remaining_packets [0x00, 0x03]
        byte[] reqTemp = RazerEcProtocol.BuildRequestReport(RazerReadOnlyCommand.GetEcTemperatures, new byte[] { 0, 0, 0 });
        byte[] respTemp = (byte[])reqTemp.Clone();
        respTemp[1] = 0x02; // Successful
        respTemp[3] = 0x00;
        respTemp[4] = 0x03; // 0x029F remaining_packets
        respTemp[9] = 2; respTemp[10] = 62; respTemp[11] = 48;
        Assert(RazerEcProtocol.TryValidateResponse(reqTemp, respTemp, out var st1, out var args1) && st1 == RazerResponseStatus.Successful,
            "0x0d85 reply with [0x00, 0x03] remaining_packets must be accepted.");
        Assert(args1[0] == 2 && args1[1] == 62 && args1[2] == 48, "Response args must preserve payload.");

        // 0x0d82 must still require matching remaining_packets
        byte[] reqMode = RazerEcProtocol.BuildRequestReport(RazerReadOnlyCommand.GetPerfAndFanMode, new byte[] { 0, 1, 0, 0 });
        byte[] respBadRem = (byte[])reqMode.Clone();
        respBadRem[1] = 0x02;
        respBadRem[4] = 0x03;
        Assert(!RazerEcProtocol.TryValidateResponse(reqMode, respBadRem, out _, out _),
            "0x0d82 reply with wrong remaining_packets must be rejected.");

        // Busy (0x01) and NotSupported (0x05) classified accurately
        byte[] respBusy = (byte[])reqMode.Clone();
        respBusy[1] = 0x01;
        Assert(!RazerEcProtocol.TryValidateResponse(reqMode, respBusy, out var stBusy, out _) && stBusy == RazerResponseStatus.Busy,
            "Status 0x01 must classify as Busy.");

        byte[] respUnsup = (byte[])reqMode.Clone();
        respUnsup[1] = 0x05;
        Assert(!RazerEcProtocol.TryValidateResponse(reqMode, respUnsup, out var stUnsup, out _) && stUnsup == RazerResponseStatus.NotSupported,
            "Status 0x05 must classify as NotSupported.");
    }

    private static void TestRazerEcTemperaturesParsing()
    {
        Assert(RazerEcProtocol.TryParseEcTemperatures(new byte[] { 2, 62, 48, 0 }, out int? cpu, out int? gpu),
            "Valid [2, 62, 48] reply must parse.");
        Assert(cpu == 62 && gpu == 48, $"Expected 62/48, got {cpu}/{gpu}.");

        Assert(!RazerEcProtocol.TryParseEcTemperatures(new byte[] { 2, 0, 255 }, out int? c2, out int? g2) && c2 is null && g2 is null,
            "Sentinel bytes 0 and 255 must be dropped.");
        Assert(!RazerEcProtocol.TryParseEcTemperatures(new byte[] { 3, 55, 45, 40 }, out _, out _),
            "Unseen sensor count layout [3, ...] must be rejected.");
    }

    private static void TestRazerEcFanRpmAndGlitchFilter()
    {
        Assert(RazerEcProtocol.TryParseFanActualRpm(new byte[] { 0, 1, 20 }, expectedZone: 1, out int rpm) && rpm == 2000,
            "Zone 1 arg 20 must decode to 2000 RPM.");
        Assert(!RazerEcProtocol.TryParseFanActualRpm(new byte[] { 0, 2, 20 }, expectedZone: 1, out _),
            "Mismatched zone must be rejected.");
        Assert(!RazerEcProtocol.TryParseFanActualRpm(new byte[] { 0, 1, 90 }, expectedZone: 1, out _),
            "Implausible 9000 RPM must be rejected.");

        // Single-zone 0-RPM sparse glitch suppressed when twin fan & previous reading were >= 1800 RPM
        var (f1, f2) = RazerEcProtocol.FilterTransientFanGlitch(rawFan1: 0, rawFan2: 2000, prevFan1: 2000, prevFan2: 1900);
        Assert(f1 == 2000 && f2 == 2000, $"Expected glitch filter to hold Fan 1 at 2000, got {f1}/{f2}.");

        // Genuine Auto 0-RPM silent mode (both fans 0) MUST pass through unfiltered!
        var (s1, s2) = RazerEcProtocol.FilterTransientFanGlitch(rawFan1: 0, rawFan2: 0, prevFan1: 1800, prevFan2: 1800);
        Assert(s1 == 0 && s2 == 0, $"Dual-fan silent 0 RPM must NOT be suppressed, got {s1}/{s2}.");
    }

    private static void TestRazerEcChargerAndModes()
    {
        var (k100, w100) = RazerEcProtocol.ParsePowerSource(new byte[] { 0x07, 0x12 });
        Assert(k100 == "usb-c" && w100 == 100, $"0x07 must decode to usb-c 100W, got {k100} {w100}.");

        var (k330, w330) = RazerEcProtocol.ParsePowerSource(new byte[] { 0x12, 0x12 });
        Assert(k330 == "main" && w330 == 330, $"0x12 must decode to main 330W, got {k330} {w330}.");

        var (kBat, wBat) = RazerEcProtocol.ParsePowerSource(new byte[] { 0x00, 0x12 });
        Assert(kBat == "battery" && wBat is null, $"0x00 must decode to battery/null, got {kBat} {wBat}.");

        var (perf, fan) = RazerEcProtocol.ParsePerfAndFanMode(new byte[] { 0, 1, 5, 2 });
        Assert(perf == "Silent" && fan == "Auto", $"Expected Silent/Auto, got {perf}/{fan}.");
    }

    private static void TestHistoryThermalSummary()
    {
        var buf = new TelemetryHistoryBuffer(capacity: 20);
        DateTimeOffset t0 = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        buf.AddSample(new TelemetryHistorySample(t0, 0, 10, 2.0, 45, false, CpuTempC: 50, GpuTempC: 42, FanAvgRpm: 1800));
        buf.AddSample(new TelemetryHistorySample(t0.AddSeconds(2), 0, 30, 3.0, 46, false, CpuTempC: 70, GpuTempC: 46, FanAvgRpm: 2600));

        var (avgCpu, peakCpu, peakGpu, peakFan) = buf.GetThermalSummary();
        Assert(avgCpu == 60.0 && peakCpu == 70.0 && peakGpu == 46.0 && peakFan == 2600.0,
            $"Unexpected thermal summary: avg={avgCpu}, peakCpu={peakCpu}, peakGpu={peakGpu}, peakFan={peakFan}.");

        buf.Clear();
        var (e1, e2, e3, e4) = buf.GetThermalSummary();
        Assert(!e1.HasValue && !e2.HasValue && !e3.HasValue && !e4.HasValue, "Empty buffer must return null thermal summary.");
    }

    private static void TestConfigEcSensorsRoundTrip()
    {
        string dir = NewTempDir();
        try
        {
            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            var (cfg, _) = store.Load();
            Assert(!cfg.EnableReadOnlyEcSensors, "Direct EC queries must be disabled by default.");

            cfg.EnableReadOnlyEcSensors = true;
            store.Save(cfg);
            var (reloaded, warn) = store.Load();
            Assert(warn is null && reloaded.EnableReadOnlyEcSensors && !reloaded.AllowAuditedOemHidControls,
                "EC telemetry must persist without granting permission to control the fans.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestGovernorAutoEcUsbC100W()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.AutoUnknown,
        };
        var ec100 = ThermalFanSnapshot.Empty() with
        {
            EcChargerWatts = Measurement<int>.Ok(100, "Razer EC", MeasurementQuality.FirmwareReported, "W", timestampUtc: clock.UtcNow),
            EcChargerKind = "usb-c",
        };
        var snap = MakeSnapshot(clock.UtcNow, onAc: true, rateMw: 5000) with { ThermalOverride = ec100 };
        var dec = gov.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
        Assert(dec.ClassifiedSource == PowerSourceKind.UsbPdLimited, $"Expected UsbPdLimited, got {dec.ClassifiedSource}.");
        Assert(dec.TargetProfile == ProfileId.Portable, $"Expected Portable on auto 100W USB-C, got {dec.TargetProfile}.");
        Assert(dec.Reasons.Any(r => r.Contains("100 W USB-C", StringComparison.Ordinal)), "Reason should explain EC 100W auto-detection.");
    }

    private static void TestGovernorAutoEcMain330W()
    {
        var clock = new MockClock();
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            DeclaredExternalAdapter = UserDeclaredAdapter.AutoUnknown,
        };
        var ec330 = ThermalFanSnapshot.Empty() with
        {
            EcChargerWatts = Measurement<int>.Ok(330, "Razer EC", MeasurementQuality.FirmwareReported, "W", timestampUtc: clock.UtcNow),
            EcChargerKind = "main",
        };
        var snap = MakeSnapshot(clock.UtcNow, onAc: true, rateMw: 0) with { ThermalOverride = ec330 };
        var dec = gov.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
        Assert(dec.ClassifiedSource == PowerSourceKind.OemFullPower, $"Expected OemFullPower, got {dec.ClassifiedSource}.");
        Assert(dec.TargetProfile == ProfileId.Balanced, $"Expected Balanced on auto 330W main, got {dec.TargetProfile}.");

        // Confirm Performance are unlocked when 330W is EC-detected
        cfg.ManualPinnedProfile = ProfileId.Performance;
        var perfDec = gov.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
        Assert(perfDec.TargetProfile == ProfileId.Performance, "EC-detected 330W must unlock Performance mode.");
    }

    private static void TestGovernorChargerOverrideAndBatteryPriority()
    {
        var batAc = new MockBatteryReader().Snapshot;
        var ec330 = ThermalFanSnapshot.Empty() with
        {
            EcChargerWatts = Measurement<int>.Ok(330, "Razer EC", MeasurementQuality.FirmwareReported, "W", timestampUtc: batAc.IsOnAcPower.TimestampUtc),
            EcChargerKind = "main",
        };

        // Explicit user override to 100W USB-C overrides Auto EC detection
        var overridden = AdaptiveGovernor.ClassifyPowerSource(batAc, UserDeclaredAdapter.UsbPd100W, false, ec330);
        Assert(overridden == PowerSourceKind.UsbPdLimited, "Explicit user UsbPd100W override must take priority.");

        // Unplugged Battery always wins even if EC snapshot carried a stale charger value
        var batDc = batAc with { IsOnAcPower = Measurement<bool>.Ok(false, "Mock", MeasurementQuality.OperatingSystemReported) };
        var onBat = AdaptiveGovernor.ClassifyPowerSource(batDc, UserDeclaredAdapter.AutoUnknown, false, ec330);
        Assert(onBat == PowerSourceKind.Battery, "Unplugged battery must always classify as Battery.");
    }

    private static void TestAllProfilesKeepUncappedMaxProcessorState()
    {
        foreach (ProfilePolicy p in ProfileCatalog.DefaultPolicies.Values)
        {
            Assert(p.MaxProcessorPercent.Value == 100,
                $"Profile {p.Id} must keep MaxProcessorPercent=100% (no artificial CPU clock cap).");
        }
    }

    private static void TestHistoryBatteryPercentSummary()
    {
        var buf = new TelemetryHistoryBuffer(capacity: 20);
        DateTimeOffset t0 = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        buf.AddSample(new TelemetryHistorySample(t0, 30, 10, 2.0, 50, false, 55, 40, 2000, BatteryPercent: 51));
        buf.AddSample(new TelemetryHistorySample(t0.AddSeconds(30), 32, 12, 2.1, 50, false, 56, 40, 2000, BatteryPercent: 54));

        var (start, now, delta) = buf.GetBatteryPercentSummary();
        Assert(start == 51.0 && now == 54.0 && delta == 3.0,
            $"Expected 51 -> 54 (+3%), got {start} -> {now} ({delta}).");

        buf.Clear();
        var (e1, e2, e3) = buf.GetBatteryPercentSummary();
        Assert(!e1.HasValue && !e2.HasValue && !e3.HasValue, "Empty buffer must return null battery summary.");
    }

    private static void TestBatterySignRazerUsbCQuirk()
    {
        // Exact live capture from RZ09-0483 on 60W USB-C: IOCTL Chg=True/Dischg=False, SBS Chg=1/Dischg=1, Rate=+36904 mW
        var (rate, chg, dischg, corrected) = BatteryRateSignResolver.Resolve(
            rawRateMw: 36904,
            isOnAcPower: true,
            ioctlCharging: true,
            ioctlDischarging: false,
            ntCharging: true,
            ntDischarging: true,
            observedCapacityDeltaMwh: null);
        Assert(rate == -36904 && !chg && dischg && corrected,
            $"Expected -36904 mW discharging (corrected=true), got rate={rate}, chg={chg}, dischg={dischg}, corrected={corrected}.");
    }

    private static void TestBatterySignCapacityDropOverridesFlags()
    {
        // Even if BOTH IOCTL and SBS falsely claim Charging=true/Discharging=false, -46 mWh drop proves discharge!
        var (rate, chg, dischg, corrected) = BatteryRateSignResolver.Resolve(
            rawRateMw: 34580,
            isOnAcPower: true,
            ioctlCharging: true,
            ioctlDischarging: false,
            ntCharging: true,
            ntDischarging: false,
            observedCapacityDeltaMwh: -46);
        Assert(rate == -34580 && !chg && dischg && corrected, "Observed mWh drop must force negative discharge rate.");
    }

    private static void TestBatterySignCapacityGainOverridesFlags()
    {
        // Genuine charging (+50 mWh gain) must resolve positive even if SBS had both flags set
        var (rate, chg, dischg, _) = BatteryRateSignResolver.Resolve(
            rawRateMw: 28000,
            isOnAcPower: true,
            ioctlCharging: true,
            ioctlDischarging: false,
            ntCharging: true,
            ntDischarging: true,
            observedCapacityDeltaMwh: +50);
        Assert(rate == 28000 && chg && !dischg, "Observed mWh gain must confirm positive charging.");
    }

    private static void TestBatterySignUnpluggedAndZero()
    {
        var (rate, chg, dischg, corrected) = BatteryRateSignResolver.Resolve(
            rawRateMw: 22000,
            isOnAcPower: false,
            ioctlCharging: false,
            ioctlDischarging: false,
            ntCharging: false,
            ntDischarging: false,
            observedCapacityDeltaMwh: null);
        Assert(rate == -22000 && !chg && dischg && corrected, "Unplugged battery must always be negative discharge.");

        var (zRate, zChg, zDis, zCorr) = BatteryRateSignResolver.Resolve(
            rawRateMw: 0,
            isOnAcPower: true,
            ioctlCharging: false,
            ioctlDischarging: false,
            ntCharging: false,
            ntDischarging: false,
            observedCapacityDeltaMwh: 0);
        Assert(zRate == 0 && !zChg && !zDis && !zCorr, "0 mW at charge limit must stay steady 0.");
    }

    private static void TestVerifiedMinChargerDraw()
    {
        // Charging +35W into battery while CPU draws 11.2W -> charger is guaranteed delivering >= 46.2W
        double? charging = CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(11.2, 35.0, isOnAcPower: true);
        Assert(charging.HasValue && Math.Abs(charging.Value - 46.2) < 0.01, $"Expected 46.2W, got {charging}.");

        // Held at 80% charge cap (0W battery flow) while CPU draws 10.9W -> charger >= 10.9W
        double? steady = CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(10.9, 0.0, isOnAcPower: true);
        Assert(steady.HasValue && Math.Abs(steady.Value - 10.9) < 0.01, $"Expected 10.9W, got {steady}.");
    }

    private static void TestVerifiedMinChargerDrawNullCases()
    {
        // Draining -32W on 60W USB-C -> must return null (do not pretend charger is supplying load)
        Assert(CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(10.9, -32.3, isOnAcPower: true) is null,
            "Draining on AC must return null min charger draw.");

        // Unplugged on battery -> must return null
        Assert(CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(10.9, -25.0, isOnAcPower: false) is null,
            "Unplugged battery must return null min charger draw.");

        // Missing CPU watts -> must return null
        Assert(CpuPowerSnapshot.ComputeVerifiedMinChargerDrawWatts(null, 35.0, isOnAcPower: true) is null,
            "Missing CPU watts must return null.");
    }

    private static void TestHistoryCpuPowerSummary()
    {
        var buf = new TelemetryHistoryBuffer(capacity: 20);
        DateTimeOffset t0 = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
        buf.AddSample(new TelemetryHistorySample(t0, 30, 10, 2.0, 50, false, 55, 40, 2000, 50, CpuPackageWatts: 10.0));
        buf.AddSample(new TelemetryHistorySample(t0.AddSeconds(2), 30, 20, 2.5, 50, false, 60, 42, 2200, 50, CpuPackageWatts: 20.0));
        var (avg, peak) = buf.GetCpuPowerSummary();
        Assert(avg == 15.0 && peak == 20.0, $"Expected Avg 15.0W / Peak 20.0W, got {avg} / {peak}.");
    }

    private static void TestAutoRefreshRestoresHighHz()
    {
        string dir = NewTempDir();
        try
        {
            var power = new MockPowerBackend();
            var display = new MockDisplayBackend { CurrentHz = 240, SupportedHz = new[] { 60, 240 } };
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var exec = new SafeExecutor(new SafeCore(), journal, power, display, new MockGpuPreferenceStore(), new MockSystemInfoReader());

            var acCtx = new SafeCoreContext(
                AccessLevel.Level1WindowsSafe, true, true, false, true, false, true, true, false, PowerSourceKind.OemFullPower);

            // Step 1: Drop from 240 Hz -> 60 Hz when switching to Portable.
            OperationResult r1 = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, acCtx, alsoApplyPreferredRefreshRate: true);
            Assert(r1.Succeeded && display.CurrentHz == 60, $"Expected Portable to drop to 60 Hz, got {display.CurrentHz} Hz ({r1.Message}).");

            // Step 2: Switching back to Balanced MUST restore original 240 Hz automatically!
            OperationResult r2 = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Balanced), PowerControlStrategy.DuplicatedScheme, acCtx, alsoApplyPreferredRefreshRate: true);
            Assert(r2.Succeeded && display.CurrentHz == 240, $"Expected Balanced to restore 240 Hz, got {display.CurrentHz} Hz ({r2.Message}).");
            Assert(r2.Message.Contains("240 Hz", StringComparison.Ordinal), $"Expected banner to report 240 Hz restore, got: {r2.Message}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestAutoRefreshHonorsPreferredHighHz()
    {
        string dir = NewTempDir();
        try
        {
            var power = new MockPowerBackend();
            var display = new MockDisplayBackend { CurrentHz = 60, SupportedHz = new[] { 60, 120, 240 } };
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var exec = new SafeExecutor(new SafeCore(), journal, power, display, new MockGpuPreferenceStore(), new MockSystemInfoReader());

            var acCtx = new SafeCoreContext(
                AccessLevel.Level1WindowsSafe, true, true, false, true, false, true, true, false, PowerSourceKind.OemFullPower);

            // User started at 60 Hz, explicitly prefers 240 Hz for Balanced/Performance -> should switch to 240 Hz!
            OperationResult r = exec.ApplyProfile(
                ProfileCatalog.Get(ProfileId.Balanced),
                PowerControlStrategy.DuplicatedScheme,
                acCtx,
                alsoApplyPreferredRefreshRate: true,
                preferredHighRefreshHz: 240);
            Assert(r.Succeeded && display.CurrentHz == 240, $"Expected preferred 240 Hz, got {display.CurrentHz} Hz.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestAcDcPolicySeparation()
    {
        // Performance MUST ALWAYS map DC slot to Eco!
        Assert(ProfileCatalog.ResolveDcPolicy(ProfileCatalog.Get(ProfileId.Performance), isOnBattery: false).Id == ProfileId.Eco,
            "Performance must keep Eco on DC slot.");

        // Balanced on AC maps DC slot to Portable; Balanced explicitly selected on Battery writes Balanced to DC!
        Assert(ProfileCatalog.ResolveDcPolicy(ProfileCatalog.Get(ProfileId.Balanced), isOnBattery: false).Id == ProfileId.Portable,
            "Balanced on AC should keep Portable on DC slot.");
        Assert(ProfileCatalog.ResolveDcPolicy(ProfileCatalog.Get(ProfileId.Balanced), isOnBattery: true).Id == ProfileId.Balanced,
            "Balanced on Battery should write Balanced to DC slot.");

        // Verify SafeExecutor passes separated AC & DC policies to IPowerBackend and verifies both.
        string dir = NewTempDir();
        try
        {
            var power = new MockPowerBackend();
            var exec = new SafeExecutor(
                new SafeCore(),
                new RecoveryJournal(Path.Combine(dir, "journal.json")),
                power,
                new MockDisplayBackend(),
                new MockGpuPreferenceStore(),
                new MockSystemInfoReader());

            var fullCtx = new SafeCoreContext(
                AccessLevel.Level1WindowsSafe, true, true, false, true, false, false, true, false, PowerSourceKind.OemFullPower);

            OperationResult res = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Performance), PowerControlStrategy.DuplicatedScheme, fullCtx, false);
            Assert(res.Succeeded, $"Performance on 330W should succeed: {res.Message}");
            Assert(power.LastAppliedPolicy?.Id == ProfileId.Performance, "AC policy should be Performance.");
            Assert(power.LastAppliedDcPolicy?.Id == ProfileId.Eco, "DC policy must be Eco (never Performance).");

            // BalancedWithOverlay must also separate AC BestPerformance vs DC BestPowerEfficiency!
            OperationResult ov = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Performance), PowerControlStrategy.BalancedWithOverlay, fullCtx, false);
            Assert(ov.Succeeded, $"Overlay Performance on 330W should succeed: {ov.Message}");
            Assert(power.AcOverlay == WindowsPowerModeOverlay.BestPerformance, "AC overlay should be BestPerformance.");
            Assert(power.DcOverlay == WindowsPowerModeOverlay.BestPowerEfficiency, "DC overlay must be BestPowerEfficiency (Eco).");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestBatterySignTighterTrickleThreshold()
    {
        // -3 mWh over 3s (~3.6W real trickle drain) must catch Razer's inverted positive sign immediately.
        var (rate, chg, dischg, corrected) = BatteryRateSignResolver.Resolve(
            rawRateMw: 3600,
            isOnAcPower: true,
            ioctlCharging: true,
            ioctlDischarging: false,
            ntCharging: true,
            ntDischarging: false,
            observedCapacityDeltaMwh: -3);
        Assert(rate == -3600 && !chg && dischg && corrected,
            $"Expected -3600 mW discharging on -3 mWh drop, got rate={rate}, chg={chg}, dischg={dischg}.");
    }

    private static void TestConfigPreferredHighHzSanitization()
    {
        var invalid = new AppConfig { PreferredHighRefreshHz = 999 }.SanitizeAndValidate();
        Assert(invalid.PreferredHighRefreshHz is null, "Out-of-range PreferredHighRefreshHz (>480) must sanitize to null.");

        var valid = new AppConfig { PreferredHighRefreshHz = 240 }.SanitizeAndValidate();
        Assert(valid.PreferredHighRefreshHz == 240, "Valid 240 Hz must be preserved.");
    }

    private static void TestAppVersionInfoNotStaleAlpha()
    {
        string ver = AppVersionInfo.Current;
        Assert(!string.IsNullOrWhiteSpace(ver) && !ver.Contains("alpha", StringComparison.OrdinalIgnoreCase),
            $"Expected clean version string, got '{ver}'.");
    }

    private static void TestBoostPolicyProfilesAndDrainConstraint()
    {
        var eco = ProfileCatalog.Get(ProfileId.Eco);
        var portable = ProfileCatalog.Get(ProfileId.Portable);
        var balanced = ProfileCatalog.Get(ProfileId.Balanced);
        var perf = ProfileCatalog.Get(ProfileId.Performance);

        Assert(eco.BoostPolicyPercent.Value == 0, "Eco BoostPolicyPercent must be 0%.");
        Assert(portable.BoostPolicyPercent.Value < balanced.BoostPolicyPercent.Value &&
               balanced.BoostPolicyPercent.Value < perf.BoostPolicyPercent.Value &&
               perf.BoostPolicyPercent.Value == 100,
            "BoostPolicyPercent must scale monotonically from Eco (0%) to Performance (100%).");

        var drain1 = ProfileCatalog.ApplyDrainConstraint(portable, step: 1);
        Assert(drain1.BoostPolicyPercent.Value < portable.BoostPolicyPercent.Value, "Drain step 1 must tighten BoostPolicyPercent.");
        Assert(drain1.MaxProcessorPercent.Value == 100, "Drain constraint must keep MaxProcessorPercent uncapped at 100%.");

        var final = ProfileCatalog.ApplyDrainConstraint(portable, step: 4);
        Assert(final.BoostPolicyPercent.Value == 0 && final.BoostMode == CpuBoostMode.Disabled,
            "Drain step 4 must set BoostMode=Disabled and BoostPolicyPercent=0%.");
    }

    private static void TestGpuActivityClassifierWakeSafety()
    {
        // NEVER override SleepingD3 or DisplayRequired or Unknown!
        Assert(GpuActivityClassifier.RefineAwakeState(GpuPowerState.SleepingD3, 50, 2048) == GpuPowerState.SleepingD3,
            "SleepingD3 must NEVER be overridden.");
        Assert(GpuActivityClassifier.RefineAwakeState(GpuPowerState.DisplayRequired, 10, 500) == GpuPowerState.DisplayRequired,
            "DisplayRequired must NEVER be overridden.");

        // D0 with tiny idle footprint (e.g. 0% util, 4.6 MB VRAM) stays AwakeD0Idle.
        Assert(GpuActivityClassifier.RefineAwakeState(GpuPowerState.AwakeD0Idle, 0.2, 4.6) == GpuPowerState.AwakeD0Idle,
            "Low util + 4.6 MB VRAM should remain AwakeD0Idle.");

        // D0 with real GPU load (>= 2% util or >= 128 MB VRAM) promotes to AwakeD0Active.
        Assert(GpuActivityClassifier.RefineAwakeState(GpuPowerState.AwakeD0Idle, 18.5, 40) == GpuPowerState.AwakeD0Active,
            "18.5% util must refine to AwakeD0Active.");
        Assert(GpuActivityClassifier.RefineAwakeState(GpuPowerState.AwakeD0Idle, 0.0, 2048) == GpuPowerState.AwakeD0Active,
            "2 GB VRAM must refine to AwakeD0Active.");

        Assert(GpuActivityClassifier.FormatVramCompact(4.2, 11995) == "4 MB / 11.7 GB",
            $"Unexpected VRAM formatting: {GpuActivityClassifier.FormatVramCompact(4.2, 11995)}");
    }

    private static void TestGovernorNamesGpuVramHolder()
    {
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true };
        var dgpu = new GpuAdapterInfo(
            "NVIDIA GeForce RTX 4080 Laptop GPU", "32.0", "NVIDIA", "PCI\\VEN_10DE",
            true, false, GpuPowerState.AwakeD0Idle, false, Array.Empty<string>(),
            UtilizationPercent: 0.0, DedicatedVramUsedMb: 4.6, DedicatedVramTotalMb: 11995,
            ActiveVramProcesses: new[] { "lghub_system_tray (5 MB)" });

        var snap = new TelemetrySnapshot(
            DateTimeOffset.UtcNow,
            new MockBatteryReader().Snapshot,
            Measurement<double>.Ok(8, "Test", MeasurementQuality.OperatingSystemReported, "%"),
            new[] { dgpu },
            null,
            PowerSourceKind.UsbPdLimited,
            false, false, false, false, null, Array.Empty<string>());

        var dec = gov.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
        Assert(dec.Reasons.Any(w => w.Contains("lghub_system_tray (5 MB)", StringComparison.Ordinal)),
            $"Governor should report VRAM allocations as information, got: {string.Join(" | ", dec.Reasons)}");
    }

    private static void TestOptimizeEverydayGpuAppsAndRestore()
    {
        string dir = NewTempDir();
        try
        {
            var store = new MockGpuPreferenceStore();
            store.RawEntries[@"C:\Program Files\Google\Chrome\Application\chrome.exe"] = "AutoHDREnable=0;";
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), store, new MockSystemInfoReader());

            var entries = new[]
            {
                new GpuPreferenceEntry(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome", GpuPreferenceMode.LetWindowsDecide, true, true),
                new GpuPreferenceEntry(@"C:\Program Files\LGHUB\system_tray\lghub_system_tray.exe", "Logitech G HUB Tray", GpuPreferenceMode.LetWindowsDecide, true, true),
                // Must NEVER touch local AI / 3D apps (IsRecommendedIntegrated = false)!
                new GpuPreferenceEntry(@"C:\Users\u\AppData\Local\Programs\Ollama\ollama app.exe", "Ollama", GpuPreferenceMode.LetWindowsDecide, true, false),
            };

            var ctx = new SafeCoreContext(
                AccessLevel.Level1WindowsSafe, true, true, false, true,
                AllowRegistryGpuPreferences: true, AutoSwitchRefreshRate: false,
                IsExplicitUserAction: true, IsEmergencyRestore: false, PowerSourceKind.UsbPdLimited);

            OperationResult res = exec.OptimizeRecommendedIntegratedGpuApps(entries, ctx);
            Assert(res.Succeeded, $"Expected optimize to succeed: {res.Message}");
            Assert(store.ReadPreference(@"C:\Program Files\Google\Chrome\Application\chrome.exe") == GpuPreferenceMode.PowerSavingIntegrated,
                "Chrome must be set to PowerSavingIntegrated.");
            Assert(store.ReadRawPreferenceValue(@"C:\Program Files\Google\Chrome\Application\chrome.exe")!.Contains("AutoHDREnable=0;", StringComparison.Ordinal),
                "Existing AutoHDREnable flag on Chrome must be preserved.");
            Assert(store.ReadPreference(@"C:\Program Files\LGHUB\system_tray\lghub_system_tray.exe") == GpuPreferenceMode.PowerSavingIntegrated,
                "LGHUB tray must be set to PowerSavingIntegrated.");
            Assert(store.ReadRawPreferenceValue(@"C:\Users\u\AppData\Local\Programs\Ollama\ollama app.exe") is null,
                "Ollama (not iGPU-recommended) must NEVER be modified by everyday optimizer.");

            // RestoreAll must revert BOTH apps back to exact pre-change values!
            var restored = exec.RestoreAll();
            Assert(restored.All(r => r.Succeeded), "RestoreAll must succeed.");
            Assert(store.ReadRawPreferenceValue(@"C:\Program Files\Google\Chrome\Application\chrome.exe") == "AutoHDREnable=0;",
                "Chrome must restore back to exact original raw string.");
            Assert(store.ReadRawPreferenceValue(@"C:\Program Files\LGHUB\system_tray\lghub_system_tray.exe") is null,
                "LGHUB tray must be cleanly removed back to prior non-existent state.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestOptimizeEverydayGpuAppsRespectsSafeCore()
    {
        string dir = NewTempDir();
        try
        {
            var store = new MockGpuPreferenceStore();
            var exec = new SafeExecutor(
                new SafeCore(),
                new RecoveryJournal(Path.Combine(dir, "journal.json")),
                new MockPowerBackend(),
                new MockDisplayBackend(),
                store,
                new MockSystemInfoReader());

            var entries = new[]
            {
                new GpuPreferenceEntry(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome", GpuPreferenceMode.LetWindowsDecide, true, true),
            };

            // AllowRegistryGpuPreferences = false -> SafeCore MUST deny!
            var ctx = new SafeCoreContext(
                AccessLevel.Level1WindowsSafe, true, true, false, true,
                AllowRegistryGpuPreferences: false, AutoSwitchRefreshRate: false,
                IsExplicitUserAction: true, IsEmergencyRestore: false, PowerSourceKind.UsbPdLimited);

            OperationResult res = exec.OptimizeRecommendedIntegratedGpuApps(entries, ctx);
            Assert(!res.Succeeded && res.WasRejectedBySafeCore, "SafeCore must block everyday GPU optimization when registry opt-in is disabled.");
            Assert(store.WriteCount == 0, "Zero writes permitted when rejected.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestDiagnosticLoggerRedaction()
    {
        string dir = NewTempDir();
        try
        {
            string logPath = Path.Combine(dir, "powertray.log");
            var logger = new DiagnosticLogger(logPath, maxBytes: 16 * 1024, userName: "alice", machineName: "ALICE-BLADE16");
            logger.Log("PROFILE", @"Switched profile for C:\Users\alice\AppData on ALICE-BLADE16");

            string text = File.ReadAllText(logPath);
            Assert(!text.Contains("alice", StringComparison.OrdinalIgnoreCase), $"Username leaked into log: {text}");
            Assert(!text.Contains("ALICE-BLADE16", StringComparison.OrdinalIgnoreCase), $"Machine name leaked into log: {text}");
            Assert(text.Contains("[PROFILE]", StringComparison.Ordinal), "Expected category tag in log.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestDiagnosticLoggerRotation()
    {
        string dir = NewTempDir();
        try
        {
            string logPath = Path.Combine(dir, "powertray.log");
            // Minimum clamped cap is 4 KB -> write ~6 KB to trigger clean rotation to .1
            var logger = new DiagnosticLogger(logPath, maxBytes: 4 * 1024, userName: "u", machineName: "host");
            string payload = new string('x', 500);
            for (int i = 0; i < 15; i++)
            {
                logger.Log("TEST", $"Entry {i}: {payload}");
            }

            Assert(File.Exists(logPath), "Active log file must exist after rotation.");
            Assert(File.Exists(logPath + ".1"), "Rotated archive .1 file must exist after crossing cap.");
            Assert(new FileInfo(logPath).Length < 8 * 1024, "Active log file must stay bounded after rotation.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestDiagnosticLoggerRespectsDisabledFlag()
    {
        string dir = NewTempDir();
        try
        {
            string logPath = Path.Combine(dir, "disabled.log");
            var logger = new DiagnosticLogger(logPath);
            logger.Log("STARTUP", "Should not write", enabled: false);
            Assert(!File.Exists(logPath), "Logger must write zero files when PersistDiagnosticLogs is false.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestAppVersionInfoIsReleaseSemVer()
    {
        string ver = AppVersionInfo.Current;
        string corePart = ver.Split('-')[0];
        Assert(Version.TryParse(corePart, out Version? parsed) && parsed.Major >= 1,
            $"Expected valid release SemVer (>= 1.0.0), got '{ver}'.");
        Assert(!ver.Contains("alpha", StringComparison.OrdinalIgnoreCase),
            $"Release version must not contain stale alpha tag: '{ver}'.");
    }

    private static void TestRazerEcAuditedWriteAllowlistAndBounds()
    {
        // Valid 91-byte packets with exact XOR CRC
        byte[] perfRep = RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetPerfAndFanMode, new byte[] { 0x01, 1, 0, 1 });
        Assert(perfRep.Length == 91 && perfRep[7] == 0x0D && perfRep[8] == 0x02, "0x0d02 packet header mismatch.");
        Assert(perfRep[89] == RazerEcProtocol.ComputePacketCrc(perfRep.AsSpan(1, 90)), "0x0d02 CRC mismatch.");

        byte[] fanRep = RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetFanManualRpm, new byte[] { 0x00, 2, 24 });
        Assert(fanRep.Length == 91 && fanRep[7] == 0x0D && fanRep[8] == 0x01 && fanRep[11] == 24, "0x0d01 packet mismatch.");

        byte[] bhoRep = RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetBatteryCareLimit, new byte[] { 0xD0 });
        Assert(bhoRep.Length == 91 && bhoRep[7] == 0x07 && bhoRep[8] == 0x12 && bhoRep[9] == 0xD0, "0x0712 packet mismatch.");

        byte[] kbdRep = RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetKeyboardBrightness, new byte[] { 0x01, 0x05, 128 });
        Assert(kbdRep.Length == 91 && kbdRep[7] == 0x03 && kbdRep[8] == 0x03 && kbdRep[11] == 128, "0x0303 packet mismatch.");

        byte[] logoRep = RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetLidLogoPower, new byte[] { 0x01, 0x04, 0 });
        Assert(logoRep.Length == 91 && logoRep[7] == 0x03 && logoRep[8] == 0x00 && logoRep[11] == 0, "0x0300 packet mismatch.");

        // Forbidden opcodes (Driver mode 0x0004, boost/OC 0x0d07, PMC bitfield 0x070f, GET opcodes) MUST throw
        foreach (ushort bad in new ushort[] { 0x0004, 0x0d07, 0x070f, 0x0f02, 0x0d82, 0x0792 })
        {
            AssertThrows<InvalidOperationException>(() =>
                RazerEcProtocol.BuildAuditedWriteReport((RazerAuditedWriteCommand)bad, new byte[] { 0 }));
        }

        // Unsafe RPM bounds (0, 1900, 5100) and bad zones (0, 3) MUST throw
        foreach (byte[] badFan in new[]
        {
            new byte[] { 0x00, 1, 0 },
            new byte[] { 0x00, 1, 19 },
            new byte[] { 0x00, 2, 51 },
            new byte[] { 0x00, 0, 24 },
            new byte[] { 0x00, 3, 24 },
        })
        {
            AssertThrows<ArgumentOutOfRangeException>(() =>
                RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetFanManualRpm, badFan));
        }

        // Unsafe perf presets (Custom=4, Hyperboost=7) MUST throw
        foreach (byte badPerf in new byte[] { 1, 3, 4, 6, 7 })
        {
            AssertThrows<ArgumentException>(() =>
                RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetPerfAndFanMode, new byte[] { 0x01, 1, badPerf, 0 }));
        }

        // Unsafe Battery Care bytes (49% = 0xB1, 101% = 0xE5) MUST throw
        AssertThrows<ArgumentOutOfRangeException>(() =>
            RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetBatteryCareLimit, new byte[] { 0xB1 }));
        AssertThrows<ArgumentOutOfRangeException>(() =>
            RazerEcProtocol.BuildAuditedWriteReport(RazerAuditedWriteCommand.SetBatteryCareLimit, new byte[] { 0xE5 }));
    }

    private static void TestRazerEcBatteryCareWireRoundTrip()
    {
        Assert(RazerEcProtocol.EncodeBatteryCareByte(50) == 0xB2, "50% must encode to 0xB2.");
        Assert(RazerEcProtocol.EncodeBatteryCareByte(80) == 0xD0, "80% must encode to 0xD0.");
        Assert(RazerEcProtocol.EncodeBatteryCareByte(100) == 0x50, "100% (off) must encode to 0x50.");

        for (int pct = 50; pct <= 100; pct++)
        {
            byte wire = RazerEcProtocol.EncodeBatteryCareByte(pct);
            Assert(RazerEcProtocol.TryParseBatteryCareByte(wire, out int decoded) && decoded == pct,
                $"Battery Care round-trip failed for {pct}% (wire 0x{wire:X2}, decoded {decoded}).");
        }

        Assert(RazerEcProtocol.TryParseBatteryCareByte(0xE4, out int e4) && e4 == 100, "0xE4 must decode as 100% (off).");
        Assert(!RazerEcProtocol.TryParseBatteryCareByte(0x80 | 49, out _), "Below 50% enabled byte must be rejected.");
        AssertThrows<ArgumentOutOfRangeException>(() => RazerEcProtocol.EncodeBatteryCareByte(49));
        AssertThrows<ArgumentOutOfRangeException>(() => RazerEcProtocol.EncodeBatteryCareByte(101));
    }

    private static void TestRazerEcKeyboardAndLogoParsing()
    {
        Assert(RazerEcProtocol.EncodeKeyboardBrightnessByte(0) == 0, "0% -> 0.");
        Assert(RazerEcProtocol.EncodeKeyboardBrightnessByte(100) == 255, "100% -> 255.");
        Assert(RazerEcProtocol.TryParseKeyboardBrightnessPercent(new byte[] { 1, 5, 128 }, out int kbd) && Math.Abs(kbd - 50) <= 1,
            $"Expected ~50% keyboard brightness, got {kbd}%.");
        Assert(!RazerEcProtocol.TryParseKeyboardBrightnessPercent(new byte[] { 1, 4, 128 }, out _),
            "Wrong region byte must be rejected.");

        Assert(RazerEcProtocol.TryParseLidLogoPower(new byte[] { 1, 4, 1 }, out bool on) && on, "Logo 1 must decode true.");
        Assert(RazerEcProtocol.TryParseLidLogoPower(new byte[] { 1, 4, 0 }, out bool off) && !off, "Logo 0 must decode false.");
        Assert(!RazerEcProtocol.TryParseLidLogoPower(new byte[] { 1, 4, 2 }, out _), "Invalid logo state 2 must be rejected.");

        Assert(RazerEcProtocol.TryParseFanSetpointRpm(new byte[] { 0, 2, 30 }, expectedZone: 2, out int sp) && sp == 3000,
            $"Expected 3000 RPM setpoint, got {sp}.");
        Assert(!RazerEcProtocol.TryParseFanSetpointRpm(new byte[] { 0, 1, 30 }, expectedZone: 2, out _),
            "Mismatched fan zone must be rejected.");
    }

    private static void TestSafeCoreOemControlsDefaultDenyAndGuards()
    {
        var sc = new SafeCore();
        SafeCoreContext baseCtx = ValidLevel1Ctx(PowerSourceKind.UsbPdLimited) with
        {
            AllowAuditedOemHidControls = true,
            VerifiedRazerBlade16Hid = true,
            FirmwareTempsFresh = true,
        };

        // Default-deny when opt-in is OFF
        var noOptIn = baseCtx with { AllowAuditedOemHidControls = false };
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, noOptIn, requestedFanRpm: 2400, currentCpuTempC: 55, currentGpuTempC: 45).Approved,
            "Must deny manual fan when opt-in is disabled.");
        Assert(!sc.Validate(SafeOperationId.SetOemBatteryChargeLimit, noOptIn, requestedBatteryLimitPercent: 80).Approved,
            "Must deny battery cap when opt-in is disabled.");

        // Default-deny on unverified hardware
        var noHw = baseCtx with { VerifiedRazerBlade16Hid = false };
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, noHw, requestedFanRpm: 2400, currentCpuTempC: 55, currentGpuTempC: 45).Approved,
            "Must deny manual fan on unverified hardware.");

        // Deny Level 0 and invalid fingerprint
        Assert(!sc.Validate(SafeOperationId.SetOemFanAuto, baseCtx with { ConfiguredAccessLevel = AccessLevel.Level0Monitoring }).Approved,
            "Must deny SetOemFanAuto in Level 0.");
        Assert(!sc.Validate(SafeOperationId.SetOemKeyboardBrightness, baseCtx with { FingerprintValid = false }, requestedKeyboardBrightnessPercent: 50).Approved,
            "Must deny keyboard write when fingerprint is invalid.");

        // Manual RPM range, step, thermal & conflict guards
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 0, currentCpuTempC: 50, currentGpuTempC: 40).Approved,
            "Must reject 0 RPM manual.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 1900, currentCpuTempC: 50, currentGpuTempC: 40).Approved,
            "Must reject <2000 RPM.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2050, currentCpuTempC: 50, currentGpuTempC: 40).Approved,
            "Must reject non-multiple of 100 RPM.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 5100, currentCpuTempC: 50, currentGpuTempC: 40).Approved,
            "Must reject >5000 RPM.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx with { TelemetryFresh = false }, requestedFanRpm: 2400, currentCpuTempC: 50, currentGpuTempC: 40).Approved,
            "Must reject stale telemetry for manual fan.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx with { FirmwareTempsFresh = false }, requestedFanRpm: 2400, currentCpuTempC: 50, currentGpuTempC: 40).Approved,
            "Must reject non-fresh firmware temps for manual fan.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: null, currentGpuTempC: 40).Approved,
            "Must reject null CPU temperature for manual fan.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: 50, currentGpuTempC: null).Approved,
            "Must reject null GPU temperature for manual fan.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: 82, currentGpuTempC: 50).Approved,
            "Must reject manual fan when CPU >= 82C.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: 60, currentGpuTempC: 78).Approved,
            "Must reject manual fan when GPU >= 78C.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx with { HasActivePowerConflict = true }, requestedFanRpm: 2400, currentCpuTempC: 55, currentGpuTempC: 45).Approved,
            "Must reject manual fan when conflicting controller is active.");
        Assert(sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: 55, currentGpuTempC: 45).Approved,
            "Valid manual fan RPM must be approved.");

        // Safe OEM presets: Silent/Balanced allowed on USB-C, Performance ONLY on OemFullPower
        Assert(sc.Validate(SafeOperationId.SetOemPerfPreset, baseCtx, requestedOemPerfPreset: RazerSafePerfPreset.Silent).Approved,
            "Silent preset must be allowed on USB-C.");
        Assert(sc.Validate(SafeOperationId.SetOemPerfPreset, baseCtx, requestedOemPerfPreset: RazerSafePerfPreset.Balanced).Approved,
            "Balanced preset must be allowed on USB-C.");
        Assert(!sc.Validate(SafeOperationId.SetOemPerfPreset, baseCtx, requestedOemPerfPreset: RazerSafePerfPreset.Performance).Approved,
            "OEM Performance preset must be blocked on USB-C.");
        Assert(sc.Validate(SafeOperationId.SetOemPerfPreset, baseCtx with { PowerSource = PowerSourceKind.OemFullPower }, requestedOemPerfPreset: RazerSafePerfPreset.Performance).Approved,
            "OEM Performance preset must be allowed on full-power AC.");

        // Emergency restore always allowed even in Level 0 without opt-in
        var emergencyCtx = noOptIn with { ConfiguredAccessLevel = AccessLevel.Level0Monitoring, IsEmergencyRestore = true };
        Assert(sc.Validate(SafeOperationId.RestoreOemHardwareControls, emergencyCtx).Approved,
            "Emergency OEM restore must always be approved.");
    }

    private static void TestThermalWatchdogAutoRevertConditions()
    {
        var wd = new OemThermalWatchdog();
        DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        // Inactive watchdog stays silent even at high temp
        Assert(!wd.Evaluate(t0, cpuTempC: 95, gpuTempC: 90, ecSensorsEnabled: true).MustRevertToAuto,
            "Inactive watchdog must not fire.");

        wd.SetManualFan(2400, t0);
        Assert(!wd.Evaluate(t0.AddSeconds(2), cpuTempC: 70, gpuTempC: 60, ecSensorsEnabled: true).MustRevertToAuto,
            "Cool temps must not trigger revert.");

        // CPU >= 82C triggers revert
        Assert(wd.Evaluate(t0.AddSeconds(4), cpuTempC: 82, gpuTempC: 60, ecSensorsEnabled: true).MustRevertToAuto,
            "CPU 82C must trigger auto-revert.");

        // GPU >= 78C triggers revert
        Assert(wd.Evaluate(t0.AddSeconds(4), cpuTempC: 65, gpuTempC: 78, ecSensorsEnabled: true).MustRevertToAuto,
            "GPU 78C must trigger auto-revert.");

        // Disabled EC sensors triggers revert
        Assert(wd.Evaluate(t0.AddSeconds(4), cpuTempC: 55, gpuTempC: 45, ecSensorsEnabled: false).MustRevertToAuto,
            "Disabled EC sensors must trigger auto-revert.");

        // Missing temp telemetry: <10s tolerated, >=10s reverts
        Assert(!wd.Evaluate(t0.AddSeconds(8), cpuTempC: null, gpuTempC: null, ecSensorsEnabled: true).MustRevertToAuto,
            "Brief missing sample (<10s) must not prematurely revert.");
        Assert(wd.Evaluate(t0.AddSeconds(15), cpuTempC: null, gpuTempC: null, ecSensorsEnabled: true).MustRevertToAuto,
            "Missing telemetry >=10s must trigger auto-revert.");
    }

    private static void TestSafeExecutorOemJournalAndRestore()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new MockRazerOemControlBackend
            {
                CurrentPerfPreset = RazerSafePerfPreset.Silent,
                CurrentFanMode = "Auto",
                BatteryChargeLimitPercent = 100,
                KeyboardBrightnessPercent = 75,
                LidLogoOn = true,
            };
            var exec = new SafeExecutor(
                new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(),
                new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);

            var ctx = ValidLevel1Ctx(PowerSourceKind.UsbPdLimited) with
            {
                AllowAuditedOemHidControls = true,
                VerifiedRazerBlade16Hid = true,
                FirmwareTempsFresh = true,
            };

            Assert(exec.SetOemFanManualRpm(2400, ctx, currentCpuTempC: 54, currentGpuTempC: 44).Succeeded, "Manual fan apply failed.");
            Assert(exec.SetOemBatteryChargeLimit(80, ctx).Succeeded, "Battery Care apply failed.");
            Assert(exec.SetOemKeyboardBrightness(20, ctx).Succeeded, "Keyboard brightness apply failed.");
            Assert(exec.SetOemLidLogoPower(false, ctx).Succeeded, "Lid logo apply failed.");

            Assert(oem.CurrentFanMode == "Manual" && oem.CurrentManualRpm == 2400, "Mock fan state mismatch.");
            Assert(oem.BatteryChargeLimitPercent == 80, "Mock battery cap mismatch.");
            Assert(oem.KeyboardBrightnessPercent == 20, "Mock kbd brightness mismatch.");
            Assert(!oem.LidLogoOn, "Mock lid logo mismatch.");

            var saved = journal.Load();
            Assert(saved.PowerTrayModifiedOemFan && saved.OriginalOemPerfMode == "Silent", "Journal did not capture original OEM perf mode.");
            Assert(saved.OriginalBatteryChargeLimitPercent == 100, "Journal did not capture original Battery Care limit.");
            Assert(saved.OriginalKeyboardBrightnessPercent == 75, "Journal did not capture original keyboard brightness.");
            Assert(saved.OriginalLidLogoOn == true, "Journal did not capture original lid logo state.");

            var restored = exec.RestoreAll();
            Assert(restored.All(r => r.Succeeded), "RestoreAll must succeed for all OEM items.");
            Assert(oem.CurrentFanMode == "Auto" && oem.CurrentPerfPreset == RazerSafePerfPreset.Silent, "Fan must revert to OEM Auto (Silent).");
            Assert(oem.BatteryChargeLimitPercent == 100, "Battery Care must restore to 100%.");
            Assert(oem.KeyboardBrightnessPercent == 75, "Keyboard brightness must restore to 75%.");
            Assert(oem.LidLogoOn, "Lid logo must restore to on.");
            Assert(!journal.Load().HasAnyRecordedChanges, "Journal must be cleared after full restore.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestEmergencyRevertFanToAutoWorksEvenWhenOptInDisabled()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new MockRazerOemControlBackend
            {
                CurrentFanMode = "Manual",
                CurrentManualRpm = 2200,
                CurrentPerfPreset = RazerSafePerfPreset.Balanced,
            };
            var exec = new SafeExecutor(
                new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(),
                new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);

            OperationResult res = exec.EmergencyRevertFanToAuto("CPU reached 82°C watchdog limit.");
            Assert(res.Succeeded, $"Emergency revert must succeed even without opt-in: {res.Message}");
            Assert(oem.CurrentFanMode == "Auto" && oem.CurrentManualRpm is null, "Fans must be back on OEM Auto.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void TestConfigSanitizesNewV110Fields()
    {
        var fresh = new AppConfig();
        Assert(!fresh.AllowAuditedOemHidControls, "AllowAuditedOemHidControls must default to false (opt-in only).");
        Assert(fresh.UseWindowsAccentColor, "UseWindowsAccentColor must default to true (Windows 11 accent default).");

        var clamped = new AppConfig
        {
            AccessLevel = AccessLevel.Level2OemReservedDisabled,
            AllowAuditedOemHidControls = true,
            UseWindowsAccentColor = false,
        }.SanitizeAndValidate();
        Assert(clamped.AccessLevel == AccessLevel.Level0Monitoring, "Level 2 enum must remain clamped to Level 0.");
        Assert(!clamped.AllowAuditedOemHidControls && !clamped.UseWindowsAccentColor, "Preserve appearance preferences while discarding OEM permissions.");
    }

    private sealed class FaultyJournalFileOps : IJournalFileOps
    {
        private readonly DiskJournalFileOps _inner = DiskJournalFileOps.Instance;
        public bool FailReadAccessDenied { get; set; }
        public bool FailWrite { get; set; }
        public int FailWriteAfterSuccessCount { get; set; } = -1;
        public int WriteCalls { get; private set; }
        public int ReadCalls { get; private set; }

        public bool Exists(string path) => _inner.Exists(path);
        public string ReadAllText(string path)
        {
            ReadCalls++;
            if (FailReadAccessDenied) throw new UnauthorizedAccessException("Simulated read access denied.");
            return _inner.ReadAllText(path);
        }
        public void WriteAtomicFlushed(string targetPath, string content)
        {
            WriteCalls++;
            if (FailWrite || (FailWriteAfterSuccessCount >= 0 && WriteCalls > FailWriteAfterSuccessCount))
            {
                throw new IOException("Simulated atomic replace / disk full failure.");
            }
            _inner.WriteAtomicFlushed(targetPath, content);
        }
        public void DeleteQuietly(string path) => _inner.DeleteQuietly(path);
        public void EnsureDirectory(string targetPath) => _inner.EnsureDirectory(targetPath);
        public bool ProbeWrite(string targetPath) => !FailWrite && _inner.ProbeWrite(targetPath);
    }

    private static void TestSliceAOemUnavailableThenReconnect()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var sys = new MockSystemInfoReader();
            var oemOnline = new MockRazerOemControlBackend { CurrentPerfPreset = RazerSafePerfPreset.Silent, BatteryChargeLimitPercent = 100 };
            var execOnline = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oemOnline);
            var ctx = ValidLevel1Ctx(PowerSourceKind.UsbPdLimited) with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(execOnline.SetOemFanManualRpm(2400, ctx, 54, 44).Succeeded, "Manual fan apply should succeed.");
            Assert(execOnline.SetOemBatteryChargeLimit(80, ctx).Succeeded, "Battery care apply should succeed.");

            // Reopen a fresh journal instance with OEM backend unavailable.
            var journalReopen = new RecoveryJournal(jPath);
            var execOffline = new SafeExecutor(new SafeCore(), journalReopen, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, razerOem: null);
            RestoreSummary offSummary = execOffline.RestoreAllDetailed();
            Assert(!offSummary.IsComplete && offSummary.PendingCount >= 2, "OEM-only journal must NOT complete when backend is unavailable.");
            Assert(offSummary.Unresolved.All(r => r.Outcome == RestoreResourceOutcome.Deferred), "Unavailable OEM resources must be Deferred.");
            Assert(journalReopen.ReadDetailed().Data.HasFanSafetyObligation, "Fan obligation must survive failed offline restore.");
            Assert(journalReopen.ReadDetailed().Data.PowerTrayModifiedBatteryLimit, "Battery care obligation must survive failed offline restore.");

            // Reconnect and retry -> must restore and clear cleanly.
            var execReconnected = new SafeExecutor(new SafeCore(), new RecoveryJournal(jPath), new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oemOnline);
            RestoreSummary onSummary = execReconnected.RestoreAllDetailed();
            Assert(onSummary.IsComplete && onSummary.PendingCount == 0, "Reconnect restore must complete.");
            Assert(oemOnline.CurrentFanMode == "Auto" && oemOnline.CurrentPerfPreset == RazerSafePerfPreset.Silent, "Fan and Silent preset must restore.");
            Assert(oemOnline.BatteryChargeLimitPercent == 100, "Battery care must restore to 100%.");
            Assert(new RecoveryJournal(jPath).ReadDetailed().IsClean, "Journal must be clean after full restore.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceAMixedWindowsOkOemFailIdempotent()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var power = new MockPowerBackend();
            var oem = new MockRazerOemControlBackend { CurrentPerfPreset = RazerSafePerfPreset.Balanced };
            var sys = new MockSystemInfoReader();
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            var ctx = ValidLevel1Ctx(PowerSourceKind.UsbPdLimited) with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, false).Succeeded, "Scheme apply failed.");
            Assert(exec.SetOemFanManualRpm(2600, ctx, 50, 42).Succeeded, "Manual fan apply failed.");

            oem.FailNextWrite = true;
            int oemWritesBefore = oem.WriteCount;
            RestoreSummary first = exec.RestoreAllDetailed();
            Assert(!first.IsComplete, "Mixed restore must stay incomplete when OEM fan fails.");
            Assert(first.Resources.Any(r => r.ResourceId == "RestorePowerScheme" && r.Outcome == RestoreResourceOutcome.Restored), "Windows scheme must restore independently.");
            Assert(first.Resources.Any(r => r.ResourceId == "RestoreOemFanManual" && r.Outcome == RestoreResourceOutcome.Failed), "OEM fan failure must be reported.");
            Assert(power.ActiveSchemeGuid == power.OriginalSchemeGuid, "Original scheme must be active.");
            Assert(!new RecoveryJournal(jPath).ReadDetailed().Data.PowerTrayModifiedScheme, "Already-restored scheme flag must be cleared on disk.");
            Assert(new RecoveryJournal(jPath).ReadDetailed().Data.HasFanSafetyObligation, "Failed OEM fan flag must stay persisted.");

            // Retry with OEM working -> must NOT replay power scheme!
            oem.FailNextWrite = false;
            RestoreSummary second = exec.RestoreAllDetailed();
            Assert(second.IsComplete, "Second restore must succeed.");
            Assert(!second.Resources.Any(r => r.ResourceId == "RestorePowerScheme"), "Already-restored power scheme must NOT be replayed.");
            Assert(oem.WriteCount == oemWritesBefore + 1, "Exactly one OEM Auto write should run on retry.");

            // Third restore -> verified no-op with zero backend writes!
            RestoreSummary third = exec.RestoreAllDetailed();
            Assert(third.IsComplete && third.IsVerifiedNoOp, "Third restore must be a verified no-op.");
            Assert(oem.WriteCount == oemWritesBefore + 1, "No-op restore must perform zero OEM writes.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceAMissingOriginalStaysOutstanding()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var sys = new MockSystemInfoReader();
            var data = new RecoveryJournalData
            {
                HardwareFingerprint = sys.Fingerprint,
                DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(sys.Fingerprint),
                PowerTrayModifiedRefreshRate = true,
                OriginalPrimaryRefreshHz = null,
                PowerTrayModifiedOemFan = true,
                OriginalOemPerfMode = null,
                PowerTrayModifiedOverlay = true,
                OriginalAcOverlay = WindowsPowerModeOverlay.Balanced,
                OriginalDcOverlay = null,
            };
            Assert(journal.TrySave(data, out _), "Seed journal save failed.");
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, new MockRazerOemControlBackend());
            RestoreSummary summary = exec.RestoreAllDetailed();
            Assert(!summary.IsComplete && summary.PendingCount == 3, "Missing originals must remain outstanding.");
            Assert(summary.Unresolved.All(r => r.Outcome == RestoreResourceOutcome.MissingOriginal), "Every missing-original item must report MissingOriginal.");
            Assert(journal.ReadDetailed().Data.HasAnyRecordedChanges, "Journal must NOT be cleared when originals are missing.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceAWrongDeviceRefusesWrites()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var sysOrig = new MockSystemInfoReader();
            var oemOrig = new MockRazerOemControlBackend { CurrentPerfPreset = RazerSafePerfPreset.Silent };
            var powerOrig = new MockPowerBackend();
            var execOrig = new SafeExecutor(new SafeCore(), journal, powerOrig, new MockDisplayBackend(), new MockGpuPreferenceStore(), sysOrig, oemOrig);
            var ctx = ValidLevel1Ctx(PowerSourceKind.UsbPdLimited) with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };
            Assert(execOrig.SetOemFanManualRpm(2400, ctx, 52, 42).Succeeded, "Seed manual fan failed.");
            Assert(execOrig.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, false).Succeeded, "Seed scheme failed.");

            var sysOther = new MockSystemInfoReader { Fingerprint = sysOrig.Fingerprint with { BiosVersion = "9.99", Model = "OtherLaptop" } };
            var oemOther = new MockRazerOemControlBackend();
            var powerOther = new MockPowerBackend();
            var execOther = new SafeExecutor(new SafeCore(), new RecoveryJournal(jPath), powerOther, new MockDisplayBackend(), new MockGpuPreferenceStore(), sysOther, oemOther);
            RestoreSummary summary = execOther.RestoreAllDetailed();
            Assert(!summary.IsComplete && summary.Unresolved.All(r => r.Outcome == RestoreResourceOutcome.Deferred), "Mismatched device must defer all writes.");
            Assert(oemOther.WriteCount == 0 && powerOther.WriteCount == 0, "ZERO writes allowed to mismatched replacement hardware.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceACorruptEmptyUnsupportedIoErrors()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var sys = new MockSystemInfoReader();
            var power = new MockPowerBackend();

            // 1. Corrupt / truncated JSON
            File.WriteAllText(jPath, "{ \"schemaVersion\": 2, \"powerTray");
            var jCorrupt = new RecoveryJournal(jPath);
            var rCorrupt = jCorrupt.ReadDetailed();
            Assert(rCorrupt.Status == JournalReadStatus.Corrupt && !rCorrupt.IsReadable && !rCorrupt.IsClean, "Truncated JSON must be Corrupt.");
            Assert(File.ReadAllText(jPath) == "{ \"schemaVersion\": 2, \"powerTray", "Corrupt file must be preserved untouched.");
            var execCorrupt = new SafeExecutor(new SafeCore(), jCorrupt, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), sys);
            Assert(!execCorrupt.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ValidLevel1Ctx(), false).Succeeded,
                "Modifying tx must be blocked on corrupt journal.");

            // 2. Empty file
            File.WriteAllText(jPath, "   \r\n");
            Assert(new RecoveryJournal(jPath).ReadDetailed().Status == JournalReadStatus.Corrupt, "Empty file must be Corrupt.");

            // 3. Unsupported schema version
            File.WriteAllText(jPath, "{\"schemaVersion\":99}");
            Assert(new RecoveryJournal(jPath).ReadDetailed().Status == JournalReadStatus.UnsupportedSchema, "Unknown schema must be UnsupportedSchema.");

            // 4. Access denied / I/O error on read
            var faulty = new FaultyJournalFileOps { FailReadAccessDenied = true };
            var jIo = new RecoveryJournal(jPath, faulty);
            Assert(jIo.ReadDetailed().Status == JournalReadStatus.IoError, "Access denied must map to IoError.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceAFinalWriteFailureRetainsObligation()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var faulty = new FaultyJournalFileOps();
            var journal = new RecoveryJournal(jPath, faulty);
            var power = new MockPowerBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());

            Assert(exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ValidLevel1Ctx(), false).Succeeded, "Apply failed.");

            // Fail every write during restore -> restore MUST report failure and retain the prior durable obligation on disk!
            faulty.FailWrite = true;
            RestoreSummary failed = exec.RestoreAllDetailed();
            Assert(!failed.IsComplete && !string.IsNullOrWhiteSpace(failed.FinalizationError), "Save failure during restore must yield IsComplete=false and FinalizationError.");

            faulty.FailWrite = false;
            var reopened = new RecoveryJournal(jPath).ReadDetailed();
            Assert(reopened.Status == JournalReadStatus.Valid && reopened.Data.PowerTrayModifiedScheme, "Durable obligation must remain intact on disk after failed save.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceABackupValidation()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var fp = new MockSystemInfoReader().Fingerprint;
            string myKey = RecoveryJournalData.ComputeDeviceIdentityKey(fp);

            var active = new RecoveryJournalData { DeviceIdentityKey = myKey, HardwareFingerprint = fp, PowerTrayModifiedScheme = true, OriginalActiveSchemeGuid = WindowsPowerGuids.BalancedScheme };
            Assert(journal.TrySave(active, out _), "Save active failed.");
            Assert(journal.TryInspectBackup(myKey, 1, out var bk, out _) && bk is not null, "Valid active backup should pass.");
            Assert(!journal.TryInspectBackup("0000000000000000", 1, out _, out _), "Wrong device backup must be rejected.");
            Assert(!journal.TryInspectBackup(myKey, active.Generation + 5, out _, out _), "Stale generation backup must be rejected.");

            Assert(journal.TryClear(out _), "TryClear failed.");
            Assert(!journal.TryInspectBackup(myKey, 1, out _, out _), "Completed-clean backup must never resurrect prior state.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceALegacyV11Migration()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            // Copied shape of v1.1 serializer with generic HasPendingTransaction=true and PowerTrayModifiedOemFan=true.
            string legacyJson = @"{
              ""schemaVersion"": 1,
              ""updatedAtUtc"": ""2026-12-20T01:00:00+00:00"",
              ""hardwareFingerprint"": {
                ""manufacturer"": ""Razer"",
                ""model"": ""Blade 16 - RZ09-0483"",
                ""baseBoardProduct"": ""SO690"",
                ""biosVersion"": ""2.02"",
                ""cpuName"": ""13th Gen Intel(R) Core(TM) i9-13950HX"",
                ""osBuild"": 26300
              },
              ""hasPendingTransaction"": true,
              ""pendingDescription"": ""Change something vague"",
              ""powerTrayModifiedOemFan"": true,
              ""originalOemPerfMode"": ""Silent"",
              ""powerTrayModifiedBatteryLimit"": true,
              ""originalBatteryChargeLimitPercent"": 100
            }";
            File.WriteAllText(jPath, legacyJson);
            var journal = new RecoveryJournal(jPath);
            var read = journal.ReadDetailed();
            Assert(read.Status == JournalReadStatus.Valid, "v1.1 JSON must load cleanly.");
            Assert(read.Data.HasLegacyAmbiguousPending, "Generic pending-only v1.1 record must flag HasLegacyAmbiguousPending.");
            Assert(read.Data.PowerTrayModifiedOemFan && read.Data.OriginalOemPerfMode == "Silent", "Legacy fan flag must be preserved.");
            Assert(read.Data.PowerTrayModifiedBatteryLimit && read.Data.OriginalBatteryChargeLimitPercent == 100, "Legacy battery care flag must be preserved.");

            var oem = new MockRazerOemControlBackend { CurrentFanMode = "Manual", CurrentPerfPreset = RazerSafePerfPreset.Balanced, BatteryChargeLimitPercent = 80 };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            RestoreSummary summary = exec.RestoreAllDetailed();
            Assert(!summary.IsComplete, "Ambiguous legacy pending record must block clean completion.");
            Assert(summary.Unresolved.Any(r => r.Outcome == RestoreResourceOutcome.AmbiguousLegacy), "Must report AmbiguousLegacy explicitly.");
            Assert(oem.CurrentFanMode == "Auto" && oem.BatteryChargeLimitPercent == 100, "Known structured legacy OEM items must still recover.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceACrossProcessMutexAndAbandoned()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            string mutexName = journal.MutexName;

            using var ready = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            Exception? holderErr = null;
            var holder = new Thread(() =>
            {
                try
                {
                    using var m = new Mutex(false, mutexName);
                    m.WaitOne();
                    ready.Set();
                    release.Wait();
                    m.ReleaseMutex();
                }
                catch (Exception ex) { holderErr = ex; }
            });
            holder.Start();
            Assert(ready.Wait(TimeSpan.FromSeconds(5)), "Mutex holder failed to start.");

            bool gotBusy = !journal.TryAcquireTransactionScope(TimeSpan.FromMilliseconds(150), out var scope, out string err, out _);
            release.Set();
            holder.Join();
            scope?.Dispose();
            Assert(holderErr is null, $"Holder threw: {holderErr}");
            Assert(gotBusy && err.Contains("Another Power Tray process", StringComparison.OrdinalIgnoreCase), "Competing lock must return busy message.");

            // Acquire again once released -> succeeds cleanly.
            Assert(journal.TryAcquireTransactionScope(TimeSpan.FromSeconds(1), out var scope2, out _, out bool abandoned), "Lock should be free after release.");
            scope2?.Dispose();
            Assert(!abandoned, "Normal release should not report abandoned.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceAEmergencyAutoPreservesUnrelatedFlags()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var sys = new MockSystemInfoReader();
            var oem = new MockRazerOemControlBackend { CurrentFanMode = "Auto", CurrentPerfPreset = RazerSafePerfPreset.Silent, BatteryChargeLimitPercent = 100 };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            var ctx = ValidLevel1Ctx(PowerSourceKind.UsbPdLimited) with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(exec.SetOemFanManualRpm(2400, ctx, 50, 40).Succeeded, "Manual fan failed.");
            var d = journal.ReadDetailed().Data;
            d.PendingScheme = true;
            d.PowerTrayModifiedBatteryLimit = true;
            d.OriginalBatteryChargeLimitPercent = 100;
            Assert(journal.TrySave(d, out _), "Seed unrelated flags failed.");

            OperationResult rev = exec.EmergencyRevertFanToAuto("CPU hit 82C.");
            Assert(rev.Succeeded && oem.CurrentFanMode == "Auto", "Emergency Auto must succeed.");
            var after = journal.ReadDetailed().Data;
            Assert(!after.HasFanSafetyObligation, "Manual fan obligation should clear after confirmed Auto.");
            Assert(after.PendingScheme && after.HasPendingTransaction, "Unrelated PendingScheme must NOT be cleared by EmergencyRevertFanToAuto.");
            Assert(after.PowerTrayModifiedBatteryLimit, "Unrelated Battery Care flag must NOT be cleared.");
            Assert(after.PowerTrayModifiedOemFan, "Original Silent preset obligation must remain when emergency forced Balanced.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceAInterruptedFanAndUnreadableLiveEmergency()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            File.WriteAllText(jPath, "{broken");
            var oem = new MockRazerOemControlBackend { CurrentFanMode = "Manual", CurrentManualRpm = 2200, CurrentPerfPreset = RazerSafePerfPreset.Balanced };
            var exec = new SafeExecutor(new SafeCore(), new RecoveryJournal(jPath), new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            RestoreSummary summary = exec.RestoreAllDetailed();
            Assert(!summary.IsComplete, "Unreadable journal must keep restore incomplete.");
            Assert(oem.CurrentFanMode == "Auto", "Live emergency Auto must still run on verified Manual device even with corrupt journal.");
            Assert(File.ReadAllText(jPath) == "{broken", "Corrupt journal file must remain untouched.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceANoInventedOverlayOriginal()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var power = new UnreadableOverlayMockPower();
            var exec = new SafeExecutor(new SafeCore(), new RecoveryJournal(jPath), power, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            OperationResult res = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.BalancedWithOverlay, ValidLevel1Ctx(), false);
            Assert(!res.Succeeded && power.WriteCount == 0, "Must abort instead of inventing Balanced overlay when read fails.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class UnreadableOverlayMockPower : IPowerBackend
    {
        private readonly MockPowerBackend _inner = new();
        public int WriteCount => _inner.WriteCount;
        public IReadOnlyList<PowerSchemeInfo> ListSchemes() => _inner.ListSchemes();
        public PowerPlanSettingsSnapshot? ReadActiveSchemeSettings() => _inner.ReadActiveSchemeSettings();
        public PowerPlanSettingsSnapshot? ReadSchemeSettings(Guid schemeGuid) => _inner.ReadSchemeSettings(schemeGuid);
        public bool TryGetOrCreateManagedScheme(Guid baseSchemeGuid, out Guid managedSchemeGuid, out string error, Guid? knownManagedSchemeGuid = null) => _inner.TryGetOrCreateManagedScheme(baseSchemeGuid, out managedSchemeGuid, out error, knownManagedSchemeGuid);
        public bool TryApplyPolicyToScheme(Guid schemeGuid, ProfilePolicy policy, out string error, ProfilePolicy? dcPolicy = null) => _inner.TryApplyPolicyToScheme(schemeGuid, policy, out error, dcPolicy);
        public bool TryActivateScheme(Guid schemeGuid, out string error) => _inner.TryActivateScheme(schemeGuid, out error);
        public bool TrySetPowerModeOverlays(WindowsPowerModeOverlay acOverlay, WindowsPowerModeOverlay dcOverlay, out string error) => _inner.TrySetPowerModeOverlays(acOverlay, dcOverlay, out error);
        public bool TryReadPowerModeOverlays(out WindowsPowerModeOverlay? acOverlay, out WindowsPowerModeOverlay? dcOverlay) { acOverlay = null; dcOverlay = null; return false; }
        public bool VerifyPolicyApplied(Guid schemeGuid, ProfilePolicy expectedPolicy, out string details, ProfilePolicy? expectedDcPolicy = null) => _inner.VerifyPolicyApplied(schemeGuid, expectedPolicy, out details, expectedDcPolicy);
    }

    private sealed class FakeRazerHidExchange : IRazerHidExchange
    {
        public bool IsAvailable { get; set; } = true;
        public int FailWriteStep { get; set; } = -1;
        public RazerHidFailureKind FailWriteKind { get; set; } = RazerHidFailureKind.None;
        public int FailQueryStep { get; set; } = -1;
        public int Zone1SetpointRpm { get; set; } = -1; // -1 => mirror last written
        public int Zone2SetpointRpm { get; set; } = -1;
        public string Zone1Perf { get; set; } = "Balanced";
        public string Zone2Perf { get; set; } = "Balanced";
        public string Zone1Fan { get; set; } = "Auto";
        public string Zone2Fan { get; set; } = "Auto";
        public int WriteCalls { get; private set; }
        public int QueryCalls { get; private set; }
        private int _writtenZ1Rpm;
        private int _writtenZ2Rpm;

        public RazerHidWriteResult WriteAudited(RazerAuditedWriteCommand command, byte[] args, byte? zone)
        {
            WriteCalls++;
            if (WriteCalls == FailWriteStep)
            {
                return RazerHidWriteResult.Fail(FailWriteKind, zone, $"Injected write failure at step {WriteCalls}.");
            }

            if (command == RazerAuditedWriteCommand.SetPerfAndFanMode)
            {
                string perf = args[2] == 0 ? "Balanced" : args[2] == 2 ? "Performance" : "Silent";
                string fan = args[3] == 0 ? "Auto" : "Manual";
                if (args[1] == 1) { Zone1Perf = perf; Zone1Fan = fan; }
                else { Zone2Perf = perf; Zone2Fan = fan; }
            }
            else if (command == RazerAuditedWriteCommand.SetFanManualRpm)
            {
                if (args[1] == 1) _writtenZ1Rpm = args[2] * 100;
                else _writtenZ2Rpm = args[2] * 100;
            }
            return RazerHidWriteResult.Ok();
        }

        public bool TryQueryReadOnly(
            RazerReadOnlyCommand command,
            byte[] args,
            byte? zone,
            out byte[] replyArgs,
            out RazerHidFailureKind failureKind,
            out string error)
        {
            QueryCalls++;
            if (QueryCalls == FailQueryStep)
            {
                replyArgs = Array.Empty<byte>();
                failureKind = RazerHidFailureKind.Timeout;
                error = $"Injected query failure at step {QueryCalls}.";
                return false;
            }

            failureKind = RazerHidFailureKind.None;
            error = string.Empty;
            if (command == RazerReadOnlyCommand.GetPerfAndFanMode)
            {
                string p = args[1] == 1 ? Zone1Perf : Zone2Perf;
                string f = args[1] == 1 ? Zone1Fan : Zone2Fan;
                byte pb = p == "Balanced" ? (byte)0 : p == "Performance" ? (byte)2 : (byte)5;
                byte fb = f == "Auto" ? (byte)0 : (byte)1;
                replyArgs = new byte[] { 0, args[1], pb, fb };
                return true;
            }

            if (command == RazerReadOnlyCommand.GetFanSetpoint)
            {
                int rpm = args[1] == 1
                    ? (Zone1SetpointRpm >= 0 ? Zone1SetpointRpm : _writtenZ1Rpm)
                    : (Zone2SetpointRpm >= 0 ? Zone2SetpointRpm : _writtenZ2Rpm);
                replyArgs = new byte[] { 0, args[1], (byte)(rpm / 100) };
                return true;
            }

            replyArgs = Array.Empty<byte>();
            return false;
        }

        public void DelayMs(int ms) { }
    }

    private static void TestCoolingZoneRecovery()
    {
        var ec = new FakeRazerHidExchange { Zone1Fan = "Manual", Zone2Fan = "Manual", FailWriteStep = 1 };
        var result = RazerBlade16FanTransaction.SetFanAuto(ec, RazerSafePerfPreset.Balanced);
        Assert(!result.Succeeded && result.FailedZone == 1 && ec.Zone1Fan == "Manual" && ec.Zone2Fan == "Auto",
            "A failed first zone must not strand the second zone or report success.");
        foreach (var preset in new[] { RazerSafePerfPreset.Balanced, RazerSafePerfPreset.Silent, RazerSafePerfPreset.Performance })
        {
            Assert(RazerBlade16FanTransaction.SetFanAuto(ec, preset).Succeeded &&
                ec.Zone1Fan == "Auto" && ec.Zone2Fan == "Auto" && ec.Zone1Perf == preset.ToString() && ec.Zone2Perf == preset.ToString(),
                "Both zones must return to the requested preset with OEM fan curves.");
            Assert(RazerBlade16FanTransaction.SetFanManualRpm(ec, 2500).Succeeded, "Failed to engage manual between presets.");
        }
    }

    private static void TestCoolingGuard()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new ScriptedOemBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var clock = new MockClock();
            var mono = new MockMonotonicClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };
            int checks = 0;
            var cancelled = coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true, () => ++checks == 1);
            Assert(!cancelled.Succeeded && oem.ManualWrites == 0 && !journal.ReadDetailed().Data.HasFanSafetyObligation,
                "A stale session must not dispatch a pending target or leave a phantom recovery obligation.");
            foreach (string fault in new[] { "missing", "hot", "disabled" })
            {
                Assert(coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true).Succeeded,
                    "Failed to engage supervised manual control.");
                if (fault == "missing") mono.AdvanceSeconds(10.1);
                var result = coord.EvaluateTelemetryTick(null, null, 55, mono.ElapsedSeconds,
                    fault == "missing" ? null : fault == "hot" ? 78 : 44, mono.ElapsedSeconds,
                    fault != "disabled", clock.UtcNow, updateFanTach: false);
                Assert(result is { Succeeded: true } && coord.GetStatus().State == FanControlState.AutoConfirmed &&
                    oem.FanMode == "Auto" && !journal.ReadDetailed().Data.HasFanSafetyObligation,
                    $"Failed to release manual speed for {fault} telemetry.");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceBFanTransactionEveryStage()
    {
        // Write step 1 (mode Z1) fails
        var f1 = new FakeRazerHidExchange { FailWriteStep = 1 };
        var r1 = RazerBlade16FanTransaction.SetFanManualRpm(f1, 2400);
        Assert(!r1.Succeeded && r1.FailureKind == RazerHidFailureKind.ModeWriteFailed && r1.FailedZone == 1, "Mode Z1 failure expected.");

        // Write step 2 (mode Z2) fails
        var f2 = new FakeRazerHidExchange { FailWriteStep = 2 };
        var r2 = RazerBlade16FanTransaction.SetFanManualRpm(f2, 2400);
        Assert(!r2.Succeeded && r2.FailureKind == RazerHidFailureKind.ModeWriteFailed && r2.FailedZone == 2, "Mode Z2 failure expected.");

        // Write step 3 (setpoint Z1) fails
        var f3 = new FakeRazerHidExchange { FailWriteStep = 3 };
        var r3 = RazerBlade16FanTransaction.SetFanManualRpm(f3, 2400);
        Assert(!r3.Succeeded && r3.FailureKind == RazerHidFailureKind.SetpointWriteFailed && r3.FailedZone == 1, "Setpoint Z1 failure expected.");

        // Write step 4 (setpoint Z2) fails
        var f4 = new FakeRazerHidExchange { FailWriteStep = 4 };
        var r4 = RazerBlade16FanTransaction.SetFanManualRpm(f4, 2400);
        Assert(!r4.Succeeded && r4.FailureKind == RazerHidFailureKind.SetpointWriteFailed && r4.FailedZone == 2, "Setpoint Z2 failure expected.");

        // Zone 2 setpoint read-back mismatch
        var f5 = new FakeRazerHidExchange { Zone2SetpointRpm = 2000 };
        var r5 = RazerBlade16FanTransaction.SetFanManualRpm(f5, 2400);
        Assert(!r5.Succeeded && r5.FailureKind == RazerHidFailureKind.SetpointReadBackFailed && r5.FailedZone == 2, "Zone 2 mismatch must fail.");

        // Zone 1 setpoint below target (cut-off write) MUST fail
        var f6 = new FakeRazerHidExchange { Zone1SetpointRpm = 2000 };
        var r6 = RazerBlade16FanTransaction.SetFanManualRpm(f6, 2400);
        Assert(!r6.Succeeded && r6.FailureKind == RazerHidFailureKind.SetpointReadBackFailed && r6.FailedZone == 1, "Zone 1 below target must fail.");

        // Documented 0x029F quirk: EC raises Zone 1 above target (3500 >= 2400) while Zone 2 == 2400 -> SUCCEEDS!
        var f7 = new FakeRazerHidExchange { Zone1SetpointRpm = 3500 };
        var r7 = RazerBlade16FanTransaction.SetFanManualRpm(f7, 2400);
        Assert(r7.Succeeded, "EC-raised Zone 1 setpoint above requested RPM must pass when Zone 2 matches.");
    }

    private static void TestSliceBZeroWritesOnJournalFail()
    {
        string dir = NewTempDir();
        try
        {
            var faulty = new FaultyJournalFileOps { FailWrite = true };
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"), faulty);
            var oem = new MockRazerOemControlBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var clock = new MockClock();
            var mono = new MockMonotonicClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            var res = coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!res.Succeeded && oem.WriteCount == 0, "Zero manual writes may be sent if pre-write persistence fails.");
            Assert(coord.GetStatus().State == FanControlState.NoManualRequest, "State must remain NoManualRequest.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ScriptedOemBackend : IRazerOemControlBackend
    {
        public bool IsVerifiedBlade16Available { get; set; } = true;
        public int AutoFailRemaining { get; set; }
        public bool FailManual { get; set; }
        public int ManualWrites { get; private set; }
        public int CurveWrites { get; private set; }
        public bool TryUpdateFanTarget(int previousRpm, int rpm, out string error)
        {
            CurveWrites++;
            return TrySetFanManualRpm(rpm, out error);
        }
        public int AutoWrites { get; private set; }
        public string FanMode { get; set; } = "Auto";
        public RazerSafePerfPreset Perf { get; set; } = RazerSafePerfPreset.Balanced;

        public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error)
        {
            AutoWrites++;
            if (AutoFailRemaining > 0)
            {
                AutoFailRemaining--;
                error = "Simulated EC Auto failure.";
                return false;
            }
            FanMode = "Auto";
            Perf = perfPreset;
            error = string.Empty;
            return true;
        }

        public bool TrySetFanManualRpm(int rpm, out string error)
        {
            ManualWrites++;
            if (FailManual)
            {
                FanMode = "Manual"; // simulate partial write leaving EC in Manual!
                error = "Simulated partial manual write failure.";
                return false;
            }
            FanMode = "Manual";
            error = string.Empty;
            return true;
        }

        public bool TrySetBatteryChargeLimit(int percent, out string error) { error = string.Empty; return true; }
        public bool TrySetKeyboardBrightness(int percent, out string error) { error = string.Empty; return true; }
        public bool TrySetLidLogoPower(bool enabled, out string error) { error = string.Empty; return true; }
        public bool TryReadBatteryChargeLimit(out int percent) { percent = 100; return true; }
        public bool TryReadKeyboardBrightness(out int percent) { percent = 50; return true; }
        public bool TryReadLidLogoPower(out bool enabled) { enabled = true; return true; }
        public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode) { perfMode = Perf.ToString(); fanMode = FanMode; return true; }
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            state = new RazerDualZoneFanModeState(Perf.ToString(), FanMode, Perf.ToString(), FanMode);
            return true;
        }
    }

    private static void TestSliceBFailWithRollbackAndRecoveryPending()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new ScriptedOemBackend { FailManual = true, AutoFailRemaining = 0 };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var clock = new MockClock();
            var mono = new MockMonotonicClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var notifications = new List<(string Title, string Body)>();
            coord.NotificationRequested += (t, b) => notifications.Add((t, b));
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            // Case 1: manual write fails, immediate Auto rollback succeeds -> STILL reported as Failed!
            var r1 = coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!r1.Succeeded && r1.RolledBack, "Failed manual request must still return Failed even when Auto rollback succeeded.");
            Assert(coord.GetStatus().State == FanControlState.AutoConfirmed && notifications.Count == 0, "Rolled-back manual failure should settle in AutoConfirmed with zero false notifications.");

            // Case 2: manual write fails AND immediate Auto rollback fails -> RecoveryPending + single entry notification!
            oem.AutoFailRemaining = 1;
            var r2 = coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!r2.Succeeded && !r2.RolledBack, "Failed rollback must report RolledBack=false.");
            Assert(coord.GetStatus().State == FanControlState.RecoveryPending, "Unconfirmed rollback must enter RecoveryPending.");
            Assert(coord.GetStatus().BlocksManualRequests, "RecoveryPending must block new manual requests.");
            Assert(journal.ReadDetailed().Data.HasFanSafetyObligation, "Durable fan obligation must stay persisted.");
            var blocked = coord.RequestManualRpm(2600, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!blocked.Succeeded && oem.ManualWrites == 2, "New manual requests must be blocked in RecoveryPending.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceBBackoffAndNotificationDedup()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new ScriptedOemBackend { AutoFailRemaining = 2 };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var clock = new MockClock();
            var mono = new MockMonotonicClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var notes = new List<(string Title, string Body)>();
            coord.NotificationRequested += (t, b) => notes.Add((t, b));
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true).Succeeded, "Manual apply failed.");

            // Watchdog trips at CPU 82C -> Auto attempt #1 fails (schedules +1s)
            var t1 = coord.EvaluateTelemetryTick(2400, 2400, 82, mono.ElapsedSeconds, 50, mono.ElapsedSeconds, true, clock.UtcNow);
            Assert(t1 is { Succeeded: false }, "Attempt 1 must fail.");
            Assert(coord.GetStatus().State == FanControlState.RecoveryPending && notes.Count == 1, "Entry notification must fire ONCE.");
            Assert(notes[0].Title.Contains("Unconfirmed", StringComparison.OrdinalIgnoreCase), "Must NOT announce success on failed Auto.");

            // Before +1s backoff expires -> must NOT retry early
            mono.AdvanceSeconds(0.5); clock.Advance(TimeSpan.FromSeconds(0.5));
            Assert(coord.EvaluateTelemetryTick(2400, 2400, 80, mono.ElapsedSeconds, 50, mono.ElapsedSeconds, true, clock.UtcNow) is null, "Must respect 1s backoff.");

            // At +1s -> Auto attempt #2 fails (schedules +2s), notification NOT duplicated
            mono.AdvanceSeconds(0.6); clock.Advance(TimeSpan.FromSeconds(0.6));
            var t2 = coord.EvaluateTelemetryTick(2400, 2400, 80, mono.ElapsedSeconds, 50, mono.ElapsedSeconds, true, clock.UtcNow);
            Assert(t2 is { Succeeded: false } && notes.Count == 1, "Second failure must NOT duplicate notification.");

            // Before +2s -> held back
            mono.AdvanceSeconds(1.5); clock.Advance(TimeSpan.FromSeconds(1.5));
            Assert(coord.EvaluateTelemetryTick(2400, 2400, 80, mono.ElapsedSeconds, 50, mono.ElapsedSeconds, true, clock.UtcNow) is null, "Must respect 2s backoff.");

            // At +2s -> Auto attempt #3 succeeds -> AutoConfirmed + single resolved notification!
            mono.AdvanceSeconds(0.6); clock.Advance(TimeSpan.FromSeconds(0.6));
            var t3 = coord.EvaluateTelemetryTick(2400, 2400, 80, mono.ElapsedSeconds, 50, mono.ElapsedSeconds, true, clock.UtcNow);
            Assert(t3 is { Succeeded: true }, "Attempt 3 should succeed.");
            Assert(coord.GetStatus().State == FanControlState.AutoConfirmed, "Must settle in AutoConfirmed.");
            Assert(notes.Count == 2 && notes[1].Title.Contains("Returned", StringComparison.OrdinalIgnoreCase), "Resolved notification must fire ONCE after success.");
            Assert(!journal.ReadDetailed().Data.HasFanSafetyObligation, "Journal fan obligation must clear after confirmed Auto.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceBMonotonicWatchdogBoundaries()
    {
        var mono = new MockMonotonicClock();
        var clock = new MockClock();
        var wd = new OemThermalWatchdog(mono);
        wd.SetManualFan(2400, clock.UtcNow, mono.ElapsedSeconds);

        // CPU 81 / GPU 77 OK; CPU 82 or GPU 78 triggers
        Assert(!wd.EvaluateMonotonic(mono.ElapsedSeconds, clock.UtcNow, 81, mono.ElapsedSeconds, 77, mono.ElapsedSeconds, true).MustRevertToAuto, "81/77 must stay allowed.");
        Assert(wd.EvaluateMonotonic(mono.ElapsedSeconds, clock.UtcNow, 82, mono.ElapsedSeconds, 70, mono.ElapsedSeconds, true).MustRevertToAuto, "CPU 82 must revert.");
        Assert(wd.EvaluateMonotonic(mono.ElapsedSeconds, clock.UtcNow, 70, mono.ElapsedSeconds, 78, mono.ElapsedSeconds, true).MustRevertToAuto, "GPU 78 must revert.");

        // Stale boundary: cached timestamp stays 0.0 even while now advances to 9.9 then 10.0
        double capturedAt = mono.ElapsedSeconds;
        mono.AdvanceSeconds(9.9);
        Assert(!wd.EvaluateMonotonic(mono.ElapsedSeconds, clock.UtcNow, 55, capturedAt, 45, capturedAt, true).MustRevertToAuto, "9.9s stale must not revert yet.");
        mono.AdvanceSeconds(0.1);
        Assert(wd.EvaluateMonotonic(mono.ElapsedSeconds, clock.UtcNow, 55, capturedAt, 45, capturedAt, true).MustRevertToAuto, "10.0s cached repaint MUST revert.");

        // Single missing sensor (CPU fresh, GPU missing >= 10s) MUST revert!
        double tNow = mono.ElapsedSeconds;
        Assert(wd.EvaluateMonotonic(tNow, clock.UtcNow, 55, tNow, null, null, true).MustRevertToAuto, "Missing GPU sensor >=10s must revert even when CPU is fresh.");
    }

    private static void TestSliceBSuspendResumeAndQuiesce()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new ScriptedOemBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true).Succeeded, "Manual apply failed.");
            var sus = coord.HandleSuspend();
            Assert(sus is { Succeeded: true } && coord.GetStatus().State == FanControlState.AutoConfirmed, "Suspend must revert manual fans to Auto.");

            // Quiesce blocks any post-shutdown manual writes (zero post-disposal I/O)
            int writesBefore = oem.ManualWrites;
            coord.QuiesceNewManualWrites();
            var afterQuiesce = coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!afterQuiesce.Succeeded && oem.ManualWrites == writesBefore, "Quiesced coordinator must send zero manual writes.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceBFailedReplacementAndPresetKeepsSupervision()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new ScriptedOemBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true).Succeeded, "Initial manual apply failed.");
            // Pre-check SafeCore rejection on replacement (e.g. out-of-range RPM 1000) MUST retain 2400 RPM supervision!
            var bad = coord.RequestManualRpm(1000, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!bad.Succeeded && coord.GetStatus().State == FanControlState.ManualConfirmed && coord.GetStatus().ConfirmedRpm == 2400,
                "Rejected replacement must preserve existing 2400 RPM supervision.");

            // Failed preset change (Performance on USB-C) must NOT clear manual supervision!
            var badPreset = coord.ApplySafePerfPreset(RazerSafePerfPreset.Performance, ctx);
            Assert(!badPreset.Succeeded && coord.GetStatus().State == FanControlState.ManualConfirmed,
                "Failed preset switch must retain manual supervision.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceBCommitFailureTriggersAuto()
    {
        string dir = NewTempDir();
        try
        {
            // Write #1 + #2 = pre-write journal + backup; Write #3 = post-write commit -> fail!
            var faulty = new FaultyJournalFileOps { FailWriteAfterSuccessCount = 2 };
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"), faulty);
            var oem = new ScriptedOemBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            var res = exec.SetOemFanManualRpm(2400, ctx, 55, 44);
            Assert(!res.Succeeded && oem.AutoWrites >= 1, "Journal commit failure after manual write must trigger immediate Auto revert.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestSliceBStaleCompletionCannotOverwriteAuto()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            using var enteredWrite = new ManualResetEventSlim(false);
            using var releaseWrite = new ManualResetEventSlim(false);
            var oem = new BlockingOemBackend(enteredWrite, releaseWrite);
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            var manualTask = Task.Factory.StartNew(
                () => coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert(enteredWrite.Wait(TimeSpan.FromSeconds(5)), "Manual apply never reached backend.");

            // Emergency Auto fires concurrently and deterministically bumps _epoch (State == ReturningToAuto) before manual is released!
            var autoTask = Task.Factory.StartNew(
                () => coord.RequestAutoRevert("Emergency CPU 82C."),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert(SpinWait.SpinUntil(() => coord.GetStatus().State == FanControlState.ReturningToAuto, TimeSpan.FromSeconds(5)),
                "Emergency Auto revert never transitioned coordinator to ReturningToAuto.");
            releaseWrite.Set();
            var manualRes = manualTask.Result;
            var autoRes = autoTask.Result;
            Assert(autoRes.Succeeded, $"Emergency Auto should succeed: {autoRes.Message}");
            Assert(!manualRes.Succeeded, "Superseded stale manual completion must NOT report success over emergency Auto.");
            Assert(coord.GetStatus().State == FanControlState.AutoConfirmed, "Final state must stay AutoConfirmed.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class BlockingOemBackend : IRazerOemControlBackend
    {
        private readonly ManualResetEventSlim _entered;
        private readonly ManualResetEventSlim _release;
        public BlockingOemBackend(ManualResetEventSlim entered, ManualResetEventSlim release)
        {
            _entered = entered;
            _release = release;
        }
        public bool IsVerifiedBlade16Available => true;
        public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error) { error = string.Empty; return true; }
        public bool TrySetFanManualRpm(int rpm, out string error) { _entered.Set(); _release.Wait(); error = string.Empty; return true; }
        public bool TrySetBatteryChargeLimit(int percent, out string error) { error = string.Empty; return true; }
        public bool TrySetKeyboardBrightness(int percent, out string error) { error = string.Empty; return true; }
        public bool TrySetLidLogoPower(bool enabled, out string error) { error = string.Empty; return true; }
        public bool TryReadBatteryChargeLimit(out int percent) { percent = 100; return true; }
        public bool TryReadKeyboardBrightness(out int percent) { percent = 50; return true; }
        public bool TryReadLidLogoPower(out bool enabled) { enabled = true; return true; }
        public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode) { perfMode = "Balanced"; fanMode = "Auto"; return true; }
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            state = new RazerDualZoneFanModeState("Balanced", "Auto", "Balanced", "Auto");
            return true;
        }
    }

    private static void TestSliceDPowerSourceWhitelist()
    {
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(Array.Empty<byte>()) == ("unknown", null, null), "Empty must be unknown.");
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(new byte[] { 0x00 }) == ("battery", null, 0x00), "0x00 must be battery.");
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(new byte[] { 0x03 }) == ("usb-c", 60, 0x03), "0x03 must be usb-c 60.");
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(new byte[] { 0x04 }) == ("usb-c", 65, 0x04), "0x04 must be usb-c 65.");
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(new byte[] { 0x07 }) == ("usb-c", 100, 0x07), "0x07 must be usb-c 100.");
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(new byte[] { 0x12 }) == ("main", 330, 0x12), "0x12 must be main 330.");
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(new byte[] { 0x10 }) == ("unknown", null, 0x10), "Unmapped 0x10 must be unknown, NOT main.");
        Assert(RazerEcProtocol.ParsePowerSourceDetailed(new byte[] { 0xFF }) == ("unknown", null, 0xFF), "Unmapped 0xFF must be unknown, NOT main.");
    }

    private static void TestSliceDGovernorRespectsFreshEcOverOemHint()
    {
        var batAc = new MockBatteryReader().Snapshot;
        var ec60 = ThermalFanSnapshot.Empty() with
        {
            EcChargerWatts = Measurement<int>.Ok(60, "Razer EC", MeasurementQuality.FirmwareReported, "W"),
            EcChargerKind = "usb-c",
            EcChargerRawCode = 0x03,
        };
        var ecUnknown = ThermalFanSnapshot.Empty() with
        {
            EcChargerKind = "unknown",
            EcChargerRawCode = 0xFF,
        };

        Assert(AdaptiveGovernor.ClassifyPowerSource(batAc, UserDeclaredAdapter.Oem330W, false, ec60) == PowerSourceKind.UsbPdLowPower,
            "Saved Oem330W declaration MUST NOT unlock full power over fresh USB-C EC evidence.");
        Assert(AdaptiveGovernor.ClassifyPowerSource(batAc, UserDeclaredAdapter.Oem330W, false, ecUnknown) == PowerSourceKind.ExternalPowerUnknown,
            "Saved Oem330W declaration MUST NOT unlock full power over unmapped/unknown EC code.");
    }

    private static void TestSliceDPowerPresentationFixtures()
    {
        DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var cfg = new AppConfig { DeclaredExternalAdapter = UserDeclaredAdapter.UsbPd100W };

        // 1. EC 60W + battery +12W (trend confirmed)
        var s60 = MakeSnapshot(t0, true, 12000) with
        {
            Battery = MakeSnapshot(t0, true, 12000).Battery with { HasCapacityTrend = true },
            ThermalOverride = ThermalFanSnapshot.Empty() with { EcChargerKind = "usb-c", EcChargerWatts = Measurement<int>.Ok(60, "EC", MeasurementQuality.FirmwareReported, "W", t0), EcChargerRawCode = 0x03 },
            CpuPowerOverride = new CpuPowerSnapshot(Measurement<double>.Ok(18.0, "RAPL", MeasurementQuality.Measured, "W", t0), Measurement<double>.Unavailable("RAPL", "W"), Measurement<double>.Unavailable("RAPL", "W")),
        };
        var p60 = PowerPresentationBuilder.Build(s60, cfg, nowUtc: t0);
        Assert(p60.SourceHeadline == "USB-C connected" && p60.IsMismatchInformational, "EC 60 vs expected 100 must flag informational mismatch.");
        Assert(p60.BatteryLabel == "Battery charging" && p60.BatteryRateText == "+12.0 W", "Battery row must show charging separately.");
        Assert(!p60.SourceHeadline.Contains("30", StringComparison.Ordinal) && p60.PartialEstimateNote!.Contains("Partial estimate from CPU and battery", StringComparison.Ordinal),
            "Partial estimate must stay out of primary headlines and use honest label.");

        // 2. EC 100W + battery +60W
        var s100 = s60 with
        {
            Battery = MakeSnapshot(t0, true, 60000).Battery with { HasCapacityTrend = true },
            ThermalOverride = ThermalFanSnapshot.Empty() with { EcChargerKind = "usb-c", EcChargerWatts = Measurement<int>.Ok(100, "EC", MeasurementQuality.FirmwareReported, "W", t0), EcChargerRawCode = 0x07 },
        };
        var p100 = PowerPresentationBuilder.Build(s100, cfg, nowUtc: t0);
        Assert(!p100.IsMismatchInformational && p100.BatteryRateText == "+60.0 W", "EC 100W matches expected 100W.");

        // 3. Unknown EC (0xFF) on AC
        var sUnk = s60 with
        {
            ThermalOverride = ThermalFanSnapshot.Empty() with { EcChargerKind = "unknown", EcChargerRawCode = 0xFF },
        };
        var pUnk = PowerPresentationBuilder.Build(sUnk, new AppConfig(), nowUtc: t0);
        Assert(pUnk.SourceHeadline == "External power connected" && pUnk.SourceDetail.Contains("0xFF", StringComparison.Ordinal), "Unknown EC code must show hex code without claiming main AC.");

        // 4. AC with -9W verified drain
        var sDrain = s60 with { Battery = MakeSnapshot(t0, true, -9000).Battery with { HasCapacityTrend = true } };
        var pDrain = PowerPresentationBuilder.Build(sDrain, cfg, nowUtc: t0);
        Assert(pDrain.FlowDirection == BatteryFlowDirection.Discharging && pDrain.BatteryRateText == "-9.0 W" && pDrain.PartialCpuPlusBatteryEstimateWatts is null,
            "Verified AC drain must show discharging and hide partial sum.");

        // 5. Single-shot questionable positive sign on <=65W AC -> Direction uncertain
        var sUnc = s60 with { Battery = MakeSnapshot(t0, true, 24000).Battery with { HasCapacityTrend = false } };
        var pUnc = PowerPresentationBuilder.Build(sUnc, cfg, nowUtc: t0);
        Assert(pUnc.FlowDirection == BatteryFlowDirection.Uncertain && pUnc.BatteryLabel == "Direction uncertain", "Unconfirmed sign must show Direction uncertain.");

        // 6. Zero near corroborated charge cap vs idle zero without corroboration
        var sCap = s60 with
        {
            Battery = MakeSnapshot(t0, true, 0).Battery with { ChargePercent = Measurement<int>.Ok(79, "Sim", MeasurementQuality.OperatingSystemReported, "%", t0), HasCapacityTrend = true },
            ThermalOverride = ThermalFanSnapshot.Empty() with { EcBatteryChargeLimitPercent = Measurement<int>.Ok(80, "EC", MeasurementQuality.FirmwareReported, "%", t0) },
        };
        Assert(PowerPresentationBuilder.Build(sCap, cfg, nowUtc: t0).FlowDirection == BatteryFlowDirection.AtChargeLimit, "Corroborated zero near 80% cap must show At charge limit.");
        var sZero = sCap with { ThermalOverride = ThermalFanSnapshot.Empty() };
        Assert(PowerPresentationBuilder.Build(sZero, cfg, nowUtc: t0).FlowDirection == BatteryFlowDirection.NoNetChange, "Uncorroborated zero must show No net change.");

        // 7. EC sensors disabled
        var pNoEc = PowerPresentationBuilder.Build(s60, cfg, nowUtc: t0, ecSensorsEnabled: false);
        Assert(pNoEc.SourceDetail.Contains("EC sensors paused", StringComparison.OrdinalIgnoreCase), "Disabled EC must explain fallback reason.");

        // 8. AC -0.1W ADC jitter stays NoNetChange while battery -0.1W stays Discharging
        var sAcJitter = s60 with { Battery = MakeSnapshot(t0, true, -100).Battery with { HasCapacityTrend = true } };
        Assert(PowerPresentationBuilder.Build(sAcJitter, cfg, nowUtc: t0).FlowDirection == BatteryFlowDirection.NoNetChange, "AC -0.1W jitter must stay NoNetChange.");
        var sBatTrickle = s60 with { Battery = MakeSnapshot(t0, false, -100).Battery with { HasCapacityTrend = true } };
        Assert(PowerPresentationBuilder.Build(sBatTrickle, cfg, nowUtc: t0).FlowDirection == BatteryFlowDirection.Discharging, "Battery -0.1W must remain Discharging.");
    }

    private static void TestSliceDSustainedMismatchTracker()
    {
        var tracker = new PowerClassMismatchTracker();
        DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        Assert(!tracker.RecordAndEvaluate(1, t0, true, "u:60"), "Sample 1 must not trigger sustained mismatch.");
        Assert(!tracker.RecordAndEvaluate(1, t0, true, "u:60"), "Duplicate cached timestamp must not count.");
        Assert(!tracker.RecordAndEvaluate(1, t0.AddSeconds(8), true, "u:60"), "Sample 2 (<15s) must not trigger.");
        Assert(!tracker.RecordAndEvaluate(1, t0.AddSeconds(12), true, "u:60"), "Sample 3 at 12s (<15s) must not trigger.");
        Assert(tracker.RecordAndEvaluate(1, t0.AddSeconds(16), true, "u:60"), ">=3 distinct samples and >=15s must trigger sustained mismatch.");
        // Generation change resets tracker
        Assert(!tracker.RecordAndEvaluate(2, t0.AddSeconds(20), true, "u:60"), "New connection generation must reset mismatch tracker.");
    }

    private static void TestSliceDCableComparisonSession()
    {
        DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        // 1. A/B/A 60 / 100 / 60
        var s1 = new CableComparisonSession(settleSeconds: 0, captureSeconds: 6);
        s1.Start("Power Tray EC class", "100 W (20 V / 5 A)", "Port C1", true, t0, 1);
        for (int i = 0; i <= 3; i++) s1.RecordSample(new(t0.AddSeconds(i * 2), 1, "usb-c", 60, 0x03, 12, true, 50, 80, "Portable", false, true), t0.AddSeconds(i * 2));
        Assert(s1.Stage == CableComparisonStage.WaitForCableB, "Should wait for cable B after A1.");
        s1.ConfirmReconnected(t0.AddSeconds(10), 2);
        // Send duplicate cached timestamp -> must only count once!
        s1.RecordSample(new(t0.AddSeconds(10), 2, "usb-c", 100, 0x07, 45, true, 50, 80, "Portable", false, true), t0.AddSeconds(10));
        s1.RecordSample(new(t0.AddSeconds(10), 2, "usb-c", 100, 0x07, 45, true, 50, 80, "Portable", false, true), t0.AddSeconds(11));
        s1.RecordSample(new(t0.AddSeconds(13), 2, "usb-c", 100, 0x07, 45, true, 51, 80, "Portable", false, true), t0.AddSeconds(13));
        s1.RecordSample(new(t0.AddSeconds(16), 2, "usb-c", 100, 0x07, 45, true, 51, 80, "Portable", false, true), t0.AddSeconds(16));
        Assert(s1.Stage == CableComparisonStage.WaitForCableA2, "Should wait for cable A2 after B.");
        s1.ConfirmReconnected(t0.AddSeconds(20), 3);
        for (int i = 0; i <= 3; i++) s1.RecordSample(new(t0.AddSeconds(20 + i * 2), 3, "usb-c", 60, 0x03, 12, true, 52, 80, "Portable", false, true), t0.AddSeconds(20 + i * 2));
        var rep1 = s1.BuildReport();
        Assert(!rep1.IsInconclusive && rep1.Headline.Contains("changed with the cable", StringComparison.OrdinalIgnoreCase), "60/100/60 must point to cable/connectors.");
        Assert(rep1.RunB.ValidSampleCount == 3, $"Duplicate timestamp must not inflate sample count (got {rep1.RunB.ValidSampleCount}).");
        string exp1 = s1.ExportRedactedSummary("1.2.0", "Alice", "PC-01");
        Assert(exp1.Contains("does NOT identify cables directly", StringComparison.Ordinal) && exp1.Contains("0x03", StringComparison.Ordinal), "Export must be honest & include raw code.");

        // 2. A/B/A 60 / 60 / 60
        var s2 = new CableComparisonSession(settleSeconds: 0, captureSeconds: 4);
        s2.Start("EC", "100 W", "", true, t0, 1);
        for (int i = 0; i < 3; i++) s2.RecordSample(new(t0.AddSeconds(i * 2), 1, "usb-c", 60, 0x03, 10, true, 50, 80, "Portable", false, true), t0.AddSeconds(i * 2));
        s2.ConfirmReconnected(t0.AddSeconds(10), 2);
        for (int i = 0; i < 3; i++) s2.RecordSample(new(t0.AddSeconds(10 + i * 2), 2, "usb-c", 60, 0x03, 10, true, 50, 80, "Portable", false, true), t0.AddSeconds(10 + i * 2));
        s2.ConfirmReconnected(t0.AddSeconds(20), 3);
        for (int i = 0; i < 3; i++) s2.RecordSample(new(t0.AddSeconds(20 + i * 2), 3, "usb-c", 60, 0x03, 10, true, 50, 80, "Portable", false, true), t0.AddSeconds(20 + i * 2));
        var rep2 = s2.BuildReport();
        Assert(!rep2.IsInconclusive && rep2.Headline.Contains("All three runs reported a 60 W class", StringComparison.OrdinalIgnoreCase), "60/60/60 must suggest charger then port.");

        // 3. Meter discrepancy (meter says 100W contract while EC says 60W 0x03)
        s2.SetManualMeterReadings("A1", contractWatts: 100, liveDrawWatts: 62);
        var repDisc = s2.BuildReport();
        Assert(repDisc.MeterDiscrepancyFlagged && s2.ExportRedactedSummary("1.2.0").Contains("0x03", StringComparison.Ordinal), "Meter discrepancy must flag and include raw hex code.");

        // 4. Interruption on source change during capture -> Inconclusive
        var s3 = new CableComparisonSession(settleSeconds: 0, captureSeconds: 4);
        s3.Start("EC", "100 W", "", true, t0, 1);
        s3.RecordSample(new(t0, 1, "usb-c", 60, 0x03, 10, true, 50, 80, "Portable", false, true), t0);
        s3.RecordSample(new(t0.AddSeconds(2), 2, "usb-c", 60, 0x03, 10, true, 50, 80, "Portable", false, true), t0.AddSeconds(2)); // gen changed!
        Assert(s3.BuildReport().IsInconclusive && s3.BuildReport().RunA1.Interrupted, "Source change mid-run must mark interrupted & inconclusive.");
    }

    private static void TestSliceETrayViewState()
    {
        DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var snap = MakeSnapshot(t0, true, 12000) with
        {
            Battery = MakeSnapshot(t0, true, 12000).Battery with { HasCapacityTrend = true },
            ThermalOverride = ThermalFanSnapshot.Empty() with { EcChargerKind = "usb-c", EcChargerWatts = Measurement<int>.Ok(60, "EC", MeasurementQuality.FirmwareReported, "W", t0), EcChargerRawCode = 0x03 },
        };
        var cfg = new AppConfig { AccessLevel = AccessLevel.Level1WindowsSafe, AdaptiveEnabled = true, DeclaredExternalAdapter = UserDeclaredAdapter.UsbPd100W };
        var dec = new GovernorDecision(t0, GovernorState.Portable, ProfileId.Portable, ProfileCatalog.Get(ProfileId.Portable), PowerSourceKind.UsbPdLimited, 0, false, "Portable active", Array.Empty<string>(), Array.Empty<string>());
        var pp = PowerPresentationBuilder.Build(snap, cfg, dec, t0);
        var fanOk = new FanSummaryForView(false, false, false, true, false, null, null, 2000, 1800, "Fans Auto confirmed", null, null, null, null);

        var normal = TrayViewStateBuilder.Build(snap, cfg, dec, pp, fanOk, JournalReadStatus.Valid, 1, false, false, true);
        Assert(!normal.ShowRecoveryBanner && normal.TrayTooltipText.Length <= TrayViewStateBuilder.NotifyIconTooltipMaxChars, "Normal tooltip must fit 63 chars.");
        Assert(normal.ProfileItems.All(i => !i.Label.Contains("100W USB-C", StringComparison.OrdinalIgnoreCase)), "Profile submenu labels must NOT say 100W USB-C.");
        Assert(normal.CompactGpuLabel == "GPU asleep" && normal.CompactFanLabel == "Fans Auto confirmed", "Compact status labels mismatch.");

        var fanFail = fanOk with { NeedsSupervision = true, NeedsRecoveryAction = true, IsAutoConfirmed = false, BadgeText = "Fan Auto unconfirmed — Retry" };
        var rec = TrayViewStateBuilder.Build(snap, cfg, dec, pp, fanFail, JournalReadStatus.Valid, 1, true, false, true);
        Assert(rec.ShowRecoveryBanner && rec.RecoveryBannerIsFanRetry && rec.ShowWarningBadgeOnIcon, "Fan recovery must win over normal status and show warning badge.");
        Assert(rec.TrayTooltipText.Contains("unconfirmed", StringComparison.OrdinalIgnoreCase), "Recovery warning must win tooltip.");
        Assert(rec.ShowDirectReturnToAuto, "Direct Return to Auto must be visible when fan recovery is active.");

        var monCfg = new AppConfig { AccessLevel = AccessLevel.Level0Monitoring };
        var monDec = dec with { State = GovernorState.ReadOnly };
        var mon = TrayViewStateBuilder.Build(snap, monCfg, monDec, pp, fanOk, JournalReadStatus.Missing, 0, false, false, false);
        Assert(mon.PolicyModeLabel == "Monitoring only" && mon.ProfileItems.All(i => !i.IsEnabled), "Monitoring mode must label itself and disable profile items.");

        var corrupt = TrayViewStateBuilder.Build(snap, cfg, dec, pp, fanOk, JournalReadStatus.Corrupt, 0, false, false, false);
        Assert(corrupt.ShowRecoveryBanner && corrupt.ShowWarningBadgeOnIcon && corrupt.ProfileItems.All(i => !i.IsEnabled), "Corrupt journal must show recovery banner and block profile switching.");
    }

    private static void TestBatch1SafeCoreRejectsNullOrNonFirmwareTemps()
    {
        var sc = new SafeCore();
        SafeCoreContext baseCtx = ValidLevel1Ctx(PowerSourceKind.UsbPdLimited) with
        {
            AllowAuditedOemHidControls = true,
            VerifiedRazerBlade16Hid = true,
            TelemetryFresh = true,
            IsExplicitUserAction = true,
            FirmwareTempsFresh = true,
        };

        SafeCoreDecision noFwFresh = sc.Validate(
            SafeOperationId.SetOemFanManualRpm,
            baseCtx with { FirmwareTempsFresh = false },
            requestedFanRpm: 2400,
            currentCpuTempC: 55,
            currentGpuTempC: 45);
        Assert(!noFwFresh.Approved && noFwFresh.PolicyRule == "StaleTelemetry-Deny",
            "Must reject manual fan when FirmwareTempsFresh is false even if Battery TelemetryFresh is true.");

        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: null, currentGpuTempC: 45).Approved,
            "Must reject null CPU temperature.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: 55, currentGpuTempC: null).Approved,
            "Must reject null GPU temperature.");
        Assert(!sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: null, currentGpuTempC: null).Approved,
            "Must reject both null temperatures.");
        Assert(sc.Validate(SafeOperationId.SetOemFanManualRpm, baseCtx, requestedFanRpm: 2400, currentCpuTempC: 55, currentGpuTempC: 45).Approved,
            "Must approve when FirmwareTempsFresh is true and both temps are valid.");
    }

    private static void TestBatch1FirmwareOnlyTempHelperRejectsAcpiAndStale()
    {
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        var acpiSnap = ThermalFanSnapshot.Empty() with
        {
            CpuTempC = Measurement<int>.Ok(50, "Windows ACPI Thermal Zone", MeasurementQuality.OperatingSystemReported, "°C", now),
            GpuTempC = Measurement<int>.Ok(45, "Razer EC (GPU)", MeasurementQuality.FirmwareReported, "°C", now),
        };
        Assert(OemThermalWatchdog.GetFirmwareTempOrNull(acpiSnap.CpuTempC) is null,
            "ACPI OS-reported CPU temp must be rejected for watchdog.");
        Assert(!OemThermalWatchdog.AreFirmwareTempsFresh(acpiSnap, now),
            "AreFirmwareTempsFresh must reject ACPI fallback CPU temp.");

        var estimatedSnap = ThermalFanSnapshot.Empty() with
        {
            CpuTempC = Measurement<int>.Ok(50, "Estimated", MeasurementQuality.Estimated, "°C", now),
            GpuTempC = Measurement<int>.Ok(45, "Razer EC (GPU)", MeasurementQuality.FirmwareReported, "°C", now),
        };
        Assert(!OemThermalWatchdog.AreFirmwareTempsFresh(estimatedSnap, now),
            "AreFirmwareTempsFresh must reject Estimated temps.");

        var missingGpu = ThermalFanSnapshot.Empty() with
        {
            CpuTempC = Measurement<int>.Ok(50, "Razer EC (CPU-side)", MeasurementQuality.FirmwareReported, "°C", now),
            GpuTempC = Measurement<int>.Unavailable("Razer EC (GPU)", "°C", now),
        };
        Assert(!OemThermalWatchdog.AreFirmwareTempsFresh(missingGpu, now),
            "AreFirmwareTempsFresh must reject unavailable GPU temp.");

        var staleSnap = ThermalFanSnapshot.Empty() with
        {
            CpuTempC = Measurement<int>.Ok(50, "Razer EC (CPU-side)", MeasurementQuality.FirmwareReported, "°C", now.AddSeconds(-11)),
            GpuTempC = Measurement<int>.Ok(45, "Razer EC (GPU)", MeasurementQuality.FirmwareReported, "°C", now),
        };
        Assert(!OemThermalWatchdog.AreFirmwareTempsFresh(staleSnap, now),
            "AreFirmwareTempsFresh must reject firmware temp older than 10s.");

        var freshSnap = ThermalFanSnapshot.Empty() with
        {
            CpuTempC = Measurement<int>.Ok(50, "Razer EC (CPU-side)", MeasurementQuality.FirmwareReported, "°C", now.AddSeconds(-2)),
            GpuTempC = Measurement<int>.Ok(45, "Razer EC (GPU)", MeasurementQuality.FirmwareReported, "°C", now.AddSeconds(-1)),
        };
        Assert(OemThermalWatchdog.AreFirmwareTempsFresh(freshSnap, now),
            "AreFirmwareTempsFresh must accept fresh FirmwareReported CPU and GPU temps.");
        Assert(OemThermalWatchdog.GetFirmwareTempOrNull(freshSnap.CpuTempC) == 50,
            "GetFirmwareTempOrNull must return value for FirmwareReported sample.");
    }

    private static void TestBatch1SupervisedPollIntervalCappedAt2Seconds()
    {
        Assert(FanControlCoordinator.ComputeEffectivePollIntervalSeconds(true, false, true, activePollSeconds: 5, backgroundPollSeconds: 10, idlePollSeconds: 15) == 2,
            "Supervised mode must cap poll interval at 2s even when locked/idle and ActivePollIntervalSeconds > 2.");
        Assert(FanControlCoordinator.ComputeEffectivePollIntervalSeconds(true, false, true, activePollSeconds: 1, backgroundPollSeconds: 10, idlePollSeconds: 15) == 1,
            "Supervised mode must honor ActivePollIntervalSeconds=1.");
        Assert(FanControlCoordinator.ComputeEffectivePollIntervalSeconds(false, false, true, activePollSeconds: 2, backgroundPollSeconds: 5, idlePollSeconds: 15) == 15,
            "Unsupervised locked/idle mode should still use IdlePollIntervalSeconds.");
        Assert(FanControlCoordinator.ComputeEffectivePollIntervalSeconds(false, true, true, activePollSeconds: 3, backgroundPollSeconds: 5, idlePollSeconds: 15) == 3,
            "Unsupervised visible UI should use ActivePollIntervalSeconds.");
        Assert(FanControlCoordinator.ComputeEffectivePollIntervalSeconds(false, false, false, activePollSeconds: 2, backgroundPollSeconds: 6, idlePollSeconds: 15) == 6,
            "Unsupervised background mode should use BackgroundPollIntervalSeconds.");
    }

    private static void TestBatch1WatchdogTickPreservesFanTachometer()
    {
        string dir = NewTempDir();
        try
        {
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var oem = new MockRazerOemControlBackend();
            var exec = new SafeExecutor(new SafeCore(), new RecoveryJournal(Path.Combine(dir, "journal.json")),
                new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true).Succeeded, "Manual fan apply failed.");
            coord.EvaluateTelemetryTick(2400, 2350, 56, mono.ElapsedSeconds, 45, mono.ElapsedSeconds, true, clock.UtcNow, updateFanTach: true);
            Assert(coord.GetStatus().MeasuredFan1Rpm == 2400 && coord.GetStatus().MeasuredFan2Rpm == 2350, "Initial fan tach should be recorded.");

            mono.AdvanceSeconds(1.0);
            clock.Advance(TimeSpan.FromSeconds(1));
            coord.EvaluateTelemetryTick(null, null, 57, mono.ElapsedSeconds, 46, mono.ElapsedSeconds, true, clock.UtcNow, updateFanTach: false);
            Assert(coord.GetStatus().MeasuredFan1Rpm == 2400 && coord.GetStatus().MeasuredFan2Rpm == 2350,
                "Watchdog-only temp tick must NOT overwrite fan tachometer readings with null.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestBatch1CrashLogRotationCap()
    {
        string dir = NewTempDir();
        try
        {
            string logPath = Path.Combine(dir, "crash.log");
            string chunk = new string('x', 2048) + "\n";
            var sync = new object();
            // maxBytes is clamped to >= 4096 inside AppendCappedLine.
            for (int i = 0; i < 6; i++)
            {
                DiagnosticLogger.AppendCappedLine(logPath, chunk, maxBytes: 4096, syncRoot: sync);
            }

            Assert(File.Exists(logPath) && File.Exists(logPath + ".1"), "crash.log must rotate to crash.log.1 when reaching cap.");
            long activeLen = new FileInfo(logPath).Length;
            long archiveLen = new FileInfo(logPath + ".1").Length;
            Assert(activeLen < 8192 && archiveLen < 8192, $"Rotated logs must stay bounded (got active={activeLen}, archive={archiveLen}).");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestBatch1StaticSafetyAuditCatchesBypasses()
    {
        string? repoRoot = null;
        var dirInfo = new DirectoryInfo(AppContext.BaseDirectory);
        while (dirInfo is not null)
        {
            if (File.Exists(Path.Combine(dirInfo.FullName, "scripts", "Test-StaticSafety.ps1")))
            {
                repoRoot = dirInfo.FullName;
                break;
            }
            dirInfo = dirInfo.Parent;
        }
        Assert(repoRoot is not null, "Could not locate scripts/Test-StaticSafety.ps1.");
        string script = Path.Combine(repoRoot!, "scripts", "Test-StaticSafety.ps1");

        static int RunAudit(string scriptPath, string targetDir)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
            {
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
            psi.ArgumentList.Add("-RootDir");
            psi.ArgumentList.Add(targetDir);
            psi.ArgumentList.Add("-SkipPsSyntaxCheck");
            using var proc = System.Diagnostics.Process.Start(psi)!;
            proc.WaitForExit(10000);
            return proc.ExitCode;
        }

        string tempRoot = NewTempDir();
        try
        {
            // Clean project passes
            File.WriteAllText(Path.Combine(tempRoot, "Directory.Build.props"), "<Project><PropertyGroup><AllowUnsafeBlocks>false</AllowUnsafeBlocks></PropertyGroup></Project>");
            Assert(RunAudit(script, tempRoot) == 0, "Clean fixture must pass static safety audit.");

            // Directory.Packages.props bypass MUST fail!
            string cpmPath = Path.Combine(tempRoot, "Directory.Packages.props");
            File.WriteAllText(cpmPath, "<Project><ItemGroup><PackageVersion Include=\"BadPkg\" Version=\"1.0.0\" /></ItemGroup></Project>");
            Assert(RunAudit(script, tempRoot) != 0, "Directory.Packages.props with PackageVersion must fail static safety audit.");
            File.Delete(cpmPath);

            // AllowUnsafeBlocks=true inside .targets MUST fail!
            string targetsPath = Path.Combine(tempRoot, "Custom.targets");
            File.WriteAllText(targetsPath, "<Project><PropertyGroup><AllowUnsafeBlocks>true</AllowUnsafeBlocks></PropertyGroup></Project>");
            Assert(RunAudit(script, tempRoot) != 0, "AllowUnsafeBlocks=true in .targets must fail static safety audit.");
            File.Delete(targetsPath);
        }
        finally { Directory.Delete(tempRoot, true); }
    }

    private static void TestBatch2ContrastMathEnforcesWcagAA()
    {
        // Shipped dark card (#2C2C2F) text & semantic tokens
        (string Name, byte R, byte G, byte B)[] darkTokens =
        {
            ("PbTextPrimary", 0xF5, 0xF5, 0xF7),
            ("PbTextSecondary", 0xC4, 0xC4, 0xCC),
            ("PbTextMuted", 0xA1, 0xA1, 0xAA),
            ("PbSuccessBrush", 0x30, 0xD1, 0x58),
            ("PbWarningBrush", 0xFF, 0xB3, 0x40),
            ("PbErrorBrush", 0xFF, 0x6B, 0x63),
            ("PbFocusBrush", 0xFF, 0xFF, 0xFF),
        };
        foreach (var t in darkTokens)
        {
            double ratio = ContrastMath.ContrastRatio(t.R, t.G, t.B, 0x2C, 0x2C, 0x2F);
            Assert(ratio >= 4.5, $"Dark token {t.Name} on #2C2C2F has contrast {ratio:F2}:1 (< 4.5:1).");
        }

        // Shipped light card (#FFFFFF) text & semantic tokens
        (string Name, byte R, byte G, byte B)[] lightTokens =
        {
            ("PbTextPrimary", 0x1D, 0x1D, 0x1F),
            ("PbTextSecondary", 0x4A, 0x4A, 0x52),
            ("PbTextMuted", 0x59, 0x59, 0x60),
            ("PbSuccessBrush", 0x10, 0x7C, 0x10),
            ("PbWarningBrush", 0x9A, 0x57, 0x00),
            ("PbErrorBrush", 0xC4, 0x2B, 0x1C),
            ("PbFocusBrush", 0x11, 0x11, 0x13),
        };
        foreach (var t in lightTokens)
        {
            double ratio = ContrastMath.ContrastRatio(t.R, t.G, t.B, 0xFF, 0xFF, 0xFF);
            Assert(ratio >= 4.5, $"Light token {t.Name} on #FFFFFF has contrast {ratio:F2}:1 (< 4.5:1).");
        }

        // Light muted text on recessed control track (#E8E8ED) must also pass >= 4.5:1
        double lightMutedOnTrack = ContrastMath.ContrastRatio(0x59, 0x59, 0x60, 0xE8, 0xE8, 0xED);
        Assert(lightMutedOnTrack >= 4.5, $"Light PbTextMuted on #E8E8ED has contrast {lightMutedOnTrack:F2}:1 (< 4.5:1).");

        // Arbitrary Windows accent colors must ALWAYS produce >= 4.5:1 filled button pair
        (byte R, byte G, byte B)[] accents =
        {
            (0x0A, 0x84, 0xFF), // old Apple Blue (failed white text at 3.98:1)
            (0x00, 0x78, 0xD4), // Windows 11 Blue
            (0xFF, 0xFF, 0x00), // Neon Yellow
            (0x64, 0xD2, 0xFF), // Pale Cyan
            (0x30, 0xD1, 0x58), // Bright Green
            (0x00, 0x20, 0x50), // Dark Navy
        };
        foreach (var a in accents)
        {
            var pair = ContrastMath.EnsureAccessibleAccentPair(a.R, a.G, a.B, 4.5);
            double ratio = ContrastMath.ContrastRatio(pair.BgR, pair.BgG, pair.BgB, pair.FgR, pair.FgG, pair.FgB);
            Assert(ratio >= 4.5, $"Accent ({a.R},{a.G},{a.B}) adjusted pair only reached {ratio:F2}:1 (< 4.5:1).");
        }
    }

    private static void TestBatch2XamlResourcesAndA11yInvariants()
    {
        string? repoRoot = null;
        var dirInfo = new DirectoryInfo(AppContext.BaseDirectory);
        while (dirInfo is not null)
        {
            if (File.Exists(Path.Combine(dirInfo.FullName, "src", "PowerTray.App", "App.xaml")))
            {
                repoRoot = dirInfo.FullName;
                break;
            }
            dirInfo = dirInfo.Parent;
        }
        Assert(repoRoot is not null, "Could not locate src/PowerTray.App/App.xaml.");
        string appDir = Path.Combine(repoRoot!, "src", "PowerTray.App");
        string appXaml = File.ReadAllText(Path.Combine(appDir, "App.xaml"));

        var definedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(appXaml, @"x:Key=""([^""]+)"""))
        {
            definedKeys.Add(m.Groups[1].Value);
        }

        Assert(definedKeys.Contains("PbPrimaryButton"), "PbPrimaryButton must be defined in App.xaml (prevents runtime StaticResource crash).");
        Assert(definedKeys.Contains("PbFocusVisual"), "PbFocusVisual must be defined in App.xaml.");
        Assert(definedKeys.Contains("PbSegmentRadio"), "PbSegmentRadio must be defined in App.xaml.");
        Assert(appXaml.Contains("x:Key=\"PbInteractiveTile\" TargetType=\"Button\">", StringComparison.Ordinal) &&
               appXaml.Contains("<Style x:Key=\"PbInteractiveTile\" TargetType=\"Button\">\r\n            <Setter Property=\"FontFamily\" Value=\"{StaticResource PbFont}\"/>\r\n            <Setter Property=\"Foreground\" Value=\"{DynamicResource PbTextPrimary}\"/>", StringComparison.Ordinal) ||
               appXaml.Replace("\r\n", "\n", StringComparison.Ordinal).Contains("<Style x:Key=\"PbInteractiveTile\" TargetType=\"Button\">\n            <Setter Property=\"FontFamily\" Value=\"{StaticResource PbFont}\"/>\n            <Setter Property=\"Foreground\" Value=\"{DynamicResource PbTextPrimary}\"/>", StringComparison.Ordinal),
            "PbInteractiveTile must explicitly set Foreground={DynamicResource PbTextPrimary} (otherwise WPF Button defaults to black text on dark cards).");

        // Every StaticResource referenced across all XAML windows must exist in App.xaml
        string[] xamlFiles = { "QuickFlyoutWindow.xaml", "DashboardWindow.xaml", "CableCompareWindow.xaml", "RestorePreviewDialog.xaml" };
        foreach (string name in xamlFiles)
        {
            string content = File.ReadAllText(Path.Combine(appDir, name));
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(content, @"\{StaticResource\s+([^}\s,]+)"))
            {
                string key = m.Groups[1].Value;
                Assert(definedKeys.Contains(key), $"{name} references undefined StaticResource '{key}'.");
            }
        }

        string flyout = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml"));
        Assert(flyout.Contains("<RadioButton x:Name=\"BtnEco\"", StringComparison.Ordinal) &&
               flyout.Contains("ModeDisabledHintText", StringComparison.Ordinal) &&
               flyout.Contains("FlyoutWatchdogBadgeText", StringComparison.Ordinal),
            "QuickFlyoutWindow must use accessible RadioButton mode selectors, in-place disabled hint, and live watchdog badge.");

        string dash = File.ReadAllText(Path.Combine(appDir, "DashboardWindow.xaml"));
        Assert(dash.Contains("DashWatchdogBadgeBorder", StringComparison.Ordinal) &&
               !dash.Contains("Quiet • 2,200", StringComparison.Ordinal),
            "DashboardWindow must bind live watchdog badge border and avoid misleading 'Quiet' fixed-RPM label.");
    }

    private static string FindRepoRoot()
    {
        var dirInfo = new DirectoryInfo(AppContext.BaseDirectory);
        while (dirInfo is not null)
        {
            if (File.Exists(Path.Combine(dirInfo.FullName, "Directory.Build.props")))
            {
                return dirInfo.FullName;
            }
            dirInfo = dirInfo.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    private static void TestPreInstallJournalLockOrderNoDeadlock()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var seed = new RecoveryJournalData
            {
                PowerTrayModifiedScheme = true,
                OriginalActiveSchemeGuid = WindowsPowerGuids.BalancedScheme,
            };
            Assert(journal.TrySave(seed, out string seedErr), $"Seed save failed: {seedErr}");

            // Simulate SafeExecutor holding OS mutex on Thread B while calling ReadDetailed() inside,
            // concurrently with Thread A calling ReadDetailed(), TrySave(), and CanWrite() from outside!
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var start = new ManualResetEventSlim(false);
            var tasks = new List<Task>();

            for (int t = 0; t < 2; t++)
            {
                tasks.Add(Task.Run(() =>
                {
                    start.Wait();
                    for (int i = 0; i < 25; i++)
                    {
                        if (!journal.TryAcquireTransactionScope(TimeSpan.FromSeconds(2), out IDisposable? scope, out string lockErr, out _))
                        {
                            errors.Enqueue($"AcquireScope failed: {lockErr}");
                            continue;
                        }
                        using (scope)
                        {
                            JournalReadResult r = journal.ReadDetailed();
                            if (!r.IsReadable)
                            {
                                errors.Enqueue($"Inner ReadDetailed failed: {r.Status} {r.ErrorMessage}");
                            }
                        }
                    }
                }));
            }

            for (int t = 0; t < 2; t++)
            {
                tasks.Add(Task.Run(() =>
                {
                    start.Wait();
                    for (int i = 0; i < 25; i++)
                    {
                        JournalReadResult r = journal.ReadDetailed();
                        if (!r.IsReadable)
                        {
                            errors.Enqueue($"Outer ReadDetailed failed: {r.Status} {r.ErrorMessage}");
                        }
                        if (!journal.CanWrite())
                        {
                            errors.Enqueue("CanWrite returned false under normal contention.");
                        }
                    }
                }));
            }

            start.Set();
            Assert(Task.WhenAll(tasks).Wait(TimeSpan.FromSeconds(15)), "Concurrent journal lock-order test timed out (possible deadlock).");
            Assert(errors.IsEmpty, $"Unexpected journal lock-order errors: {string.Join(" | ", errors.Take(5))}");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestPreInstallCancelShutdownAllowsPresetsAgain()
    {
        string dir = NewTempDir();
        try
        {
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var oem = new ScriptedOemBackend { AutoFailRemaining = 1 };
            var exec = new SafeExecutor(new SafeCore(), new RecoveryJournal(Path.Combine(dir, "journal.json")),
                new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            Assert(coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true).Succeeded, "Manual apply failed.");

            // Simulate Shutdown() start -> Auto fails -> user clicks Cancel.
            coord.QuiesceNewManualWrites();
            OperationResult failedExit = coord.RequestAutoRevert("Exit attempt", RazerSafePerfPreset.Balanced, isEmergency: true);
            Assert(!failedExit.Succeeded && coord.GetStatus().State == FanControlState.RecoveryPending, "Expected RecoveryPending after failed exit Auto.");

            coord.ResumeAfterCancelledShutdown();
            // Manual RPM MUST remain blocked while RecoveryPending is active!
            OperationResult blockedManual = coord.RequestManualRpm(2600, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(!blockedManual.Succeeded, "Manual RPM must remain blocked during RecoveryPending even after CancelShutdown.");

            // Once Return to Auto succeeds, safe OEM presets must work again (NOT permanently stuck in shutting-down state!).
            OperationResult autoOk = coord.RequestAutoRevert("User retried Auto", targetPreset: null, isEmergency: false, userCtx: ctx);
            Assert(autoOk.Succeeded, $"Retry Auto should succeed: {autoOk.Message}");

            OperationResult presetOk = coord.ApplySafePerfPreset(RazerSafePerfPreset.Balanced, ctx);
            Assert(presetOk.Succeeded, $"OEM preset must work again after cancelled exit & confirmed Auto: {presetOk.Message}");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestPreInstallDarkSidebarBadgeContrastAndExternalManual()
    {
        (string Name, byte BgR, byte BgG, byte BgB, byte FgR, byte FgG, byte FgB)[] badges =
        {
            ("Dark Thermal badge", 0xFF, 0xB3, 0x40, 0x11, 0x11, 0x13),
            ("Dark Success badge", 0x30, 0xD1, 0x58, 0x11, 0x11, 0x13),
            ("Dark Indigo badge", 0x4E, 0x4C, 0xCC, 0xFF, 0xFF, 0xFF),
            ("Dark Teal badge", 0x00, 0x7B, 0x96, 0xFF, 0xFF, 0xFF),
            ("Dark Gray badge", 0x5E, 0x5E, 0x63, 0xFF, 0xFF, 0xFF),
            ("Light Thermal badge", 0x9A, 0x57, 0x00, 0xFF, 0xFF, 0xFF),
            ("Light Success badge", 0x10, 0x7C, 0x10, 0xFF, 0xFF, 0xFF),
        };
        foreach (var b in badges)
        {
            double ratio = ContrastMath.ContrastRatio(b.BgR, b.BgG, b.BgB, b.FgR, b.FgG, b.FgB);
            Assert(ratio >= 4.5, $"{b.Name} contrast {ratio:F2}:1 (< 4.5:1).");
        }

        string appDir = Path.Combine(FindRepoRoot(), "src", "PowerTray.App");
        string dashCs = File.ReadAllText(Path.Combine(appDir, "DashboardWindow.xaml.cs"));
        string flyoutCs = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml.cs"));
        string dashXaml = File.ReadAllText(Path.Combine(appDir, "DashboardWindow.xaml"));
        Assert(dashCs.Contains("EC Manual (not supervised by Power Tray)", StringComparison.Ordinal), "Dashboard badge must warn on external EC Manual mode.");
        Assert(flyoutCs.Contains("EC Manual (not supervised by Power Tray)", StringComparison.Ordinal), "Flyout badge must warn on external EC Manual mode.");
        Assert(dashXaml.Contains("PbThermalBadgeFg", StringComparison.Ordinal) &&
               dashXaml.Contains("PbSuccessBadgeFg", StringComparison.Ordinal) &&
               dashXaml.Contains("Foreground=\"{DynamicResource PbAccentTextBrush}\"", StringComparison.Ordinal),
            "Sidebar badges must bind accessible foreground brushes.");
    }

    private static void TestReleaseVersionSynced()
    {
        string root = FindRepoRoot();
        Assert(AppVersionInfo.Current == "1.6.8", $"Expected AppVersionInfo.Current == '1.6.8', got '{AppVersionInfo.Current}'.");
        Assert(File.ReadAllText(Path.Combine(root, "Directory.Build.props")).Contains("<Version>1.6.8</Version>", StringComparison.Ordinal),
            "Directory.Build.props must declare <Version>1.6.8</Version>.");
        Assert(File.ReadAllText(Path.Combine(root, "installer", "PowerTray.iss")).Contains("#define AppVersion \"1.6.8\"", StringComparison.Ordinal),
            "PowerTray.iss must define AppVersion 1.6.8.");
        Assert(File.ReadAllText(Path.Combine(root, "scripts", "Install-PowerTray.ps1")).Contains("$versionRaw = \"1.6.8\"", StringComparison.Ordinal),
            "Install-PowerTray.ps1 fallback version must be 1.6.8.");
    }

    private static void TestPreInstallShutdownAndEscapeGuards()
    {
        string appDir = Path.Combine(FindRepoRoot(), "src", "PowerTray.App");
        string appCs = File.ReadAllText(Path.Combine(appDir, "App.xaml.cs"));
        string ctrlCs = File.ReadAllText(Path.Combine(appDir, "AppController.cs"));
        string flyoutXaml = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml"));
        string flyoutCs = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml.cs"));

        Assert(appCs.Contains("_activeShutdownTask", StringComparison.Ordinal) &&
               appCs.Contains("ctrl.CancelShutdown()", StringComparison.Ordinal),
            "App.xaml.cs must guard overlapping Shutdown() calls and invoke CancelShutdown() on Cancel.");
        Assert(ctrlCs.Contains("_shutdownInFlight", StringComparison.Ordinal) &&
               !ctrlCs.Contains("CachedJournal = _host.Journal.Load();", StringComparison.Ordinal),
            "AppController.cs must guard overlapping Shutdown() and always use UpdateCachedJournal(ReadDetailed()).");
        Assert(!flyoutXaml.Contains("ProfileSelectorPanel", StringComparison.Ordinal) &&
               !flyoutXaml.Contains("DetailsScroll", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"FlyoutPowerChart\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"FlyoutCpuChart\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"FlyoutRamChart\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"DisplayHzChipsPanel\"", StringComparison.Ordinal) &&
               flyoutCs.Contains("ReanchorToTaskbar()", StringComparison.Ordinal),
            "QuickFlyoutWindow must show dense graphs/modes/controls inline (zero buried accordions) and re-anchor to taskbar edge on resize.");
    }

    private static void TestFinalAuditFanButtonAndAutoChipStates()
    {
        string appDir = Path.Combine(FindRepoRoot(), "src", "PowerTray.App");
        string dashCs = File.ReadAllText(Path.Combine(appDir, "DashboardWindow.xaml.cs"));
        string flyoutCs = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml.cs"));
        string appCs = File.ReadAllText(Path.Combine(appDir, "App.xaml.cs"));

        Assert(dashCs.Contains("bool manualAllowed = oemReady && !fanStatus.BlocksManualRequests;", StringComparison.Ordinal) &&
               dashCs.Contains("DashBtnFanAuto.IsEnabled = true;", StringComparison.Ordinal) &&
               dashCs.Contains("BtnDashApplyFanRpm.IsEnabled = manualAllowed;", StringComparison.Ordinal),
            "Dashboard must keep Auto enabled for recovery and gate manual buttons/Apply on !BlocksManualRequests.");
        Assert(flyoutCs.Contains("StyleChip(BtnFanAuto, !fs.NeedsSupervision && th.EcFanMode is", StringComparison.Ordinal),
            "Flyout Auto chip must not highlight during external EC Manual mode.");
        Assert(appCs.Contains("Adaptive (enables Power control)", StringComparison.Ordinal) &&
               appCs.Contains("_flyout.Opacity = 0;", StringComparison.Ordinal),
            "Tray menu must label Adaptive honestly when Power control is off and avoid mixed-DPI show flash.");
    }

    private static void TestFinalAuditReleaseNotesSynced()
    {
        string root = FindRepoRoot();
        Assert(File.ReadAllText(Path.Combine(root, "CHANGELOG.md")).Contains("## [1.6.8]", StringComparison.Ordinal),
            "CHANGELOG.md must contain [1.6.8] release notes.");
        string readme = File.ReadAllText(Path.Combine(root, "README.md"));
        Assert(readme.Contains("Key Features Built (v1.6.8)", StringComparison.Ordinal) &&
               readme.Contains("Razer cooling", StringComparison.Ordinal) && readme.Contains("Save & start curves", StringComparison.Ordinal),
            "README.md must document cooling and the current release.");
    }

    private static void TestUpdaterSemVerAndAllowlists()
    {
        Assert(ReleaseUpdateService.TryParseSemVer("v1.2.3", out Version v1) && v1 == new Version(1, 2, 3), "Should parse v-prefixed SemVer.");
        Assert(ReleaseUpdateService.TryParseSemVer("1.10.0", out Version v2) && v2 == new Version(1, 10, 0), "Should parse plain SemVer.");
        Assert(!ReleaseUpdateService.TryParseSemVer("1.2.0-rc1", out _), "Must reject prerelease suffix.");
        Assert(!ReleaseUpdateService.TryParseSemVer("1.2.0+build5", out _), "Must reject build metadata.");
        Assert(!ReleaseUpdateService.TryParseSemVer("1.2", out _), "Must reject incomplete SemVer.");
        Assert(!ReleaseUpdateService.TryParseSemVer("-1.2.3", out _), "Must reject negative major.");

        Assert(ReleaseUpdateService.IsAllowedMetadataUri(new Uri(ReleaseUpdateService.LatestReleaseApiUrl)), "Official API URL must be allowed.");
        Assert(!ReleaseUpdateService.IsAllowedMetadataUri(new Uri("http://api.github.com/repos/ramamoo3/Power-Tray-for-Windows/releases/latest")), "Must reject HTTP metadata URL.");
        Assert(!ReleaseUpdateService.IsAllowedMetadataUri(new Uri("https://api.github.com/repos/other/repo/releases/latest")), "Must reject wrong repo.");

        var dl = new Uri("https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.3.0/PowerTray-Portable-1.3.0-win-x64.zip");
        var cdn = new Uri("https://objects.githubusercontent.com/github-production-release-asset-123/asset");
        var cdn2 = new Uri("https://release-assets.githubusercontent.com/github-production-release-asset-123/asset");
        Assert(ReleaseUpdateService.IsAllowedDownloadUri(dl, isRedirect: false), "Official release download URL must be allowed.");
        Assert(!ReleaseUpdateService.IsAllowedDownloadUri(cdn, isRedirect: false), "CDN host must only be allowed on redirect.");
        Assert(ReleaseUpdateService.IsAllowedDownloadUri(cdn, isRedirect: true), "objects.githubusercontent.com redirect must be allowed.");
        Assert(ReleaseUpdateService.IsAllowedDownloadUri(cdn2, isRedirect: true), "release-assets.githubusercontent.com redirect must be allowed.");
        Assert(!ReleaseUpdateService.IsAllowedDownloadUri(new Uri("https://raw.githubusercontent.com/foo/bar"), isRedirect: true), "raw.githubusercontent.com must be rejected.");
        Assert(!ReleaseUpdateService.IsAllowedDownloadUri(new Uri("https://githubusercontent.com/foo"), isRedirect: true), "Bare githubusercontent.com must be rejected.");
        Assert(!ReleaseUpdateService.IsAllowedDownloadUri(new Uri("https://evil.example.com/file.zip"), isRedirect: true), "Untrusted redirect must be blocked.");
        Assert(!ReleaseUpdateService.IsAllowedDownloadUri(new Uri("http://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.3.0/a.zip"), isRedirect: false), "HTTP download must be blocked.");
    }

    private static void TestUpdaterParseReleaseJson()
    {
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

        var draft = ReleaseUpdateService.ParseReleaseJson("{\"draft\":true,\"tag_name\":\"v9.0.0\"}", "1.2.0", now);
        Assert(draft.Status == UpdateCheckStatus.UpToDate, "Draft release must be ignored.");

        var pre = ReleaseUpdateService.ParseReleaseJson("{\"prerelease\":true,\"tag_name\":\"v9.0.0\"}", "1.2.0", now);
        Assert(pre.Status == UpdateCheckStatus.UpToDate, "Prerelease must be ignored.");

        var same = ReleaseUpdateService.ParseReleaseJson("{\"tag_name\":\"v1.2.0\",\"html_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/tag/v1.2.0\"}", "1.2.0", now);
        Assert(same.Status == UpdateCheckStatus.UpToDate, "Equal version must report UpToDate.");

        string validJson = "{\"tag_name\":\"v1.6.7\",\"body\":\"Bug fixes\",\"html_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/tag/v1.6.7\",\"assets\":[" +
            "{\"name\":\"PowerTray-1.6.7-portable-win-x64.zip\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.7/PowerTray-1.6.7-portable-win-x64.zip\",\"size\":1024}," +
            "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.7/SHA256SUMS.txt\",\"size\":200}]}";
        var ok = ReleaseUpdateService.ParseReleaseJson(validJson, "1.6.6", now);
        Assert(ok.Status == UpdateCheckStatus.UpdateAvailable && ok.LatestVersion == "1.6.7" && ok.PortableZipAsset is not null && ok.ChecksumsAsset is not null,
            "Valid v1.6.7 release with renamed portable ZIP and SHA256SUMS must be recognized.");

        // Pre-v1.6.7 portable filename must not match v1.6.7+ asset lookup (and vice versa protects older builds).
        string legacyZipJson = "{\"tag_name\":\"v1.6.7\",\"assets\":[{\"name\":\"PowerTray-Portable-1.6.7-win-x64.zip\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.7/PowerTray-Portable-1.6.7-win-x64.zip\",\"size\":1024}," +
            "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.7/SHA256SUMS.txt\",\"size\":200}]}";
        var legacy = ReleaseUpdateService.ParseReleaseJson(legacyZipJson, "1.6.6", now);
        Assert(legacy.PortableZipAsset is null, "Legacy PowerTray-Portable-* asset name must not match v1.6.7+ portable ZIP lookup.");

        string noSumsJson = "{\"tag_name\":\"v1.6.7\",\"assets\":[{\"name\":\"PowerTray-1.6.7-portable-win-x64.zip\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.7/PowerTray-1.6.7-portable-win-x64.zip\",\"size\":1024}]}";
        var noSums = ReleaseUpdateService.ParseReleaseJson(noSumsJson, "1.6.6", now);
        Assert(noSums.Status == UpdateCheckStatus.UpdateAvailable && noSums.ChecksumsAsset is null, "Missing SHA256SUMS must leave ChecksumsAsset null.");

        string evilUrlJson = "{\"tag_name\":\"v1.6.7\",\"assets\":[{\"name\":\"PowerTray-1.6.7-portable-win-x64.zip\",\"browser_download_url\":\"https://evil.example.com/PowerTray-1.6.7-portable-win-x64.zip\",\"size\":1024}," +
            "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.7/SHA256SUMS.txt\",\"size\":200}]}";
        var evil = ReleaseUpdateService.ParseReleaseJson(evilUrlJson, "1.6.6", now);
        Assert(evil.PortableZipAsset is null, "Untrusted asset download URL must be rejected.");
    }

    private static void TestUpdaterSha256Verification()
    {
        string dir = NewTempDir();
        try
        {
            string file = Path.Combine(dir, "PowerTray-Portable-1.3.0-win-x64.zip");
            File.WriteAllText(file, "hello power tray");
            string goodHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
            string sums = $"{goodHash.ToUpperInvariant()} *PowerTray-Portable-1.3.0-win-x64.zip\n{new string('a', 64)}  other.zip\n";

            Assert(ReleaseUpdateService.ParseSha256Sums(sums, "PowerTray-Portable-1.3.0-win-x64.zip", out string parsed) && parsed == goodHash,
                "ParseSha256Sums must match asterisk & uppercase digest.");
            Assert(!ReleaseUpdateService.ParseSha256Sums(sums, "missing.zip", out _), "ParseSha256Sums must fail for missing filename.");
            Assert(!ReleaseUpdateService.ParseSha256Sums("abc123  PowerTray-Portable-1.3.0-win-x64.zip", "PowerTray-Portable-1.3.0-win-x64.zip", out _),
                "ParseSha256Sums must reject short hashes.");
            Assert(ReleaseUpdateService.VerifyFileSha256(file, goodHash), "VerifyFileSha256 must accept matching digest.");
            Assert(!ReleaseUpdateService.VerifyFileSha256(file, new string('0', 64)), "VerifyFileSha256 must reject mismatched digest.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestUpdaterZipSlipProtection()
    {
        string dir = NewTempDir();
        try
        {
            string makeZip(string name, params string[] entries)
            {
                string path = Path.Combine(dir, name);
                using var fs = new FileStream(path, FileMode.Create);
                using var za = new ZipArchive(fs, ZipArchiveMode.Create);
                foreach (string entry in entries)
                {
                    using var sw = new StreamWriter(za.CreateEntry(entry).Open());
                    sw.Write("x");
                }
                return path;
            }

            string clean = makeZip("clean.zip", "PowerTray.exe", "sub/helper.dll");
            using (var z = ZipFile.OpenRead(clean))
            {
                Assert(ReleaseUpdateService.ValidateZipEntriesNoSlip(z, Path.Combine(dir, "out1"), out string err), $"Clean zip rejected: {err}");
            }

            string slip = makeZip("slip.zip", "PowerTray.exe", "../evil.dll");
            using (var z = ZipFile.OpenRead(slip))
            {
                Assert(!ReleaseUpdateService.ValidateZipEntriesNoSlip(z, Path.Combine(dir, "out2"), out _), "Traversal zip entry must be rejected.");
            }

            string rooted = makeZip("rooted.zip", "PowerTray.exe", "/Windows/evil.dll");
            using (var z = ZipFile.OpenRead(rooted))
            {
                Assert(!ReleaseUpdateService.ValidateZipEntriesNoSlip(z, Path.Combine(dir, "out3"), out _), "Rooted zip entry must be rejected.");
            }

            string noExe = makeZip("noexe.zip", "other.dll");
            using (var z = ZipFile.OpenRead(noExe))
            {
                Assert(!ReleaseUpdateService.ValidateZipEntriesNoSlip(z, Path.Combine(dir, "out4"), out _), "Archive missing PowerTray.exe must be rejected.");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestUpdaterScriptSafety()
    {
        string script = ReleaseUpdateService.BuildUpdaterScript(
            @"C:\Users\O'Brien\AppData\Local\Programs\PowerTray",
            @"C:\Temp\staged",
            @"C:\Temp\work",
            "1.3.0",
            "O'Brien");
        Assert(script.Contains(@"O''Brien", StringComparison.Ordinal), "PowerShell single quotes must be escaped.");
        Assert(script.Contains(@"Local\PowerTray.RequestExit.O''Brien", StringComparison.Ordinal), "Must signal same-user graceful exit event.");
        Assert(script.Contains("unins000.exe", StringComparison.Ordinal), "Must preserve Inno Setup uninstaller metadata.");
        Assert(!script.Contains("Stop-Process", StringComparison.OrdinalIgnoreCase), "Updater script must never force-kill PowerTray.");
    }

    private static void TestUpdaterConfigAndUiInvariants()
    {
        string dir = NewTempDir();
        try
        {
            var def = new AppConfig();
            Assert(!def.AutoCheckForUpdates, "AutoCheckForUpdates must default to false (opt-in zero background network).");

            var store = new ConfigStore(Path.Combine(dir, "config.json"));
            def.AutoCheckForUpdates = true;
            store.Save(def);
            var (reloaded, warn) = store.Load();
            Assert(warn is null && reloaded.AutoCheckForUpdates, "AutoCheckForUpdates must round-trip cleanly.");

            string appDir = Path.Combine(FindRepoRoot(), "src", "PowerTray.App");
            string flyoutXaml = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml"));
            string dashXaml = File.ReadAllText(Path.Combine(appDir, "DashboardWindow.xaml"));
            string ctrlCs = File.ReadAllText(Path.Combine(appDir, "AppController.cs"));
            string appCs = File.ReadAllText(Path.Combine(appDir, "App.xaml.cs"));

            Assert(flyoutXaml.Contains("x:Name=\"FlyoutVersionButton\"", StringComparison.Ordinal), "Flyout must expose clickable version badge.");
            Assert(dashXaml.Contains("x:Name=\"SidebarVersionButton\"", StringComparison.Ordinal) &&
                   dashXaml.Contains("x:Name=\"SetAutoCheckUpdatesToggle\"", StringComparison.Ordinal) &&
                   dashXaml.Contains("x:Name=\"BtnCheckUpdates\"", StringComparison.Ordinal) &&
                   dashXaml.Contains("x:Name=\"BtnApplyUpdate\"", StringComparison.Ordinal),
                "Dashboard must expose sidebar version badge and Settings updater controls.");
            Assert(ctrlCs.Contains("_fanCoordinator.IsSupervisionActive", StringComparison.Ordinal) &&
                   ctrlCs.Contains("entryJournal.Data.HasFanSafetyObligation", StringComparison.Ordinal) &&
                   ctrlCs.Contains("preLaunchJournal.Data.HasAnyPendingResource", StringComparison.Ordinal),
                "ApplyAvailableUpdateAsync must block updates during manual fan supervision or pending restore obligations.");
            Assert(appCs.Contains("_controller.MaybeAutoCheckForUpdates();", StringComparison.Ordinal),
                "App must trigger opt-in MaybeAutoCheckForUpdates when opening flyout/Settings.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestV124PowerFlowBreakdown()
    {
        DateTimeOffset t0 = new(2026, 12, 21, 5, 0, 0, TimeSpan.Zero);
        var cfg = new AppConfig();
        var dgpuAwake = new GpuAdapterInfo("NVIDIA GeForce RTX 4080 Laptop GPU", "1.0", "NVIDIA", "PCI\\1", true, false,
            GpuPowerState.AwakeD0Active, false, Array.Empty<string>(), 25.0, 2048, 12282, Array.Empty<string>(), 12.0, 50.0, 24.0, 54);
        var dgpuSleep = dgpuAwake with { PowerState = GpuPowerState.SleepingD3, UtilizationPercent = null, DedicatedVramUsedMb = null, PowerWatts = null, PowerPercent = null, TemperatureC = null };

        // 1. AC charging: CPU 18.0W + dGPU 12.0W = Use >=30.0W, bat +20.0W => In >=50.0W (exact identity: In - Use == Net)
        var sChg = MakeSnapshot(t0, true, 20000) with
        {
            Battery = MakeSnapshot(t0, true, 20000).Battery with { HasCapacityTrend = true },
            Gpus = new[] { dgpuAwake },
            CpuPowerOverride = new CpuPowerSnapshot(Measurement<double>.Ok(18.0, "RAPL", MeasurementQuality.Measured, "W", t0), Measurement<double>.Unavailable("RAPL", "W"), Measurement<double>.Unavailable("RAPL", "W")),
        };
        var pChg = PowerPresentationBuilder.Build(sChg, cfg, nowUtc: t0);
        var bChg = PowerPresentationBuilder.BuildFlowBreakdown(pChg, sChg);
        Assert(bChg.ConsumptionText == "Use: ≥30.0 W" && bChg.InputText == "In: ≥50.0 W", $"AC charging breakdown mismatch: {bChg}");

        // 2. AC steady with sleeping dGPU: CPU 10.0W + 0.0W = Use >=10.0W, In >=10.0W
        var sSteady = sChg with
        {
            Battery = MakeSnapshot(t0, true, 0).Battery with { HasCapacityTrend = true },
            Gpus = new[] { dgpuSleep },
            CpuPowerOverride = new CpuPowerSnapshot(Measurement<double>.Ok(10.0, "RAPL", MeasurementQuality.Measured, "W", t0), Measurement<double>.Unavailable("RAPL", "W"), Measurement<double>.Unavailable("RAPL", "W")),
        };
        var pSteady = PowerPresentationBuilder.Build(sSteady, cfg, nowUtc: t0);
        var bSteady = PowerPresentationBuilder.BuildFlowBreakdown(pSteady, sSteady);
        Assert(bSteady.ConsumptionText == "Use: ≥10.0 W" && bSteady.InputText == "In: ≥10.0 W", $"AC steady breakdown mismatch: {bSteady}");

        // 3. AC discharging with EC 60W class: In must honestly say <Use (60W class)
        var sAcDrain = sChg with
        {
            Battery = MakeSnapshot(t0, true, -12000).Battery with { HasCapacityTrend = true },
            ThermalOverride = ThermalFanSnapshot.Empty() with { EcChargerKind = "usb-c", EcChargerWatts = Measurement<int>.Ok(60, "EC", MeasurementQuality.FirmwareReported, "W", t0), EcChargerRawCode = 0x03 },
        };
        var pAcDrain = PowerPresentationBuilder.Build(sAcDrain, cfg, nowUtc: t0);
        var bAcDrain = PowerPresentationBuilder.BuildFlowBreakdown(pAcDrain, sAcDrain);
        Assert(bAcDrain.ConsumptionText == "Use: ≥30.0 W" && bAcDrain.InputText == "In: <Use (60W class)", $"AC draining breakdown mismatch: {bAcDrain}");

        // 4. Battery discharging: physically measured total draw, In = 0.0 W
        var sBat = sChg with { Battery = MakeSnapshot(t0, false, -14500).Battery with { HasCapacityTrend = true } };
        var pBat = PowerPresentationBuilder.Build(sBat, cfg, nowUtc: t0);
        var bBat = PowerPresentationBuilder.BuildFlowBreakdown(pBat, sBat);
        Assert(bBat.ConsumptionText == "Use: 14.5 W" && bBat.InputText == "In: 0.0 W", $"Battery breakdown mismatch: {bBat}");

        // 5. Stale AC reading: must not fabricate Input W
        var pStale = PowerPresentationBuilder.Build(sChg, cfg, nowUtc: t0.AddMinutes(5));
        var bStale = PowerPresentationBuilder.BuildFlowBreakdown(pStale, sChg);
        Assert(bStale.InputText == "In: —", $"Stale reading must hide input W: {bStale}");
    }

    private static void TestV124QuickRefreshRateSelector()
    {
        Assert(DisplayRefreshSelector.SelectQuickRefreshRates(new[] { 60, 75, 100, 120, 240, 240 }, 60).SequenceEqual(new[] { 60, 120, 240 }),
            "Blade 16 rates must select exactly [60, 120, 240].");
        Assert(DisplayRefreshSelector.SelectQuickRefreshRates(new[] { 60, 144 }, 144).SequenceEqual(new[] { 60, 144 }),
            "Non-Blade 60/144 Hz panel must keep both rates.");
        Assert(DisplayRefreshSelector.SelectQuickRefreshRates(new[] { 60, 90, 144, 165 }, 90).SequenceEqual(new[] { 60, 90, 165 }),
            "Multi-rate non-Blade panel must keep [min, current/mid, max].");
        Assert(DisplayRefreshSelector.SelectQuickRefreshRates(new[] { 60 }, 60).SequenceEqual(new[] { 60 }),
            "Single-rate panel must return [60].");
        Assert(DisplayRefreshSelector.SelectQuickRefreshRates(Array.Empty<int>(), 0).Length == 0,
            "Empty rate list must return empty array.");
    }

    private static void TestV124GpuVramHistoryRecording()
    {
        var buf = new TelemetryHistoryBuffer(10);
        DateTimeOffset t0 = new(2026, 12, 21, 5, 0, 0, TimeSpan.Zero);

        var awake = new GpuAdapterInfo("NVIDIA GeForce RTX 4080 Laptop GPU", "1.0", "NVIDIA", "PCI\\1", true, false,
            GpuPowerState.AwakeD0Active, false, Array.Empty<string>(), 42.0, 6141, 12282, Array.Empty<string>(), 25.0, 50.0, 50.0, 61);
        buf.Add(MakeSnapshot(t0, true, 10000) with { Gpus = new[] { awake } });

        var sleep = awake with { PowerState = GpuPowerState.SleepingD3, UtilizationPercent = null, DedicatedVramUsedMb = null, PowerWatts = null, PowerPercent = null, TemperatureC = null };
        buf.Add(MakeSnapshot(t0.AddSeconds(2), true, 15000) with { Gpus = new[] { sleep } });

        var list = buf.GetSamples();
        Assert(list.Count == 2, "Expected 2 recorded samples.");
        Assert(list[0].GpuUtilizationPercent == 42.0 && list[0].GpuPowerWatts == 25.0 && list[0].GpuPowerPercent == 50.0 && list[0].GpuVramPercent == 50.0,
            "Awake D0 sample must record GPU util, power W, power %, and VRAM %.");
        Assert(list[1].GpuUtilizationPercent == 0.0 && list[1].GpuPowerWatts == 0.0 && list[1].GpuPowerPercent == 0.0 && list[1].GpuVramPercent == 0.0,
            "SleepingD3 sample must zero GPU util, power, and VRAM % so sparklines drop cleanly.");
    }

    private static void TestV124UiAndNvmlWakeSafetyInvariants()
    {
        string root = FindRepoRoot();
        string appDir = Path.Combine(root, "src", "PowerTray.App");
        string flyoutXaml = File.ReadAllText(Path.Combine(appDir, "QuickFlyoutWindow.xaml"));
        string dashXaml = File.ReadAllText(Path.Combine(appDir, "DashboardWindow.xaml"));
        string gpuMonCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32GpuMonitor.cs"));

        Assert(flyoutXaml.Contains("x:Name=\"FlyoutGpuUsageChart\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"FlyoutVramChart\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"FlyoutPowerUseText\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("x:Name=\"FlyoutPowerInText\"", StringComparison.Ordinal) &&
               flyoutXaml.Contains("<StackPanel x:Name=\"DisplayHzChipsPanel\"", StringComparison.Ordinal) &&
               !flyoutXaml.Contains("FlyoutKbdSlider", StringComparison.Ordinal),
            "Flyout must show dGPU/VRAM charts, Use/In breakdown, single-line DisplayHzChipsPanel, and omit keyboard backlight slider.");
        Assert(dashXaml.Contains("x:Name=\"OvPowerUseText\"", StringComparison.Ordinal) &&
               dashXaml.Contains("x:Name=\"OvPowerInText\"", StringComparison.Ordinal),
            "Dashboard Power Flow card must expose OvPowerUseText and OvPowerInText.");
        Assert(gpuMonCs.Contains("CloseNvmlLocked();", StringComparison.Ordinal) &&
               gpuMonCs.Contains("if (!anyDiscreteAwake || !includeLiveActivityWhenAwake || !uniqueDiscrete)", StringComparison.Ordinal) &&
               gpuMonCs.Contains("nvmlDeviceGetEnforcedPowerLimit", StringComparison.Ordinal),
            "Win32GpuMonitor must shut down NVML whenever dGPU sleeps or live polling is off, and prefer enforced power limit.");
    }

    private sealed class StubHttpMessageHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> _handler;
        public StubHttpMessageHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> handler) => _handler = handler;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    private static void TestV130UpdaterEcdsaSignatureAndFailClosed()
    {
        using var ecdsa = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        string pubPem = new string(System.Security.Cryptography.PemEncoding.Write("PUBLIC KEY", ecdsa.ExportSubjectPublicKeyInfo()));
        string otherPem = new string(System.Security.Cryptography.PemEncoding.Write("PUBLIC KEY", other.ExportSubjectPublicKeyInfo()));

        byte[] payload = System.Text.Encoding.UTF8.GetBytes("deadbeef  PowerTray-Portable-1.3.0-win-x64.zip\n");
        string sigB64 = Convert.ToBase64String(ecdsa.SignData(payload, System.Security.Cryptography.HashAlgorithmName.SHA256));

        Assert(ReleaseUpdateService.VerifyDetachedSignature(payload, sigB64, pubPem), "Valid ECDSA P-256 signature must verify.");
        byte[] tampered = System.Text.Encoding.UTF8.GetBytes("deadbeee  PowerTray-Portable-1.3.0-win-x64.zip\n");
        Assert(!ReleaseUpdateService.VerifyDetachedSignature(tampered, sigB64, pubPem), "Tampered payload must fail ECDSA verification.");
        Assert(!ReleaseUpdateService.VerifyDetachedSignature(payload, sigB64, otherPem), "Wrong public key must fail ECDSA verification.");
        Assert(!ReleaseUpdateService.VerifyDetachedSignature(payload, "not-base64!!!", pubPem), "Malformed Base64 signature must return false.");
        Assert(!ReleaseUpdateService.VerifyDetachedSignature(Array.Empty<byte>(), sigB64, pubPem), "Empty payload must return false.");

        // Pinned ECDSA P-256 public key must be configured and valid, while unsigned releases MUST still fail closed.
        Assert(ReleaseUpdateService.IsCryptographicAuthenticityConfigured &&
               !string.IsNullOrWhiteSpace(ReleaseUpdateService.PinnedReleaseSigningPublicKeyPem),
            "Pinned release signing public key must be configured.");
        using (var pinnedCheck = System.Security.Cryptography.ECDsa.Create())
        {
            pinnedCheck.ImportFromPem(ReleaseUpdateService.PinnedReleaseSigningPublicKeyPem!.AsSpan());
            Assert(pinnedCheck.KeySize == 256, $"Pinned ECDSA key must be NIST P-256 (256-bit), got {pinnedCheck.KeySize}.");
        }
        string dir = NewTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "PowerTray.exe"), "stub");
            using var svc = new ReleaseUpdateService();
            var unsignedCheck = new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable, "1.6.2", "1.6.3", "notes", ReleaseUpdateService.ReleasesPageUrl,
                new ReleaseAssetInfo("PowerTray-Portable-1.6.3-win-x64.zip", "https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.3/PowerTray-Portable-1.6.3-win-x64.zip", 100),
                new ReleaseAssetInfo("SHA256SUMS.txt", "https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.3/SHA256SUMS.txt", 100),
                "Update available", DateTimeOffset.UtcNow);
            var blocked = svc.DownloadAndStageUpdateAsync(unsignedCheck, dir).GetAwaiter().GetResult();
            Assert(!blocked.Succeeded && blocked.Message.Contains("not yet cryptographically signed", StringComparison.OrdinalIgnoreCase),
                $"Unsigned update missing SHA256SUMS.txt.sig must fail closed: {blocked.Message}");

            var missingSig = svc.DownloadAndStageUpdateAsync(unsignedCheck, dir, pinnedPublicKeyPemOverride: pubPem).GetAwaiter().GetResult();
            Assert(!missingSig.Succeeded, "Release missing SHA256SUMS.txt.sig must fail closed even with override key.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestV130UpdaterInnoDetectionEtagAndRateLimitFallback()
    {
        string validJson = "{\"tag_name\":\"v9.9.9\",\"html_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/tag/v9.9.9\",\"assets\":[" +
            "{\"name\":\"PowerTray-Setup-9.9.9-x64.exe\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v9.9.9/PowerTray-Setup-9.9.9-x64.exe\",\"size\":2048}," +
            "{\"name\":\"PowerTray-9.9.9-portable-win-x64.zip\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v9.9.9/PowerTray-9.9.9-portable-win-x64.zip\",\"size\":1024}," +
            "{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v9.9.9/SHA256SUMS.txt\",\"size\":200}," +
            "{\"name\":\"SHA256SUMS.txt.sig\",\"browser_download_url\":\"https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v9.9.9/SHA256SUMS.txt.sig\",\"size\":120}]}";
        var parsed = ReleaseUpdateService.ParseReleaseJson(validJson, "1.3.0");
        Assert(parsed.SetupExeAsset is not null && parsed.SignatureAsset is not null, "ParseReleaseJson must capture SetupExeAsset and SignatureAsset.");

        string dir = NewTempDir();
        try
        {
            Assert(!ReleaseUpdateService.IsInnoSetupInstall(dir), "Dir without unins000.exe must not detect as Inno install.");
            File.WriteAllText(Path.Combine(dir, "unins000.exe"), "stub");
            Assert(ReleaseUpdateService.IsInnoSetupInstall(dir), "Dir with unins000.exe must detect as Inno install.");
        }
        finally { Directory.Delete(dir, true); }

        int calls = 0;
        string? seenEtag = null;
        using var etagClient = new System.Net.Http.HttpClient(new StubHttpMessageHandler(req =>
        {
            calls++;
            if (calls == 1)
            {
                var r = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(validJson, System.Text.Encoding.UTF8, "application/json"),
                };
                r.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"abc123\"");
                return r;
            }
            seenEtag = req.Headers.IfNoneMatch.ToString();
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotModified);
        }));
        using (var svc = new ReleaseUpdateService(etagClient))
        {
            var r1 = svc.CheckForUpdatesAsync("1.3.0").GetAwaiter().GetResult();
            var r2 = svc.CheckForUpdatesAsync("1.3.0").GetAwaiter().GetResult();
            Assert(r1.LatestVersion == "9.9.9" && r2.LatestVersion == "9.9.9" && seenEtag == "\"abc123\"",
                $"Expected ETag 304 reuse with If-None-Match='\"abc123\"', got '{seenEtag}'.");
        }

        using var rateClient = new System.Net.Http.HttpClient(new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
            }
            var redir = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Redirect);
            redir.Headers.Location = new Uri("https://github.com/ramamoo3/Power-Tray-for-Windows/releases/tag/v9.9.9");
            return redir;
        }));
        using (var svc = new ReleaseUpdateService(rateClient))
        {
            var fb = svc.CheckForUpdatesAsync("1.3.0").GetAwaiter().GetResult();
            Assert(fb.Status == UpdateCheckStatus.UpdateAvailable && fb.IsRateLimitedFallback && fb.LatestVersion == "9.9.9",
                $"403 fallback should resolve latest tag via redirect: {fb}");
        }
    }

    private static void TestV130DualEcArbitrationAndExternalAutoYield()
    {
        string root = FindRepoRoot();
        string conflictCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ConflictAndTelemetry.cs"));
        Assert(!conflictCs.Contains("Razer EC writes stay disabled", StringComparison.Ordinal),
            "Win32ConflictAndTelemetry.cs must not falsely claim Razer EC writes stay disabled.");
        Assert(conflictCs.Contains("HasRazerOemControllerRunning", StringComparison.Ordinal),
            "Win32ConflictAndTelemetry.cs must expose HasRazerOemControllerRunning.");

        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new ScriptedOemBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            // Put coordinator into ManualConfirmed via valid write
            var manualRes = coord.RequestManualRpm(2400, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(manualRes.Succeeded && coord.GetStatus().State == FanControlState.ManualConfirmed, "Coordinator should enter ManualConfirmed.");

            int autoWritesBefore = oem.AutoWrites;
            Assert(!coord.HandleExternalAutoOverride("Must refuse while EC still reports Manual."),
                "HandleExternalAutoOverride must refuse while EC still reports Manual.");
            // Simulate external controller (e.g. Razer Synapse) switching EC back to Auto
            oem.FanMode = "Auto";
            bool yielded = coord.HandleExternalAutoOverride("Synapse returned fans to Auto.");
            Assert(yielded && coord.GetStatus().State == FanControlState.AutoConfirmed && oem.AutoWrites == autoWritesBefore,
                "HandleExternalAutoOverride must yield ManualConfirmed -> AutoConfirmed with zero EC writes.");
            Assert(!journal.ReadDetailed().Data.HasFanSafetyObligation,
                "HandleExternalAutoOverride must clear RecoveryJournal.HasFanSafetyObligation after both-zone confirmation.");
            Assert(!coord.HandleExternalAutoOverride("Second call should no-op."), "Second yield call must return false.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestV130ShutdownGuardAndCliRestoreTimeout()
    {
        string root = FindRepoRoot();
        string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));
        Assert(appCs.Contains("Shutdown exception:", StringComparison.Ordinal) &&
               appCs.Contains("ExitApplicationCore(bool interactive", StringComparison.Ordinal),
            "App.xaml.cs ExitApplicationCore must wrap shutdown in a top-level try/catch that logs redacted crash details and disposes tray/mutex.");

        string cliCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Cli", "Program.cs"));
        Assert(cliCs.Contains("--timeout-seconds", StringComparison.Ordinal) &&
               cliCs.Contains("Environment.Exit(2)", StringComparison.Ordinal),
            "PowerTray.Cli HandleRestore must enforce --timeout-seconds deadline.");
    }

    private static void TestV130WorkflowSecurityNet10AndDocsReconciled()
    {
        string root = FindRepoRoot();
        string releaseYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        string ciYml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml"));

        Assert(releaseYml.Contains("dotnet-version: '10.0.405'", StringComparison.Ordinal) &&
               ciYml.Contains("dotnet-version: '10.0.405'", StringComparison.Ordinal) &&
               !releaseYml.Contains("net8.0", StringComparison.Ordinal) &&
               !ciYml.Contains("net8.0", StringComparison.Ordinal),
            "Both CI and Release workflows must target .NET 10 LTS with zero leftover net8.0 references.");

        // Ensure zero ${{ expressions inside any `run:` block in release.yml.
        string[] lines = releaseYml.Split('\n');
        bool inRun = false;
        int runIndent = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            string trimmed = line.TrimStart();
            int indent = line.Length - trimmed.Length;
            if (trimmed.StartsWith("run:", StringComparison.Ordinal))
            {
                inRun = true;
                runIndent = indent;
                Assert(!trimmed.Contains("${{", StringComparison.Ordinal), $"Expression injection in release.yml line {i + 1}: {line}");
                continue;
            }
            if (inRun)
            {
                if (trimmed.Length > 0 && indent <= runIndent)
                {
                    inRun = false;
                }
                else
                {
                    Assert(!line.Contains("${{", StringComparison.Ordinal), $"Expression injection in release.yml run block line {i + 1}: {line}");
                }
            }
        }

        string securityMd = File.ReadAllText(Path.Combine(root, "SECURITY.md"));
        Assert(!securityMd.Contains("zero NVML", StringComparison.OrdinalIgnoreCase) &&
               !securityMd.Contains("Zero BIOS or embedded-controller firmware modifications or writes.", StringComparison.Ordinal),
            "SECURITY.md must reconcile opt-in EC writes and D0-only NVML accurately.");

        string readmeMd = File.ReadAllText(Path.Combine(root, "README.md"));
        Assert(!readmeMd.Contains("zero outbound network calls", StringComparison.OrdinalIgnoreCase) &&
               !readmeMd.Contains("never loads NVML", StringComparison.OrdinalIgnoreCase) &&
               !readmeMd.Contains("135 Tests", StringComparison.OrdinalIgnoreCase) &&
               !readmeMd.Contains("135%20Tests", StringComparison.OrdinalIgnoreCase) &&
               !readmeMd.Contains("93 Unit Tests", StringComparison.OrdinalIgnoreCase) &&
               !readmeMd.Contains("93 unit", StringComparison.OrdinalIgnoreCase),
            "README.md must reconcile network, NVML, and stale test-count claims.");

        string auditMd = File.ReadAllText(Path.Combine(root, "docs", "SAFETY_AUDIT.md"));
        Assert(auditMd.Contains("historical internal engineering log", StringComparison.OrdinalIgnoreCase),
            "docs/SAFETY_AUDIT.md must declare itself a historical internal engineering log.");
    }

    private sealed class TwoZoneControllableOemBackend : IRazerOemControlBackend
    {
        public bool BothZonesAuto { get; set; }
        public int AutoWrites { get; private set; }
        public bool IsVerifiedBlade16Available => true;
        public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error) { AutoWrites++; error = string.Empty; return true; }
        public bool TrySetFanManualRpm(int rpm, out string error) { error = string.Empty; return true; }
        public bool TrySetBatteryChargeLimit(int percent, out string error) { error = string.Empty; return true; }
        public bool TrySetKeyboardBrightness(int percent, out string error) { error = string.Empty; return true; }
        public bool TrySetLidLogoPower(bool enabled, out string error) { error = string.Empty; return true; }
        public bool TryReadBatteryChargeLimit(out int percent) { percent = 100; return true; }
        public bool TryReadKeyboardBrightness(out int percent) { percent = 50; return true; }
        public bool TryReadLidLogoPower(out bool enabled) { enabled = true; return true; }
        public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode) { perfMode = "Balanced"; fanMode = "Auto"; return true; }
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            state = new RazerDualZoneFanModeState("Balanced", "Auto", "Balanced", BothZonesAuto ? "Auto" : "Manual");
            return true;
        }
        public bool TryConfirmBothZonesFanAuto() => BothZonesAuto;
    }

    private static void TestV131NvmlReleaseWhenHiddenAndStrictSystemPath()
    {
        string root = FindRepoRoot();
        string gpuCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32GpuMonitor.cs"));
        string hostCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "WindowsPlatformHost.cs"));
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));

        Assert(gpuCs.Contains("public void ReleaseLivePollingHandles()", StringComparison.Ordinal) &&
               !gpuCs.Contains("NativeLibrary.TryLoad(\"nvml.dll\"", StringComparison.Ordinal),
            "Win32GpuMonitor must expose ReleaseLivePollingHandles() and must not fall back to bare \"nvml.dll\" search path.");
        Assert(hostCs.Contains("Gpus: Gpu.ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: false)", StringComparison.Ordinal) &&
               hostCs.Contains("Gpu.ReleaseLivePollingHandles();", StringComparison.Ordinal),
            "WindowsPlatformHost must skip live NVML/PDH in CollectInventory() and release live handles in BackgroundMinimal when Adaptive is off.");
        Assert(ctrlCs.Contains("_host.Gpu.ReleaseLivePollingHandles();", StringComparison.Ordinal),
            "AppController.SetUiVisible(false) must immediately release NVML/PDH handles.");
    }

    private static void TestV131ExternalAutoYieldRequiresBothZonesAndClearsJournal()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new TwoZoneControllableOemBackend { BothZonesAuto = false };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var mono = new MockMonotonicClock();
            var clock = new MockClock();
            var coord = new FanControlCoordinator(exec, new OemThermalWatchdog(mono), clock, mono);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            var manualRes = coord.RequestManualRpm(2600, ctx, 55, mono.ElapsedSeconds, 44, mono.ElapsedSeconds, true);
            Assert(manualRes.Succeeded && coord.GetStatus().State == FanControlState.ManualConfirmed, "Should enter ManualConfirmed.");
            Assert(journal.ReadDetailed().Data.HasFanSafetyObligation, "Journal must record manual fan obligation.");

            // Zone 1 reported Auto, but Zone 2 is still Manual -> MUST refuse to disarm watchdog or clear journal!
            bool rejectedYield = coord.HandleExternalAutoOverride("Zone 1 transient Auto.");
            Assert(!rejectedYield && coord.GetStatus().State == FanControlState.ManualConfirmed && coord.IsSupervisionActive,
                "Must NOT disarm thermal watchdog when both EC zones do not confirm Auto.");
            Assert(journal.ReadDetailed().Data.HasFanSafetyObligation, "Journal obligation must remain set when yield is refused.");

            // Now both Zone 1 & Zone 2 confirm Auto -> yield cleanly AND clear journal obligation with zero EC writes!
            oem.BothZonesAuto = true;
            bool acceptedYield = coord.HandleExternalAutoOverride("Both zones confirmed Auto.");
            Assert(acceptedYield && coord.GetStatus().State == FanControlState.AutoConfirmed && !coord.IsSupervisionActive && oem.AutoWrites == 0,
                "Confirmed both-zone Auto must transition to AutoConfirmed with zero EC writes.");
            Assert(!journal.ReadDetailed().Data.HasFanSafetyObligation, "Journal manual-fan obligation must be cleared after confirmed external Auto.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestV131InnoUpdaterDirRecoveryShutdownSignalAndCliFlush()
    {
        string script = ReleaseUpdateService.BuildInnoUpdaterScript(
            @"C:\Custom Path\PowerTray",
            @"C:\Temp\PowerTray-Setup-1.3.1-x64.exe",
            @"C:\Temp\work",
            "1.3.1",
            "TestUser");
        Assert(script.Contains("\"/DIR=`\"$installDir`\"\"", StringComparison.Ordinal) &&
               script.Contains("Remove-Item -LiteralPath $workRoot", StringComparison.Ordinal) &&
               !script.Contains("Stop-Process", StringComparison.OrdinalIgnoreCase),
            "BuildInnoUpdaterScript must pass quoted /DIR, clean workRoot on exit/error, and never force-kill.");

        int relaunchMatches = System.Text.RegularExpressions.Regex.Matches(script, @"Start-Process -FilePath \$exePath").Count;
        Assert(relaunchMatches >= 3, $"BuildInnoUpdaterScript must relaunch PowerTray on success, non-zero exit, and catch (found {relaunchMatches}).");

        string root = FindRepoRoot();
        string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));
        int catchIdx = appCs.IndexOf("Shutdown exception:", StringComparison.Ordinal);
        Assert(catchIdx > 0 && appCs[catchIdx..].Contains("_shutdownSignal?.Set();", StringComparison.Ordinal),
            "App.xaml.cs ExitApplicationCore catch path must signal _shutdownSignal before disposing it.");

        string cliCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Cli", "Program.cs"));
        Assert(cliCs.Contains("Console.Error.Flush();", StringComparison.Ordinal),
            "PowerTray.Cli HandleRestore timeout must flush Console.Error before Environment.Exit(2).");
    }

    private static void TestWave1F01DualZoneRestoreAndZoneByteValidation()
    {
        // T12: Zone 1 Auto reply MUST be rejected when querying Zone 2!
        byte[] z1AutoArgs = { 0x00, 0x01, 0x00, 0x00 }; // zone=1, Balanced, Auto
        Assert(RazerEcProtocol.TryParsePerfAndFanMode(z1AutoArgs, expectedZone: 1, out string? p1, out string? f1) &&
               p1 == "Balanced" && f1 == "Auto",
            "Valid Zone 1 Auto frame must parse for Zone 1.");
        Assert(!RazerEcProtocol.TryParsePerfAndFanMode(z1AutoArgs, expectedZone: 2, out _, out _),
            "Zone 1 Auto frame MUST be rejected when expectedZone == 2 (T12).");

        // T12 wire-level check: transaction ConfirmPerfAndFanMode rejects swapped Zone 1 reply for Zone 2 query.
        var swappedExchange = new SwappedZone2Exchange();
        RazerHidWriteResult txRes = RazerBlade16FanTransaction.SetFanAuto(swappedExchange, RazerSafePerfPreset.Balanced);
        Assert(!txRes.Succeeded && txRes.FailureKind == RazerHidFailureKind.ModeReadBackFailed && txRes.FailedZone == 2,
            "SetFanAuto must fail when Zone 2 read-back echoes zone byte 1.");

        // T01: RestoreAllDetailed MUST NOT clear pending manual fan when Zone 1 is Auto but Zone 2 is still Manual!
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new MockRazerOemControlBackend
            {
                CurrentPerfPreset = RazerSafePerfPreset.Balanced,
                CurrentFanMode = "Auto",
                Zone2FanModeOverride = "Manual",
            };
            var sys = new MockSystemInfoReader();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);

            // Seed durable pending manual fan obligation on matching device.
            var data = new RecoveryJournalData
            {
                HardwareFingerprint = sys.ReadFingerprint(),
                DeviceIdentityKey = RecoveryJournalData.ComputeDeviceIdentityKey(sys.ReadFingerprint()),
                PendingOemFanManual = true,
                PowerTrayModifiedOemFanManual = true,
                OriginalOemPerfMode = "Balanced",
            };
            Assert(journal.TrySave(data, out _), "Seed journal save must succeed.");

            // First restore: Auto write fails -> Zone 2 stays Manual -> MUST NOT report AlreadyVerified or clear obligation!
            oem.FailNextWrite = true;
            RestoreSummary failSummary = exec.RestoreAllDetailed();
            Assert(!failSummary.IsComplete && journal.ReadDetailed().Data.HasFanSafetyObligation,
                "T01: Restore must NOT clear manual obligation when Zone 1 is Auto, Zone 2 is Manual, and Auto write fails.");
            Assert(failSummary.Resources.All(r => r.Outcome != RestoreResourceOutcome.AlreadyVerified),
                "T01: Must NOT return AlreadyVerified while Zone 2 is still Manual.");

            // Second restore: Auto write succeeds -> writes Auto to both zones and completes!
            oem.FailNextWrite = false;
            RestoreSummary okSummary = exec.RestoreAllDetailed();
            Assert(okSummary.IsComplete && oem.WriteCount == 1 && !journal.ReadDetailed().Data.HasFanSafetyObligation,
                "T01: Restore must actively write Auto to reconcile Zone 2 and complete only after write succeeds.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class SwappedZone2Exchange : IRazerHidExchange
    {
        public bool IsAvailable => true;
        public RazerHidWriteResult WriteAudited(RazerAuditedWriteCommand command, byte[] args, byte? zone) => RazerHidWriteResult.Ok();
        public bool TryQueryReadOnly(RazerReadOnlyCommand command, byte[] args, byte? zone, out byte[] replyArgs, out RazerHidFailureKind failureKind, out string error)
        {
            failureKind = RazerHidFailureKind.None;
            error = string.Empty;
            // Deliberately return zone=1 Balanced Auto even when Zone 2 was queried!
            replyArgs = new byte[] { 0x00, 0x01, 0x00, 0x00 };
            return true;
        }
        public void DelayMs(int ms) { }
    }

    private static void TestWave1F03MissingPrimaryWithActiveBackupRefusesNoOp()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var sys = new MockSystemInfoReader();
            var journal = new RecoveryJournal(jPath);
            var oem = new MockRazerOemControlBackend { CurrentFanMode = "Auto" };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            // 1. Pristine install (neither primary nor .bak exists) -> verified no-op.
            RestoreSummary pristine = exec.RestoreAllDetailed();
            Assert(pristine.IsComplete && pristine.IsVerifiedNoOp && pristine.InitialJournalStatus == JournalReadStatus.Missing,
                "Pristine install with no journal or backup must remain a verified no-op.");

            // 2. Apply manual fan (writes both journal.json and journal.json.bak), then delete primary journal.json (T05).
            Assert(exec.SetOemFanManualRpm(2600, ctx, 55, 45).Succeeded, "Manual fan apply must succeed.");
            Assert(File.Exists(jPath) && File.Exists(jPath + ".bak"), "Both primary and backup journal must exist.");
            File.Delete(jPath);

            // Reopen fresh instance and inspect/restore: MUST NOT report Missing or IsVerifiedNoOp!
            var journalAfter = new RecoveryJournal(jPath);
            JournalReadResult readAfter = journalAfter.ReadDetailed();
            Assert(readAfter.Status == JournalReadStatus.MissingPrimaryWithBackup && !readAfter.IsReadable,
                $"Expected MissingPrimaryWithBackup, got {readAfter.Status}.");

            var execAfter = new SafeExecutor(new SafeCore(), journalAfter, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            RestoreSummary summary = execAfter.RestoreAllDetailed();
            Assert(!summary.IsComplete && !summary.IsVerifiedNoOp,
                "T05: Missing primary with pending backup MUST return incomplete (never verified no-op).");
            Assert(oem.CurrentFanMode == "Auto",
                "T05: Live Manual fan must still be reverted to Auto during unreadable/missing-primary recovery.");
            Assert(File.Exists(jPath + ".bak"), "Companion backup must remain preserved for inspection.");

            // 3. Clean backup after clean completion (primary missing) -> genuine clean no-op.
            var cleanJournal = new RecoveryJournal(Path.Combine(dir, "clean.json"));
            Assert(cleanJournal.TrySave(new RecoveryJournalData { PendingScheme = true }, out _), "Save clean test.");
            Assert(cleanJournal.TryClear(out _), "Clear clean test.");
            File.Delete(Path.Combine(dir, "clean.json"));
            Assert(cleanJournal.ReadDetailed().Status == JournalReadStatus.Missing,
                "Missing primary with CompletedClean backup must cleanly report Missing.");

            // 4. Access denied on primary -> IoError, never Missing.
            var faulty = new FaultyJournalFileOps { FailReadAccessDenied = true };
            var deniedJournal = new RecoveryJournal(Path.Combine(dir, "denied.json"), faulty);
            Assert(deniedJournal.ReadDetailed().Status == JournalReadStatus.IoError,
                "Access denied reading journal must return IoError, never Missing.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave1F04UnconfirmedOemWriteAndRequiredBaseline()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var sys = new MockSystemInfoReader();
            var oem = new MockRazerOemControlBackend { BatteryChargeLimitPercent = 100 };
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, oem);
            var ctx = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };

            // T03: Unreadable baseline MUST block discretionary OEM writes with zero writes sent!
            oem.FailBaselineRead = true;
            Assert(!exec.SetOemBatteryChargeLimit(80, ctx).Succeeded && oem.WriteCount == 0,
                "T03: Battery Care write must be refused when original baseline cannot be read.");
            Assert(!exec.SetOemKeyboardBrightness(40, ctx).Succeeded && oem.WriteCount == 0,
                "T03: Keyboard brightness write must be refused when original baseline cannot be read.");
            Assert(!exec.SetOemLidLogoPower(false, ctx).Succeeded && oem.WriteCount == 0,
                "T03: Lid logo write must be refused when original baseline cannot be read.");
            Assert(!exec.SetOemPerfPreset(RazerSafePerfPreset.Silent, ctx).Succeeded && oem.WriteCount == 0,
                "T03: OEM preset write must be refused when original baseline cannot be read.");
            Assert(!exec.SetOemFanManualRpm(2400, ctx, 55, 45).Succeeded && oem.WriteCount == 0,
                "T03: Manual fan write must be refused when original baseline cannot be read.");
            Assert(!journal.ReadDetailed().Data.HasAnyUnresolvedObligation, "Refused baseline reads must leave journal clean.");

            // T02: Unconfirmed write (bytes mutated firmware 100% -> 80%, then read-back timed out) MUST keep PendingBatteryLimit!
            oem.FailBaselineRead = false;
            var unconfirmedOem = new UnconfirmedBatteryCareOemBackend { BatteryChargeLimitPercent = 100 };
            var execUnconf = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), sys, unconfirmedOem);

            OperationResult unconfRes = execUnconf.SetOemBatteryChargeLimit(80, ctx);
            Assert(!unconfRes.Succeeded, "Unconfirmed write must return failure.");
            Assert(unconfirmedOem.BatteryChargeLimitPercent == 80, "Simulated firmware mutated to 80%.");
            RecoveryJournalData jd = journal.ReadDetailed().Data;
            Assert(jd.PendingBatteryLimit && jd.OriginalBatteryChargeLimitPercent == 100,
                "T02: Unconfirmed OEM write MUST preserve PendingBatteryLimit and OriginalBatteryChargeLimitPercent=100.");

            unconfirmedOem.SimulateUnconfirmedNext = false;
            RestoreSummary restored = execUnconf.RestoreAllDetailed();
            Assert(restored.IsComplete && !restored.IsVerifiedNoOp && unconfirmedOem.BatteryChargeLimitPercent == 100,
                "T02: Restore after unconfirmed Battery Care write must actively revert firmware 80% -> 100%.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class UnconfirmedBatteryCareOemBackend : IRazerOemControlBackend
    {
        public bool IsVerifiedBlade16Available => true;
        public bool SimulateUnconfirmedNext { get; set; } = true;
        public int BatteryChargeLimitPercent { get; set; } = 100;
        public bool TrySetFanAuto(RazerSafePerfPreset perfPreset, out string error) { error = string.Empty; return true; }
        public bool TrySetFanManualRpm(int rpm, out string error) { error = string.Empty; return true; }
        public bool TrySetBatteryChargeLimit(int percent, out string error)
        {
            BatteryChargeLimitPercent = percent;
            if (SimulateUnconfirmedNext)
            {
                error = "0x0712 written but 0x0792 read-back timed out.";
                return false;
            }
            error = string.Empty;
            return true;
        }
        public bool TrySetKeyboardBrightness(int percent, out string error) { error = string.Empty; return true; }
        public bool TrySetLidLogoPower(bool enabled, out string error) { error = string.Empty; return true; }
        public bool TryReadBatteryChargeLimit(out int percent) { percent = BatteryChargeLimitPercent; return true; }
        public bool TryReadKeyboardBrightness(out int percent) { percent = 50; return true; }
        public bool TryReadLidLogoPower(out bool enabled) { enabled = true; return true; }
        public bool TryReadPerfAndFanMode(out string? perfMode, out string? fanMode) { perfMode = "Balanced"; fanMode = "Auto"; return true; }
        public bool TryReadDualZonePerfAndFanMode(out RazerDualZoneFanModeState? state)
        {
            state = new RazerDualZoneFanModeState("Balanced", "Auto", "Balanced", "Auto");
            return true;
        }
    }

    private static void TestWave1F05CleanJournalClearsStaleDeviceIdentity()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var sys = new MockSystemInfoReader();
            var power = new MockPowerBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), sys);
            var ctx = ValidLevel1Ctx();

            // 1. Apply and restore cleanly on OS build 26300.
            Assert(exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, alsoApplyPreferredRefreshRate: false).Succeeded,
                "Initial apply must succeed.");
            RestoreSummary r1 = exec.RestoreAllDetailed();
            Assert(r1.IsComplete, "First restore must complete.");
            RecoveryJournalData cleanData = journal.ReadDetailed().Data;
            Assert(cleanData.CompletedClean && cleanData.DeviceIdentityKey is null && cleanData.HardwareFingerprint is null,
                "T06: Clean journal finalization must clear stale DeviceIdentityKey and HardwareFingerprint.");

            // 2. Simulate Windows Update / BIOS update (OS build 26300 -> 26400, BIOS 2.02 -> 2.05).
            sys.Fingerprint = sys.Fingerprint with { OsBuild = 26400, BiosVersion = "2.05" };

            // 3. Apply and restore on updated OS/BIOS -> must capture new identity and restore cleanly without mismatch!
            Assert(exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, alsoApplyPreferredRefreshRate: false).Succeeded,
                "Apply after OS/BIOS update must succeed.");
            RestoreSummary r2 = exec.RestoreAllDetailed();
            Assert(r2.IsComplete && r2.Resources.All(res => res.Outcome != RestoreResourceOutcome.Deferred),
                "T06: Restore after OS/BIOS update must succeed without stale DeviceIdentityKey mismatch.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave1F09StrictGpuD0GateAndMinimizedStartup()
    {
        // D0 (1) -> confirmed awake
        var (sD0, d0Ok) = GpuActivityClassifier.MapWin32DevicePowerState(1, displayRequired: false);
        Assert(sD0 == GpuPowerState.AwakeD0Idle && d0Ok, "D0 without display must map to AwakeD0Idle + confirmed D0.");

        var (sD0Disp, d0DispOk) = GpuActivityClassifier.MapWin32DevicePowerState(1, displayRequired: true);
        Assert(sD0Disp == GpuPowerState.DisplayRequired && d0DispOk, "D0 with display must map to DisplayRequired + confirmed D0.");

        // D1 (2), D2 (3), D3 (4) -> sleeping, NOT confirmed D0!
        foreach (int sleepState in new[] { 2, 3, 4 })
        {
            var (st, isD0) = GpuActivityClassifier.MapWin32DevicePowerState(sleepState, displayRequired: true);
            Assert(st == GpuPowerState.SleepingD3 && !isD0,
                $"DEVICE_POWER_STATE {sleepState} (D{sleepState - 1}) must map to SleepingD3 with ConfirmedHardwareD0=false.");
        }

        // Unspecified (0) / Invalid (5) -> Unknown, NOT confirmed D0!
        var (sUnk, unkD0) = GpuActivityClassifier.MapWin32DevicePowerState(0, displayRequired: true);
        Assert(sUnk == GpuPowerState.Unknown && !unkD0, "Unknown power state must NEVER confirm D0.");

        // Verify App.xaml.cs passes startMinimized to AppController and Win32GpuMonitor gates polling on confirmedHardwareD0.
        string root = FindRepoRoot();
        string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));
        string gpuCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32GpuMonitor.cs"));
        Assert(appCs.Contains("new AppController(startMinimized: startMinimized)", StringComparison.Ordinal),
            "App.xaml.cs must pass startMinimized into AppController constructor.");
        Assert(ctrlCs.Contains("startMinimized\r\n            ? TelemetryPollScope.BackgroundMinimal", StringComparison.Ordinal) ||
               ctrlCs.Contains("startMinimized\n            ? TelemetryPollScope.BackgroundMinimal", StringComparison.Ordinal),
            "AppController constructor must use BackgroundMinimal scope when started with --minimized.");
        Assert(gpuCs.Contains("if (confirmedHardwareD0)", StringComparison.Ordinal) &&
               !gpuCs.Contains("return displayRequired ? GpuPowerState.DisplayRequired : GpuPowerState.Unknown;", StringComparison.Ordinal),
            "Win32GpuMonitor must only poll live GPU activity when CM_POWER_DATA confirmed D0 and must return Unknown on failed reads.");
    }

    private static void TestWave1F10StaleChargerAndImmediateSafetyDowngrade()
    {
        DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        BatterySnapshot acBattery = new MockBatteryReader().Snapshot with
        {
            IsOnAcPower = Measurement<bool>.Ok(true, "Mock", MeasurementQuality.OperatingSystemReported, timestampUtc: t0),
            SignedRateMw = Measurement<long>.Ok(15000, "Mock", MeasurementQuality.OperatingSystemReported, "mW", timestampUtc: t0),
        };

        // T08: Hour-old 330W EC reading MUST NOT unlock OemFullPower!
        ThermalFanSnapshot stale330W = ThermalFanSnapshot.Empty("stale") with
        {
            EcChargerWatts = Measurement<int>.Ok(330, "Razer EC", MeasurementQuality.FirmwareReported, "W", timestampUtc: t0.AddHours(-1)),
            EcChargerKind = "main",
        };
        PowerSourceKind staleClassified = AdaptiveGovernor.ClassifyPowerSource(acBattery, UserDeclaredAdapter.Oem330W, false, stale330W, t0, TimeSpan.FromSeconds(45));
        Assert(staleClassified == PowerSourceKind.ExternalPowerUnknown,
            $"T08: Hour-old 330W EC reading must be classified as ExternalPowerUnknown, got {staleClassified}.");

        // Fresh 330W EC reading STILL classifies as OemFullPower.
        ThermalFanSnapshot fresh330W = stale330W with
        {
            EcChargerWatts = Measurement<int>.Ok(330, "Razer EC", MeasurementQuality.FirmwareReported, "W", timestampUtc: t0.AddSeconds(-5)),
        };
        Assert(AdaptiveGovernor.ClassifyPowerSource(acBattery, UserDeclaredAdapter.AutoUnknown, false, fresh330W, t0, TimeSpan.FromSeconds(45)) == PowerSourceKind.OemFullPower,
            "Fresh 330W EC reading must classify as OemFullPower.");

        // T10: Active Performance profile must IMMEDIATELY downshift when AC becomes unknown/limited within 30s dwell!
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            AutoPerformanceForGames = true,
            MinimumProfileDwellSeconds = 30,
        };
        gov.MarkApplied(ProfileId.Performance, constraintStep: 0, appliedAtUtc: t0);

        // Only 5 seconds later (< 30s dwell!), charger becomes stale/unknown -> MUST immediately apply Portable!
        DateTimeOffset t1 = t0.AddSeconds(5);
        var snapDown = new TelemetrySnapshot(
            CapturedAtUtc: t1,
            Battery: acBattery with { IsOnAcPower = Measurement<bool>.Ok(true, "Mock", MeasurementQuality.OperatingSystemReported, timestampUtc: t1) },
            CpuUtilizationPercent: Measurement<double>.Ok(20, "Mock", MeasurementQuality.OperatingSystemReported, "%", t1),
            Gpus: Array.Empty<GpuAdapterInfo>(),
            PrimaryDisplay: null,
            DetectedPowerSource: PowerSourceKind.ExternalPowerUnknown,
            SystemSuspended: false,
            DisplayOff: false,
            HasActiveHeavyWorkload: false,
            HasActiveAiWorkload: false,
            ActiveForegroundProcess: "chrome",
            DetectedWorkloadHints: Array.Empty<string>(),
            ThermalOverride: stale330W);

        GovernorDecision downDecision = gov.Evaluate(snapDown, cfg, fingerprintValid: true, hasConflict: false);
        Assert(downDecision.TargetProfile == ProfileId.Portable && downDecision.ShouldApply,
            $"T10: Mandatory safety downgrade from Performance to Portable must bypass 30s dwell (Target={downDecision.TargetProfile}, ShouldApply={downDecision.ShouldApply}).");
    }

    private static void TestWave1F11IdleDrainMonitorCadenceMath()
    {
        var gov = new AdaptiveGovernor();
        var cfg = new AppConfig
        {
            AccessLevel = AccessLevel.Level1WindowsSafe,
            AdaptiveEnabled = true,
            DrainAverageWindowSeconds = 30,
            IdlePollIntervalSeconds = 15,
            DrainConstrainWatts = 8.0,
            TelemetryStaleSeconds = 30.0,
        };

        DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        // T13: Simulate 3 idle polls spaced 15.1 seconds apart (t=0s, 15.1s, 30.2s) with -15W sustained AC discharge!
        GovernorDecision? last = null;
        foreach (double offsetSec in new[] { 0.0, 15.1, 30.2 })
        {
            DateTimeOffset ts = t0.AddSeconds(offsetSec);
            BatterySnapshot bat = new MockBatteryReader().Snapshot with
            {
                IsOnAcPower = Measurement<bool>.Ok(true, "Mock", MeasurementQuality.OperatingSystemReported, timestampUtc: ts),
                SignedRateMw = Measurement<long>.Ok(-15000, "Mock", MeasurementQuality.OperatingSystemReported, "mW", timestampUtc: ts),
                IsCharging = false,
                IsDischarging = true,
            };
            var snap = new TelemetrySnapshot(
                CapturedAtUtc: ts,
                Battery: bat,
                CpuUtilizationPercent: Measurement<double>.Ok(35, "Mock", MeasurementQuality.OperatingSystemReported, "%", ts),
                Gpus: Array.Empty<GpuAdapterInfo>(),
                PrimaryDisplay: null,
                DetectedPowerSource: PowerSourceKind.UsbPdLimited,
                SystemSuspended: false,
                DisplayOff: false,
                HasActiveHeavyWorkload: false,
                HasActiveAiWorkload: false,
                ActiveForegroundProcess: null,
                DetectedWorkloadHints: Array.Empty<string>());
            last = gov.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
        }

        Assert(last is not null && last.DrainConstraintStep >= 1 && last.State == GovernorState.PowerConstrained && last.ShouldApply,
            $"T13: Sustained -15W AC discharge at 15.1s idle spacing MUST trigger drain constraint (Step={last?.DrainConstraintStep}, State={last?.State}).");
    }

    private static void TestWave1F13ConfigBackupStripsWriteConsent()
    {
        string dir = NewTempDir();
        try
        {
            string cfgPath = Path.Combine(dir, "config.json");
            var store = new ConfigStore(cfgPath);

            // Save a config with ALL write permissions enabled + custom UI preference -> populates .bak on second save.
            var privileged = new AppConfig
            {
                AccessLevel = AccessLevel.Level1WindowsSafe,
                AdaptiveEnabled = true,
                ManualPinnedProfile = ProfileId.Balanced,
                AllowAuditedOemHidControls = true,
                AllowRegistryGpuPreferences = true,
                AutoSwitchRefreshRate = true,
                UseWindowsAccentColor = false,
            };
            store.Save(privileged);
            // User revokes permissions on second save (previous enabled state is now in .bak!).
            var revoked = new AppConfig
            {
                AccessLevel = AccessLevel.Level0Monitoring,
                AdaptiveEnabled = false,
                AllowAuditedOemHidControls = false,
                UseWindowsAccentColor = false,
            };
            store.Save(revoked);

            // Corrupt primary config.json -> Load() falls back to .bak!
            File.WriteAllText(cfgPath, "{ corrupt json");
            var (loaded, warning) = store.Load();
            Assert(warning is not null, "Corrupt config must produce a warning.");
            Assert(loaded.AccessLevel == AccessLevel.Level0Monitoring &&
                   !loaded.AdaptiveEnabled &&
                   loaded.ManualPinnedProfile is null &&
                   !loaded.AllowAuditedOemHidControls &&
                   !loaded.AllowRegistryGpuPreferences &&
                   !loaded.AutoSwitchRefreshRate,
                "T14: Backup config recovery MUST strip all write-consent permissions back to Level 0.");
            Assert(!loaded.UseWindowsAccentColor, "Non-write UI preference from backup may still be preserved.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave1F14SetOemFanAutoPresetEnforcesSafeCore()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new MockRazerOemControlBackend();
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);

            // T15a: Level 0 context + arbitrary Performance preset -> MUST reject with zero writes!
            var lvl0 = ValidLevel1Ctx(PowerSourceKind.OemFullPower) with
            {
                ConfiguredAccessLevel = AccessLevel.Level0Monitoring,
                AllowAuditedOemHidControls = false,
                VerifiedRazerBlade16Hid = true,
            };
            OperationResult r1 = exec.SetOemFanAuto(lvl0, RazerSafePerfPreset.Performance);
            Assert(!r1.Succeeded && r1.WasRejectedBySafeCore && oem.WriteCount == 0,
                "T15: SetOemFanAuto(Performance) MUST be rejected under Level 0 / opt-out.");

            // T15b: Level 1 + opt-in + Battery + Performance preset -> MUST reject with zero writes!
            var battCtx = ValidLevel1Ctx(PowerSourceKind.Battery) with
            {
                AllowAuditedOemHidControls = true,
                VerifiedRazerBlade16Hid = true,
            };
            OperationResult r2 = exec.SetOemFanAuto(battCtx, RazerSafePerfPreset.Performance);
            Assert(!r2.Succeeded && r2.WasRejectedBySafeCore && oem.WriteCount == 0,
                "T15: SetOemFanAuto(Performance) MUST be rejected on Battery power.");

            // Emergency Auto WITHOUT an arbitrary preset still works when a fan safety obligation exists!
            var lvl1 = ValidLevel1Ctx() with { AllowAuditedOemHidControls = true, VerifiedRazerBlade16Hid = true, FirmwareTempsFresh = true };
            Assert(exec.SetOemFanManualRpm(2400, lvl1, 55, 45).Succeeded, "Manual apply should succeed.");
            OperationResult rEmergency = exec.SetOemFanAuto(lvl0, perfPreset: null);
            Assert(rEmergency.Succeeded && oem.CurrentFanMode == "Auto" && oem.CurrentPerfPreset == RazerSafePerfPreset.Balanced,
                "Safety-restoring SetOemFanAuto(null) must still recover an active manual fan obligation back to Balanced Auto.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave1F15GpuPrefCaseInsensitivityAndTriStateRead()
    {
        string dir = NewTempDir();
        try
        {
            string jPath = Path.Combine(dir, "journal.json");
            var journal = new RecoveryJournal(jPath);
            var gpuPrefs = new MockGpuPreferenceStore();
            gpuPrefs.RawEntries[@"C:\Apps\Tool.exe"] = "GpuPreference=2;AutoHDREnable=1;";
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), new MockDisplayBackend(), gpuPrefs, new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true };

            // First write with PascalCase path.
            Assert(exec.SetGpuPreference(@"C:\Apps\Tool.exe", GpuPreferenceMode.PowerSavingIntegrated, ctx).Succeeded,
                "First GPU preference apply must succeed.");

            // Reload journal fresh from disk (JSON deserialization!), then write again with lowercase path (T07).
            var journal2 = new RecoveryJournal(jPath);
            var exec2 = new SafeExecutor(new SafeCore(), journal2, new MockPowerBackend(), new MockDisplayBackend(), gpuPrefs, new MockSystemInfoReader());
            Assert(exec2.SetGpuPreference(@"c:\apps\tool.exe", GpuPreferenceMode.LetWindowsDecide, ctx).Succeeded,
                "Second mixed-case GPU preference apply must succeed.");

            RecoveryJournalData loaded = journal2.ReadDetailed().Data;
            Assert(loaded.OriginalGpuPreferenceRawValues.Count == 1 &&
                   loaded.OriginalGpuPreferenceRawValues.TryGetValue(@"C:\APPS\TOOL.EXE", out string? orig) &&
                   orig == "GpuPreference=2;AutoHDREnable=1;",
                $"T07: Deserialized journal must stay case-insensitive and preserve original value (count={loaded.OriginalGpuPreferenceRawValues.Count}).");

            // Restore must revert back to the true original value (GpuPreference=2;AutoHDREnable=1;), NOT the intermediate value!
            RestoreSummary restored = exec2.RestoreAllDetailed();
            Assert(restored.IsComplete && gpuPrefs.RawEntries[@"C:\Apps\Tool.exe"] == "GpuPreference=2;AutoHDREnable=1;",
                "T07: Restore must revert to exact first original HKCU string.");

            // Tri-state registry read error MUST block writing instead of assuming 'missing' (null).
            gpuPrefs.FailRead = true;
            OperationResult unreadableRes = exec2.SetGpuPreference(@"C:\Apps\Other.exe", GpuPreferenceMode.PowerSavingIntegrated, ctx);
            Assert(!unreadableRes.Succeeded && !gpuPrefs.RawEntries.ContainsKey(@"C:\Apps\Other.exe"),
                "Unreadable HKCU registry must block GPU preference writes.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave1F20DiagnosticsExportRedactsLocalAppPaths()
    {
        var inv = new SystemInventory(
            CapturedAtUtc: DateTimeOffset.UtcNow,
            Fingerprint: new MockSystemInfoReader().Fingerprint,
            WindowsDisplayVersion: "26H2",
            OsArchitecture: "X64",
            BiosReleaseDate: "09/19/2023",
            CpuTopology: new MockSystemInfoReader().Topology,
            Gpus: Array.Empty<GpuAdapterInfo>(),
            CurrentDisplayModes: Array.Empty<DisplayModeInfo>(),
            AvailablePrimaryRefreshRates: Array.Empty<DisplayModeInfo>(),
            RazerUsbDevices: Array.Empty<RazerDeviceInfo>(),
            PowerSchemes: Array.Empty<PowerSchemeInfo>(),
            ActivePowerSettings: null,
            Conflicts: Array.Empty<ConflictEntry>(),
            GpuPreferences: new[]
            {
                new GpuPreferenceEntry(@"D:\Clients\Acme\secret.exe", "secret", GpuPreferenceMode.PowerSavingIntegrated, true, false),
                new GpuPreferenceEntry(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome", GpuPreferenceMode.PowerSavingIntegrated, true, true),
            },
            Battery: new MockBatteryReader().Snapshot,
            IsElevatedProcess: false);

        string exported = DiagnosticsRedactor.SerializeSafeDiagnosticsExport(
            version: "1.3.1",
            accessLevel: AccessLevel.Level0Monitoring,
            inventory: inv,
            capabilities: Array.Empty<CapabilityEntry>(),
            journalStatus: JournalReadStatus.Valid,
            journalOriginalGpuPreferenceKeys: new[] { @"D:\Clients\Acme\secret.exe" },
            journalHasPending: false,
            journalHasFanObligation: false,
            journalHasRecordedChanges: true,
            journalOriginalSchemeName: "Balanced",
            safeCoreAudit: Array.Empty<string>(),
            recentDecision: null,
            userName: "alice",
            machineName: "ALICE-PC");

        Assert(!exported.Contains("Clients", StringComparison.OrdinalIgnoreCase) &&
               !exported.Contains("Acme", StringComparison.OrdinalIgnoreCase) &&
               !exported.Contains("secret", StringComparison.OrdinalIgnoreCase) &&
               !exported.Contains(@"D:\", StringComparison.OrdinalIgnoreCase),
            $"T17: Exported diagnostics leaked private local app path or name: {exported}");
        Assert(exported.Contains("[REDACTED_APP#", StringComparison.Ordinal) &&
               exported.Contains("chrome.exe", StringComparison.OrdinalIgnoreCase),
            "T17: Export should replace private apps with deterministic hash tokens while preserving allowlisted public apps.");
    }

    private static void TestWave2F06GuidBasedPlanOwnership()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            Guid foreignGuid = new("99999999-8888-7777-6666-555555555555");
            var power = new MockPowerBackend
            {
                ForeignSameNameSchemeGuid = foreignGuid,
                ActiveSchemeGuid = foreignGuid,
            };
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx();

            // Active scheme happens to be named "Power Tray" but is NOT our persisted GUID ->
            // MUST record foreignGuid as OriginalActiveSchemeGuid (NOT assume Balanced) and create our own managed GUID!
            OperationResult apply = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, alsoApplyPreferredRefreshRate: false, knownManagedSchemeGuid: null);
            Assert(apply.Succeeded, $"Apply must succeed: {apply.Message}");
            RecoveryJournalData jd = journal.ReadDetailed().Data;
            Assert(jd.OriginalActiveSchemeGuid == foreignGuid,
                $"F06: Foreign plan named 'Power Tray' must be preserved as original ({jd.OriginalActiveSchemeGuid} != {foreignGuid}).");
            Assert(jd.ManagedSchemeGuid == power.ManagedSchemeGuid && jd.ManagedSchemeGuid != foreignGuid,
                "F06: Must create and track Power Tray's own distinct managed GUID.");

            RestoreSummary restored = exec.RestoreAllDetailed();
            Assert(restored.IsComplete && power.ActiveSchemeGuid == foreignGuid,
                "F06: Restore must reactivate the user's exact original foreign scheme GUID.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave2F07OverlayFullBaselineAndPartialWrite()
    {
        // Unknown OEM overlay GUID must be rejected by PowerOverlayCodec (never coerced to Balanced).
        Guid unknownOemGuid = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        Assert(!PowerOverlayCodec.TryFromGuid(unknownOemGuid, out _), "Unknown overlay GUID must be rejected.");
        Assert(PowerOverlayCodec.TryFromGuid(WindowsPowerGuids.PowerModeOverlayBestEfficiency, out var eff) && eff == WindowsPowerModeOverlay.BestPowerEfficiency,
            "Documented BestPowerEfficiency GUID must parse.");

        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var power = new MockPowerBackend { FailReadDcOverlay = true };
            var exec = new SafeExecutor(new SafeCore(), journal, power, new MockDisplayBackend(), new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx();

            // T04a: Half-baseline (AC readable, DC unreadable) MUST abort with zero writes!
            OperationResult halfRes = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.BalancedWithOverlay, ctx, alsoApplyPreferredRefreshRate: false);
            Assert(!halfRes.Succeeded && power.WriteCount == 0,
                "T04: Overlay apply MUST refuse when only half of the AC/DC baseline can be read.");

            // T04b: Partial overlay write (AC changed, DC failed) while rollback also fails -> MUST retain PendingOverlay!
            power.FailReadDcOverlay = false;
            power.AcOverlay = WindowsPowerModeOverlay.Balanced;
            power.DcOverlay = WindowsPowerModeOverlay.Balanced;
            power.SimulatePartialOverlayFailure = true;
            OperationResult partialRes = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.BalancedWithOverlay, ctx, alsoApplyPreferredRefreshRate: false);
            Assert(!partialRes.Succeeded && !partialRes.RolledBack, "Partial overlay write with failed rollback must report RolledBack=false.");
            RecoveryJournalData jd = journal.ReadDetailed().Data;
            Assert(jd.PendingOverlay && jd.OriginalAcOverlay == WindowsPowerModeOverlay.Balanced && jd.OriginalDcOverlay == WindowsPowerModeOverlay.Balanced,
                "T04: Partial overlay failure must preserve PendingOverlay and full AC/DC original baseline.");

            // Subsequent restore recovers cleanly once writes succeed.
            power.SimulatePartialOverlayFailure = false;
            RestoreSummary restored = exec.RestoreAllDetailed();
            Assert(restored.IsComplete && power.AcOverlay == WindowsPowerModeOverlay.Balanced && power.DcOverlay == WindowsPowerModeOverlay.Balanced,
                "T04: Restore after partial overlay write must revert AC/DC back to originals.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave2F08VerifiedWindowsRestoresAndDisplayIdentity()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var power = new MockPowerBackend();
            var display = new MockDisplayBackend { DeviceName = @"\\.\DISPLAY1", Width = 2560, Height = 1600, CurrentHz = 240 };
            var gpuPrefs = new MockGpuPreferenceStore();
            gpuPrefs.RawEntries[@"C:\Apps\Browser.exe"] = "GpuPreference=2;";
            var exec = new SafeExecutor(new SafeCore(), journal, power, display, gpuPrefs, new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AllowRegistryGpuPreferences = true, AutoSwitchRefreshRate = true };

            Assert(exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, alsoApplyPreferredRefreshRate: true).Succeeded, "Apply scheme + 60Hz.");
            Assert(exec.SetGpuPreference(@"C:\Apps\Browser.exe", GpuPreferenceMode.PowerSavingIntegrated, ctx).Succeeded, "Apply GPU pref.");

            // T16: Silent no-op restores (setter returns true without actually changing OS state) MUST fail read-back and keep journal!
            power.SimulateSilentActivateNoOp = true;
            display.SimulateSilentNoOp = true;
            gpuPrefs.SimulateSilentRawWriteNoOp = true;
            RestoreSummary silentFail = exec.RestoreAllDetailed();
            Assert(!silentFail.IsComplete && silentFail.PendingCount == 3,
                $"T16: Silent no-op Windows restores must fail verification and keep all 3 items pending (pending={silentFail.PendingCount}).");

            // Dock switch: primary display changed to external 4K 60Hz monitor -> MUST defer refresh restore instead of falsely matching 60Hz!
            power.SimulateSilentActivateNoOp = false;
            display.SimulateSilentNoOp = false;
            gpuPrefs.SimulateSilentRawWriteNoOp = false;
            display.DeviceName = @"\\.\DISPLAY2";
            display.Width = 3840;
            display.Height = 2160;
            display.CurrentHz = 60;
            RestoreSummary dockedRestore = exec.RestoreAllDetailed();
            Assert(!dockedRestore.IsComplete &&
                   dockedRestore.Resources.Any(r => r.ResourceId == "RestoreRefreshRate" && r.Outcome == RestoreResourceOutcome.Deferred),
                "F08: Docked external display must defer laptop refresh-rate restore instead of matching/mutating wrong monitor.");

            // Undock back to original internal panel -> completes cleanly and verifies 240 Hz!
            display.DeviceName = @"\\.\DISPLAY1";
            display.Width = 2560;
            display.Height = 1600;
            display.CurrentHz = 60;
            RestoreSummary finalRestore = exec.RestoreAllDetailed();
            Assert(finalRestore.IsComplete && display.CurrentHz == 240,
                "F08: Returning to original display must restore 240 Hz and complete cleanly.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave2F12CliAndInstallerCoordination()
    {
        string root = FindRepoRoot();
        string cliCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Cli", "Program.cs"));
        string iss = File.ReadAllText(Path.Combine(root, "installer", "PowerTray.iss"));

        Assert(cliCs.Contains("config.ManualPinnedProfile = null;", StringComparison.Ordinal) &&
               cliCs.Contains("config.AccessLevel = AccessLevel.Level0Monitoring;", StringComparison.Ordinal) &&
               cliCs.Contains("--stop-tray", StringComparison.Ordinal) &&
               cliCs.Contains("TryWaitForRunningTrayExit", StringComparison.Ordinal),
            "T09/F12: CLI must clear ManualPinnedProfile on adaptive enable, pause Level 1 on restore, and support --stop-tray.");
        Assert(iss.Contains("AppMutex=Local\\PowerTray.SingleInstance.{username}", StringComparison.Ordinal) &&
               iss.Contains("restore --stop-tray --timeout-seconds 25", StringComparison.Ordinal),
            "F12: Inno installer must declare AppMutex and pass --stop-tray before running CLI restore.");
    }

    private static void TestWave2F16PartialApplyAndStrategyDrift()
    {
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var power = new MockPowerBackend();
            var display = new MockDisplayBackend { FailSet = true, CurrentHz = 240 };
            var exec = new SafeExecutor(new SafeCore(), journal, power, display, new MockGpuPreferenceStore(), new MockSystemInfoReader());
            var ctx = ValidLevel1Ctx() with { AutoSwitchRefreshRate = true };

            // T11: Scheme succeeds, requested 60Hz display switch fails -> MUST report WasVerifiedByReadBack=false!
            OperationResult partial = exec.ApplyProfile(ProfileCatalog.Get(ProfileId.Portable), PowerControlStrategy.DuplicatedScheme, ctx, alsoApplyPreferredRefreshRate: true);
            Assert(partial.Succeeded && !partial.WasVerifiedByReadBack,
                "T11: Partial profile apply (failed refresh switch) MUST NOT report WasVerifiedByReadBack=true.");

            // Strategy change in AdaptiveGovernor forces immediate re-apply!
            var gov = new AdaptiveGovernor();
            DateTimeOffset t0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
            var cfg = new AppConfig
            {
                AccessLevel = AccessLevel.Level1WindowsSafe,
                AdaptiveEnabled = true,
                PowerStrategy = PowerControlStrategy.DuplicatedScheme,
                MinimumProfileDwellSeconds = 30,
            };
            gov.MarkApplied(ProfileId.Portable, 0, t0, PowerControlStrategy.DuplicatedScheme);
            cfg.PowerStrategy = PowerControlStrategy.BalancedWithOverlay;
            TelemetrySnapshot snap = MakeSnapshot(t0.AddSeconds(5), onAc: true, rateMw: 10000);
            GovernorDecision dec = gov.Evaluate(snap, cfg, fingerprintValid: true, hasConflict: false);
            Assert(dec.ShouldApply, "F16: Changing PowerStrategy must trigger re-apply in AdaptiveGovernor.");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestWave2F17UncleanCrashAndCancelShutdownSafety()
    {
        string root = FindRepoRoot();
        string ctrlCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "AppController.cs"));
        string appCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.App", "App.xaml.cs"));

        Assert(ctrlCs.Contains("CachedCrashGuard.ConsecutiveUncleanExits > 0", StringComparison.Ordinal),
            "F17: Startup recovery must reconcile committed routine changes after an unclean crash even without an abandoned journal mutex.");
        Assert(ctrlCs.Contains("_shutdownCancelled", StringComparison.Ordinal) &&
               !appCs.Contains("if (!timedOut)\r\n                            {\r\n                                ctrl.CancelShutdown();", StringComparison.Ordinal) &&
               !appCs.Contains("if (!timedOut)\n                            {\n                                ctrl.CancelShutdown();", StringComparison.Ordinal),
            "F17: Interactive Cancel after 8s timeout must call CancelShutdown() and prevent late Shutdown() task from disposing _host.");
    }

    private static void TestWave2F18BatteryUnitAndMultiPackGuards()
    {
        string root = FindRepoRoot();
        string batCs = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32BatteryReader.cs"));
        Assert(batCs.Contains("bool unitsVerifiedNonRelative = false;", StringComparison.Ordinal) &&
               batCs.Contains("if (status.Rate != BatteryUnknownRate && unitsVerifiedNonRelative)", StringComparison.Ordinal) &&
               batCs.Contains("SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref guid, 1, ref secondIface)", StringComparison.Ordinal),
            "F18: Win32BatteryReader must require verified non-relative units before emitting mW/mWh and avoid mixing single-pack IOCTL on multi-battery systems.");
    }

    private static void TestWave2F19WorkloadActivityPrecision()
    {
        var externalDisplayIdleGpu = new[]
        {
            new GpuAdapterInfo("NVIDIA RTX 4080 Laptop GPU", "560", "NVIDIA", "PCI\\VEN_10DE", true, false,
                GpuPowerState.DisplayRequired, HasAttachedDisplay: true, AttachedDisplays: new[] { @"\\.\DISPLAY2" },
                UtilizationPercent: 0.0, DedicatedVramUsedMb: 120.0),
        };

        // 2 idle ollama processes + external monitor at 0% GPU util -> MUST NOT trigger active AI!
        var (hintsIdle, aiIdle, heavyIdle) = WorkloadActivityClassifier.Evaluate(
            new[] { "ollama", "ollama", "blender" },
            foregroundProcessName: "chrome",
            externalDisplayIdleGpu);
        Assert(!aiIdle && !heavyIdle,
            "F19: Idle 2-process Ollama or background Blender on a 0% DisplayRequired external monitor must NOT trigger active AI/Heavy.");

        // Active GPU compute (AwakeD0Active) + ollama_llama_server -> MUST trigger active AI!
        var activeComputeGpu = new[]
        {
            new GpuAdapterInfo("NVIDIA RTX 4080 Laptop GPU", "560", "NVIDIA", "PCI\\VEN_10DE", true, false,
                GpuPowerState.AwakeD0Active, HasAttachedDisplay: false, AttachedDisplays: Array.Empty<string>(),
                UtilizationPercent: 68.0, DedicatedVramUsedMb: 6400.0),
        };
        var (_, aiActive, _) = WorkloadActivityClassifier.Evaluate(
            new[] { "ollama_llama_server" },
            foregroundProcessName: "chrome",
            activeComputeGpu);
        Assert(aiActive, "F19: Confirmed active dGPU compute with inference runner must trigger active AI.");
    }

    private static void TestWave3F02WatchdogIsolationHandleRecoveryAndDisclosure()
    {
        // Behavioral proof: EmergencyRevertFanToAuto succeeds immediately on dedicated _fanEmergencyLock
        // even while another thread is blocked inside a routine transaction on _txLock!
        string dir = NewTempDir();
        try
        {
            var journal = new RecoveryJournal(Path.Combine(dir, "journal.json"));
            var oem = new MockRazerOemControlBackend { CurrentFanMode = "Manual" };
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            var slowDisplay = new BlockingDisplayBackend(entered, release);
            var exec = new SafeExecutor(new SafeCore(), journal, new MockPowerBackend(), slowDisplay, new MockGpuPreferenceStore(), new MockSystemInfoReader(), oem);
            var ctx = ValidLevel1Ctx() with { AutoSwitchRefreshRate = true };

            var bgTx = Task.Factory.StartNew(
                () => exec.SetRefreshRate(60, ctx),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            Assert(entered.Wait(TimeSpan.FromSeconds(3)), "Routine refresh transaction should hold _txLock.");
            try
            {
                // Emergency Auto MUST NOT block behind _txLock!
                var emergencyTask = Task.Run(() => exec.EmergencyRevertFanToAuto("Watchdog priority revert test"));
                Assert(emergencyTask.Wait(TimeSpan.FromSeconds(2)),
                    "F02: EmergencyRevertFanToAuto MUST NOT stall behind routine transactions holding _txLock.");
                OperationResult emRes = emergencyTask.Result;
                Assert(emRes.Succeeded && oem.CurrentFanMode == "Auto",
                    $"F02: Emergency Auto must succeed while routine tx holds _txLock (ok={emRes.Succeeded}, mode={oem.CurrentFanMode}).");
            }
            finally
            {
                release.Set();
                bgTx.Wait(TimeSpan.FromSeconds(3));
            }
        }
        finally { Directory.Delete(dir, true); }

        // Source-level architecture invariants for F02 & modular splits.
        string root = FindRepoRoot();
        string tfCore = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ThermalFanReader.cs"));
        string tfOem = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "Win32ThermalFanReader.OemControls.cs"));
        string host = File.ReadAllText(Path.Combine(root, "src", "PowerTray.Windows", "WindowsPlatformHost.cs"));
        Assert(tfCore.Contains("!RazerEcProtocol.IsCoolingWrite(command)", StringComparison.Ordinal) &&
               tfOem.Contains("RazerBlade16FanTransaction.SetFanManualRpm", StringComparison.Ordinal) &&
               host.Contains("GpuPreferences, SystemInfo, ThermalFans)", StringComparison.Ordinal),
               "The production adapter must use the cooling-only transport and verified transaction.");
        foreach (ushort value in Enumerable.Range(0, 65536).Select(i => (ushort)i))
            Assert(RazerEcProtocol.IsCoolingWrite((RazerAuditedWriteCommand)value) == (value is 0x0d01 or 0x0d02),
                "No other operation is permitted on the live HID transport.");
        var old = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(
            """{"enableReadOnlyEcSensors":true,"allowAuditedOemHidControls":true}""", JsonDefaults.Options)!;
        Assert(old.EnableReadOnlyEcSensors && !old.AllowAuditedOemHidControls, "Legacy write consent must not enable fan control.");
        var cooling = new AppConfig { EnableReadOnlyEcSensors = true, AllowAuditedOemHidControls = true };
        string saved = System.Text.Json.JsonSerializer.Serialize(cooling.SanitizeAndValidate(), JsonDefaults.Options);
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(saved, JsonDefaults.Options)!;
        Assert(reloaded.AllowAuditedOemHidControls, "Explicit cooling opt-in must persist.");
        reloaded.EnableReadOnlyEcSensors = false;
        Assert(!reloaded.SanitizeAndValidate().AllowAuditedOemHidControls, "No fan permission without EC telemetry.");
        Assert(File.Exists(Path.Combine(root, "src", "PowerTray.Safety", "SafeExecutor.OemControls.cs")) &&
               File.Exists(Path.Combine(root, "src", "PowerTray.Safety", "SafeExecutor.Restore.cs")),
            "Wave 3 modularity: SafeExecutor must be split cleanly into core, OemControls, and Restore partials.");
    }

    private sealed class BlockingDisplayBackend : IDisplayBackend
    {
        private readonly ManualResetEventSlim _entered;
        private readonly ManualResetEventSlim _release;
        private int _hz = 240;
        public BlockingDisplayBackend(ManualResetEventSlim entered, ManualResetEventSlim release)
        {
            _entered = entered;
            _release = release;
        }
        public IReadOnlyList<DisplayModeInfo> GetCurrentModes() => new[] { GetPrimaryCurrentMode()! };
        public IReadOnlyList<DisplayModeInfo> GetPrimaryAvailableModes() => new[]
        {
            new DisplayModeInfo(@"\\.\DISPLAY1", 2560, 1600, 32, 60, true, _hz == 60),
            new DisplayModeInfo(@"\\.\DISPLAY1", 2560, 1600, 32, 240, true, _hz == 240),
        };
        public DisplayModeInfo? GetPrimaryCurrentMode() => new(@"\\.\DISPLAY1", 2560, 1600, 32, _hz, true, true);
        public bool TryValidateRefreshRate(int refreshHz, out string error) { error = string.Empty; return true; }
        public bool TrySetRefreshRate(int refreshHz, out string error)
        {
            _entered.Set();
            _release.Wait();
            _hz = refreshHz;
            error = string.Empty;
            return true;
        }
    }

    private static void AssertThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException($"Expected exception {typeof(TException).Name} was not thrown.");
    }
}
