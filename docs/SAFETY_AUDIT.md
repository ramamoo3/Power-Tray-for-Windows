# Power Tray v1.0 — Full 5-Batch CTO Audit Report (Historical Snapshot)

> **Important Disclosure:** This document is a **historical internal engineering log** covering `v1.0.0-alpha.7` through the `v1.2-audit` hardening branch — **not** an independent third-party security audit. Later releases intentionally superseded two earlier statements recorded in Batch 6 below:
> - `v1.1.0` added **5 opt-in, compile-time-allowlisted standard-user `0x029F` HID SET opcodes** (`0x0d02`, `0x0d01`, `0x0712`, `0x0303`, `0x0300`, OFF by default).
> - `v1.2.4` added **D0-only read-only `nvml.dll` power/temperature telemetry** strictly when an NVIDIA dGPU is already awake in `D0` and UI is visible (`nvmlShutdown()` called on `D3` sleep / hidden / suspend / dispose).
>
> For current commitments, automated CI gates, and open hardware checks, see [`SECURITY.md`](../SECURITY.md), [`scripts/Test-StaticSafety.ps1`](../scripts/Test-StaticSafety.ps1), and [`docs/SAFETY_CHECKLIST.md`](SAFETY_CHECKLIST.md).

**Build:** `1.0.0-alpha.7` (`Release`, `TreatWarningsAsErrors=true`, `Nullable=enable`, `AllowUnsafeBlocks=false`)  
**Date:** 2026-12-20  
**Total defects identified & fixed across deep line-by-line CTO audits:** **46** (39 core/platform + 6 UI/analytics + 1 Razer ACPI battery sign quirk)  
**Automated verification (historical v1.0.0-alpha.7 snapshot):** **70 / 70 tests passing** (see Batch 10 below for current **120 / 120 portable tests + 9 / 9 disposable installer fixture tests** on `feat/v1.2-audit-fixes`).

---

## Batch 1 — `PowerTray.Core` & `PowerTray.Safety` (12 Bugs Caught & Fixed)
1. **[CRITICAL/HIGH] `SafeCore` power-source bypass:** `PowerSourceKind.Unknown` and `PowerSourceKind.Transitioning` slipped past the limited-power check and could approve `Performance`/`Compute`. Rewritten to default-deny allowlist: unrestricted profiles require `PowerSourceKind.OemFullPower`.
2. **[HIGH] `BalancedWithOverlay` unverified & wrong base plan:** Did not activate the built-in `Balanced` base scheme (`381b4222-...`) required by Windows 11 overlays and reported `verified: true` without reading back overlays. Now activates `Balanced`, reads back AC & DC overlays, and rolls back on mismatch.
3. **[HIGH] `SafeExecutor` transaction concurrency race:** Added `_txLock` serializing all profile/display/GPU-pref/restore transactions so UI clicks and background ticks cannot race on `RecoveryJournal`.
4. **[HIGH] Lossy HKCU GPU preference edits & restore:** Switching to `LetWindowsDecide` deleted the entire registry entry (wiping extra Windows flags like `AutoHDREnable=0;`). Journal now stores exact raw original strings (`OriginalGpuPreferenceRawValues`) for 100% lossless rollback, and rolls back if registry read-back fails.
5. **[HIGH] `SafeExecutor` weakened `JournalWritable=false`:** Changed override to `ctx.JournalWritable && _journal.CanWrite()`.
6. **[HIGH] `RestoreAll()` audit & partial-failure handling:** Now logs every restore action through `SafeCore`, checks `HasPendingTransaction` recovery properly, and persists incremental rollback progress if a partial failure occurs.
7. **[MEDIUM] `CreateManagedPowerScheme` skipped conflict check:** Now blocks creation if an active competing power controller is running.
8. **[MEDIUM] `ValidateGpuPref` accepted UNC (`\\server\...`), `..` traversal, and `;`:** Replaced with strict canonical local-drive `.exe` validation (`IsSafeLocalExePath`).
9. **[MEDIUM] `AppConfig` `Math.Clamp(NaN)` footgun:** `double.NaN` and `Infinity` survived `Math.Clamp`, disabling drain thresholds. Guarded with `double.IsFinite(...)`.
10. **[MEDIUM] `FingerprintCache` disk side effects & concurrency:** Split read-only `VerifyReadOnly()` (zero disk writes) from `VerifyOrInitialize()`, added thread locks, and switched all stores (`ConfigStore`, `RecoveryJournal`, `CrashGuard`, `FingerprintCache`) to unique per-process atomic `.tmp` files.
11. **[MEDIUM] `ApplyDrainConstraint` relaxed `Eco` boost:** At drain step 1, `Eco` (`BoostMode.Disabled`) was inadvertently upgraded to `EfficientEnabled`. Fixed so constraints never relax boost.
12. **[LOW] `DiagnosticsRedactor` short username collision:** Added identifier boundary matching so short usernames (e.g., `"dev"`) never corrupt ordinary words (`"device"`).

