# Changelog

All notable changes to **Power Tray for Windows** are documented in this file.
This project adheres to [Semantic Versioning](https://semver.org/).

## [1.6.8] — 2026-12-29

### Deep Audit Remediation (All 46 Findings `F01–F46` & 30 Probes Addressed)

#### Hardware Safety, Recovery & Transactions
- **Foreign Fan Obligation Quarantine (`F01`):** Separated live local fan sessions (`LocalLiveSession`), matched persisted obligations, and quarantined foreign/missing-identity fan records (`ForeignOrMissingIdentity`) so a mismatched device record can never trigger automatic HID writes on watchdog ticks, suspend/resume, reconnect, or exit while local active sessions still auto-revert immediately.
- **Preset Preservation & Non-Blocking Fan Dispatch (`F04`, `F05`):** Requesting Auto while already in Auto preserves existing OEM presets (e.g., `Silent`) with zero writes, external Auto handoffs reconcile preset ownership cleanly, failed manual writes roll back to the original safe preset, and manual HID I/O releases `_txLock`/`_stateLock` so status reads, emergency recovery, and shutdown cancellation never stall behind slow I/O.
- **Hardened Journal, Windows Power Plans, Overlays & Display Target Binding (`F06–F12`, `F18`, `F22–F25`, `F35`):**
  - Rejected empty `{}` and unknown-only JSON journals as `Corrupt`, counted standalone `PendingPlanBackup` as pending, blocked missing-identity routine restores, and separated pending intent (`PendingDisplayRefreshHz`, `PendingGpuPreferenceWrites`) from confirmed ownership so a failed second edit never makes the first change unrestorable.
  - Verified active Balanced GUID immediately and on read-back in `BalancedWithOverlay`, rolled failed strategy switches back to the immediately preceding state (preserving the original baseline), preserved newer external Windows scheme/overlay edits during routine restore, persisted created managed scheme GUIDs immediately, and made `FingerprintCache` fail closed when unwritable.
  - Bound display refresh-rate mutations and restores to Windows CCD physical monitor device paths (`DISPLAYCONFIG_TARGET_DEVICE_NAME`) and dropped non-primary fallback so identical-resolution monitor swaps never redirect writes.
  - Preserved unsupported future config schemas (`schemaVersion > 1`), added FIFO command queueing with config-save rollback and atomic tray Adaptive toggle, kept `CrashGuard.ActiveSession = true` on in-app restore, released shutdown-only quiesce on refused exits, and persisted durable migration receipts (`legacy-oem-migration-receipt.json`) with typed `RetiredUnsupported` outcomes for pre-`v1.4.0` non-cooling records.

#### Governor, Telemetry & Privacy
- **Policy, Sampling & Measurement Fixes (`F13–F17`, `F19–F21`, `F27–F34`):**
  - Tracked applied DC slot policy so AC ↔ Battery swaps on pinned `Balanced` update DC settings accurately, stopped `BalancedWithOverlay` churn across identical-overlay drain steps, made profile apply idempotent when preferred display Hz is unsupported, and unified `ConnectionGeneration` across unplug/replug edges.
  - Capped hidden `ChargeDiagnostics.SampleLoad` at 90 seconds per episode, enforced `allowNvml: false` during `BackgroundMinimal` polling, aligned `SafeCore` conflict and fresh-telemetry gates across display/GPU/high-power requests, added `CableComparisonStage.Interrupted` + strict valid-sample/tie/checklist/reconnect checks, and added recent `3–25 s` slope reversal detection (`BatteryCapacityTrendAnalyzer`) so post-load charging is not inverted by stale 90 s history.
  - Redacted bare `.exe` names from `SafeCore` audit entries, private VRAM holders, custom power scheme names, `ActiveVramRecords`, and `MonitorDevicePath` in support exports (`F21`).
  - Closed every enumerated `D3DKMT` adapter handle once in guaranteed cleanup (`F28`), classified discrete Intel Arc GPUs (`F29`), accepted PDH status `0|1` with `PDH_FMT_NOCAP100` and per-engine-ordinal GPU utilization (`F30`), added typed PID + CreationTime VRAM attribution (`F31`), excluded minimized windows and locked sessions from live polling with off-UI visibility-tagged handle release (`F32`, `F33`), ordered startup recovery ahead of full inventory with 64 KiB bounded log-tail reads and removed forced working-set eviction (`F33`), and batched bulk GPU preference edits to `O(1)` journal flushes — cutting 100-app edits from 400 flushes down to 4 (`F34`).
  - Added unprivileged cross-session file locking (`<journal>.lock`, `.razer-ec-hid.lock`) and active-console session gating (`Win32SessionGuard`) (`F26`).

#### Installer, Updater & Release Supply Chain
- **Ownership-Safe Script Install/Uninstall & Per-User Inno Scope (`F02`, `F03`, `F41`, `F42`):** Refused pre-existing file/directory collisions on first install, restricted `-RemoveUserData` strictly to verified owned Power Tray files, split manifest removal into two phases keeping the recovery CLI/helpers/manifest until last so locked-file retries succeed normally, locked Inno Setup to per-user scope (`MinVersion=10.0.22000`), and verified `HKCU\...\Run\PowerTray` target paths before uninstall removal.
- **Durable Portable Updater Readiness, UTF-8 BOM & Bounded Downloads (`F36–F40`):** Added UTF-8 BOM for Windows PowerShell 5.1 Unicode paths, GUID backup folders with ownership markers, durable `update-txn.json` + standalone idempotent `Recover-PowerTrayUpdate.ps1`, startup readiness confirmation (`--update-ready-event`) before committing `DisplayVersion`, live pre-launch journal re-reads + early helper exit detection, linked HTTP body-streaming timeouts, and 500 MB / duplicate-destination ZIP guards.
- **4-Job Isolated Release CI & Expanded Coverage (`F43–F46`):** Split `.github/workflows/release.yml` into `build` → `sign` (read-only, non-production ephemeral key on `verify_only`) → `verify-candidate` (read-only, zero secrets) → `publish` (per-tag `concurrency`, `target_commitish` bound to built SHA, silent-replacement guard), expanded `.github/CODEOWNERS`, reconciled `README.md` wording and isolated publish paths, and expanded automated verification to **243 unit/behavioral tests + 14 installer fixtures**.

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

## [1.6.7] — 2026-12-28

### Security & Updater Fixes (External Audit Response)
- **Critical Fix — Manifest-Scoped Portable In-App Updater (`ReleaseUpdateService`):** Replaced directory-wide backup/delete in `BuildUpdaterScript` with strict file-level ownership verified against `powertray-install-manifest.json` (now shipped inside every portable ZIP). Portable in-app updates fail closed before downloading if the manifest is missing or invalid, refuse to overwrite unowned files, and never move or delete unrelated user files or folders sitting beside Power Tray.
- **Protection for Existing `v1.6.3–v1.6.6` Portable Installs:** Renamed the portable release asset to `PowerTray-<version>-portable-win-x64.zip` so pre-`v1.6.7` portable installations fail closed safely instead of executing their legacy updater script. Inno Setup installs (`PowerTray-Setup-<version>-x64.exe`) continue one-click updates seamlessly.
- **High Fix — Inno Setup Updater Spaced Paths:** Properly embedded quotes around `/DIR="$installDir"` in `BuildInnoUpdaterScript` so Windows usernames and custom install folders containing spaces update cleanly in Windows PowerShell 5.1.
- **Safe File-Level Rollback:** Portable rollbacks now restore individual backed-up files directly (preventing `de/de/...` subfolder nesting) and preserve the `PowerTray-backup-*` directory on disk if any file restore fails.
- **Native DLL, Crash/Sleep Fan Safety & Isolated Release Signing:** Added `[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` to `PowerTray.Windows`, `PowerTray.App`, and `PowerTray.Cli`; added bounded best-effort fan Auto release on unhandled UI/domain exceptions and before Modern Standby sleep (`1.5 s` cap); split `.github/workflows/release.yml` into isolated `build` (read-only, zero secrets) → `sign-and-publish` (`environment: release`) jobs; and expanded the automated test suite to **222 passing tests** (including live Windows PowerShell 5.1 portable & spaced-path Inno updater tests).

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

## [1.6.6] — 2026-12-27

### Fixed & Polished (Thunderbolt ASPM & AC Plug-In Settle Hygiene)
- **Aligned PCIe ASPM with Stock Windows (`PcieAspmMode.Off`):** Changed `Eco`, `Portable`, `Balanced`, `Performance`, and `ApplyDrainConstraint` steps `1–4` to keep `PCIe Link State Power Management (ASPM)` at **`Off` (`0x0`)** instead of overriding it to `Maximum power savings` (`0x2`). Prevents unnecessary Intel Thunderbolt (`nhi`) RTD3 link wake/sleep cycling on profile switches while preserving full EPP/Boost/Overlay efficiency, and automatically heals older Power Tray managed schemes back to `Off` on the next apply.
- **5-Second AC Plug-In Settle Window (`PlugInSettlePolicy`):** Added a deterministic 5-second settle window on fresh `Battery -> AC` plug-ins (including rapid `< 750 ms` unplug/replug swaps via lock-free `GetSystemPowerStatus` tracking) so Power Tray waits for USB-C PD negotiation to settle before issuing `0x078c` Razer EC charger-class queries or activating a Windows power scheme. Unplug transitions (`AC -> Battery`, `750 ms`), mandatory safety downgrades (`Performance -> Portable`), manual user pins/clicks, and thermal fan watchdog reads are never delayed.
- **Regression Coverage:** Expanded the automated test suite to **219 passing tests** covering `PCIe ASPM = Off` invariants, legacy managed-scheme healing, and plug-in settle debounce/deferral boundaries.

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

## [1.6.5] — 2026-12-27

### Fixed & Polished (Post-v1.6.4 Live Audit)
- **Eliminated Charge-Cap Jitter Loop (`ChargeDiagnostics`):** Required real pack loss (`≥ 2.0 W` and `≥ 80 mWh` drop over `≥ 60 s`) and suppressed `15 mWh` LSB fuel-gauge relaxation noise while parked neutrally at a charge ceiling (e.g. 80% Battery Care), while keeping stuck-0-mW high-drain detection (`≥ 3.0 W`) intact.
- **Preserved Window Across Transient EC Class Blinks:** Keyed `ChargeDiagnostics` continuity on `(ConnectionGeneration, IsOnAcPower)` instead of raw transient EC class (`100 W ↔ null`), preventing single HID read misses from wiping the 60 s diagnostic window and resetting the baseline.
- **Idle-Cadence Adaptation & Loss-Only Background Sampling:** Scaled `ChargeDiagnostics` drop freshness (`15 s` active / cadence-adaptive on `15 s` idle polling) and gap cutoffs to `IdlePollIntervalSeconds`, and restricted background D0 `SampleLoad` polling strictly to active 100 W loss investigations (immediately stopping on recovery or healthy charging).
- **Non-dGPU Latch Support, Dual-Port Recovery Guidance & Log Rotation Replay:** Restored `discreteGpu == null => 0.0 W` so iGPU-only Windows 11 laptops can corroborate low-input latches, expanded latch guidance to include **sleep ~60 s and wake** and **unplug wall charger for 15 s** alongside trying the other USB-C port, marked `AdaptiveGovernor._charging` `volatile`, and included rotated `powertray.log.1` when restoring `[CHARGE]` timeline history on startup.
- **Battery Page UI & Accessibility (`PbExpander`):** Added a dark/light Fluent `PbExpander` style replacing WPF's stock light-chrome chevron on **Connection and recovery history**, hid its scrollbar to match the rest of the app, added `"No charging transitions recorded yet."` empty state, added warning spacing and `AutomationProperties.Name` labels, tokenized Battery chart header sizes to `PbFontLg`, and expanded the suite to **217 automated tests**.

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

## [1.6.4] — 2026-12-26

- Added a Battery page timeline of adapter classes, capacity changes and recovery. Diagnostic logging retains the latest events across restarts when enabled.
- Check recent battery loss before warning about a possible USB-C latch. No resets or charging commands are issued.
- Portable retains its 35% base boost policy and existing adaptive protection. Fan curves, the thermal watchdog and OEM Auto behavior are unchanged.
- Added reconnect trace replays and recovery checks. All 214 tests passed. See the [two-port results](docs/HARDWARE_REPORT.md#adaptive-usb-c-power).
- Upgrade using the [installation guide](README.md#installation-guide). Return fans to OEM Auto before updating.

## [1.6.3] — 2026-12-26

### Added & Improved
- **Cryptographically Signed One-Click In-App Updates (ECDSA P-256):**
  - Pinned Power Tray's NIST P-256 SPKI public key in `ReleaseUpdateService.PinnedReleaseSigningPublicKeyPem` so Power Tray verifies detached `SHA256SUMS.txt.sig` signatures **before** downloading or applying any release package. Releases without a valid detached signature continue to fail closed.
  - Added zero-dependency signing helper scripts (`scripts/New-ReleaseSigningKey.ps1` and `scripts/Sign-ReleaseChecksums.ps1`) compatible with both PowerShell 7+ (`pwsh`) and Windows PowerShell 5.1 (.NET Framework 4.8).
  - Updated `.github/workflows/release.yml` to run under the `release` GitHub Environment and automatically sign & verify `SHA256SUMS.txt` → `SHA256SUMS.txt.sig` against the pinned public key when `RELEASE_SIGNING_KEY_PEM` is configured (with clean offline-signing fallback otherwise).
  - Portable/PowerShell in-app updates now also synchronize `DisplayVersion` in `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerTray` when the install path matches.
  - Expanded the automated test suite to **212 tests** (including end-to-end signed update staging, tamper rejection, and PowerShell → `.NET 10` cross-verification tests).

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

## [1.6.2] — 2026-12-26

### Added
- **Live Processes Tab (`Dashboard → Processes`):** Standard-user, read-only per-process activity viewer tracking CPU share, private/working-set memory, I/O read/write rates, threads, handles, and live D0-only **dGPU VRAM holder badges** with 60-sample sparklines, `150 ms` debounced name/PID search with inline clear button, resizable columns, and a **Compact (9-column) / All (22-column)** toggle. Sampling pauses automatically when the tab or window is hidden.
- **USB-C PD Low-Input Latch Diagnostics & Forensics:** When a 100 W USB-C supply sustains `≥ 20 W` net battery drain while measured CPU + GPU compute draw is `≤ 30 W` at maximum boost reduction (step 4/4), Power Tray flags a probable USB-C PD / EC low-input latch (noting awake dGPU when applicable), recommends trying the alternate USB-C port, power-cycling the wall charger for 15 s, or restarting Windows, and records rate-limited redacted `[SUPPLY_WARN]` diagnostics.
- **One-Time Legacy Upgrade Migration (`v1.1`–`v1.3.1` → `v1.6.2`):** Automatically retires legacy Battery Care, keyboard backlight, and lid-logo recovery records on startup (and during Restore) on the cooling-only Windows backend, surfacing the exact original baseline values to verify in Razer Synapse while preserving active Windows power and fan safety obligations.

### Fixed & Hardened
- **Safety, Governor & Hardware Compatibility:**
  - Bounded `Win32ThermalFanReader` HID lock acquisition (`400 ms` `Monitor.TryEnter`) across read and mode-query paths (returning an empty snapshot instead of stale unlocked cache on timeout).
  - Serialized manual-fan failure Auto rollbacks under `_fanDispatchLock` + `_fanGeneration` in `SafeExecutor.OemControls`.
  - Tolerated absent `PERFEPP1` on non-hybrid CPUs (only when both AC and DC explicitly return `ERROR_FILE_NOT_FOUND` / `ERROR_NOT_FOUND`), keeping half-missing baselines rejected.
  - Fixed `AdaptiveGovernor` `_connection` tracking for `UsbPdLimited` so the 30 s dwell rule holds after the initial power-source switch, and refreshed `Inventory.ActivePowerSettings` immediately after verified Adaptive applies.
  - Widened `Win32BatteryReader` rolling `RemainingCapacity` trend window from `30 s` to `90 s` for coarse fuel gauges.
  - Fixed `scripts/Install-PowerTray.ps1` on Windows PowerShell 5.1 where `$PSScriptRoot` inside `param(...)` resolved empty.
- **Tray Flyout CDO Polish, Accessibility & Toolchain Hygiene:**
  - Removed dead read-only Battery Cap / Logo placeholders from the tray flyout and unused `BatCareCard` / `SetOemLightingPanel` blocks from `DashboardWindow`.
  - Replaced external motifs with original High-Contrast-aware Power Tray branding (`POWER BUS // LIVE TELEMETRY`, geometric power-bus indicator, `NET FLOW` chart label), hid the flyout scrollbar chrome, added `AutomationProperties.Name` to tray toggles, added `HotInk` contrast mapping for High Contrast `Performance`, added gold focus rings to `Slider` and `ComboBox`, preserved circular icon buttons in `G3Border`, and froze static WPF brushes/pens/geometries.
  - Pinned `global.json` to `.NET 10.0.405`, dropped EOL `net6.0` fallback in `Directory.Build.props`, enabled `<AnalysisLevel>latest</AnalysisLevel>`, and expanded the test suite to **210 automated tests** (including a verbatim `v1.2.3` JSON disk-fixture upgrade test) + **11 installer fixture tests**.

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

## [1.6.1] — 2026-12-26 (Public Beta)

- Buttons, switches and dropdowns now share continuous G3 corners. Switches slide into position, keyboard focus follows the shape of each control, and hover and press feedback ease between states. The new transitions respect Windows animation preferences.
- Power Tray now filters extreme NVIDIA power readings before they reach the dashboard and history. For example, a 588 W sample against a 55 W limit is treated as unavailable. The next valid sample appears immediately. This check adds no GPU polling and changes no power limits.
- Adaptive power management, the 35% starting boost policy for Portable, dynamic fan curves, thermal watchdog and OEM Auto recovery are unchanged.

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

## [1.6.0] — 2026-12-25 (Public Beta)

Status messages now sit in the sidebar so they stay visible while you scroll. The Battery page aligns charge level and net flow for easier comparison. The power governor, fan curves, thermal watchdog and OEM Auto recovery are unchanged.

[Install or upgrade](README.md#installation-guide) · [Screenshots](README.md#screenshots--visual-tour)

- Refined toggle geometry, fan presets and keyboard focus on chart shortcuts. Added compact layouts for smaller work areas.

- Redesigned the tray flyout with a black instrument panel, live battery flow, timestamped hardware graphs, illustrated shortcuts and color-coded profiles.
- Preserves existing Adaptive, power, cooling and recovery policies. Charge limit and logo indicators are read-only.

## [1.5.1] — 2026-12-24 (Public Beta)

Adaptive selects Eco on 60 W USB-C and Portable on 100 W USB-C. Portable starts at 35% boost, reduces boost during sustained battery loss and restores it gradually. Confirmed full OEM power unlocks Performance. Existing Compute pins migrate to Performance.

- The dashboard adds recent battery flow and observed discrete GPU sleep. Adaptive leaves other applications and their graphics preferences alone.
- Repeated bursts are tracked across foreground, background and idle polling. A zero rate can be checked against falling capacity. An isolated spike leaves boost unchanged.

- Portable retains 35% boost by default. Adaptive now checks cumulative battery loss, guards low reserves and warns if discharge persists with boost disabled.
- USB-C battery readings indicate uncertainty during initialization. Routine status events preserve active restrictions. Performance requires fresh full-power evidence.
- Power Tray distinguishes pending profiles from verified settings and restores the previous Windows policy on interrupted writes.

## [1.5.0] — Development build

- Adaptive selects Eco for 60 W USB-C, Portable for 100 W and Balanced for normal full OEM power. Performance covers local AI and gaming. Older Compute selections migrate automatically.
- Portable uses signed battery flow with gradual boost adjustment and recovery. Switching supply clears the decision history.
- Analytics adds a Performance shortcut, recent net battery flow and observed time asleep for the discrete GPU. Adaptive leaves running applications and their GPU preferences alone.
- Preserves dynamic fan curves, the thermal watchdog and OEM Auto recovery.

## [1.4.0] — 2026-12-21 (Public Beta)

### Dynamic fan curves on the Razer Blade 16
- Edit five CPU and five GPU temperature/RPM points and preview both curves in **Thermals & Fans**. Both fans receive the higher interpolated target. Individual tachometers show actual speeds.
- Use 2,000–5,000 RPM in 100 RPM steps. Speeds can rise at the next eligible poll. After six seconds of lower demand, the target drops by at most 300 RPM per update.
- The independent watchdog requests OEM Auto at 82°C CPU, 78°C GPU or when the curve worker stalls. Missing curve inputs or loss of control also end the session. Both zones must confirm Auto. An unconfirmed release remains pending for retry.
- Curve points persist. Control never resumes on its own after Auto, sleep or restart. See the [setup guide](README.md#dynamic-fan-curves) and [reference device results](docs/HARDWARE_REPORT.md#dynamic-fan-curve-tests).

### Upgrade notes
- **Return fans to Auto and exit before upgrading.** On the Blade 16 (2023, PID `0x029F`), enable **Power Control** and **Enable Razer cooling** in Settings. Previous general OEM permissions do not enable writes. Windows monitoring is available independently.
- **Battery charge limits and lighting controls are disabled.** Check any previous overrides in the manufacturer's utility. Older unresolved recovery records can require attention before uninstalling.

### Reliability and distribution
- Hardened recovery journal handling, overlapping fan commands, CLI ownership, conflict checks and restore verification. Improved power-source classification, battery discharge tracking and background GPU monitoring.
- Pinned the .NET 10 SDK, checked shared app and CLI binaries before packaging and added installer recovery tests. The suite covers 183 automated checks and 11 installer fixtures.

## [1.3.1] — 2026-12-21 (Public Beta)

### Fixed (Post-v1.3.0 Deep Audit Fixes)
- **NVML & GPU PDH Handle Release While Minimized (`Win32GpuMonitor`, `WindowsPlatformHost`, `AppController`):** Added `ReleaseLivePollingHandles()` and invoked it immediately on `SetUiVisible(false)` and whenever `BackgroundMinimal` skips GPU polling (`AdaptiveEnabled == false`), and changed `CollectInventory()` to pass `includeLiveActivityWhenAwake: false`. Prevents open NVML / GPU PDH handles from lingering in the background while hidden to tray.
- **Strict `nvml.dll` Load Path:** Removed the bare `"nvml.dll"` DLL search-order fallback in `Win32GpuMonitor.EnsureNvmlReadyLocked()`, loading strictly from `System32\nvml.dll` (or `%ProgramFiles%\NVIDIA Corporation\NVSMI\nvml.dll`).
- **Both-Zone EC Auto Verification & Journal Reconciliation:** Added `IRazerOemControlBackend.TryConfirmBothZonesFanAuto()` (overridden in `Win32ThermalFanReader` to confirm BOTH Zone 1 and Zone 2 of `0x0d82` report `"Auto"`) and `SafeExecutor.TryClearVerifiedExternalFanAutoObligation()`. `FanControlCoordinator.HandleExternalAutoOverride()` now verifies both zones and clears `RecoveryJournal.HasFanSafetyObligation` atomically before disarming the thermal watchdog, preventing both single-zone false disarms and orphaned recovery warnings.
- **Inno Updater Script, Shutdown Catch & CLI Stderr Flush:** Passed `"/DIR=$installDir"` and added cleanup + app relaunch on installer failure in `ReleaseUpdateService.BuildInnoUpdaterScript()`, set `Accept: text/html` on the rate-limit `HEAD` redirect request, signaled `_shutdownSignal` and joined `_activateListenerThread` in `App.ExitApplicationCore`'s `catch` teardown, flushed `Console.Error` before `Environment.Exit(2)` in `PowerTray.Cli` restore timeout, refreshed `HasRazerOemCoexistenceWarning` on `SetAccessLevel` / `SelectProfile`, and expanded the automated suite to **153 tests**.

## [1.3.0] — 2026-12-21 (Public Beta)

### Security, Runtime & Audit Hardening
- **Migrated CI & Release to `.NET 10` LTS (supported through November 2028):** Updated `.github/workflows/ci.yml` and `.github/workflows/release.yml` from end-of-support `.NET 8` to `.NET 10`, and updated `Directory.Build.props` to auto-select `net10.0` (with `net8.0`/`net6.0` fallback on older local SDKs).
- **Hardened `release.yml` & Added `.github/CODEOWNERS`:** Removed all `${{ ... }}` expression interpolations from `run:` blocks in `release.yml` (passed via `env:` + strict SemVer regex validation), added an optional `prerelease` input, labeled releases honestly as **Public Beta**, and documented `gh attestation verify`. Added `.github/CODEOWNERS` covering safety, EC protocol, updater, static audit, and workflow files.
- **Expanded Static Safety Gate (`scripts/Test-StaticSafety.ps1`):** Added string-aware C# comment stripping, golden call-site allowlists (`HidD_SetFeature`, `HttpClient`/`SocketsHttpHandler`/`HttpMessageInvoker`, zero `WebClient`/`HttpWebRequest`, `nvml.dll`), and exact 5-opcode enum verification for `RazerAuditedWriteCommand` (`0x0300`, `0x0303`, `0x0712`, `0x0d01`, `0x0d02`).
- **Fail-Closed Updater Authenticity & Resilience (`ReleaseUpdateService.cs`):** Added detached ECDSA P-256 signature verification (`SHA256SUMS.txt.sig`) against `PinnedReleaseSigningPublicKeyPem` so automatic in-app install **fails closed** until offline signing is provisioned (UI opens verified GitHub Releases instead). Added Inno Setup detection (`unins000.exe`) + `BuildInnoUpdaterScript`, narrowed CDN redirects strictly to `objects.githubusercontent.com` and `release-assets.githubusercontent.com`, added `ETag` (`304 Not Modified`) caching, and added a `/releases/latest` `HEAD` redirect fallback when GitHub API rate-limits (`403`/`429`).
- **Uninstaller Escape Hatches & Restore Timeout:** Added `--timeout-seconds <N>` (default `25`) deadline timer to `PowerTray.Cli.exe restore`, added `-ForceSkipFailedRestore` to `scripts/Uninstall-PowerTray.ps1`, and added interactive **No (cancel, recommended) / Yes (abandon & warn)** plus silent `/FORCEUNINSTALL` support to `installer/PowerTray.iss`.
- **Shutdown Crash Guard & Dual-EC Arbitration:** Wrapped `App.ExitApplicationCore` in a top-level `try/catch` that logs redacted crash details and guarantees tray/mutex teardown. Updated Synapse coexistence copy accurately, added a Settings dual-writer advisory when opt-in OEM HID controls are enabled alongside Synapse, and added `FanControlCoordinator.HandleExternalAutoOverride` so Power Tray yields cleanly when fresh EC read-back confirms an external controller switched fans back to Auto.
- **Deterministic Tests & Documentation Reconciliation:** Replaced `Thread.Sleep(50)` in `TestSliceBStaleCompletionCannotOverwriteAuto` with deterministic `ManualResetEventSlim` + `TaskCreationOptions.LongRunning`, added 5 new `v1.3.0` tests (**150 total**) + 2 installer fixture tests (**11 total**), and reconciled `SECURITY.md`, `README.md`, and `docs/SAFETY_AUDIT.md` (explicit historical log banner, accurate EC write & D0-only NVML disclosures, Public Beta status, and consistent test counts).

## [1.2.4] — 2026-12-21

### Added & Improved (Live Power Breakdown, dGPU/VRAM Graphs & Compact Tray)
- **Live Consumption (`Use`) & Input (`In`) Breakdown:** Added `PowerPresentationBuilder.BuildFlowBreakdown` and displayed small secondary `Use:` and `In:` readouts alongside the untouched cumulative `+/- W` figure on both the Dashboard Power Flow card and the Tray Flyout hero card. Shows exact `Use + Charge == In` lower bounds on AC (`≥`, RAPL CPU + D0-only NVML dGPU), `<Use` when draining on AC, and exact battery discharge draw when unplugged.
- **Wake-Safe D0-Only NVML dGPU Power & Temp Telemetry:** Extended `Win32GpuMonitor` with a zero-dependency, `AllowUnsafeBlocks = false` `nvml.dll` reader (preferring `nvmlDeviceGetEnforcedPowerLimit` for mobile RTX GPUs on USB-C) strictly gated to confirmed-awake D0 NVIDIA GPUs while UI is visible. Calls `nvmlShutdown()` immediately on `SleepingD3`, hidden background polls, suspend, and dispose.
- **Live dGPU & VRAM Sparklines in Tray Flyout:** Replaced the static `dGPU Awake` tile with side-by-side clickable **dGPU** (`Usage %` area + `Power %` amber line via dual-series `SparklineChart`, live wattage, and temp) and **VRAM** (`Used / Total GB`, `% used`, area sparkline) cards, plus a compact 3-column `Display | Thermals | Fans` strip.
- **Single-Line 3-Tier Refresh Rate Row:** Added `DisplayRefreshSelector.SelectQuickRefreshRates` (prefers `60 / 120 / 240 Hz` tiers with clean fallback for non-Blade panels) and switched `DisplayHzChipsPanel` to a single-line `StackPanel` with `Auto-Hz`.
- **Cleaner Tray Hardware Card:** Removed keyboard backlight controls from the tray flyout (kept in Dashboard → Settings) and aligned `Battery cap` (`60% / 80% / 100%`) with `Logo` on one compact row.
- **CLI & Tests:** Appended live dGPU wattage/limit `%` to `PowerTray.Cli.exe status` and expanded the automated suite to **145 tests** covering power breakdown math, quick refresh-rate tiers, GPU/VRAM history recording (including D3 flatline), UI layout invariants, and NVML wake-safety shutdown paths.

## [1.2.3] — 2026-12-20

### Fixed & Improved (Smooth Hidden Scrolling)
- **Hidden Scrollbars Across All Views:** Switched `VerticalScrollBarVisibility="Hidden"` across `QuickFlyoutWindow`, `DashboardWindow` (main content + release-notes box), `CableCompareWindow` (view + report box), and `PbComboBox` dropdowns so trackpad gestures, mouse wheel, and keyboard scrolling work cleanly without visible scrollbar clutter.
- **Global Damped Scrolling (`RegisterDampedScrolling`):** Added a `PreviewMouseWheel` class handler in `App.xaml.cs` targeting only the innermost scrollable `ScrollViewer` (scales `delta * 0.22`, clamped at `±36 px/event`) to tame hypersensitive Precision Touchpad and high-resolution mouse-wheel scrolling.

## [1.2.2] — 2026-12-20

### Fixed & Improved (Live CTO/CDO Audit Batch)
- **Battery Care (`0x0792`) Read-Back Diagnostics & Poll Window:** Extended single-write confirmation polling from `8 × 250 ms` (`2 s`) to `16 × 250 ms` (`4 s`) in `Win32ThermalFanReader.TrySetBatteryChargeLimit` and logged the exact raw `0x0792` hex reply byte and parsed value on mismatch to diagnose Blade 16 BIOS `2.02` lag or EC rejection.
- **AC Trickle Deadband:** Widened the AC-attached `PowerPresentation` deadband from `±0.05 W` to `±0.2 W` (while keeping `±0.05 W` on battery) so tiny `-0.1 W` ADC jitter at steady charge no longer triggers a red `"Battery draining on AC"` alert.
- **Honest Level 1 Idle Headline:** Updated `AdaptiveGovernor` so when `Power control` is on with `Adaptive` off and no profile pinned yet, the headline explicitly states the suggested profile (`"Ready (suggested: Portable) — pick a mode or enable Adaptive."`).
- **Dashboard Typography Tokenization & Cleanup:** Replaced all leftover half-pixel and sub-11 px font sizes (`10`, `10.5`, `11.5`, `12.5`, `13.5`, `15.5`, `17`, `21`, `23`) in `DashboardWindow.xaml` with whole-pixel `PbFont*` tokens, and removed a redundant ternary in `QuickFlyoutWindow.xaml.cs`.

## [1.2.1] — 2026-12-20

### Fixed & Improved (Tray Dashboard UX Polish)
- **Dense Single-Glance Tray Dashboard (`QuickFlyoutWindow`):** Removed the buried `Change profile` and `More details` accordions so Power Flow + sparkline, CPU & Memory sparklines, 2×2 clickable glance tiles (`GPU`, `Display`, `Thermals`, `Fans`), the 5-mode `<RadioButton>` bar + `Adaptive` toggle, inline refresh-rate pills + `Auto-Hz`, expected-adapter dropdown, and `Fans & Hardware` controls (or a one-click `Enable…` shortcut straight to Settings) are all visible immediately at one glance (`456 DIP` wide).
- **Floating-Window Taskbar Anchor Fix:** Replaced `ClampToWorkArea` on `SizeChanged` with `ReanchorToTaskbar()`, detecting bottom/top/left/right taskbar edges and re-anchoring on every grow and shrink so opening/closing `Why?` or the recovery banner never leaves the tray floating mid-screen.
- **Dark-Mode Glance Tile Contrast Fix:** Added explicit `FontFamily="{StaticResource PbFont}"` and `Foreground="{DynamicResource PbTextPrimary}"` to `PbInteractiveTile` in `App.xaml` (fixing WPF's default black `Button` text bleeding onto dark tiles) plus a regression assertion.
- **Smooth Native Windows 11 Rounded Corners:** Added `DWMWA_BORDER_COLOR` (`34`) for flyout chrome in `Win32ThemeDetector`, removed the conflicting `14 px` XAML outer border against Windows 11's native `8 px` `DWMWCP_ROUND` clip, and applied chrome inside `SourceInitialized` before the first frame renders.
- **Cleaner Header & Footer:** Moved the master `Power control` toggle (`Level1Toggle`) and clickable version badge (`v1.2.1` / `↑ vX.Y.Z`) into the top header bar, tucked `Auto-Hz` onto the `Refresh rate` row, and tightened the footer to a single row (`Dashboard | Cables… | Restore…`).

## [1.2.0] — 2026-12-20

### Fixed (Audit IDs 1–7, CTO/CDO & Pre-Install Audits)
- **#1 Partial Fan Writes Left Unmonitored:** Extracted `RazerBlade16FanTransaction` (`IRazerHidExchange` test seam) verifying both Zone 1 (`>= rpm`, honoring Blade 16 EC upward adjustment) and Zone 2 (`== rpm`) setpoints via `0x0d81`, returning distinct failure kinds for mode write, mode read-back, setpoint write, setpoint read-back, timeout, disconnect, and cancellation. `SafeExecutor.SetOemFanManualRpm` persists `PendingOemFanManual` before the first HID write and immediately attempts verified Auto on any failure, exception, or post-write journal commit failure.
- **#2 Failed Emergency Auto Reset Cleared Watchdog & Reported Success:** Introduced WPF-free `FanControlCoordinator` wrapping monotonic `OemThermalWatchdog` (`≥82°C CPU`, `≥78°C GPU`, `≥10s` stale on either sensor). Routes every Auto path through one handler, keeps supervision and durable obligation until read-back confirms Auto, retries with bounded `1, 2, 4, 8, 15s` backoff (single attempt in flight, never sleeping under lock), deduplicates notifications (once on failure entry, once on confirmed resolution), and shows **Fan Auto unconfirmed · Retry**.
- **#3 Restore Could Discard Unresolved OEM Changes:** Upgraded `RecoveryJournal` to additive schema v2 with typed read outcomes (`Missing`, `Valid`, `Corrupt`, `UnsupportedSchema`, `IoError` — preserving unreadable files untouched), cross-process session-local mutex (`Local\PowerTray.Journal.<hash>`), flushed atomic writes + validated backup generation/device identity checks, legacy v1.1 migration (`HasLegacyAmbiguousPending` blocks clean completion on vague pending records), and per-resource `RestoreAllDetailed()` reconciliation. Fan safety restores first; progress saves after each resource; `CrashGuard.Reset()` and CLI exit `0` occur only when zero obligations remain and finalization succeeds.
- **#4 Uninstallers Could Delete Unrelated Files:** PowerShell installer records a versioned JSON file ownership manifest (`powertray-install-manifest.json`); uninstaller removes only manifest-owned regular files via `-LiteralPath` and deletes empty directories bottom-up while rejecting roots, system/profile dirs, overlaps, wildcards, traversal, and reparse points. Removed Inno Setup's `[UninstallDelete] filesandordirs` rule on `{app}` and switched to tracked file removal.
- **#5 Exit Could Leave Manual Fan Control Active:** `AppController.Shutdown` quiesces new manual writes and releases manual fan control independently of `Config.RestoreOnFullExit` while HID transport is still alive. Interactive Auto failures keep the tray alive via an async bounded close flow offering **Retry**, **Exit anyway with recovery pending**, or **Cancel**; forced exits leave the durable obligation for startup reconciliation.
- **#6 Custom PowerShell Installs Registered Wrong Uninstall Target:** `Install-PowerTray.ps1` now registers an explicit quoted `-InstallDir "<canonical>"` in `UninstallString`; `Uninstall-PowerTray.ps1` defaults to its own validated `$PSScriptRoot` and verifies manifest + registry `InstallLocation` agreement.
- **#7 PowerShell & Inno Uninstallers Ignored Restore Failures:** Both uninstallers now gate removal (including `-RemoveUserData`) synchronously on `PowerTray.Cli.exe restore` exit code `0`, leaving binaries, registration, manifest, recovery journal, and user data intact on missing CLI, launch failure, timeout, or nonzero exit. Removed blind `Stop-Process -Force` by name in favor of a narrow same-user graceful exit event (`Local\PowerTray.RequestExit.<user>`).
- **Dedicated Watchdog Thread, Firmware-Only Temp Gate & Bounded Shutdown (Batch 1):**
  - Added `PowerTray.ThermalWatchdog` (`ThreadPriority.Normal`) isolated from `_workLock`, reading lightweight `0x0d85` firmware temps only every `1s` during supervision (`5s` idle) with `updateFanTach: false` so tachometer values stay intact.
  - Hard-capped polling at `<= 2s` whenever `IsSupervisionActive` (even while locked/idle).
  - Added `FirmwareTempsFresh` (default `false`) to `SafeCoreContext` and `OemThermalWatchdog.AreFirmwareTempsFresh` / `GetFirmwareTempOrNull`; OS/ACPI fallback, `Estimated`, stale, and `null` CPU/GPU temperatures are all rejected for manual fan control.
  - Bounded `AppController.Shutdown()` with `Monitor.TryEnter(_workLock, ...)` (`1.25s` on `SessionEnding`, `3s` normal) and skipped native disposal if worker/watchdog threads remain alive.
  - Wrapped `AppController` background actions in `RunSafely(...)` with rate-limited redacted error logging (no silently swallowed exceptions) and capped `crash.log` at `2 MB` rotating to `crash.log.1`.
- **Missing `PbPrimaryButton` Runtime Crash Fix (Batch 2):** Defined `PbPrimaryButton` in `App.xaml` (referenced as `StaticResource` by Flyout, Dashboard, Restore Preview, and Cable Compare windows) and added an automated test validating every `StaticResource` reference across all XAML windows.
- **Concurrency, Shutdown Re-Entry & UI Accuracy Fixes (Pre-Install Audits):**
  - Fixed AB-BA lock-order inversion in `RecoveryJournal` (`ReadDetailed`, `TryClear`, `TrySaveInternal`, `CanWrite`) so the cross-process OS mutex is always acquired **outside** `lock (_lock)`.
  - Added `_shutdownInFlight` and `_activeShutdownTask` so Retry/Exit Anyway cannot spawn overlapping `Shutdown()` calls behind a hung HID call; added `ResumeAfterCancelledShutdown()` so cancelling exit leaves `RecoveryPending` active without permanently locking OEM presets.
  - Fixed `DashBtnFanAuto`, manual fan buttons, and `BtnDashApplyFanRpm` gating during `RecoveryPending`, external EC Manual mode badge & `Auto` chip highlight on both Flyout and Dashboard, Escape resetting `BtnChangeProfile.Content`, deferred `MouseLeftButtonUp` on Battery Care/Backlight sliders, mutex `busBusy` handling in `Win32ThermalFanReader`, `UpdateCachedJournal(ReadDetailed())` sync, zero-flash mixed-DPI flyout positioning, and honest `"Adaptive (enables Power control)"` tray menu label.

### Changed & Added
- **Windows 11 Accent Default, WCAG Contrast & Accessibility (Batch 2):**
  - Added `ContrastMath.EnsureAccessibleAccentPair` (`>= 4.5:1` across arbitrary Windows accent colors). `UseWindowsAccentColor` now defaults to `true`.
  - Raised light/dark text, muted, semantic, and sidebar icon badge contrast (`PbThermalBadgeFg`, `PbSuccessBadgeFg`, darkened Indigo/Teal/Gray badges) to `>= 4.5:1`.
  - Added high-contrast `PbFocusVisual`, `>= 24 px` target minimums, whole-pixel typography/radius/padding tokens, `AutomationProperties.Name` across controls, an accessible `<RadioButton>` 5-mode selector with in-place disabled hint, live watchdog status badges, and honest copy (removed hardcoded `"RTX 4080"` / `"330W"` / `"Quiet"` fixed-RPM wording and softened crash dialog text).
- **Unified Power Interpretation (`PowerPresentation`) & Guided A/B/A Cable Comparison (`CableCompareWindow`):** Explicit EC `0x078c` whitelist (`unknown` for unmapped/empty codes), `Oem330W` hint cannot override fresh limited USB-C or unknown EC evidence, `ConnectionGeneration` + `15s` background refresh, sustained mismatch tracker (`≥15s` & `≥3` samples), `"Direction uncertain"` / `"At charge limit"` / `"No net change"` states, `"Why this reading?"` drawer, and redacted A/B/A export.
- **Shared `TrayViewState` & Compact Control Center Flyout:** Rebuilt `QuickFlyoutWindow` (`404 DIP`, separate source vs. battery rows, sticky recovery banner, collapsible **More details**, preview-then-**Apply** fan slider, DPI-safe negative-coordinate placement, innermost-first `Escape`).
- **CI & Release Hardening:** Added `scripts/Test-StaticSafety.ps1` scanning all `*.csproj`, `*.props`, and `*.targets` (catches `Directory.Packages.props` bypasses), pinned GitHub Actions to full commit SHAs, added `-p:ContinuousIntegrationBuild=true`, added `actions/attest-build-provenance`, and removed the unpinned `choco install innosetup` fallback.
- **Visible Version Badges & In-App GitHub Releases Updater:** Added clickable `v1.2.0` version badges on the Quick Flyout footer and Dashboard sidebar plus a Settings updater (`ReleaseUpdateService`) with an opt-in auto-check toggle (off by default, max once every 6 hours when opening panel or Settings), strict HTTPS repo/redirect allowlists, `SHA256SUMS.txt` digest verification, zip-slip checks, safety gating against manual fan/recovery obligations, and automatic backup/rollback on restart.
- **Automated Tests:** Expanded to **141 portable unit/fault-injection/contrast/XAML/updater tests** + **9 disposable PowerShell installer fixture tests**.

### Known Limitations
- **Unsigned installer & releases:** Windows Defender SmartScreen may show a warning on first launch until Authenticode signing is added. In-app updater SHA-256 verification protects against corrupted or wrong-asset downloads, not against a compromised GitHub release account.
- **Runtime target:** CI/release builds currently target `.NET 8` (EOL November 10, 2026) and local builds default to `.NET 6`; migration to `.NET 10` LTS is tracked for a follow-up update.
- **No out-of-process watchdog / Win32 HID timeout:** Synchronous `HidD_SetFeature`/`GetFeature` calls have no OS timeout, and a hard kill or hung driver call won't revert manual fans until next launch/reboot.
- **Hardware validation & upgrade note:** Automated tests are simulated/unit checks; visual UI inspection and live Blade 16 (`0x029F`) verification should be completed interactively. Exit `v1.1.0` from the system tray before upgrading, and do **not** downgrade to `v1.1.0` while a v2 recovery journal has pending obligations (run `PowerTray.Cli.exe restore` exit `0` first).

## [1.1.0] — 2026-12-20

### Fixed
- **Settings `Start with Windows` Registry Sync:** `AppController()` now reads the actual `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\PowerTray` entry on startup so the Settings toggle matches what Inno Setup configured during installation.
- **Duplicate `[STARTUP]` Log Lines:** Removed 4 stray duplicate startup log calls in `RefreshInventoryLocked`, `SetAccessLevel`, `SetAllowRegistryGpuPrefs`, and `SetEnableReadOnlyEcSensors` — only the true startup constructor event logs `STARTUP`.

### Changed
- **Apple macOS Sequoia HIG UI Redesign (A-to-Z):**
  - Rebuilt `ThemeManager.cs`, `App.xaml`, `SparklineChart.cs`, and `TrayMenuRenderer.cs` using authentic macOS Sequoia Light/Dark semantic palettes (elevated opaque surfaces keeping WPF `RenderMode.SoftwareOnly` so sleeping discrete GPUs never wake), Apple System Blue (`#0A84FF` / `#007AFF`) default with an optional **Match Windows Accent Color** toggle in Settings, capsule toggle switches, segmented pill selectors, sleek macOS sliders, and minimal Apple Activity Monitor sparklines.
  - Redesigned `QuickFlyoutWindow` into a **macOS Control Center** popover (`438 px`, dynamic scroll clamping) with inline clickable display Hz pills, clickable GPU/Thermals/Fans Control Center tiles, expandable Fan Speed + Battery Care + Keyboard Backlight/Logo drawer, recessed segmented Mode bar, and inline **Auto-Hz** toggle.
  - Redesigned `DashboardWindow` into **macOS System Settings** (`236 px` sidebar with 22×22 rounded-square Apple-tinted icon badges, full accent selection highlight, bold display headers, and grouped inset preference cards).

### Added
- **Opt-In Audited Razer Blade 16 (`0x029F`) Standard-User USB HID Controls (`AllowAuditedOemHidControls`, OFF by default):**
  - **Bounded Fan Speed Control (`0x0d02` + `0x0d01` + `0x0d81` Zone 2 read-back):** `Auto (OEM)` plus bounded manual `2,000–5,000 RPM` in `100 RPM` steps (uses `Balanced + Manual`, never `Custom` which floors at `3,800 RPM`, rejects `0` or out-of-range values before wire).
  - **Mandatory `OemThermalWatchdog` Safety Auto-Revert:** Forces fans back to OEM `Auto` whenever `CPU ≥ 82 °C`, `GPU ≥ 78 °C`, EC sensors are disabled, temp telemetry is unavailable for `≥ 10s`, on Sleep/Resume, on **Restore Defaults**, or on clean exit (`RestoreOnFullExit`). Performs lightweight `0x0d85` temp checks even when minimized while manual fan mode is active.
  - **Battery Care Charge Limit (`0x0712` / `0x0792`):** Firmware charge cap `50–99%` or `100%` (Off) with `50 ms` false-off double-read filter and single-write confirmation polling.
  - **Keyboard Backlight (`0x0303` / `0x0383`) & Lid Logo (`0x0300` / `0x0380`):** Normal-mode brightness (`0–100%`, keeping native Fn keys intact) and exterior lid logo toggle.
  - **Safe OEM Chassis Presets (`0x0d02` + Auto fans):** `Silent`, `Balanced`, and `Performance` (full-power AC only; excludes `Custom`, `Hyperboost`, and `Overclock`).
  - Explicitly refuses `0x0004` (Driver mode), `0x0d07` (boost/overclock), `0x070f` (PMC bitfield), WinRing0/PawnIO kernel drivers, and BIOS/voltage writes.
- **8 New Automated Unit Tests (93 Total):** Covers audited write allowlists/bounds, Battery Care round-trip, backlight/logo/setpoint parsing, `SafeCore` opt-in/thermal/AC guards, `OemThermalWatchdog` auto-revert rules, lossless `SafeExecutor` OEM rollback, emergency Auto revert without opt-in, and `v1.1.0` config defaults.

## [1.0.0] — 2026-12-20 (Initial Public Open-Source Release)

### Added
- **Native Windows 11 Tray App & 7-Tab Analytics Dashboard (`PowerTray.exe`)**: Live Windows Light/Dark theme and Accent Color sync, compact G-Helper-style Quick Flyout, Task-Manager-style live `SparklineChart`s (Power Flow, Battery %, CPU %/GHz, CPU Package Watts, RAM, CPU/GPU Temps, Dual Fan RPM).
- **Safe Level 1 Power Control (`SafeCore` + `SafeExecutor` + `RecoveryJournal` + `CrashGuard`)**: 5 uncapped-clock operating profiles (`Eco`, `Portable`, `Balanced`, `Compute`, `Performance`) using a separate duplicated `"Power Tray"` Windows scheme (`PERFEPP`, `PERFEPP1`, `PERFBOOSTMODE`, `PERFBOOSTPOL`, `PCIE_ASPM`, `PROCTHROTTLEMAX = 100%`) with AC vs. DC policy separation and lossless rollback.
- **Adaptive Governor & USB-C Drain Protection**: Deterministic power-source classification, asymmetric-hysteresis AC drain throttling, dwell-time anti-flapping, and active local AI workload detection (including modern Ollama v0.5+ active runners while ignoring idle background servers).
- **Wake-Safe Discrete GPU Monitor & Exact VRAM-Holder Detection**: Zero-NVML, zero-D3D PnP `CM_POWER_DATA` sleep detection (`RenderMode.SoftwareOnly`), plus D0-only WDDM/PDH live GPU utilization %, Dedicated VRAM usage, and active process attribution (automatically closes PDH handles when dGPU sleeps in D3).
- **Per-App Graphics Preferences & One-Click *"Optimize Everyday Apps (iGPU)"***: Auto-detects everyday browsers, editors, chat apps, and tray helpers; reversible HKCU preferences preserving extra Windows flags (`AutoHDREnable`); leaves local AI/3D apps and games untouched.
- **Standard-User Live CPU Wattage (RAPL)**: Reads Windows 11 `\Energy Meter(RAPL_Package0_PKG / PP0 / PP1)\Power` counters with zero kernel drivers and computes verified minimum charger draw (`≥ CPU + Battery Charge W`).
- **Auto-Switch & Auto-Restore Display Refresh Rate**: `CDS_TEST`-validated refresh rate switching that drops to `60 Hz` in `Eco`/`Portable` and automatically restores your high refresh rate in `Balanced`/`Compute`/`Performance`.
- **Read-Only Hardware Thermals & Fans**: Audited read-only Razer Blade 16 (`0x029F`) HID `GET` (`0x8x`) sensor telemetry (temperatures, dual fan RPMs, OEM fan/perf mode, EC charger wattage) with universal Windows ACPI Thermal Zone fallback.
- **ACPI Battery Sign-Inversion Protection (`BatteryRateSignResolver`)**: Corrects firmware quirks where limited USB-C adapters report positive unsigned `mW` while draining by cross-checking `SystemBatteryState.Discharging` and physical `mWh` capacity trends.
- **Background Performance & S0ix Resilience**: Off-UI-thread serialized telemetry worker, 15s idle/screen-lock throttling, `CreateToolhelp32Snapshot` zero-handle process snapshots, cached static GPU/battery metadata, memoized tray icon, visible-tab-only dashboard refresh, batched chart geometries, working-set trim on hide, clean HID suspend/resume, and `750 ms` USB-C event debounce.
- **Production Polish & Distribution**: Single-instance bring-to-front (`EventWaitHandle`), dynamic right-click tray menu with checkmarks & live status, rolling redacted `2 MB` diagnostic event log (`logs/powertray.log`) + *Open Logs Folder*, CLI tool (`PowerTray.Cli.exe`), native Inno Setup `.exe` installer (`installer/PowerTray.iss`), standard-user PowerShell installer/uninstaller with Windows Installed Apps registration, GitHub Actions CI + automated Release workflow, and **85 automated tests**.
