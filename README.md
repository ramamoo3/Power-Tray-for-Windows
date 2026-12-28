<div align="center">
  <img src="assets/branding/powertray-icon-128.png" alt="Power Tray for Windows Logo" width="84" height="84" />
  <h1>Power Tray for Razer Blade</h1>
  <p><strong>Performance without waste.</strong><br/>
  A Windows 11 power manager and live hardware monitor built around the Razer Blade 16 (2023).<br/>
  An independent community project, unaffiliated with Razer.</p>

  <p>
    <a href="https://github.com/ramamoo3/Power-Tray-for-Windows/releases"><img src="https://img.shields.io/github/v/release/ramamoo3/Power-Tray-for-Windows?style=flat-square&color=44D62C" alt="Latest Release" /></a>
    <a href="https://github.com/ramamoo3/Power-Tray-for-Windows/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/ramamoo3/Power-Tray-for-Windows/ci.yml?style=flat-square&label=CI" alt="CI Status" /></a>
    <img src="https://img.shields.io/badge/Tests-243%20Passed-brightgreen?style=flat-square" alt="243 Tests Passed" />
    <img src="https://img.shields.io/badge/Runtime-.NET%2010%20LTS-512BD4?style=flat-square" alt=".NET 10 LTS" />
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-blue?style=flat-square" alt="Apache 2.0 License" /></a>
    <img src="https://img.shields.io/badge/Windows-11%20x64-0078D4?style=flat-square" alt="Windows 11 x64" />
    <img src="https://img.shields.io/badge/NuGet%20Dependencies-0-success?style=flat-square" alt="Zero Dependencies" />
    <img src="https://img.shields.io/badge/Admin%20Required-No%20(Standard%20User)-brightgreen?style=flat-square" alt="Standard User" />
  </p>

**v1.6.8 · Full 46-finding audit remediation: foreign-fan quarantine, CCD display path binding, durable readiness updater, O(1) batched GPU prefs & 4-job release CI**

Plugged in but losing battery? Open **Dashboard → Battery** to see the adapter class, recent net battery flow and change in stored energy. Expand **Connection and recovery history** to see when a dip stopped or charging resumed — now immune to 80% charge-cap fuel-gauge jitter and transient EC read blinks, with expanded dual-port recovery guidance.

The redesigned tray puts net battery flow, CPU, memory, GPU and VRAM history beside your power and cooling controls, with continuous G3 corners, original High-Contrast-aware branding, and full keyboard focus support. Select a graph to open its dashboard page.

Adaptive selects Eco on 60 W USB-C and Portable on 100 W USB-C. Portable starts at 35% boost, reduces boost during sustained battery loss and restores it gradually. Confirmed full OEM power unlocks Performance. Existing Compute pins migrate to Performance.