---

## Batch 2 — `PowerTray.Governor` & `PowerTray.Platform` (8 Bugs Caught & Fixed)
13. **[HIGH] Premature state commit in `AdaptiveGovernor.Evaluate()`:** Previously updated `_lastTargetProfile` inside `Evaluate()` even on preview-only calls (`evaluateAndApply: false`) or failed applies, preventing retries on the next tick. Split out `MarkApplied(...)`, invoked strictly after `SafeExecutor` confirms success.
14. **[HIGH] `Unknown`/`Transitioning` fall-through to 330W full power:** `ResolveDesiredProfile` fell through to the `330W` branch for `PowerSourceKind.Unknown` and `Transitioning`. Fixed to require explicit `OemFullPower` match; everything else defaults conservatively to `Portable`.
15. **[HIGH] `DrainMonitor` oscillation, stale battery history & overflow:** Added asymmetric hysteresis (`8 W` up / `3 W` down; `12 W` up / `6.8 W` down), cleared sample queue on AC disconnect or backward clock jump, and guarded `Math.Abs(long.MinValue)`.
16. **[MEDIUM] Shared AI & heavy graphics hysteresis dropped Compute between prompts:** Split `_aiConfirmed` and `_heavyConfirmed` independently and wired the 60-second de-escalation hold directly into `ResolveDesiredProfile`.
17. **[MEDIUM] Silent auto-apply on first Level 1 tick:** Fixed so enabling Level 1 with `AdaptiveEnabled = false` and no manually pinned profile holds cleanly without touching Windows until the user clicks a mode or enables Adaptive.
18. **[MEDIUM] Governor thread safety:** Added `_lock` around `Evaluate`, `MarkApplied`, and `Reset`.
19. **[MEDIUM] Governor telemetry freshness guard:** Evaluates battery freshness directly and holds safely when stale.
20. **[LOW] Human-readable adapter labels:** Formatted enum names cleanly in plain-English decision reasons.

---

## Batch 3 — `PowerTray.Windows` Win32 P/Invoke Layer (8 Bugs Caught & Fixed)
21. **[CRITICAL — CRASH BUG] `PowerDuplicateScheme` P/Invoke `out IntPtr` Access Violation:** Microsoft's `PowerDuplicateScheme` requires `*DestinationSchemeGuid == NULL` on entry to allocate a new GUID; C# `out IntPtr` passes uninitialized stack memory and risks an instant `0xC0000005` crash on first Level 1 use. Fixed to `ref IntPtr` initialized to `IntPtr.Zero`.
22. **[CRITICAL] `VerifyPolicyApplied` passed silently on `null` read-back:** Now requires non-null matching `AcEpp`, `DcEpp`, `AcBoostMode`, and `DcBoostMode`. Also checks `PowerWriteFriendlyName` return code so unnamed duplicate plans are never left behind.
23. **[HIGH] `Win32DisplayBackend` `DEVMODEW` safety:** Asserts exact `220`-byte `DEVMODEW` marshaled size, resets `dmSize`/`dmDriverExtra` on every enumeration iteration, and copies the exact driver-enumerated mode for `(Width, Height, BPP, Orientation, RefreshHz)` while preserving desktop position.
24. **[HIGH] `Win32BatteryReader` handle privilege & fallback interaction:** Requests `GENERIC_READ` first and falls back to Microsoft's documented `GENERIC_READ | GENERIC_WRITE` only if refused; updates `isAc` for both online and offline; prevents `CallNtPowerInformation(SystemBatteryState)` from clobbering relative-unit batteries or valid IOCTL flags.
25. **[HIGH] Active Razer Synapse 3/4 conflict detection:** `HasActivePowerControllerConflict` now pauses writes if Razer Synapse (`Razer Synapse`, `RazerSynapse`, `SynapseService`, `RazerAppEngine`) is actively running, and narrowed overly broad `"xtu"` substring matching.
26. **[MEDIUM] `Win32GpuMonitor` empty-key match & honest D0 status:** Guarded `!string.IsNullOrWhiteSpace(kv.Key)` in attached-display matching and stopped mislabeling active `D0` GPU states as "idle" while AI/3D workloads are running.
27. **[MEDIUM] `Win32CpuTelemetryReader` thread safety & counter wrap guard:** Added locking and checked `cur < prev` / `dIdle > dTotal`.
28. **[MEDIUM] `WindowsPlatformHost` read-only disk hygiene & capability accuracy:** Uses `VerifyReadOnly` in Level 0 and cites the actual live telemetry source (`SystemBatteryState` / `BatteryIOCTL`).

