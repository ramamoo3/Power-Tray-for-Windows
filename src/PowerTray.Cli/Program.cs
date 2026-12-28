using System.Text.Json;
using PowerTray.Core;
using PowerTray.Safety;
using PowerTray.Windows;

namespace PowerTray.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        if (args[0] is "-v" or "--version" or "version")
        {
            Console.WriteLine($"PowerTray.Cli {AppVersionInfo.Current}");
            return 0;
        }

        string verb = args[0].ToLowerInvariant();
        bool writes = verb is "adaptive" or "restore" ||
            (verb == "profile" && args.Length > 1 && args[1].Equals("set", StringComparison.OrdinalIgnoreCase));
        using var lease = writes ? new Mutex(false, $"Local\\PowerTray.SingleInstance.{Environment.UserName}") : null;
        if (lease is not null && !TryWaitForRunningTrayExit(lease,
            verb == "restore" && args.Any(a => a.Equals("--stop-tray", StringComparison.OrdinalIgnoreCase)), out string reason))
        {
            Console.Error.WriteLine(reason);
            return 1;
        }

        try
        {
            if (writes && verb != "restore" && Mutex.TryOpenExisting($"Local\\PowerTray.Removing.{Environment.UserName}", out var removal))
            {
                removal.Dispose();
                Console.Error.WriteLine("Power Tray removal is in progress.");
                return 1;
            }
            using var host = new WindowsPlatformHost();
            var (config, cfgWarning) = host.ConfigStore.Load();
            if (cfgWarning is not null)
            {
                Console.Error.WriteLine($"Warning: {cfgWarning}");
            }

            bool asJson = args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase));
            string cmd = args[0].ToLowerInvariant();
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : string.Empty;

            switch (cmd)
            {
                case "probe":
                case "hardware":
                    return HandleProbe(host, config, asJson);

                case "status":
                    return HandleStatus(host, config, asJson);

                case "capabilities":
                    return HandleCapabilities(host, config, asJson);

                case "battery":
                    return HandleBattery(host, asJson);

                case "gpu":
                    if (sub == "prefs")
                    {
                        return HandleGpuPrefs(host, asJson);
                    }
                    return HandleGpuStatus(host, asJson);

                case "profiles":
                    return HandleProfilesList(asJson);

                case "profile":
                    if (sub == "get" || string.IsNullOrEmpty(sub))
                    {
                        Console.WriteLine($"Access level: {config.AccessLevel}");
                        Console.WriteLine($"Pinned profile: {config.ManualPinnedProfile?.ToString() ?? "None (automatic/adaptive)"}");
                        Console.WriteLine($"Adaptive enabled: {config.AdaptiveEnabled}");
                        return 0;
                    }
                    if (sub == "set" && args.Length >= 3)
                    {
                        return HandleProfileSet(host, config, args[2]);
                    }
                    Console.Error.WriteLine("Usage: PowerTray.Cli profile get | profile set <eco|portable|balanced|performance>");
                    return 2;

                case "adaptive":
                    if (sub == "enable")
                    {
                        config.AdaptiveEnabled = true;
                        // Clear manual pin so Adaptive Mode actually takes effect (F12 / T09).
                        config.ManualPinnedProfile = null;
                        host.ConfigStore.Save(config);
                        Console.WriteLine(config.AccessLevel == AccessLevel.Level1WindowsSafe
                            ? "Adaptive mode enabled (manual profile pin cleared)."
                            : "Adaptive mode saved (manual pin cleared), currently paused because Access Level is Level 0 (Monitoring).");
                        return 0;
                    }
                    if (sub == "disable")
                    {
                        config.AdaptiveEnabled = false;
                        host.ConfigStore.Save(config);
                        Console.WriteLine("Adaptive mode disabled.");
                        return 0;
                    }
                    Console.Error.WriteLine("Usage: PowerTray.Cli adaptive enable|disable");
                    return 2;

                case "diagnostics":
                case "explain":
                    return HandleDiagnostics(host, config);

                case "restore":
                    return HandleRestore(host, config, args);

                case "export-diagnostics":
                    return HandleExportDiagnostics(host, config);

                default:
                    Console.Error.WriteLine($"Unknown command '{cmd}'. Run with --help for usage.");
                    return 2;
            }
        }
        finally
        {
            lease?.ReleaseMutex();
        }
    }

    private static int HandleProbe(WindowsPlatformHost host, AppConfig config, bool asJson)
    {
        SystemInventory inv = host.CollectInventory();
        if (asJson)
        {
            string raw = JsonSerializer.Serialize(inv, JsonDefaults.Options);
            Console.WriteLine(DiagnosticsRedactor.RedactText(raw, Environment.UserName, Environment.MachineName));
            return 0;
        }

        Console.WriteLine("Power Tray — Read-Only Hardware Probe (Level 0, zero settings modified)");
        Console.WriteLine(new string('-', 68));
        Console.WriteLine($"Device:          {inv.Fingerprint.Manufacturer} {inv.Fingerprint.Model}");
        Console.WriteLine($"Board / BIOS:    {inv.Fingerprint.BaseBoardProduct} / BIOS {inv.Fingerprint.BiosVersion} ({inv.BiosReleaseDate})");
        Console.WriteLine($"OS:              Windows {inv.WindowsDisplayVersion} ({inv.OsArchitecture})");
        Console.WriteLine($"CPU:             {inv.Fingerprint.CpuName}");
        Console.WriteLine($"Topology:        {inv.CpuTopology.PhysicalCores} cores ({inv.CpuTopology.PerformanceCoreCount} P / {inv.CpuTopology.EfficiencyCoreCount} E), {inv.CpuTopology.LogicalProcessors} logical");
        Console.WriteLine($"Elevated:        {inv.IsElevatedProcess} (expected: False)");
        Console.WriteLine($"Access Level:    {config.AccessLevel}");
        Console.WriteLine();
        Console.WriteLine("GPUs (wake-safe PnP power state, D0-only NVML):");
        foreach (GpuAdapterInfo g in inv.Gpus)
        {
            Console.WriteLine($"  - {g.Name} [Driver {g.DriverVersion}] -> {g.PowerState} | ExternalDisplay={g.HasAttachedDisplay}");
        }
        Console.WriteLine();
        Console.WriteLine("Display:");
        foreach (DisplayModeInfo m in inv.CurrentDisplayModes)
        {
            Console.WriteLine($"  - {m.DeviceName}: {m.Width}x{m.Height} @ {m.RefreshHz} Hz (Primary={m.IsPrimary})");
        }
        if (inv.AvailablePrimaryRefreshRates.Count > 0)
        {
            Console.WriteLine($"  Available primary refresh rates: {string.Join(", ", inv.AvailablePrimaryRefreshRates.Select(r => r.RefreshHz + " Hz"))}");
        }
        Console.WriteLine();
        Console.WriteLine($"Razer USB HID devices (read-only): {inv.RazerUsbDevices.Count}");
        foreach (RazerDeviceInfo r in inv.RazerUsbDevices)
        {
            Console.WriteLine($"  - VID_{r.VendorId} PID_{r.ProductId}: {r.Description}");
        }
        Console.WriteLine();
        Console.WriteLine($"Power schemes ({inv.PowerSchemes.Count}):");
        foreach (PowerSchemeInfo s in inv.PowerSchemes)
        {
            Console.WriteLine($"  - {(s.IsActive ? "* " : "  ")}{s.Name} ({s.Guid})");
        }
        Console.WriteLine();
        Console.WriteLine($"Battery:         {(inv.Battery.ChargePercent.IsAvailable ? inv.Battery.ChargePercent.Value + "%" : "Unknown")} | AC={(inv.Battery.IsOnAcPower.IsAvailable ? inv.Battery.IsOnAcPower.Value.ToString() : "Unknown")} | Rate={FormatRate(inv.Battery)} | Health={(inv.Battery.HealthPercent.IsAvailable ? inv.Battery.HealthPercent.Value.ToString("F1") : "Unknown")}%");
        Console.WriteLine($"Conflicts found: {inv.Conflicts.Count} ({inv.Conflicts.Count(c => c.IsRunning)} running, {inv.Conflicts.Count(c => c.IsInstalledService)} installed services)");
        return 0;
    }

    private static int HandleStatus(WindowsPlatformHost host, AppConfig config, bool asJson)
    {
        TelemetrySnapshot snap = host.CollectTelemetry(config, cpuPowerPrimeMs: 250);
        bool fpOk = host.FingerprintCache.VerifyReadOnly(host.SystemInfo.ReadFingerprint()).Valid;
        var blocking = Win32ConflictDetector.GetBlockingConflictNames(host.Conflicts.DetectConflicts());
        GovernorDecision decision = host.Governor.Evaluate(snap, config, fpOk, blocking.Count > 0, blocking);

        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { config.AccessLevel, decision, snapshot = snap }, JsonDefaults.Options));
            return 0;
        }

        PowerPresentation pp = PowerPresentationBuilder.Build(snap, config, decision, host.Clock.UtcNow, host.MismatchTracker, config.EnableReadOnlyEcSensors);
        Console.WriteLine($"Power Tray Status ({config.AccessLevel})");
        Console.WriteLine($"  State:         {decision.State}");
        Console.WriteLine($"  Headline:      {decision.Headline}");
        Console.WriteLine($"  Source:        {pp.SourceHeadline} — {pp.SourceDetail}");
        Console.WriteLine($"  Power Policy:  {decision.ClassifiedSource} (Expected adapter hint: {PowerPresentationBuilder.FormatExpectedAdapterLabel(config.DeclaredExternalAdapter)})");
        Console.WriteLine($"  Battery:       {(pp.BatteryPercent.HasValue ? pp.BatteryPercent.Value + "%" : "Unknown")} | {pp.BatteryLabel} ({pp.BatteryRateText})");
        if (snap.CpuFrequency.EffectiveGhz.IsAvailable)
        {
            Console.WriteLine($"  CPU Speed:     {snap.CpuFrequency.EffectiveGhz.Value:F2} GHz (Base {snap.CpuFrequency.BaseMaxGhz.Value:F2} GHz, Turbo={snap.CpuFrequency.IsTurboActive})");
        }
        if (snap.CpuPower.PackageWatts.IsAvailable)
        {
            string breakdown = snap.CpuPower.CoresWatts.IsAvailable
                ? $" (Cores {snap.CpuPower.CoresWatts.Value:F1} W" + (snap.CpuPower.IntegratedGpuWatts.IsAvailable ? $", iGPU {snap.CpuPower.IntegratedGpuWatts.Value:F1} W)" : ")")
                : "";
            Console.WriteLine($"  CPU Power:     {snap.CpuPower.PackageWatts.Value:F1} W{breakdown} [RAPL Energy Meter]");
            if (pp.PartialCpuPlusBatteryEstimateWatts.HasValue)
            {
                Console.WriteLine($"  Partial Est.:  {pp.PartialCpuPlusBatteryEstimateWatts.Value:F1} W — {pp.PartialEstimateNote}");
            }
        }
        if (snap.Memory.UsedGb.IsAvailable && snap.Memory.TotalGb.IsAvailable)
        {
            Console.WriteLine($"  Memory:        {snap.Memory.UsedGb.Value:F1} / {snap.Memory.TotalGb.Value:F1} GB ({snap.Memory.LoadPercent.Value}%)");
        }
        ThermalFanSnapshot th = snap.Thermal;
        string cpuT = th.CpuTempC.IsAvailable ? $"{th.CpuTempC.Value} °C ({th.CpuTempC.Source})" : "Unavailable";
        string gpuT = th.GpuTempC.IsAvailable ? $"{th.GpuTempC.Value} °C ({th.GpuTempC.Source})" : "Unavailable";
        string fans = th.Fan1Rpm.IsAvailable || th.Fan2Rpm.IsAvailable
            ? $"{(th.Fan1Rpm.IsAvailable ? th.Fan1Rpm.Value.ToString("N0") : "--")} / {(th.Fan2Rpm.IsAvailable ? th.Fan2Rpm.Value.ToString("N0") : "--")} RPM" + (th.EcFanMode.IsAvailable ? $" ({th.EcFanMode.Value})" : "")
            : "Unavailable";
        Console.WriteLine($"  Temperatures:  CPU {cpuT} | GPU {gpuT}");
        Console.WriteLine($"  Cooling Fans:  {fans}");
        if (th.EcChargerWatts.IsAvailable)
        {
            string raw = th.EcChargerRawCode.HasValue ? $" code 0x{th.EcChargerRawCode.Value:X2}" : "";
            Console.WriteLine($"  EC Class:      {th.EcChargerKind} {th.EcChargerWatts.Value} W class (read-only 0x078c{raw}; not PD contract)");
        }
        if (th.EcBatteryChargeLimitPercent is { IsAvailable: true })
        {
            int lim = th.EcBatteryChargeLimitPercent.Value;
            Console.WriteLine($"  Battery Care:  {(lim == 100 ? "Off (100%)" : $"{lim}% cap")} (0x0792)");
        }
        if (th.EcKeyboardBrightnessPercent is { IsAvailable: true })
        {
            Console.WriteLine($"  Kbd Backlight: {th.EcKeyboardBrightnessPercent.Value}% (0x0383)");
        }
        foreach (GpuAdapterInfo g in snap.Gpus.Where(g => g.IsDiscrete))
        {
            string util = g.UtilizationPercent.HasValue ? $" | {g.UtilizationPercent.Value:F0}%" : "";
            string pwr = g.PowerWatts.HasValue
                ? (g.PowerLimitWatts is > 0 && g.PowerPercent.HasValue
                    ? $" | {g.PowerWatts.Value:F1}/{g.PowerLimitWatts.Value:F0} W ({g.PowerPercent.Value:F0}%)"
                    : $" | {g.PowerWatts.Value:F1} W")
                : "";
            string vram = g.DedicatedVramUsedMb.HasValue ? $" | VRAM {GpuActivityClassifier.FormatVramCompact(g.DedicatedVramUsedMb.Value, g.DedicatedVramTotalMb)}" : "";
            string holders = g.ActiveVramProcesses is { Count: > 0 } ? $" | Held by: {string.Join(", ", g.ActiveVramProcesses)}" : "";
            Console.WriteLine($"  Discrete GPU:  {g.Name} -> {g.PowerState}{util}{pwr}{vram}{holders}");
        }
        if (snap.PrimaryDisplay is not null)
        {
            Console.WriteLine($"  Display:       {snap.PrimaryDisplay.Width}x{snap.PrimaryDisplay.Height} @ {snap.PrimaryDisplay.RefreshHz} Hz");
        }
        return 0;
    }

    private static int HandleCapabilities(WindowsPlatformHost host, AppConfig config, bool asJson)
    {
        SystemInventory inv = host.CollectInventory();
        IReadOnlyList<CapabilityEntry> caps = host.EvaluateCapabilities(config, inv);
        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(caps, JsonDefaults.Options));
            return 0;
        }
        foreach (CapabilityEntry c in caps)
        {
            Console.WriteLine($"[{c.State}] {c.Name} ({c.RequiredLevel})");
            Console.WriteLine($"    {c.Reason}");
        }
        return 0;
    }

    private static int HandleBattery(WindowsPlatformHost host, bool asJson)
    {
        BatterySnapshot b = host.Battery.ReadBattery();
        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(b, JsonDefaults.Options));
            return 0;
        }
        Console.WriteLine($"AC Online:     {(b.IsOnAcPower.IsAvailable ? b.IsOnAcPower.Value.ToString() : "Unknown")}");
        Console.WriteLine($"Charge:        {(b.ChargePercent.IsAvailable ? b.ChargePercent.Value + "%" : "Unknown")}");
        Console.WriteLine($"Signed Rate:   {FormatRate(b)}");
        Console.WriteLine($"Voltage:       {(b.VoltageMv.IsAvailable ? b.VoltageMv.Value + " mV" : "Unknown")}");
        Console.WriteLine($"Full / Design: {(b.FullChargeCapacityMwh.IsAvailable ? b.FullChargeCapacityMwh.Value.ToString() : "?")} / {(b.DesignCapacityMwh.IsAvailable ? b.DesignCapacityMwh.Value.ToString() : "?")} mWh");
        Console.WriteLine($"Health (est):  {(b.HealthPercent.IsAvailable ? b.HealthPercent.Value.ToString("F1") + "%" : "Unknown")}");
        return 0;
    }

    private static int HandleGpuStatus(WindowsPlatformHost host, bool asJson)
    {
        IReadOnlyList<GpuAdapterInfo> gpus = host.Gpu.ReadAdaptersWakeSafe(includeLiveActivityWhenAwake: true, primeDelayMs: 200);
        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(gpus, JsonDefaults.Options));
            return 0;
        }
        foreach (GpuAdapterInfo g in gpus)
        {
            Console.WriteLine($"{g.Name} ({(g.IsDiscrete ? "Discrete" : g.IsIntegrated ? "Integrated" : "Other")})");
            string vram = g.DedicatedVramUsedMb.HasValue ? $" | VRAM: {GpuActivityClassifier.FormatVramCompact(g.DedicatedVramUsedMb.Value, g.DedicatedVramTotalMb)}" : "";
            string util = g.UtilizationPercent.HasValue ? $" | Util: {g.UtilizationPercent.Value:F0}%" : "";
            Console.WriteLine($"  State: {g.PowerState}{util}{vram} | Driver: {g.DriverVersion} | ExternalDisplay: {g.HasAttachedDisplay}");
            if (g.ActiveVramProcesses is { Count: > 0 })
            {
                Console.WriteLine($"  Active VRAM holders: {string.Join(", ", g.ActiveVramProcesses)}");
            }
        }
        return 0;
    }

    private static int HandleGpuPrefs(WindowsPlatformHost host, bool asJson)
    {
        IReadOnlyList<GpuPreferenceEntry> prefs = host.GpuPreferences.ReadKnownPreferences();
        if (asJson)
        {
            string raw = JsonSerializer.Serialize(prefs, JsonDefaults.Options);
            Console.WriteLine(DiagnosticsRedactor.RedactText(raw, Environment.UserName, Environment.MachineName));
            return 0;
        }
        foreach (GpuPreferenceEntry e in prefs)
        {
            Console.WriteLine($"{e.DisplayName,-24} {e.Mode,-26} (Recommended iGPU: {e.IsRecommendedIntegrated})");
        }
        return 0;
    }

    private static int HandleProfilesList(bool asJson)
    {
        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(ProfileCatalog.DefaultPolicies.Values, JsonDefaults.Options));
            return 0;
        }
        foreach (ProfilePolicy p in ProfileCatalog.DefaultPolicies.Values)
        {
            Console.WriteLine($"{p.DisplayName,-12} EPP={p.EppPercent,-4} Boost={p.BoostMode,-18} BoostPol={p.BoostPolicyPercent,-4} ASPM={p.PcieAspm}");
            Console.WriteLine($"    {p.Summary}");
        }
        return 0;
    }

    private static int HandleProfileSet(WindowsPlatformHost host, AppConfig config, string rawName)
    {
        ProfileId? id = ProfileCatalog.TryParse(rawName);
        if (id is null)
        {
            Console.Error.WriteLine($"Unknown profile '{rawName}'. Valid values: eco, portable, balanced, performance.");
            return 2;
        }

        TelemetrySnapshot snap = host.CollectTelemetry(config);
        SafeCoreContext ctx = host.BuildSafeCoreContext(config, snap, isExplicitUserAction: true);
        ProfilePolicy policy = ProfileCatalog.Get(id.Value);
        OperationResult res = host.Executor.ApplyProfile(
            policy,
            config.PowerStrategy,
            ctx,
            alsoApplyPreferredRefreshRate: config.AutoSwitchRefreshRate,
            preferredHighRefreshHz: config.PreferredHighRefreshHz,
            knownManagedSchemeGuid: config.ManagedSchemeGuid);

        Console.WriteLine(res.Message);
        if (res.Succeeded)
        {
            JournalReadResult jr = host.Journal.ReadDetailed();
            if (jr.IsReadable && jr.Data.ManagedSchemeGuid.HasValue)
            {
                config.ManagedSchemeGuid = jr.Data.ManagedSchemeGuid;
            }
            config.ManualPinnedProfile = id.Value;
            config.AdaptiveEnabled = false;
            host.ConfigStore.Save(config);
            return res.WasVerifiedByReadBack ? 0 : 1;
        }
        return res.WasRejectedBySafeCore ? 3 : 1;
    }

    private static int HandleDiagnostics(WindowsPlatformHost host, AppConfig config)
    {
        SystemInventory inv = host.CollectInventory();
        TelemetrySnapshot snap = host.CollectTelemetry(config);
        bool fpOk = host.FingerprintCache.VerifyReadOnly(inv.Fingerprint).Valid;
        var blocking = Win32ConflictDetector.GetBlockingConflictNames(inv.Conflicts);
        GovernorDecision decision = host.Governor.Evaluate(snap, config, fpOk, blocking.Count > 0, blocking);
        JournalReadResult journalRead = host.Journal.ReadDetailed();
        RecoveryJournalData journal = journalRead.Data;

        Console.WriteLine("Power Tray Diagnostics");
        Console.WriteLine(new string('-', 60));
        Console.WriteLine(decision.Headline);
        foreach (string r in decision.Reasons) Console.WriteLine($"  Reason:  {r}");
        foreach (string w in decision.Warnings) Console.WriteLine($"  Warning: {w}");
        PowerPresentation pp = PowerPresentationBuilder.Build(snap, config, decision, host.Clock.UtcNow, host.MismatchTracker, config.EnableReadOnlyEcSensors);
        Console.WriteLine($"Source: {pp.SourceHeadline} — {pp.SourceDetail}");
        Console.WriteLine($"Battery: {pp.BatteryLabel} ({pp.BatteryRateText})");
        Console.WriteLine("Why this reading?:");
        foreach (PowerEvidenceRow row in pp.EvidenceRows)
        {
            Console.WriteLine($"  - {row.Label}: {row.Value} ({row.Detail})");
        }
        Console.WriteLine($"Next step: {pp.RecommendedNextStep}");
        Console.WriteLine($"Recovery journal status:              {journalRead.Status}");
        if (!string.IsNullOrWhiteSpace(journalRead.ErrorMessage))
        {
            Console.WriteLine($"Recovery journal error:               {DiagnosticsRedactor.RedactText(journalRead.ErrorMessage, Environment.UserName, Environment.MachineName)}");
        }
        Console.WriteLine($"Recovery journal pending transaction: {journal.HasPendingTransaction}");
        Console.WriteLine($"Recovery journal legacy ambiguous:    {journal.HasLegacyAmbiguousPending}");
        Console.WriteLine($"Recovery journal fan obligation:      {journal.HasFanSafetyObligation}");
        Console.WriteLine($"Recovery journal recorded changes:    {journal.HasAnyRecordedChanges}");
        Console.WriteLine($"Original power scheme recorded:       {journal.OriginalActiveSchemeName ?? "None (untouched)"}");
        IReadOnlyList<string> pendingItems = host.Executor.DescribeRecordedChanges(journal);
        if (pendingItems.Count > 0)
        {
            Console.WriteLine("Recorded resources:");
            foreach (string item in pendingItems) Console.WriteLine($"  - {item}");
        }
        return 0;
    }

    private static int HandleRestore(WindowsPlatformHost host, AppConfig config, string[] args)
    {
        int timeoutSeconds = 25;
        for (int i = 1; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--timeout-seconds", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], out int parsed))
            {
                timeoutSeconds = Math.Clamp(parsed, 5, 120);
                break;
            }
        }

        using var watchdog = new System.Threading.Timer(_ =>
        {
            Console.Error.WriteLine($"Windows recovery timed out after {timeoutSeconds}s.");
            Console.Error.Flush();
            Environment.Exit(2);
        }, null, TimeSpan.FromSeconds(timeoutSeconds), Timeout.InfiniteTimeSpan);
        // Pause automation before attempting recovery, including deferred and timed-out restores.
        // Never allow an unsupported or read-only config file to suppress safety recovery (F22).
        config.AccessLevel = AccessLevel.Level0Monitoring;
        config.AdaptiveEnabled = false;
        config.ManualPinnedProfile = null;
        try
        {
            host.ConfigStore.Save(config);
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"  [WARN] Configuration file was not updated ({DiagnosticsRedactor.RedactText(ex.Message, Environment.UserName, Environment.MachineName)}); continuing with safety restore.");
        }
        Console.WriteLine("Restoring original settings recorded by Power Tray...");
        RestoreSummary summary = host.Executor.RestoreAllDetailed();
        foreach (RestoreResourceResult r in summary.Resources)
        {
            string tag = r.Outcome switch
            {
                RestoreResourceOutcome.Restored => "OK",
                RestoreResourceOutcome.AlreadyVerified => "VERIFIED",
                RestoreResourceOutcome.RetiredUnsupported => "RETIRED-MANUAL",
                RestoreResourceOutcome.Deferred => "DEFERRED",
                RestoreResourceOutcome.MissingOriginal => "MISSING",
                RestoreResourceOutcome.AmbiguousLegacy => "AMBIGUOUS",
                _ => "FAIL",
            };
            string safeMsg = DiagnosticsRedactor.RedactText(r.Message, Environment.UserName, Environment.MachineName);
            Console.WriteLine($"  [{tag}] {r.ResourceLabel}: {safeMsg}");
            if (!r.IsResolved && !string.IsNullOrWhiteSpace(r.RetryHint))
            {
                Console.WriteLine($"          Next: {r.RetryHint}");
            }
        }

        if (!string.IsNullOrWhiteSpace(summary.FinalizationError))
        {
            string safeErr = DiagnosticsRedactor.RedactText(summary.FinalizationError, Environment.UserName, Environment.MachineName);
            Console.Error.WriteLine($"  [FAIL] Journal finalization: {safeErr}");
        }

        if (summary.IsComplete)
        {
            host.CrashGuard.Reset();
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(summary.RetryInstruction))
        {
            Console.Error.WriteLine($"Restore incomplete ({summary.PendingCount} unresolved item(s)). {summary.RetryInstruction}");
        }
        return 1;
    }

    private static bool TryWaitForRunningTrayExit(Mutex lease, bool requestExit, out string error)
    {
        error = "Power Tray is busy. Close the tray before changing settings.";
        try
        {
            if (lease.WaitOne(0)) return true;
            if (!requestExit) return false;
            using var signal = EventWaitHandle.OpenExisting($"Local\\PowerTray.RequestExit.{Environment.UserName}");
            signal.Set();
            return lease.WaitOne(TimeSpan.FromSeconds(10));
        }
        catch (AbandonedMutexException) { return true; }
        catch (Exception ex)
        {
            error = $"Could not acquire exclusive control. {ex.Message}";
            return false;
        }
    }

    private static int HandleExportDiagnostics(WindowsPlatformHost host, AppConfig config)
    {
        SystemInventory inv = host.CollectInventory();
        IReadOnlyList<CapabilityEntry> caps = host.EvaluateCapabilities(config, inv);
        JournalReadResult journalRead = host.Journal.ReadDetailed();
        string redacted = DiagnosticsRedactor.SerializeSafeDiagnosticsExport(
            version: AppVersionInfo.Current,
            accessLevel: config.AccessLevel,
            inventory: inv,
            capabilities: caps,
            journalStatus: journalRead.Status,
            journalOriginalGpuPreferenceKeys: journalRead.Data.OriginalGpuPreferenceRawValues.Keys,
            journalHasPending: journalRead.Data.HasPendingTransaction,
            journalHasFanObligation: journalRead.Data.HasFanSafetyObligation,
            journalHasRecordedChanges: journalRead.Data.HasAnyRecordedChanges,
            journalOriginalSchemeName: journalRead.Data.OriginalActiveSchemeName,
            safeCoreAudit: host.SafeCore.GetRecentAuditEntries(),
            recentDecision: null,
            userName: Environment.UserName,
            machineName: Environment.MachineName);
        Console.WriteLine(redacted);
        return 0;
    }

    private static string FormatRate(BatterySnapshot b)
    {
        if (b.DirectionUncertain) return "Direction uncertain";
        if (!b.SignedRateMw.IsAvailable)
        {
            return "Unknown";
        }
        double watts = b.SignedRateMw.Value / 1000.0;
        if (Math.Abs(watts) < 0.05) return "0.0 W (no net change)";
        return watts > 0 ? $"+{watts:F1} W (charging)" : $"{watts:F1} W (discharging)";
    }

    private static void PrintUsage()
    {
        Console.WriteLine($"PowerTray.Cli v{AppVersionInfo.Current} — Safe, standard-user Windows power control CLI");
        Console.WriteLine("Commands:");
        Console.WriteLine("  --version                    Print application version");
        Console.WriteLine("  probe --read-only [--json]   Read hardware, GPUs, battery, power plans (no changes)");
        Console.WriteLine("  status [--json]              Show current state and governor explanation");
        Console.WriteLine("  capabilities [--json]        List verified, read-only, and disabled capabilities");
        Console.WriteLine("  battery [--json]             Show battery telemetry and health estimate");
        Console.WriteLine("  gpu status [--json]          Wake-safe dGPU D-state (D0-only NVML power/temp)");
        Console.WriteLine("  gpu prefs list [--json]      List HKCU per-app GPU preferences");
        Console.WriteLine("  profiles list [--json]       List safe Level 1 profiles");
        Console.WriteLine("  profile get                  Show active profile settings");
        Console.WriteLine("  profile set <name>           Apply eco|portable|balanced|performance (requires Level 1)");
        Console.WriteLine("  adaptive enable|disable      Toggle adaptive policy switching");
        Console.WriteLine("  diagnostics / explain        Show human-readable decision & recovery diagnostics");
        Console.WriteLine("  restore [--stop-tray] [--timeout-seconds N]  Pause control and restore recorded Windows settings");
        Console.WriteLine("  export-diagnostics           Output redacted JSON diagnostics");
    }
}