[Download Windows installer](https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.8/PowerTray-Setup-1.6.8-x64.exe) · [Portable ZIP](https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.8/PowerTray-1.6.8-portable-win-x64.zip) · [Installation guide](#installation-guide) · [Release notes](CHANGELOG.md)

Power Tray can now adjust both fans using separate CPU and GPU curves. The higher cooling request wins. [Set up dynamic cooling](#dynamic-fan-curves) on a Blade 16 with PID `0x029F`. Other models can use Windows power management and available sensors.
> **Upgrading?** Return the fans to OEM Auto and exit the old version before installing. Battery charge limits and lighting controls are disabled in this release. Check any previous overrides in the manufacturer's utility. Keep manual and dynamic cooling sessions attended. [Read the recovery limits](SECURITY.md).

</div>

<img src="assets/screenshots/tray-control-center.png" width="320" alt="Portable profile on USB-C" /> <img src="assets/screenshots/dashboard-analytics.png" width="580" alt="Analytics with a sidebar notification" />

*Power Tray 1.6.8 with sample readings.*

---

## Why Power Tray for Windows?

High-performance Windows laptops (gaming laptops and mobile workstations with HX-series CPUs and RTX discrete GPUs) often behave like plugged-in desktops even when you are simply browsing 80 Chrome tabs, using coding agents, chatting, or listening to music:

- Aggressive OEM defaults spike CPU boost constantly, heat up your lap, and spin fans loudly during light web work.
- Background tray utilities quietly hold a few megabytes of VRAM on your discrete GPU, preventing NVIDIA Optimus / AMD Switchable Graphics from letting the dGPU enter `D3` sleep.
- Plugging into a portable **60W–100W USB-C Power Delivery charger** can result in unexpected battery drain unless power policies, boost aggressiveness, display refresh rate, and per-app GPU routing are coordinated cleanly.
- Traditional OEM control suites consume hundreds of megabytes of background RAM, require cloud accounts, and lock you into opaque presets.

**Power Tray for Windows** bridges the gap between workstation hardware and cool, quiet everyday portability — **without ever touching voltages, overclocking, undervolting, BIOS/EC firmware flashing, or installing risky kernel drivers**.

> **Hardware Verification Scope.** Self-contained packages include **.NET 10 LTS** (supported through November 2028). Optional Razer cooling and fan-curve tests cover the [Blade 16 reference device](docs/HARDWARE_REPORT.md#dynamic-fan-curve-tests); see the [hardware checklist](docs/SAFETY_CHECKLIST.md) for additional scenarios. Windows power management and read-only telemetry run on any Windows 11 x64 laptop.

- **Display.** The tray uses a black background and color-coded controls. The larger dashboard supports the Windows accent color.
- **Standard user.** Monitoring is the default. Windows power settings and Razer cooling require separate opt-ins.
- **Zero Cloud, Zero Telemetry, Zero Third-Party Packages:** `0` external NuGet dependencies, `AllowUnsafeBlocks = false`, `TreatWarningsAsErrors = true`, and zero background network calls by default (only the opt-in GitHub Releases update checker makes outbound HTTPS requests, verifying a pinned ECDSA P-256 signature on `SHA256SUMS.txt.sig` before installing any update).

---

## Table of Contents

- [Screenshots & Visual Tour](#screenshots--visual-tour)
- [Key Features Built (v1.6.8)](#key-features-built-v168)
  - [Dynamic fan curves](#dynamic-fan-curves)
- [Hardware Safety & Privilege Model](#hardware-safety--privilege-model)
- [System Architecture](#system-architecture)
- [Installation Guide](#installation-guide)
- [Upgrading & Version Control](#upgrading--version-control)
- [Uninstalling & Emergency Restore](#uninstalling--emergency-restore)
- [Operating Profiles & Adaptive Governor](#operating-profiles--adaptive-governor)
- [Command-Line Interface (`PowerTray.Cli.exe`)](#command-line-interface-powertraycliexe)
- [Hardware Compatibility Matrix](#hardware-compatibility-matrix)
- [Building & Testing From Source](#building--testing-from-source)
- [What We've Built vs. Public Roadmap](#what-weve-built-vs-public-roadmap)
- [Contributing & Security](#contributing--security)
- [License & Acknowledgments](#license--acknowledgments)

---

## Screenshots & Visual Tour

These screenshots use simulated readings in the compiled Windows app. The Performance example illustrates a discharge warning. Select a screenshot for full resolution.

| Eco | Portable | Balanced | Performance |
| --- | --- | --- | --- |
| ![Eco](assets/screenshots/tray-eco.png) | ![Portable](assets/screenshots/tray-control-center.png) | ![Balanced](assets/screenshots/tray-balanced.png) | ![Performance](assets/screenshots/tray-performance.png) |

[Expanded power details](assets/screenshots/tray-control-center-expanded.png) · [Dynamic cooling](assets/screenshots/tray-dynamic.png) · [Analytics](assets/screenshots/dashboard-analytics.png) · [Processes](assets/screenshots/dashboard-processes.png)

### Reading a USB-C reconnect

![Battery dashboard showing the 100 W adapter class and recovery after a brief drop](assets/screenshots/dashboard-battery.png)

- **Capacity flat** means the battery stopped losing energy. **Gaining charge** means stored energy increased. Neither reading tells you the wattage at the USB-C port.
- A **possible low-input latch** warning means substantial loss continued with boost disabled and a low sampled CPU and discrete GPU load. Try the other USB-C port with the same cable and charger, then compare the trends. Power Tray never resets the port.
- [Read the Blade 16 two-port test](docs/HARDWARE_REPORT.md#adaptive-usb-c-power). These screenshots use sample data.

Status messages sit in the sidebar so they stay visible while you scroll. The **Processes** tab adds per-process CPU, memory, I/O, and live D0-only dGPU VRAM holder tracking with sparklines and Compact/All column modes.

## Key Features Built (v1.6.8)

### 1. Compact Single-Glance System-Tray Dashboard
- Open the tray for Windows power, battery, display and available system telemetry.
- Choose a profile or enable Adaptive. Use **Why?** for power details, **Dashboard** for full graphs, or **Settings** for sensor and cooling options.

### 2. Analytics & Process Monitoring Dashboard
Use the sidebar to switch between Analytics, Processes, Thermals & Fans, Power & Modes, GPU & Apps, Battery, Diagnostics and Settings.
- **Live Processes Tab (Read-Only, Standard User):** Tracks per-process CPU share, private/resident memory, I/O read/write rates, thread/handle counts, and live D0-only **dGPU VRAM holder badges** with 60-sample sparklines, debounced name/PID filtering, resizable columns, and a Compact (9-column) / All (22-column) toggle. Sampling pauses automatically when the tab or window is hidden.
- **Live Signed Power Flow Chart:** Green (`▲ +W`) when positively charging, red (`▼ -W`) when discharging, neutral (`● 0.0 W`) when full or held at a charge cap — rendered via custom zero-GPU `DrawingContext` batched geometries (`SparklineChart`).
- **Live Battery Percentage Trend (`0–100%`):** Tracks session battery delta (`Start% → Now%`) alongside estimated remaining runtime and battery health estimates.
- **CPU power and battery flow.** Windows Energy Meter and battery readings provide a partial estimate. Power Tray can adapt Windows power policies to the detected supply. It does not measure wall input, set charging current or negotiate USB-C power.
- **Live CPU % / Effective GHz & Physical RAM Graphs:** Combines `GetSystemTimes`, `CallNtPowerInformation(ProcessorInformation)`, Task Manager's PDH `% Processor Performance` counter, and `GlobalMemoryStatusEx`.

### 3. Discrete GPU monitoring
- **Background monitoring.** Power Tray uses Windows device power information and software rendering. Live GPU counters are skipped when hidden except during brief D0-only corroboration when actively investigating a real 100 W USB-C pack loss. Background AI work can go undetected when counters are skipped.
- **D0-Only Live GPU % + Power % + Dedicated VRAM + Culprit Processes:** **Strictly only** when `CM_POWER_DATA` confirms your discrete GPU is already awake in `D0` (and UI is visible for NVML), Power Tray maps the adapter LUID via native WDDM `D3DKMTEnumAdapters2`, queries LUID-scoped DxgKrnl PDH counters, and reads D0-only `nvml.dll` power/enforced-limit/temperature to show:
  - Live GPU utilization % (Task Manager engine-max formula), wattage, enforced power limit %, and GPU temp
  - Dedicated VRAM used / total (e.g., `4 MB / 11.7 GB`)
- Processes with reported GPU memory allocations. Allocated memory alone cannot establish the cause of a wake event.
  - The instant the dGPU enters `Sleeping (D3)` (or UI hides / suspends), all GPU PDH and NVML handles are closed (`nvmlShutdown()`) immediately.
- **Per-App Graphics Preferences + One-Click *"Optimize Everyday Apps (iGPU)"*:** Only on explicit user request, detects everyday Win32 apps (`Chrome`, `Edge`, `Brave`, `Firefox`, `Spotify`, `VS Code`, `Cursor`, `Antigravity`, `Discord`, `Slack`, `Notion`, `Obsidian`, `Logitech G HUB Tray`) while keeping local AI & 3D apps (`Ollama`, `LM Studio`, `Whisper Windows`, `Blender`, `Fusion 360`, games) untouched. Every HKCU registry change preserves extra Windows flags (e.g., `AutoHDREnable=0;`) and is recorded for rollback via **Restore changes…**.

### 4. Uncapped-Clock Power Control & Smart Display Refresh Switching
- **Zero Frequency Capping:** Every profile keeps `PROCTHROTTLEMAX = 100%` so your laptop never artificially caps peak CPU speed. Efficiency comes from tuning Windows' native Intel/AMD **Energy Performance Preference (`PERFEPP` & Hybrid P-core `PERFEPP1`)**, **Boost Mode (`PERFBOOSTMODE`)**, **Boost Policy (`PERFBOOSTPOL`)**, and **PCIe ASPM**.
- **AC vs. DC Policy Separation:** `Performance` **never** writes aggressive settings into the Battery (DC) slot (DC always retains `Eco`), and `Balanced` on AC keeps `Portable` in the DC slot so unplugging stays cool immediately.
- **Auto-Switch & Auto-Restore Refresh Rate:** Opt-in display switching (`EnumDisplaySettingsEx` + `CDS_TEST` pre-validation) drops to `60 Hz` in `Eco`/`Portable` and **automatically restores your preferred high refresh rate (e.g. `240 Hz`)** when switching back to `Balanced` or `Performance`.

### 5. Razer cooling

1. Turn on **Read Razer EC sensors** in Settings. Thermals & Fans displays CPU and GPU temperatures and the actual tachometer reading from each fan. Windows thermal zones cannot authorize a manual request.
2. For manual targets and presets, turn on **Power Control** and **Enable Razer cooling**. The latter enables EC readings too. Old broad HID permission does not enable fan writes.
3. In **Thermals & Fans**, select **Auto** to use Razer’s built-in curves, or choose a fixed target from 2,000 through 5,000 RPM in steps of 100 and click **Apply**. The target is shared by both fans. Measured RPM may differ. Silent, Balanced and Performance use Auto. Performance additionally requires live full-power AC confirmation.
4. The software watchdog requests Auto when either temperature reaches the app threshold (82°C CPU or 78°C GPU), when a temperature goes stale for 10 seconds, and when controls are disabled. Session lock, suspend and normal exit also trigger release. Auto requires separate confirmation from both zones. If unconfirmed, supervision and retry continue while running. Confirm Auto before leaving the device. A crash or stuck driver can prevent release.

#### Dynamic fan curves

In **Thermals & Fans**, edit the five CPU and five GPU points under **Dynamic fan curves**. Temperatures must increase from left to right on the graph (top to bottom in the table). Use whole degrees below the release thresholds. RPM must stay level or increase in 100 RPM steps from 2,000 to 5,000. **Reset points** previews the defaults. **Save & start curves** saves both tables and starts an attended session. The settings persist, but control must be started again after leaving the mode or restarting the app.

| Sensor | Point 1 | Point 2 | Point 3 | Point 4 | Point 5 |
|---|---|---|---|---|---|
| CPU | 40°C · 2,000 | 55°C · 2,400 | 65°C · 3,100 | 73°C · 4,000 | 80°C · 5,000 |
| GPU | 35°C · 2,000 | 50°C · 2,400 | 60°C · 3,100 | 69°C · 4,000 | 76°C · 5,000 |

Power Tray interpolates each temperature independently, holds the nearest endpoint outside the configured range and rounds upward to a supported speed. Both fans receive the higher request. With the defaults, 65°C CPU requests 3,100 RPM and 69°C GPU requests 4,000 RPM, so both fans target 4,000 RPM. Actual tachometer readings may differ.

The controller polls while the tray is hidden. It changes speed at most once per two seconds. Higher demand can raise the target at the next eligible poll. Lower demand must persist for six seconds, then the target falls by at most 300 RPM per update. Choosing a fixed target replaces dynamic control. **Return to Razer Auto** stops the session. Choosing a stock preset also uses the OEM curves.

The independent watchdog remains active. A missing curve input, loss of verified manual control, conflicting controller, failed update or six seconds without a curve evaluation triggers a return to Auto. If both zones already confirm an external Auto selection, Power Tray yields. Check the recovery status if Auto cannot be confirmed. These are software safeguards. The default points have not been calibrated on a physical laptop. No firmware flashing, overclocking or undervolting is involved.

- **ACPI Battery Sign-Inversion Protection (`BatteryRateSignResolver`):** Catches firmware quirks (such as Razer Blade 16 on 60W USB-C reporting positive unsigned `mW` while draining) by combining `IsOnAcPower`, `SystemBatteryState.Discharging`, and a rolling 90-second physical `RemainingCapacity (mWh)` trend (`±2 mWh` over `≥ 3s`).

### 6. Ultra-Low Background Footprint & Sleep/Resume Resilience
- The background worker reduces polling while idle and normally skips live GPU counters when hidden. Only while actively investigating real battery loss on a reported 100 W USB-C connection can Adaptive briefly sample CPU package power and an already awake GPU (stopping immediately on recovery). On ambiguous multi-GPU systems the app skips live sampling rather than accessing an unidentified device. An AI server alone does not establish GPU activity.

---

## Hardware Safety & Privilege Model

Power Tray enforces a strict, compile-time and runtime access hierarchy:

| Access Tier | Status in v1.6.8 | Scope |
|---|---|---|
| **Level 0 — Read-Only Monitoring** | **Default on first launch** | Hardware discovery, battery, RAPL CPU power, wake-safe dGPU state/VRAM, read-only EC/ACPI sensors, conflict detection, redacted diagnostics. **Writes zero Windows settings.** |
| **Level 1 — Windows Safe Control** | **Explicit user opt-in** | Separate duplicated `"Power Tray"` Windows power scheme (`PERFEPP`/`PERFEPP1`/`PERFBOOSTMODE`/`PERFBOOSTPOL`/`PCIE_ASPM`) or Balanced+Overlay, `CDS_TEST`-validated refresh rate, opt-in HKCU per-app GPU preferences. |
| **Razer cooling** | Opt-in | Standard-user HID on the supported Blade 16 only. Fan mode, bounded fixed or dynamic targets and stock presets. |
| **Level 2 Enum (`Level2OemReservedDisabled`)** | **Disabled & Clamped** | Config-level enum remains clamped to Level 0; unverified hardware writes are impossible. |
| **Level 3 — Direct Hardware / Risky Ops** | **Permanently Non-Existent** | **NEVER implemented:** raw MSRs, voltage control, undervolting, overclocking, BIOS/EC flashing, `0x0004` Driver mode, `0x0d07` boost/OC, WinRing0/PawnIO kernel drivers, Device Manager GPU disabling, manual `0 RPM` fan stop, thermal protection disabling. |

### Defense-in-Depth Safeguards
1. **`SafeCore` Default-Deny Validation Gate:** Sits between the UI/Governor and every Windows backend. Blocks writes if Access Level ≠ Level 1, hardware/BIOS fingerprint changed, `RecoveryJournal` is unwritable, telemetry is stale, a conflicting active power controller (`ThrottleStop`, `Intel XTU UI`, `G-Helper`, `razer-ctl`) is running, or a high-power profile is requested on battery/limited USB-C.
2. **Recovery journal.** Records original Windows settings before applying changes. Recovery can be deferred when the target changes or verification is unavailable.
3. **`CrashGuard` Anti-Bootloop Protection:** After 3 consecutive unclean exits, Power Tray automatically drops to **Level 0 Read-Only Monitoring** so it can never repeatedly apply a faulty policy.
4. **Ownership.** Mutating CLI commands require an exclusive tray session. Use `restore --stop-tray` to request a graceful shutdown before restoring.
5. **Privacy-Redacted Rolling Logs:** Operational lifecycle logs (`%LOCALAPPDATA%\PowerTray\logs\powertray.log`, capped at `2 MB` + `.1` archive) and JSON diagnostic exports automatically strip your Windows username, hostname, and profile paths.

---

## System Architecture

```mermaid
flowchart TD
    UI["Presentation Layer<br/>PowerTray.App (WPF SoftwareOnly + Win32 Tray)<br/>QuickFlyout • 8-Tab Dashboard • CLI (PowerTray.Cli)"]
    CTRL["Application Control<br/>AppController (Single Background Worker • 5s AC Plug-In Settle / 750ms Debounce • S0ix)"]
    GOV["Policy & Governor Layer<br/>PowerTray.Governor (AdaptiveGovernor • DrainMonitor • Hysteresis)"]
    SAFE["Safety & Transactional Layer<br/>PowerTray.Safety (SafeCore Default-Deny • SafeExecutor • RecoveryJournal • CrashGuard)"]
    PLAT["Platform Abstractions<br/>PowerTray.Platform (Interfaces + In-Memory Mocks for 243 Unit Tests)"]
    WIN["Windows User-Mode Backends (PowerTray.Windows)<br/>powrprof • ChangeDisplaySettingsEx • BatteryIOCTL • PDH RAPL/GPU<br/>CM_POWER_DATA + D3DKMT • CreateToolhelp32Snapshot"]

    UI --> CTRL
    CTRL --> GOV
    CTRL --> SAFE
    GOV --> SAFE
    SAFE --> PLAT
    PLAT --> WIN
```

### Solution Structure

| Project / Directory | Responsibility |
|---|---|
| [`src/PowerTray.Core`](src/PowerTray.Core) | Domain models, `WindowsPercent`, 4 uncapped-clock `ProfileCatalog` policies, `BatteryRateSignResolver`, `GpuActivityClassifier`, read-only `RazerEcProtocol` (5-opcode `0x8x` GET allowlist), `AppConfig`, `DiagnosticLogger`, `DiagnosticsRedactor`, `TelemetryHistoryBuffer`. |
| [`src/PowerTray.Platform`](src/PowerTray.Platform) | Hardware/OS abstraction interfaces (`IPowerBackend`, `IDisplayBackend`, `IBatteryReader`, `IGpuMonitor`, `IThermalFanReader`, etc.) and deterministic in-memory mocks for hardware-free testing. |
| [`src/PowerTray.Safety`](src/PowerTray.Safety) | Independent default-deny `SafeCore`, transactional `SafeExecutor`, atomic `RecoveryJournal`, `CrashGuard`, and `FingerprintCache`. |
| [`src/PowerTray.Governor`](src/PowerTray.Governor) | Deterministic `AdaptiveGovernor` and asymmetric-hysteresis `DrainMonitor` (moving-average AC drain detection, workload hysteresis, dwell-time anti-flapping). |
| [`src/PowerTray.Windows`](src/PowerTray.Windows) | Documented standard-user Win32 P/Invoke backends (`powrprof.dll`, `user32.dll`, `setupapi.dll`, `cfgmgr32.dll`, `gdi32.dll`, `pdh.dll`, `kernel32.dll`). |
| [`src/PowerTray.App`](src/PowerTray.App) | Native Windows 11 WPF (`RenderMode.SoftwareOnly`) Quick Flyout, 8-tab Analytics & Processes Dashboard, custom `SparklineChart` / `InstrumentChart`, live Windows theme sync, and system tray host. |
| [`src/PowerTray.Cli`](src/PowerTray.Cli) | Scriptable CLI (`PowerTray.Cli.exe`) sharing the exact same `SafeCore` and `SafeExecutor` pipeline. |
| [`tests/PowerTray.Tests`](tests/PowerTray.Tests) | Zero-dependency automated test runner executing **243 unit, invariant, 2,000-case fuzz, rollback, protocol, watchdog, updater, process-analytics, and simulation tests**. |
| [`installer/PowerTray.iss`](installer/PowerTray.iss) | Native Inno Setup 6 standard-user Windows installer script (`PrivilegesRequired=lowest`) with restore-first uninstaller. |
| [`scripts/`](scripts) | Standard-user PowerShell installer ([`Install-PowerTray.ps1`](scripts/Install-PowerTray.ps1)) and restore-first uninstaller ([`Uninstall-PowerTray.ps1`](scripts/Uninstall-PowerTray.ps1)). |

---

## Installation Guide

The Windows x64 packages include the .NET runtime and install for the current user. Windows 11 x64 is the reference platform. Razer fan control is optional and limited to the supported Blade 16.

**Before a manual upgrade**, select **Return to Razer Auto**, confirm both zones are on Auto and exit the tray app. Resolve pending recovery warnings first. Check old battery or lighting overrides using the manufacturer's software.

After upgrading, open **Dashboard** and confirm **v1.6.8** in the sidebar. Check the selected profile in **Power & Modes**. On USB-C, open **Battery**, wait at least a minute, then expand **Connection and recovery history**. With diagnostic logging enabled, recent entries from the local log (including rotated `.1` archives) are available after a restart. If you use dynamic cooling, confirm both sensors are reporting before restarting your curves.

### Option 1 — Native Windows Installer (Recommended for Everyone)
1. Open [the v1.6.8 release](https://github.com/ramamoo3/Power-Tray-for-Windows/releases/tag/v1.6.8).
2. Download `PowerTray-Setup-1.6.8-x64.exe` and `SHA256SUMS.txt` from **Assets**.
3. In PowerShell, compare the hash to the installer entry in `SHA256SUMS.txt`. If you have GitHub CLI, also verify the build attestation.
   ```powershell
   Get-FileHash .\PowerTray-Setup-1.6.8-x64.exe -Algorithm SHA256
   gh attestation verify .\PowerTray-Setup-1.6.8-x64.exe --repo ramamoo3/Power-Tray-for-Windows
   ```
4. Run **`PowerTray-Setup-1.6.8-x64.exe`**. The wizard offers the following options.
   - Installs cleanly into `%LOCALAPPDATA%\Programs\PowerTray\` (no UAC prompt).
   - Creates a **Power Tray for Windows** Start Menu shortcut.
   - Registers in **Windows Settings → Apps → Installed Apps** for clean one-click uninstall.
   - Optional checkbox to start minimized in the tray with Windows.
5. On a fresh install the app starts in monitoring mode. Open the tray and select **Dashboard → Power & Modes → Power Control** to opt in. Enable **Adaptive** in the tray for automatic profile selection. Check **Dashboard → Battery** to see whether capacity is rising or falling.
6. On a supported Blade, enable **Read Razer EC sensors** and check both temperatures and fan speeds. Enable **Razer cooling** separately, then open **Thermals & Fans → Dynamic fan curves**. Choose **Save & start curves** to start an attended session. Use **Return to Razer Auto** to stop.

> The binaries are unsigned. Windows may display a SmartScreen warning. Verify the source and file before running it. Stop if the checksum differs or the attestation fails.

### Option 2 — Portable ZIP (No Installation)
1. Download [PowerTray-1.6.8-portable-win-x64.zip](https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/v1.6.8/PowerTray-1.6.8-portable-win-x64.zip). Verify it using the ZIP filename in the commands above.
2. Extract the complete ZIP into a new folder and run `PowerTray.exe`. Keep `powertray-install-manifest.json`, the CLI, and runtime files together — in-app portable updates require the manifest so unrelated files are never touched. The portable and installed editions share settings and recovery data in `%LOCALAPPDATA%\PowerTray`. Run one copy at a time.

### Option 3 — Build & Install Locally From Source
Follow [Building & Testing From Source](#building--testing-from-source). The final step installs the local build and registers it in Windows Settings.

---

## Upgrading & Version Control

Power Tray for Windows follows **[Semantic Versioning (SemVer)](https://semver.org/)** (`MAJOR.MINOR.PATCH`):
- Every tagged release (`v1.0.0`, `v1.1.0`, `v1.2.0`, etc.) is built via [GitHub Actions (`.github/workflows/release.yml`)](.github/workflows/release.yml) with SHA-pinned actions, `-p:ContinuousIntegrationBuild=true`, build provenance attestation, the expanded static safety audit (`scripts/Test-StaticSafety.ps1`), installer fixture tests, and all unit tests.
- **First launch.** Enable Power Control and select Adaptive for automatic switching. Use the duplicated Windows plan for boost adjustment. Verify the detected supply and battery trend in the dashboard. If you previously pinned Compute, select Adaptive to clear the migrated Performance pin.
- **Updating from 1.6.3 or later.** Return both fans to Auto first. In **Dashboard → Settings**, use **Download & Update** if available. Power Tray requires a valid detached signature and matching package checksum. If the signature is missing or verification fails, stop and check the release files. Releases from 1.6.4 onward include signed checksums. The release workflow checks the signature and both package hashes with the updater before publishing.
- Existing Windows preferences are retained. The previous general OEM permission does not grant cooling access. Re-enable cooling explicitly. Saved curve points persist, and starting a new session always requires user action.

---

## Uninstalling & Emergency Restore

### Standard Uninstall
- Open **Windows Settings → Apps → Installed Apps → Power Tray for Windows → Uninstall** (or run [`scripts/Uninstall-PowerTray.ps1`](scripts/Uninstall-PowerTray.ps1)).
- The uninstaller attempts to restore recorded settings first. If it reports a failure, cancel removal, keep the recovery journal and retry after resolving the warning.
- **Prior OEM changes.** Verify these externally. A forced uninstall can leave settings in place. Keep the recovery data.
- User config/logs in `%LOCALAPPDATA%\PowerTray\` are preserved by default (pass `-RemoveUserData` to `Uninstall-PowerTray.ps1` to delete them too).

### Instant Emergency Restore (Anytime)
If you need to stop a cooling session or restore recorded settings, follow these steps.
1. Select **Return to Auto** and verify both fan zones. If confirmation fails, check the fan mode in Razer Synapse.
2. Use **Restore changes…** in the tray menu to restore recorded changes. Review any deferred, retired (with migration receipt), or unresolved items.
3. For command-line recovery, open PowerShell in the application directory and run `.\PowerTray.Cli.exe restore --stop-tray --timeout-seconds 25`. Check the result before removing files. Changing a Windows power plan alone does not release a manual fan override.

---

## Operating Profiles & Adaptive Governor

All four profiles keep **`MaxProcessorPercent = 100%`** (zero CPU frequency capping):

| Profile | EPP (E / P-cores) | Boost Mode | Boost Policy | PCIe ASPM | Refresh Rate (if Auto-Switch On) | Battery (DC) Slot Policy | Allowed Sources |
|---|---|---|---|---|---|---|---|
| **Eco** | `85% / 85%` | `Disabled` | `0%` | Off | `60 Hz` | Eco | All |
| **Portable** | `60% / 65%` | `EfficientEnabled` | `35%` | Off | `60 Hz` | Portable | All |
| **Balanced** | `35% / 40%` | `EfficientEnabled` | `60%` | Off | Restores High Hz (`240 Hz` etc.) | Portable (when on AC) | All |
| **Performance** | `0% / 0%` | `Aggressive` | `100%` | Off | Restores High Hz | Eco (never bleeds to DC) | Full OEM AC only |

### Adaptive Governor Rules
- **Battery or low-power USB-C (up to 65 W, including 60 W)** → Eco, boost disabled. A low-power declaration can also narrow the policy.
- **100 W USB-C** → Portable, starting at 35% boost policy. Unknown AC defaults to Portable until evidence arrives. These are charger classes, not live input measurements.
- **Full OEM AC** → Balanced by default. Confirmed AI work or enabled heavy graphics detection can select Performance. A manual pin takes priority within the allowed source restrictions. Performance includes the former Compute use cases. Old Compute pins and CLI commands map to Performance.
- **Battery flow** → on Portable USB-C and unknown AC, average signed flow over a nominal 30 seconds. The fast check requires at least three samples spanning 15 seconds and a majority supporting a change. A separate check looks for repeated net energy loss in both halves of a 60–75 second window. Sparse idle polling can extend this window to nine intervals, up to three minutes. At critical charge or 5% and below, a sustained deficit of at least 1 W disables boost. At default sensitivity, 2, 3.5, 5 and 10 W of sustained net drain correspond to 30%, 25%, 15% and disabled boost. Move one step every 15 seconds, except severe sustained drain goes straight to disabled. Recover one step at a time below 8, 4, 2.5 and 1 W respectively. Zero flow at a charge ceiling counts toward recovery. Missing readings do not.
- **Transitions** → a measured disconnect resets battery history. Routine Windows notifications and brief gaps in USB-C identification preserve protection. A full-power hint alone cannot unlock Performance. Full OEM power does not inherit USB restrictions. These changes use the duplicated Windows plan. The alternate Windows overlay strategy only requests a power mode and cannot tune individual boost steps.
- **Analytics and Battery** → the recent battery average uses up to two minutes on the same connection. The GPU sleep percentage is time-weighted over observed intervals. Gaps and unknown states count toward neither sleep nor wake time. No Adaptive rule closes, pauses, changes priority or changes graphics preferences for any application. Graphics preferences remain separate explicit opt-in actions.
- **Verification & USB-C PD Latch Diagnostics** → Power Tray withholds ambiguous flow readings while checking capacity. Persistent drain with boost disabled produces a supply warning (and logs redacted `[SUPPLY_WARN]` telemetry forensics). If a 100 W USB-C connection still drains `≥ 20 W` while measured CPU + GPU compute draw is `≤ 30 W`, Power Tray flags a possible **USB-C PD / EC low-input latch** and suggests trying the other port, sleeping for ~60 s and waking, or unplugging the wall charger for 15 s. The Battery page shows the last 40 connection and recovery events, including recent events from local logs (and rotated `.1` archives) when logging is enabled. The warning requires sustained real capacity loss over at least a minute and ignores 15 mWh charge-cap relaxation jitter. Battery flow and adapter class cannot establish actual USB-C input watts. In duplicated-plan mode Power Tray backs up the AC and DC settings before writing and checks the result (tolerating absent `PERFEPP1` on non-hybrid CPUs). If any required setting is unreadable, the switch stays unverified. If rollback fails, run Restore before making another change.
- The boost setting is a Windows policy hint. Sustained workloads may still draw on the battery. Positive charging and a particular package power are not guaranteed.

---

## Command-Line Interface (`PowerTray.Cli.exe`)

| Command | Description |
|---|---|
| `PowerTray.Cli.exe --version` | Print installed version (`1.6.8`). |
| `PowerTray.Cli.exe probe --read-only [--json]` | Full read-only hardware, GPU, battery, display, and power-plan inventory (modifies nothing). |
| `PowerTray.Cli.exe status [--json]` | Live governor decision, unified power source/battery flow (class vs. flow), RAPL CPU watts, partial CPU+battery estimate (diagnostics only), Windows temperatures and D0-only RTX/dGPU VRAM & holder processes. |
| `PowerTray.Cli.exe capabilities [--json]` | List verified, read-only, opt-in, and safety-disabled capabilities. |
| `PowerTray.Cli.exe battery [--json]` | Battery charge, signed flow rate, voltage, capacity, and estimated health. |
| `PowerTray.Cli.exe gpu status [--json]` | Wake-safe dGPU D-state plus live utilization %, VRAM, and active VRAM-holding processes when awake. |
| `PowerTray.Cli.exe gpu prefs [--json]` | List detected Win32 per-app HKCU GPU preferences and iGPU recommendations. |
| `PowerTray.Cli.exe profiles list [--json]` | Display all 4 Level 1 policies (EPP, Boost Mode, Boost Policy, ASPM). |
| `PowerTray.Cli.exe profile get` | Show current access level, pinned profile, and adaptive toggle. |
| `PowerTray.Cli.exe profile set <name>` | Apply `eco \| portable \| balanced \| performance` via `SafeCore` (requires Level 1). |
| `PowerTray.Cli.exe adaptive enable\|disable` | Toggle Adaptive Mode. |
| `PowerTray.Cli.exe diagnostics` | Print human-readable governor explanation and recovery journal state. |
| `PowerTray.Cli.exe export-diagnostics` | Print privacy-redacted JSON diagnostics for bug reports. |
| `PowerTray.Cli.exe restore [--timeout-seconds <N>]` | Restore original Windows power scheme, display refresh rate, and HKCU GPU preferences (default 25 s timeout). |

---

## Hardware Compatibility Matrix

**Which features work on my PC?** Power Tray was developed and tested on the [Blade 16 reference machine](docs/HARDWARE_REPORT.md#reference-device-read-only-probe). On other Windows 11 x64 PCs, start in monitoring mode. Available metrics depend on the sensors and drivers Windows exposes. Enable Windows power management separately if your device supports the settings.

The Razer name alone does not establish compatibility. Only the verified Blade 16 with USB product ID `0x029F` supports the optional Razer temperature, fan and adapter readings, fan curves and OEM presets in this release. Leave cooling to the manufacturer on other models. A reported charger class is not a measurement of delivered watts.

| Capability | Other Windows 11 x64 PCs | Verified Reference: Razer Blade 16 (2023, `RZ09-0483`, BIOS `2.02`) |
|---|---|---|
| Level 1 Windows Power Plans (`PERFEPP`/`PERFEPP1`/`PERFBOOSTMODE`/`PERFBOOSTPOL`) | Where Windows exposes the settings (non-hybrid CPUs without `PERFEPP1` supported) | ✅ Live-verified |
| Display Refresh-Rate Switching & Auto-Restore (`CDS_TEST`) | Where the display and driver offer multiple rates | ✅ Live-verified (`60/75/100/120/240 Hz`) |
| Wake-Safe dGPU Sleep Detection + D0-Only Live % / VRAM / Holder Process | Depends on GPU, driver and available counters | ✅ Live-verified (RTX 4080 + Intel UHD) |
| Per-App GPU Preferences + One-Click Everyday iGPU Optimizer | Where Windows exposes the settings | ✅ Live-verified |
| Standard-User RAPL CPU Package / Cores / iGPU Wattage | Where a Windows energy meter is available | ✅ Live-verified (i9-13950HX) |
| Battery Rate, Health & Sign-Inversion Protection | Depends on battery telemetry | ✅ Live-verified (incl. 60W USB-C quirk) |
| Windows thermal zone | When available | When available |
| Razer EC temperatures, both fan speeds and control | Unavailable | Opt-in on PID 0x029F |
| Lighting and charge thresholds | Unavailable | Unavailable |

---

## Building & Testing From Source

Use the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows x64. CI uses SDK `10.0.405`. The local framework-dependent build needs the .NET 10 Desktop Runtime to run.

```powershell
git clone https://github.com/ramamoo3/Power-Tray-for-Windows.git
cd Power-Tray-for-Windows

# Build Release (.NET 10 LTS auto-detected; pass -p:PowerTrayBaseTfm=net10.0 explicitly if desired)
dotnet build PowerTray.sln -c Release

# Run the regression suite, including simulated thermal watchdog and recovery checks
dotnet exec tests/PowerTray.Tests/bin/Release/net10.0/PowerTray.Tests.dll

# Publish portable binaries locally (isolated staging dirs matching .github/workflows/release.yml)
dotnet publish src/PowerTray.App/PowerTray.App.csproj -c Release -o dist/stage-app
dotnet publish src/PowerTray.Cli/PowerTray.Cli.csproj -c Release -o dist/stage-cli
Copy-Item -Path dist/stage-app/* -Destination dist/PowerTray -Recurse -Force
Copy-Item -Path dist/stage-cli/PowerTray.Cli.* -Destination dist/PowerTray -Force

# Install cleanly as a standard-user Windows app (Start Menu + Installed Apps)
powershell -ExecutionPolicy Bypass -File .\scripts\Install-PowerTray.ps1
```

To build the native Inno Setup `.exe` installer locally (requires [Inno Setup 6](https://jrsoftware.org/isinfo.php)):
```powershell
dotnet publish src/PowerTray.App/PowerTray.App.csproj -c Release -r win-x64 --self-contained true -o dist/stage-app-x64
dotnet publish src/PowerTray.Cli/PowerTray.Cli.csproj -c Release -r win-x64 --self-contained true -o dist/stage-cli-x64
Copy-Item -Path dist/stage-app-x64/* -Destination dist/publish-x64 -Recurse -Force
Copy-Item -Path dist/stage-cli-x64/PowerTray.Cli.* -Destination dist/publish-x64 -Force
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\PowerTray.iss
```

---

## What We've Built vs. Public Roadmap

The following history describes earlier releases. The current Razer cooling policy above supersedes older descriptions of hardware access.

### Completed & Shipped (`v1.0.0` – `v1.6.8`)
- [x] Standard-user native Windows 11 tray flyout & 8-tab resizable Analytics & Processes Dashboard (live Light/Dark + Accent sync)
- [x] Zero-dependency `SafeCore` default-deny gate, atomic `RecoveryJournal`, `CrashGuard`, and hardware/BIOS `FingerprintCache`
- [x] 4 uncapped-clock operating profiles (`Eco`, `Portable`, `Balanced`, `Performance`) with separated AC/DC power slots and `PERFBOOSTPOL` tuning
- [x] Deterministic `AdaptiveGovernor` with asymmetric-hysteresis USB-C drain protection and modern Ollama v0.5+ active-runner detection
- [x] Auto-switch & auto-restore display refresh rate (`CDS_TEST` pre-validated)
- [x] Wake-safe dGPU D0/D3 monitor + D0-only WDDM/PDH live GPU %, Dedicated VRAM, and active VRAM-holding process detection
- [x] Expanded per-app GPU store + reversible one-click **Optimize Everyday Apps (iGPU)** button
- [x] Standard-user Windows RAPL CPU Package / Cores / iGPU wattage + partial CPU+battery diagnostic estimate (not measured wall input)
- [x] Unified power interpretation (`PowerPresentation`), explicit EC `0x078c` whitelist, and guided read-only A/B/A cable comparison (`Compare cables`)
- [x] Durable v2 recovery journal with cross-process locking, supervised `FanControlCoordinator` (`1/2/4/8/15s` retry backoff, both-zone `0x0d81` checks, safe exit), and manifest-based restore-gated uninstallers

### Power Source Class vs. Battery Flow vs. PD Contract

- **Firmware EC class (`0x078c`):** A category code reported by Blade 16 firmware (e.g., `0x03` = 60 W class, `0x07` = 100 W class, `0x12` = 330 W class). Unmapped codes report `unknown`. This is **not** a decoded USB-PD contract, cable identifier, or live wattage meter.
- **Battery net flow:** Signed energy entering (`+W`) or leaving (`−W`) the battery pack. Single-sample positive spikes on `≤65 W` AC show `Direction uncertain` until mWh capacity trend checks direction; `0.0 W` says `At charge limit` only when corroborated near a configured cap, otherwise `No net change`.
- **Active PD contract & wall input:** Require an external inline USB-C meter. Use **Why this reading? → Compare cables (A/B/A)…** to compare your original cable against a known 5 A (100 W/240 W) cable under matched conditions.

### Scope of restore

Restore handles Windows settings and recorded fan obligations. Legacy battery-limit and lighting records from older pre-`v1.4.0` journals are retired automatically on startup (and on Restore) with a reminder of your original baseline values to verify in Razer Synapse so upgrades and uninstalls are never blocked.
- **Downgrade warning:** Do **not** downgrade to `v1.1.0` while a v2 recovery journal has pending/unresolved obligations. Run `PowerTray.Cli.exe restore` (exit code `0`) first.
- [x] Audited strictly read-only Razer Blade 16 (`0x029F`) EC thermal/fan/charger reader + universal ACPI fallback
- [x] Razer 60W USB-C ACPI battery sign-inversion protection (`BatteryRateSignResolver`)
- [x] Off-UI-thread background worker, 15s idle throttling, `CreateToolhelp32Snapshot`, batched `SparklineChart`, off-UI GPU handle release, S0ix sleep/resume HID cleanup, and `5 s` AC plug-in settle / `750 ms` status debounce
- [x] Single-instance bring-to-front, dynamic right-click tray menu with checkmarks, rolling redacted diagnostic log (`2 MB` cap)
- [x] Native Inno Setup `.exe` installer, manifest-based PowerShell standard-user installer/uninstaller, GitHub Actions CI + attested tag-based Releases, and **243 automated tests** (+ 14 installer fixture tests)
- [x] **v1.2.0 — Safety Hardening, Accessibility, Version Badges & In-App Updater:** Dedicated `PowerTray.ThermalWatchdog` thread (`<= 2s` poll cap, firmware-only temp gating), deadlock-free `RecoveryJournal` v2 lock order, shutdown re-entry & `SessionEnding` budget guards, `ResumeAfterCancelledShutdown`, WCAG `>= 4.5:1` contrast with Windows 11 accent default, high-contrast keyboard focus rings, `<RadioButton>` mode selector, live watchdog / external EC Manual badges, `PbPrimaryButton` crash fix, clickable version badges + opt-in SHA-256-verified GitHub Releases updater, and `scripts/Test-StaticSafety.ps1`.
- [x] **v1.2.1 — Dense Single-Glance Tray Dashboard & Corner/Contrast Polish:** Removed buried accordions in `QuickFlyoutWindow` (`456 DIP` single-glance view), fixed `SizeChanged` taskbar edge re-anchoring (`ReanchorToTaskbar()`), fixed `PbInteractiveTile` dark-mode black text, switched to native Win11 DWM rounded corners/border (`DWMWA_BORDER_COLOR`), and moved the master `Power control` toggle + clickable version badge into the header bar.
- [x] **v1.2.2 — Live Audit Polish:** Extended Battery Care `0x0792` read-back polling to `4 s` with raw hex diagnostics, added `±0.2 W` AC trickle deadband, clarified Level 1 idle headline copy, and tokenized `DashboardWindow.xaml` typography to whole-pixel `PbFont*` tokens.
- [x] **v1.2.3 — Smooth Hidden Scrolling:** Hid visible scrollbars across all windows/dropdowns (`VerticalScrollBarVisibility="Hidden"`) and added global damped `PreviewMouseWheel` scrolling (`delta * 0.22`, clamped `±36 px/event`, innermost scrollable view).
- [x] **v1.2.4 — Power Breakdown, Live dGPU/VRAM Graphs & Compact Tray:** Added `Use:` / `In:` stats alongside the cumulative `+/- W` readout on Dashboard and Flyout, added D0-only wake-safe NVML GPU power/limit/temp monitoring, replaced the blind `dGPU Awake` tile with dual-series **dGPU** (`Usage %` + `Power %` line) and **VRAM** sparklines, compacted refresh-rate pills to single-line `60 / 120 / 240 Hz`, and removed keyboard backlight controls from the tray flyout (kept in Settings).
- [x] **v1.3.0 (Public Beta) — External Audit Hardening:** Migrated CI/Release to **.NET 10 LTS** (auto-detected via `Directory.Build.props`), eliminated `${{ ... }}` injection in `release.yml`, added `.github/CODEOWNERS` and golden call-site + 5-opcode enum gates in `scripts/Test-StaticSafety.ps1`, made the updater fail closed without a detached ECDSA P-256 signature (`SHA256SUMS.txt.sig`) with Inno-aware updates, narrowed CDN redirects, `ETag` caching & rate-limit fallback, added uninstaller timeout + explicit override escape hatches (`--timeout-seconds`, `-ForceSkipFailedRestore`, `/FORCEUNINSTALL`), wrapped `ExitApplicationCore` in a top-level crash/cleanup guard, added Synapse dual-EC coexistence advisory & external-Auto yield, fixed the fan-coordinator race test deterministically, and reconciled `SECURITY.md`, `README.md`, and `docs/SAFETY_AUDIT.md`.
- [x] **v1.3.1 (Public Beta) — Post-Audit Bugfix Pass:** Fixed NVML/PDH handle release when hidden to tray with `AdaptiveEnabled == false` and on `CollectInventory()`, removed bare `"nvml.dll"` DLL search-order fallback, enforced both-zone EC Auto verification + atomic `RecoveryJournal` clearing on external-Auto yield, hardened `BuildInnoUpdaterScript` (`/DIR=` + failure recovery relaunch), signaled `_shutdownSignal` in `ExitApplicationCore`'s `catch` path, flushed `Console.Error` on CLI restore timeout, and expanded the suite to **153 tests**.
- [x] **v1.6.8 — Deep Audit Remediation (`F01–F46` / `P01–P30`):** Foreign-device fan quarantine, non-blocking fan dispatch & preset preservation, strict journal validation + separate pending/confirmed display & GPU ownership, Windows CCD physical monitor path binding, fail-closed fingerprint & future-schema preservation, unified connection epochs & DC policy tracking, 90 s hidden load sampling cap + zero hidden NVML, typed PID+CreationTime VRAM attribution, `O(1)`-flush batched bulk GPU preferences, cross-session file locking + active-console session guard, two-phase locked-file-safe manifest uninstall, per-user Inno scope + verified Run cleanup, durable portable updater transaction + `--update-ready-event` handshake + UTF-8 BOM Unicode paths, 4-job isolated release CI with immutable `target_commitish`, and **243 automated tests (+ 14 installer fixtures)**.
- [x] **v1.6.7 — Manifest-scoped portable updater (file-level replace/rollback protecting unrelated files + renamed `PowerTray-<v>-portable-win-x64.zip` to safeguard `v1.6.3–v1.6.6` portable installs), spaced-path `/DIR=` Inno quoting fix, `DefaultDllImportSearchPaths(System32)` hardening, bounded crash/sleep fan Auto release, isolated 2-job GitHub Actions release signing, and 222 automated tests.**
- [x] **v1.6.6 — Thunderbolt-safe `PCIe ASPM = Off` alignment across all profiles (healing legacy `MaximumPowerSavings` managed schemes), 5-second `Battery -> AC` plug-in settle window skipping mid-handshake `0x078c` EC queries and scheme switches without delaying unplugs or safety downgrades, and 219 automated tests.**
- [x] **v1.6.5 — Charge-cap jitter filtering, EC-blink window continuity, idle-cadence & loss-only background sampling, iGPU-only latch support, `PbExpander` Battery UI polish, and 217 automated tests.**
- [x] **v1.6.4 — Battery flow diagnostics, connection and recovery history, and capacity checks for USB-C warnings. 214 automated tests.**
- [x] **v1.6.3 — Cryptographically signed one-click in-app updates (pinned ECDSA P-256 key, `SHA256SUMS.txt.sig` workflow & offline signing scripts, Installed Apps version sync, and 212 automated tests).**
- [x] **v1.6.2 — Live Processes tab (with dGPU VRAM holders), USB-C PD low-input latch diagnostics, one-time `v1.1–v1.3.1` legacy record migration, non-hybrid CPU `PERFEPP1` support, bounded HID locks, original High-Contrast-aware tray branding, and 210 automated tests.**
- [x] **v1.6.1 — Continuous corners, motion and NVIDIA power sample validation.**
- [x] **v1.6.0 — Tray and dashboard redesign.** [View screenshots](#screenshots--visual-tour)
- [x] **v1.5.1 — Adaptive USB-C power.** Four profiles, battery flow history, verified Windows policy changes and recovery. [Blade test results](docs/HARDWARE_REPORT.md#adaptive-usb-c-power)
- [x] **v1.4.0 — Dynamic fan curves.** Five editable points for each sensor, a graph preview, delayed speed reductions and independent watchdog recovery. Includes 183 automated tests and 11 installer fixtures.

### Planned Next (Roadmap)
- [ ] **Ultra-Lean Pure Win32 Tray Host:** Replace `UseWindowsForms=true` (`NotifyIcon`/`ContextMenuStrip`) with a pure Win32 `Shell_NotifyIconW` + native WPF menu to cut steady-state tray memory by another ~20–30 MB.
- [ ] **WinGet Distribution:** Submit official `winget` community manifest (`winget install ramamoo3.PowerTray`).
- [ ] **Multi-OEM Read-Only Sensor Backends:** Community-verified, strictly read-only EC/WMI thermal, fan, and charger telemetry plugins for additional laptop families (Razer Blade 14/15/18, Lenovo ThinkPad/Legion, Dell XPS, ASUS, Framework).
- [ ] **Per-Profile Custom Target Presets & Display Brightness Policies:** Optional user-editable profile targets and AC/USB-C/Battery brightness targets without overriding manual adjustments.
- [ ] **Code Signing:** Authenticode signing via open-source signing certificate (e.g., SignPath) to eliminate Windows SmartScreen warnings.

---

## Contributing & Security

- Read [`CONTRIBUTING.md`](CONTRIBUTING.md) before opening a pull request. All PRs must pass the automated CI safety audit (`0` NuGet dependencies, `AllowUnsafeBlocks = false`, `asInvoker`, `0` warnings, and all unit tests).
- Read [`SECURITY.md`](SECURITY.md) for our hardware safety commitments and how to report security/safety issues with redacted diagnostics.
- Additional engineering reports live in [`docs/SAFETY_AUDIT.md`](docs/SAFETY_AUDIT.md), [`docs/SAFETY_CHECKLIST.md`](docs/SAFETY_CHECKLIST.md), and [`docs/HARDWARE_REPORT.md`](docs/HARDWARE_REPORT.md).

---

## License & Acknowledgments

Licensed under the **[Apache License 2.0](LICENSE)**. See [`NOTICE`](NOTICE) for full third-party provenance and research attributions.