---

## Batch 4 — `PowerTray.App` & `PowerTray.Cli` (11 Bugs Caught & Fixed)
29. **[CRITICAL UX] Tray click-to-close reopen race:** Clicking the tray icon while the flyout was open fired `Deactivated -> Hide()` milliseconds before `MouseClick -> ToggleQuickFlyout()`, immediately reopening the flyout. Fixed with a 300 ms deactivation debounce.
30. **[CRITICAL RENDERING] First-launch flyout off-screen:** `PositionBottomRight()` ran before `Show()` while `ActualHeight == 0`, placing 97% of the flyout below the bottom of the screen. Fixed by positioning after `Show()` and re-anchoring on `SizeChanged`.
31. **[CRITICAL RENDERING] Semi-transparent `SoftwareOnly` WPF backdrop glitches:** Switched to crisp opaque Windows 11 Fluent surface colors (`#202020` / `#2B2B2B` Dark, `#F3F3F3` / `#FBFBFB` Light) + native DWM dark frame & rounded corners (`DWMWCP_ROUND`).
32. **[HIGH UX] Bright white WinForms tray context menu in Dark Mode:** Added `FluentTrayMenuRenderer` synchronizing context menu colors live with Windows Dark/Light mode and accent color.
33. **[HIGH UX] 3-second poll destroying open ComboBoxes & refreshing hidden windows:** Skipped `RefreshView()` when hidden, stopped clearing `RefreshCombo.Items` unless available rates change, and guarded `IsDropDownOpen` on all ComboBoxes.
34. **[HIGH STABILITY] Missing global UI crash handler:** Added `DispatcherUnhandledException` logging redacted details to `logs/crash.log` and keeping the user informed safely.
35. **[HIGH] Read-only CLI & Level 0 UI still called `VerifyOrInitialize`:** Switched all read-only paths to `VerifyReadOnly` (verified: zero bytes created in `%LOCALAPPDATA%\PowerTray`).
36. **[MEDIUM] Missing `--minimized` on startup Run key:** `SetStartWithWindows(true)` now passes `--minimized`.
37. **[MEDIUM] Active conflicts never re-checked after startup:** Added a 30-second periodic conflict re-check in `AppController` (and immediate check when enabling Level 1).
38. **[MEDIUM] Dashboard layout & duplicate app labels:** Replaced fixed `Width="590"` with fluid stretching (`MaxWidth="680"`), disambiguated duplicate app names (e.g., multiple `AcCoreConsole` paths) with parent folder labels, and clarified `"Awake (D0)"`.
39. **[LOW] CLI `profile set` + dead code cleanup:** `PowerTray.Cli profile set` now sets `AdaptiveEnabled = false` consistently with the UI; removed unused `_exitApp` field in `QuickFlyoutWindow`.

---

## Batch 5 — UI & Analytics Overhaul Audit (Batches A–E, 6 Additional Refinements Caught & Fixed)
40. **[HIGH UX] Dashboard overlapping controls:** Previous `DashboardWindow.xaml` placed text stacks and right-side toggles/dropdowns/buttons in `<Grid>` containers without `<Grid.ColumnDefinitions>`, causing controls to overlap descriptions. Fixed every row across all 6 pages with strict `Width="*"` + `Margin="0,0,16,0"` / `Width="Auto"` 2-column grids and fluid window resizing (`MinWidth="760"`, `MinHeight="540"`).
41. **[MEDIUM RENDERING] Signed power sparkline zero-crossing bowtie & NaN safety:** Added exact 0 W crossing interpolation (`t = a / (a - b)`) in `SparklineChart.cs` so charging (`+W` green) to discharging (`−W` red) transitions never self-intersect, plus `NaN`/`Infinity` guards.
42. **[MEDIUM UX] Stale banner status color in `AppController`:** Centralized banner updates through `SetBanner(message, isSuccess)` so error/warning banners never inherit a previous green confirmation highlight, removed duplicate constructor conflict check, and added verified Hz & Adaptive change notifications (`NotifyOnChange = true`).
43. **[MEDIUM UX] GPU session sleep residency bar initial/resize width:** Bound `GpuSleepBarFill` to `GpuSleepBarHost.SizeChanged` + `Loaded` with `ClipToBounds="True"` so resizing or switching tabs keeps the bar pixel-accurate.
44. **[MEDIUM RESOURCE] Event unsubscribe on exit:** Unsubscribed `_controller.StateUpdated` and `_controller.NotificationRequested` inside `App.ExitApplication()` and ensured `_host.Dispose()` closes the read-only PDH query handle cleanly.
45. **[LOW UX] Tray copy cleanup & disabled ComboBox cue:** Removed verbose defensive copy from the tray flyout (kept safety documentation calmly in *Settings*), added `TextTrimming` / `TextWrapping` guards for narrow widths, and added disabled opacity feedback to `PbComboBox`.

### Newly Audited Read-Only Win32 P/Invokes (Batch A)
- `kernel32.dll!GlobalMemoryStatusEx`: strictly read-only physical RAM usage/total/available.
- `powrprof.dll!CallNtPowerInformation(ProcessorInformation=11)`: strictly read-only base & current MHz.
- `pdh.dll!PdhOpenQueryW / PdhAddEnglishCounterW / PdhCollectQueryData / PdhGetFormattedCounterValue / PdhCloseQuery`: strictly read-only `\Processor Information(_Total)\% Processor Performance` counter (no GPU wake, no kernel driver, properly closed via `IDisposable`).

---

## Batch 6 — Option A Read-Only Thermal & Fan Telemetry Audit (`0x029F`)
- **Upstream protocol verification:** Audited directly against MIT-licensed `sqmagellan/razer-ctl` (`packet.rs`, `command.rs`, `types.rs`, `device.rs`, `tests/ec/0x029f-blade16-2023.json`). Attribution recorded in `NOTICE`.
- **Structural Read-Only Enforcement (`RazerEcProtocol.cs`):**
  - Strictly allowlists ONLY 5 `GET` opcodes (all have bit `0x80` set): `0x0084` (interface probe), `0x0d82` (OEM perf/fan mode), `0x0d85` (EC CPU-side & GPU temps), `0x0d88` (Fan 1/2 actual tachometer RPM), `0x078c` (EC charger wattage rating).
  - **Zero `SET` opcodes exist anywhere in `src/`.** Passing any forged non-allowlisted command throws `InvalidOperationException` before touching `hid.dll`.
  - Verified hardware ID filtering (`VID 0x1532`, `PID 0x029F`, `FeatureReportByteLength == 91`), cross-process `Local\PowerTray.RazerEcReadOnly` mutex (250 ms bounded wait), 1.5s poll rate-limit, 3-failure 30s circuit breaker, and single-zone transient 0-RPM glitch filtering (while passing real dual-fan 0-RPM silent state untouched).
  - **Zero GPU wake:** Reads GPU temperature from the EC over USB HID — never initializes NVML or Direct3D.
  - **ACPI fallback:** Falls back cleanly to read-only Windows PDH `\Thermal Zone Information(\_TZ.TZRZ / \_TZ.TZ00)\High Precision Temperature` if EC sensors are disabled in Settings or unavailable.

### Final Verification Results (`1.0.0-alpha.3`)
- **Compilation:** `0 Warning(s), 0 Error(s)` across all 8 projects (`Release`, clean portable build in `dist/PowerTray/`).
- **Automated Tests:** **58 / 58 passed**, `0 failed`.
- **Static Prohibited-API & EC Write-Opcode Scan:** **0 violations** (`HidD_SetFeature` exists ONLY inside `Win32ThermalFanReader.cs` gated behind `RazerReadOnlyCommand`; 0 Razer EC `SET` opcodes anywhere in `src/`).
- **External NuGet Dependencies:** **0** (`PackageReference` count = 0).

- **Live Hardware Verification (`RZ09-0483`, BIOS `2.02`, standard user, zero writes):**
  - `Temperatures: CPU 88 °C (Razer EC (CPU-side)) | GPU 57 °C (Razer EC (GPU))`
  - `Cooling Fans: 3,000 / 2,900 RPM (Auto)`
  - `EC Charger: main 330 W (read-only 0x078c)`
  - `Discrete GPU: NVIDIA GeForce RTX 4080 Laptop GPU -> AwakeD0Idle` (zero NVML/D3D loaded)

## Batch 7 — RazerAppEngine Coexistence, Auto EC Charger Classification & Zero-Clock-Cap Verification (`1.0.0-alpha.4`)
- **Synapse / `RazerAppEngine` & Factory `XtuService` Coexistence (`Win32ConflictAndTelemetry.cs`):** Level 1 Windows power controls (separate `"Power Tray"` scheme + refresh rate) now coexist cleanly with Razer's factory `RazerAppEngine` / Synapse and `XtuService` background services while Razer EC writes stay permanently disabled. Active competing Windows power-plan/tuning apps (`G-Helper`, `Intel XTU UI`, `ThrottleStop`, `razer-ctl`, `R-Helper`) remain hard-blocked and are now named explicitly in the UI and CLI.
- **Automatic EC Charger Classification (`AdaptiveGovernor.cs`):** Wired audited read-only `0x078c` EC charger readings into `ClassifyPowerSource` so `Auto (EC Detect)` automatically detects `40–100 W USB-C PD` (`UsbPdLimited` → Portable) vs. `330 W main` (`OemFullPower` → Balanced / unlocks Compute & Performance) without manual dropdown switching.
- **Zero CPU/GPU Frequency Caps:** Verified all 5 profiles keep `MaxProcessorPercent = 100%` with zero `PROCFREQMAX` or GPU clock caps — efficiency is achieved purely via Windows EPP, smart boost scheduling, PCIe ASPM, and display refresh rate.
- **ACPI Fallback Fix (`Win32ThermalFanReader.cs`):** Corrected fallback PDH path to `\_SB.PC00.LPCB.EC0.TZRZ` instead of the static `27.9 °C` `\_TZ.TZ00` stub.
- **Immediate Adaptive Switch:** Enabling Adaptive Mode resets dwell so the optimal profile applies immediately instead of waiting 30s.

## Batch 8 — Live Battery Percentage Graphs & Razer 60W USB-C Battery Sign Fix (`1.0.0-alpha.6`)
- **Hardware Bug Discovered & Fixed (`BatteryRateSignResolver` in `Models.cs` & `Win32BatteryReader.cs`):** Live measurements on the user's `RZ09-0483` plugged into a 60W USB-C PD source proved that Razer's ACPI battery driver reports an **unsigned positive mW rate (`+34–46 W`)** with `IOCTL Charging=True, Discharging=False` while `SystemBatteryState` sets **both** `Charging=1` and `Discharging=1` and physical `RemainingCapacity` drops (`34,742 → 34,635 mWh` over 10s = `−38 W`). Fixed with two-layer verification: always cross-checks `SystemBatteryState.Discharging` AND rolling physical `RemainingCapacity` mWh delta (`>= 3s`) so the Power Flow UI (`▼ −W` red) and `DrainMonitor` always reflect physical energy flow.
- **Live Battery Percentage Graphs:** Added live `0–100%` Battery Level area charts (with session delta & runtime) on both the Analytics landing page and the Battery page, plus an automatic amber alert when EC Fan Mode is locked to high Manual RPM while temperatures are cool.

## Batch 9 — Standard-User Live RAPL CPU Package Power (`1.0.0-alpha.7`, superseded wording in v1.2)
- **Zero-Driver Hardware CPU Power (`Win32CpuPowerReader`):** Reads Windows 11's built-in standard-user `\Energy Meter(RAPL_Package0_PKG / PP0 / PP1)\Power` PDH counters (zero WinRing0, zero kernel drivers, zero admin, zero GPU wake).
- **Partial Estimate (Clarified in v1.2):** `CPU Package W + Positive Battery Charge W` excludes display, RAM, SSD, fans, dGPU, and conversion losses and uses differently timed sensors; in v1.2 it is removed from primary surfaces and shown only in diagnostics as `"Partial estimate from CPU and battery"` with input ages.
- **UI Integration:** Live CPU watts displayed in Details/Analytics and on the **Power & Modes** page.

## Batch 10 — v1.2 Audit Fixes (Audit IDs 1–7, Local Branch `feat/v1.2-audit-fixes`)
- **#1 (Partial fan writes):** `RazerBlade16FanTransaction` (`IRazerHidExchange` seam) verifies Zone 2 (`== rpm`) and Zone 1 (`>= rpm`, honoring documented Blade 16 EC upward adjustment) with typed failure kinds; `SafeExecutor.SetOemFanManualRpm` persists `PendingOemFanManual` before the first HID write and attempts immediate Auto on any failure, exception, or commit failure.
- **#2 (Failed emergency Auto reset):** `FanControlCoordinator` owns all fan transitions with monotonic `OemThermalWatchdog` (`≥82°C CPU`, `≥78°C GPU`, `≥10s` stale on either sensor), bounded `1, 2, 4, 8, 15s` retry backoff, single in-flight Auto attempt, and deduplicated notifications (once on entry, once on confirmed resolution).
- **#3 (Restore discarding unresolved OEM changes):** `RecoveryJournal` schema v2 introduces typed reads (`Missing`, `Valid`, `Corrupt`, `UnsupportedSchema`, `IoError` — preserving unreadable files untouched), cross-process mutex (`Local\PowerTray.Journal.<hash>`), flushed atomic writes, validated backups, legacy v1.1 migration (`HasLegacyAmbiguousPending`), per-resource `RestoreAllDetailed()`, and `CrashGuard.Reset()` / CLI exit `0` only on complete reconciliation.
- **#4, #6, #7 (Installers & uninstallers):** Manifest-based PowerShell install/uninstall (`powertray-install-manifest.json`, `-LiteralPath`, canonical path/overlap/reparse guards, quoted explicit `-InstallDir`, narrow graceful exit event, synchronous CLI exit-code gate preserving binaries/manifest/journal/`-RemoveUserData` on failure); Inno Setup removes `[UninstallDelete] filesandordirs` and blind `[UninstallRun]` and cancels via `InitializeUninstall()` on missing CLI, launch failure, or nonzero exit.
- **#5 (Exit leaving manual control active):** `AppController.Shutdown` quiesces new manual writes and attempts Auto release independently of `RestoreOnFullExit`; interactive Auto failure keeps the tray alive with Retry / explicit exit-with-recovery-pending / Cancel.
- **Verification Scope Disclosure:** All Slice A–E tests (`120/120` C# unit/fault-injection + `9/9` PowerShell disposable fixture tests) run against fakes and temporary directories. Live Razer Blade 16 firmware fault injection, Inno Setup VM execution (`ISCC.exe` not installed locally), `.NET 8` CI execution (local SDK is `.NET 6.0.423`), multi-monitor DPI/accessibility matrix, and owner A/B/A cable check remain separate manual/CI verification items.

### Built Artifact SHA-256 Checksums (`dist/PowerTray-v1.0.7/`)
- `PowerTray.exe` (apphost): `89D5023B08B7AA1302A4E6E3D9470E40206636B20CBDF16F95398A80C4CF2554`
- `PowerTray.dll` (managed app): `CD499A58D8FF1490A41D59AF419452F73E13120E48D7D14F76D0A895784F8B58`
- `PowerTray.Cli.exe` (apphost): `B5356C1BD5204EAA00F4D4890C0F10DA347B63E25C04363B8BD77F37F8D2A8AE`

### Residual Limitations (Honestly Disclosed)
1. **Unsigned Alpha binaries:** Windows SmartScreen may show an unknown-publisher prompt until code-signed.
2. **`.NET 6` SDK EOL:** Built offline with your locally installed `.NET SDK 6.0.423`; upgrade SDK target to `.NET 8/10 LTS` before public release.
3. **Interactive desktop verification pending:** All 45 tests and read-only live probes passed without touching your live Windows settings. Complete the 15-item physical checklist in `docs/SAFETY_CHECKLIST.md` before turning on **Start with Windows**.

### Final CTO Sign-Off
- **Level 0 (Read-Only Monitoring):** **GREEN LIGHT.**
- **Level 1 (Interactive Windows Safe Control testing):** **GREEN LIGHT** (keep auto-start OFF until you verify sleep/resume, restart, and USB-C behavior on your desk).
