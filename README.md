<div align="center">
  <img src="assets/branding/powertray-icon-128.png" alt="Power Tray for Windows Logo" width="84" height="84" />
  <h1>Power Tray for Windows</h1>
  <p><strong>Performance without waste.</strong><br/>
  A lightweight, native, local-first Windows 11 system-tray power manager and live hardware analytics utility.</p>

  <p>
    <a href="https://github.com/ramamoo3/Power-Tray-for-Windows/releases"><img src="https://img.shields.io/github/v/release/ramamoo3/Power-Tray-for-Windows?style=flat-square&color=44D62C" alt="Latest Release" /></a>
    <a href="https://github.com/ramamoo3/Power-Tray-for-Windows/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/ramamoo3/Power-Tray-for-Windows/ci.yml?style=flat-square&label=CI%20%26%20153%20Tests" alt="CI Status" /></a>
    <img src="https://img.shields.io/badge/Status-Public%20Beta-orange?style=flat-square" alt="Public Beta" />
    <img src="https://img.shields.io/badge/Runtime-.NET%2010%20LTS-512BD4?style=flat-square" alt=".NET 10 LTS" />
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-blue?style=flat-square" alt="Apache 2.0 License" /></a>
    <img src="https://img.shields.io/badge/Windows-11%20x64-0078D4?style=flat-square" alt="Windows 11 x64" />
    <img src="https://img.shields.io/badge/NuGet%20Dependencies-0-success?style=flat-square" alt="Zero Dependencies" />
    <img src="https://img.shields.io/badge/Admin%20Required-No%20(Standard%20User)-brightgreen?style=flat-square" alt="Standard User" />
  </p>
</div>

<table align="center">
  <tr>
    <td align="center" valign="middle">
      <img src="assets/screenshots/tray-control-center-expanded.png" alt="Power Tray macOS Control Center Tray Popover" width="290" />
    </td>
    <td align="center" valign="middle">
      <img src="assets/screenshots/dashboard-analytics.png" alt="Power Tray Live Analytics Dashboard" width="600" />
    </td>
  </tr>
  <tr>
    <td align="center"><sub><strong>System Tray Control Center</strong> (Live telemetry, inline Hz pills, Fan Speed &amp; Battery Care drawer)</sub></td>
    <td align="center"><sub><strong>System Settings Dashboard</strong> (macOS Sequoia HIG • Zero GPU wake • Live RAPL &amp; VRAM attribution)</sub></td>
  </tr>
</table>

---

## Why Power Tray for Windows?

High-performance Windows laptops (gaming laptops and mobile workstations with HX-series CPUs and RTX discrete GPUs) often behave like plugged-in desktops even when you are simply browsing 80 Chrome tabs, using coding agents, chatting, or listening to music:

- Aggressive OEM defaults spike CPU boost constantly, heat up your lap, and spin fans loudly during light web work.
- Background tray utilities quietly hold a few megabytes of VRAM on your discrete GPU, preventing NVIDIA Optimus / AMD Switchable Graphics from letting the dGPU enter `D3` sleep.
- Plugging into a portable **60W–100W USB-C Power Delivery charger** can result in unexpected battery drain unless power policies, boost aggressiveness, display refresh rate, and per-app GPU routing are coordinated cleanly.
- Traditional OEM control suites consume hundreds of megabytes of background RAM, require cloud accounts, and lock you into opaque presets.

**Power Tray for Windows** bridges the gap between workstation hardware and cool, quiet everyday portability — **without ever touching voltages, overclocking, undervolting, BIOS/EC firmware flashing, or installing risky kernel drivers**.

> **Public Beta Status:** Self-contained releases run on **.NET 10 LTS (supported through November 2028)**. Hardware verification currently covers one reference machine (**Razer Blade 16 2023, `RZ09-0483`, BIOS `2.02`**), and the 17-item [`docs/SAFETY_CHECKLIST.md`](docs/SAFETY_CHECKLIST.md) remains open.

- **Windows 11 Accent & Accessible Design:** Clean layered Light & Dark design that matches your Windows 11 accent color by default, enforces WCAG `>= 4.5:1` contrast, provides high-contrast keyboard focus indicators and accessible UIA controls (`RadioButton` mode selector, `AutomationProperties.Name`, `>= 24 px` targets), and keeps WPF `RenderMode.SoftwareOnly` so sleeping discrete GPUs never wake.
- **Zero Hardware Risk:** Runs strictly as a standard user (`asInvoker`), creates its own reversible `"Power Tray"` Windows power scheme (leaving your original `Balanced` plan untouched), keeps opt-in OEM HID controls **OFF by default**, and validates every single action through an independent default-deny `SafeCore` gate.
- **Zero Cloud, Zero Telemetry, Zero Third-Party Packages:** `0` external NuGet dependencies, `AllowUnsafeBlocks = false`, `TreatWarningsAsErrors = true`, and zero background network calls by default (only the opt-in GitHub Releases update checker makes outbound HTTPS requests; in-app self-update stays disabled until detached signing ships).

---

## Table of Contents

- [Screenshots & Visual Tour](#screenshots--visual-tour)
- [Key Features Built (v1.3.1)](#key-features-built-v131)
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

*Screenshots below were captured from `v1.1.0` on Windows 11 x64 (`RenderMode.SoftwareOnly`, personal paths redacted). `v1.2.1` ships the dense `456 DIP` single-glance tray dashboard (zero buried accordions), taskbar edge re-anchoring, native Win11 DWM rounded corners, top-header master toggle & version badge, Windows 11 accent default, WCAG `>= 4.5:1` contrast, keyboard focus rings, live watchdog badges, and the guided A/B/A cable comparison window.*

### System Tray Control Center

<table>
  <tr>
    <th align="center" width="50%">Compact Everyday Popover</th>
    <th align="center" width="50%">Expanded Hardware Drawer (Opt-In `0x029F`)</th>
  </tr>
  <tr>
    <td align="center">
      <img src="assets/screenshots/tray-control-center.png" alt="Compact System Tray Control Center Popover" width="340" /><br/>
      <sub>Live Power Flow, CPU/RAPL watts, Memory, wake-safe dGPU state, inline <code>60 Hz / 240 Hz</code> pills, Thermals, Fans, segmented Mode bar, Adaptive &amp; Auto-Hz toggles, and charger detection.</sub>
    </td>
    <td align="center">
      <img src="assets/screenshots/tray-control-center-expanded.png" alt="Expanded System Tray Control Center with Fan Speed and Battery Care Drawer" width="340" /><br/>
      <sub>One click on the Cooling Fans tile reveals bounded Fan Speed controls (<code>2,000–5,000 RPM</code> + <code>Watchdog ≥82°C</code> badge), Battery Care presets (<code>60% / 80% / 100%</code>), keyboard backlight slider, and lid logo toggle.</sub>
    </td>
  </tr>
</table>

### macOS System Settings Dashboard

<table>
  <tr>
    <th align="center" width="50%">Analytics (Live Telemetry)</th>
    <th align="center" width="50%">Thermals &amp; Fans (Watchdog + Presets)</th>
  </tr>
  <tr>
    <td align="center">
      <img src="assets/screenshots/dashboard-analytics.png" alt="Analytics Dashboard" width="100%" /><br/>
      <sub>Live signed Power Flow, Battery Level trend, RAPL CPU package watts, RAM, dGPU sleep residency &amp; VRAM holder attribution, Display Hz, and active plan summary.</sub>
    </td>
    <td align="center">
      <img src="assets/screenshots/dashboard-thermals.png" alt="Thermals and Fans Dashboard" width="100%" /><br/>
      <sub>Dual EC CPU/GPU temperature graphs, dual-fan tachometer chart, and opt-in Fan Speed &amp; Safe OEM Chassis Control guarded by the <code>≥82°C CPU / ≥78°C GPU</code> thermal watchdog.</sub>
    </td>
  </tr>
  <tr>
    <th align="center">Power &amp; Modes</th>
    <th align="center">GPU &amp; Apps (Wake-Culprit Detection)</th>
  </tr>
  <tr>
    <td align="center">
      <img src="assets/screenshots/dashboard-power.png" alt="Power and Modes Dashboard" width="100%" /><br/>
      <sub>Live Windows Energy Meter (RAPL) wattage graph, Power Control &amp; Strategy toggles, Auto-switch Refresh Rate, and uncapped-clock operating profiles (<code>MaxProcessorPercent = 100%</code>).</sub>
    </td>
    <td align="center">
      <img src="assets/screenshots/dashboard-gpu.png" alt="GPU and Apps Dashboard" width="100%" /><br/>
      <sub>D0-only live VRAM &amp; exact process attribution exposing hidden apps keeping the discrete GPU awake, plus one-click <em>Optimize Everyday Apps (iGPU)</em> with automatic path redaction.</sub>
    </td>
  </tr>
  <tr>
    <th align="center">Battery &amp; Battery Care</th>
    <th align="center">Settings (Grouped macOS Controls)</th>
  </tr>
  <tr>
    <td align="center">
      <img src="assets/screenshots/dashboard-battery.png" alt="Battery and Battery Care Dashboard" width="100%" /><br/>
      <sub>Live battery percentage &amp; signed charge/discharge flow charts, hardware Battery Care charge limit (<code>50–100%</code> on verified <code>0x029F</code>), voltage, capacities, and health estimate.</sub>
    </td>
    <td align="center">
      <img src="assets/screenshots/dashboard-settings.png" alt="Settings Dashboard" width="100%" /><br/>
      <sub>Grouped Appearance (Apple Blue vs. Windows Accent), Telemetry &amp; Startup (synced live with <code>HKCU\...\Run</code>), opt-in OEM Hardware Controls (OFF by default), and emergency restore info.</sub>
    </td>
  </tr>
</table>

---

## Key Features Built (v1.3.1)

### 1. Compact Single-Glance System-Tray Dashboard
- Left-click the lightning-bolt tray icon from anywhere to open a compact **single-glance tray dashboard** (`456 DIP`, auto-scrolling on any DPI with hidden scrollbars and damped smooth wheel/trackpad scrolling) showing live Power Flow (`+/- W` plus secondary `Use:` / `In:` lower bounds), Battery %, CPU/RAPL watts, Memory, dual-series **dGPU** (`Usage %` + `Power %` line, W, temp) and **VRAM** sparklines, Display/Thermals/Fans glance strip, single-line `60 / 120 / 240 Hz` selector, segmented Mode bar, Adaptive & Auto-Hz toggles, charger detection, and opt-in Fan/Battery Care/Logo controls.
- Switch between **Eco**, **Portable**, **Balanced**, **Compute**, and **Perf** inside a recessed macOS segmented control bar, toggle **Adaptive**, **Power Control**, and **Auto-Hz**, pick your charger type (`Auto (EC Detect)`, `100W USB-C PD`, `<100W USB-C`, `OEM Full-Power AC`), or jump straight into Analytics, GPU & Apps, or Restore.
- **Dynamic Right-Click Tray Menu:** Styled in macOS Sequoia Light/Dark popover style with rounded Apple Blue highlights, live status header (`AC/USB-C • Battery % • ±W • CPU W`), Adaptive Mode toggle, Power Control pause/resume toggle, and instant **Restore OEM Settings**.
- **Single-Instance Bring-to-Front:** Re-launching Power Tray from the Start Menu brings up the existing Quick Panel silently instead of spawning duplicate instances or modal popups.

### 2. macOS System Settings-Style Analytics Dashboard
Seven clean, resizable macOS System Settings views (`Analytics`, `Thermals & Fans`, `Power & Modes`, `GPU & Apps`, `Battery`, `Diagnostics`, `Settings`) with a tinted rounded-square icon sidebar and crisp Apple Activity Monitor-style graphs:
- **Live Signed Power Flow Chart:** Green (`▲ +W`) when positively charging, red (`▼ -W`) when discharging, neutral (`● 0.0 W`) when full or held at a charge cap — rendered via custom zero-GPU `DrawingContext` batched geometries (`SparklineChart`).
- **Live Battery Percentage Trend (`0–100%`):** Tracks session battery delta (`Start% → Now%`) alongside estimated remaining runtime and battery health estimates.
- **Hardware-Measured CPU Package Wattage (Standard User, Zero WinRing0):** Reads Windows 11's native `\Energy Meter(RAPL_Package0_PKG / PP0 / PP1)\Power` PDH counters to show live **CPU Package, CPU Cores, and iGPU watts**, plus a mathematically verified lower bound for charger input (`≥ CPU + Battery Charge W`).
- **Live CPU % / Effective GHz & Physical RAM Graphs:** Combines `GetSystemTimes`, `CallNtPowerInformation(ProcessorInformation)`, Task Manager's PDH `% Processor Performance` counter, and `GlobalMemoryStatusEx`.

### 3. Wake-Safe Discrete GPU Monitor & Exact Wake-Culprit Detection
- **100% Wake-Safe Baseline:** Uses Windows PnP `DEVPKEY_Device_PowerData` (`CM_POWER_DATA`) and `EnumDisplayDevicesW` to distinguish `Sleeping (D3)`, `Awake (D0)`, `Active (D0)`, and `External Display`. Power Tray forces `RenderMode.SoftwareOnly` before creating any WPF window and makes **zero NVML or Direct3D/DXGI calls while the dGPU is sleeping in `D3` or hidden in the background**.
- **D0-Only Live GPU % + Power % + Dedicated VRAM + Culprit Processes:** **Strictly only** when `CM_POWER_DATA` confirms your discrete GPU is already awake in `D0` (and UI is visible for NVML), Power Tray maps the adapter LUID via native WDDM `D3DKMTEnumAdapters2`, queries LUID-scoped DxgKrnl PDH counters, and reads D0-only `nvml.dll` power/enforced-limit/temperature to show:
  - Live GPU utilization % (Task Manager engine-max formula), wattage, enforced power limit %, and GPU temp
  - Dedicated VRAM used / total (e.g., `4 MB / 11.7 GB`)
  - **The exact processes holding VRAM on your dGPU** (e.g., `Held by: lghub_system_tray (5 MB)`) — immediately exposing hidden tray apps preventing GPU sleep!
  - The instant the dGPU enters `Sleeping (D3)` (or UI hides / suspends), all GPU PDH and NVML handles are closed (`nvmlShutdown()`) immediately.
- **Per-App Graphics Preferences + One-Click *"Optimize Everyday Apps (iGPU)"*:** Auto-detects everyday Win32 apps (`Chrome`, `Edge`, `Brave`, `Firefox`, `Spotify`, `VS Code`, `Cursor`, `Antigravity`, `Discord`, `Slack`, `Notion`, `Obsidian`, `Logitech G HUB Tray`) while keeping local AI & 3D apps (`Ollama`, `LM Studio`, `Whisper Windows`, `Blender`, `Fusion 360`, games) untouched. Every HKCU registry change preserves extra Windows flags (e.g., `AutoHDREnable=0;`) and is recorded for rollback via **Restore changes…**.

### 4. Uncapped-Clock Power Control & Smart Display Refresh Switching
- **Zero Frequency Capping:** Every profile keeps `PROCTHROTTLEMAX = 100%` so your laptop never artificially caps peak CPU speed. Efficiency comes from tuning Windows' native Intel/AMD **Energy Performance Preference (`PERFEPP` & Hybrid P-core `PERFEPP1`)**, **Boost Mode (`PERFBOOSTMODE`)**, **Boost Policy (`PERFBOOSTPOL`)**, and **PCIe ASPM**.
- **AC vs. DC Policy Separation:** High-power profiles (`Compute`, `Performance`) **never** write aggressive settings into the Battery (DC) slot (DC always retains `Eco`), and `Balanced` on AC keeps `Portable` in the DC slot so unplugging stays cool immediately.
- **Auto-Switch & Auto-Restore Refresh Rate:** Opt-in display switching (`EnumDisplaySettingsEx` + `CDS_TEST` pre-validation) drops to `60 Hz` in `Eco`/`Portable` and **automatically restores your preferred high refresh rate (e.g. `240 Hz`)** when switching back to `Balanced`, `Compute`, or `Performance`.

### 5. Thermals, Fan Control Research & Opt-In Razer Blade 16 (`0x029F`) Controls
- **Why Fan Control Differs by Laptop:** Windows has **no universal driverless API** for laptop fan speeds. Generic tools (`FanControl`, `NBFC`) require kernel drivers such as WinRing0 or PawnIO, which Power Tray **refuses to ship**. Vendor-native interfaces (like Razer USB HID Feature Reports) work safely as a standard user with zero drivers.
- **Opt-In Audited Razer Blade 16 (`0x029F`) Controls (OFF by default):** When explicitly enabled in **Settings → OEM Hardware Controls** on verified PID `0x029F` hardware:
  - **Bounded Fan Speed (`0x0d02` + `0x0d01` + `0x0d81` Zone 2 verify):** `Auto (OEM)` (only Auto can spin down to `0 RPM`) plus bounded manual `2,000–5,000 RPM` in `100 RPM` steps (matching measured `0x029F` floor/ceiling; rejects `< 2,000` or `> 5,000` before wire). Uses `Balanced + Manual` (not `Custom`, which floors at `3,800 RPM`).
  - **Mandatory Thermal Watchdog (`OemThermalWatchdog`):** Automatically forces fans back to OEM `Auto` whenever `CPU ≥ 82 °C`, `GPU ≥ 78 °C`, EC temperature telemetry is unavailable for `≥ 10s`, EC sensors are disabled, on Sleep/Resume, on Restore, or on clean exit (`RestoreOnFullExit`). Manual RPM is intended for cool everyday productivity — reverting to OEM Auto under heavy load (such as `88 °C` full load) is **intentional**, and Power Tray does not auto-re-enter manual mode afterward. Even when minimized to tray, manual mode runs a lightweight `0x0d85` temp check on a dedicated watchdog thread (`≤ 2 s` cap).
  - **Battery Care Charge Limit (`0x0712` / `0x0792`):** Firmware charge cap `50–99%` (recommended `80%`) or `100%` (Off), with `50 ms` false-off double-read filter and `4 s` read-back confirmation polling. Note: this setting persists inside EC firmware until reset.
  - **Keyboard Backlight (`0x0303` / `0x0383`) & Lid Logo (`0x0300` / `0x0380`):** Normal-mode brightness (`0–100%`, keeping native Fn keys intact) and exterior lid logo toggle.
  - **Safe OEM Chassis Presets (`0x0d02` + Auto fans):** `Silent`, `Balanced`, and `Performance` (AC full-power only; excludes `Custom`, `Hyperboost`, and `Overclock`).
- **Universal Read-Only Fallback:** On all other Windows 11 laptops, falls back cleanly to documented Windows PDH ACPI Thermal Zones (`\Thermal Zone Information(*)\High Precision Temperature`) and keeps cooling 100% under OEM firmware control.
- **ACPI Battery Sign-Inversion Protection (`BatteryRateSignResolver`):** Catches firmware quirks (such as Razer Blade 16 on 60W USB-C reporting positive unsigned `mW` while draining) by combining `IsOnAcPower`, `SystemBatteryState.Discharging`, and a rolling 30-second physical `RemainingCapacity (mWh)` trend (`±2 mWh` over `≥ 3s`).

### 6. Ultra-Low Background Footprint & Sleep/Resume Resilience
- **Off-UI-Thread Background Worker:** All Win32/HID/PDH/process work runs on a single serialized `BelowNormal` worker thread — zero UI stalls.
- **Idle & Tray Throttling:** Automatically relaxes polling to `15s` on user idle (`GetLastInputInfo`) or screen lock (`SessionLock`), pauses EC temp/fan queries when minimized to tray, replaces `Process.GetProcesses()` with zero-handle Win32 `CreateToolhelp32Snapshot`, caches static GPU/battery metadata, memoizes tray icons, renders only the visible dashboard tab, and trims idle WPF software backbuffer pages when hidden to tray.
- **Modern Standby (S0ix) & USB-C Debounce:** Closes USB HID handles cleanly on `Suspend`, re-opens fresh on `Resume`, and debounces rapid `PowerModes.StatusChange` USB-C PD renegotiation bursts (`750 ms`).

---

## Hardware Safety & Privilege Model

Power Tray enforces a strict, compile-time and runtime access hierarchy:

| Access Tier | Status in v1.3.1 (Public Beta) | Scope |
|---|---|---|
| **Level 0 — Read-Only Monitoring** | **Default on first launch** | Hardware discovery, battery, RAPL CPU power, wake-safe dGPU state/VRAM, read-only EC/ACPI sensors, conflict detection, redacted diagnostics. **Writes zero Windows settings.** |
| **Level 1 — Windows Safe Control** | **Explicit user opt-in** | Separate duplicated `"Power Tray"` Windows power scheme (`PERFEPP`/`PERFEPP1`/`PERFBOOSTMODE`/`PERFBOOSTPOL`/`PCIE_ASPM`) or Balanced+Overlay, `CDS_TEST`-validated refresh rate, opt-in HKCU per-app GPU preferences. |
| **Opt-In Audited OEM HID (`0x029F`)** | **OFF by default (`AllowAuditedOemHidControls`)** | Verified Razer Blade 16 (`0x029F`) standard-user USB HID only: bounded manual fan (`2,000–5,000 RPM` + `≥82°C/78°C` watchdog auto-revert), Battery Care (`50–100%`), keyboard backlight, lid logo, and safe OEM presets (`Silent`/`Balanced`/`Performance [AC]`). Zero kernel drivers. |
| **Level 2 Enum (`Level2OemReservedDisabled`)** | **Disabled & Clamped** | Config-level enum remains clamped to Level 0; unverified hardware writes are impossible. |
| **Level 3 — Direct Hardware / Risky Ops** | **Permanently Non-Existent** | **NEVER implemented:** raw MSRs, voltage control, undervolting, overclocking, BIOS/EC flashing, `0x0004` Driver mode, `0x0d07` boost/OC, WinRing0/PawnIO kernel drivers, Device Manager GPU disabling, manual `0 RPM` fan stop, thermal protection disabling. |

### Defense-in-Depth Safeguards
1. **`SafeCore` Default-Deny Validation Gate:** Sits between the UI/Governor and every Windows backend. Blocks writes if Access Level ≠ Level 1, hardware/BIOS fingerprint changed, `RecoveryJournal` is unwritable, telemetry is stale, a conflicting active power controller (`ThrottleStop`, `Intel XTU UI`, `G-Helper`, `razer-ctl`) is running, or a high-power profile is requested on battery/limited USB-C.
2. **Atomic Write-Before-Apply `RecoveryJournal`:** Snapshots your original active Windows scheme, power overlays, display refresh rate, and raw HKCU GPU registry strings to `%LOCALAPPDATA%\PowerTray\recovery-journal.json` **before** applying any change, and verifies every write by read-back (rolling back immediately on mismatch).
3. **`CrashGuard` Anti-Bootloop Protection:** After 3 consecutive unclean exits, Power Tray automatically drops to **Level 0 Read-Only Monitoring** so it can never repeatedly apply a faulty policy.
4. **Coexistence & Dual-EC Arbitration:** Detects OEM background services (`RazerAppEngine`, factory `XtuService`, etc.) read-only without stopping or disabling them. If opt-in Razer OEM HID controls are enabled alongside Synapse, Settings displays a dual-writer advisory (avoid editing fans/presets/battery caps in both tools at once) and `FanControlCoordinator` yields supervision cleanly whenever fresh EC read-back confirms an external controller switched fans back to Auto.
5. **Privacy-Redacted Rolling Logs:** Operational lifecycle logs (`%LOCALAPPDATA%\PowerTray\logs\powertray.log`, capped at `2 MB` + `.1` archive) and JSON diagnostic exports automatically strip your Windows username, hostname, and profile paths.

---

## System Architecture

```mermaid
flowchart TD
    UI["Presentation Layer<br/>PowerTray.App (WPF SoftwareOnly + Win32 Tray)<br/>QuickFlyout • 7-Tab Dashboard • CLI (PowerTray.Cli)"]
    CTRL["Application Control<br/>AppController (Single Background Worker • 750ms Debounce • S0ix)"]
    GOV["Policy & Governor Layer<br/>PowerTray.Governor (AdaptiveGovernor • DrainMonitor • Hysteresis)"]
    SAFE["Safety & Transactional Layer<br/>PowerTray.Safety (SafeCore Default-Deny • SafeExecutor • RecoveryJournal • CrashGuard)"]
    PLAT["Platform Abstractions<br/>PowerTray.Platform (Interfaces + In-Memory Mocks for 153 Unit Tests)"]
    WIN["Windows User-Mode Backends (PowerTray.Windows)<br/>powrprof • ChangeDisplaySettingsEx • BatteryIOCTL • PDH RAPL/GPU<br/>CM_POWER_DATA + D3DKMT • CreateToolhelp32Snapshot • Read-Only 0x029F HID"]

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
| [`src/PowerTray.Core`](src/PowerTray.Core) | Domain models, `WindowsPercent`, 5 uncapped-clock `ProfileCatalog` policies, `BatteryRateSignResolver`, `GpuActivityClassifier`, read-only `RazerEcProtocol` (5-opcode `0x8x` GET allowlist), `AppConfig`, `DiagnosticLogger`, `DiagnosticsRedactor`, `TelemetryHistoryBuffer`. |
| [`src/PowerTray.Platform`](src/PowerTray.Platform) | Hardware/OS abstraction interfaces (`IPowerBackend`, `IDisplayBackend`, `IBatteryReader`, `IGpuMonitor`, `IThermalFanReader`, etc.) and deterministic in-memory mocks for hardware-free testing. |
| [`src/PowerTray.Safety`](src/PowerTray.Safety) | Independent default-deny `SafeCore`, transactional `SafeExecutor`, atomic `RecoveryJournal`, `CrashGuard`, and `FingerprintCache`. |
| [`src/PowerTray.Governor`](src/PowerTray.Governor) | Deterministic `AdaptiveGovernor` and asymmetric-hysteresis `DrainMonitor` (moving-average AC drain detection, workload hysteresis, dwell-time anti-flapping). |
| [`src/PowerTray.Windows`](src/PowerTray.Windows) | Documented standard-user Win32 P/Invoke backends (`powrprof.dll`, `user32.dll`, `setupapi.dll`, `cfgmgr32.dll`, `gdi32.dll`, `pdh.dll`, `hid.dll`, `kernel32.dll`). |
| [`src/PowerTray.App`](src/PowerTray.App) | Native Windows 11 WPF (`RenderMode.SoftwareOnly`) Quick Flyout, 7-tab Analytics Dashboard, custom `SparklineChart`, live Windows theme sync, and system tray host. |
| [`src/PowerTray.Cli`](src/PowerTray.Cli) | Scriptable CLI (`PowerTray.Cli.exe`) sharing the exact same `SafeCore` and `SafeExecutor` pipeline. |
| [`tests/PowerTray.Tests`](tests/PowerTray.Tests) | Zero-dependency automated test runner executing **153 unit, invariant, 2,000-case fuzz, rollback, protocol, watchdog, updater, and simulation tests**. |
| [`installer/PowerTray.iss`](installer/PowerTray.iss) | Native Inno Setup 6 standard-user Windows installer script (`PrivilegesRequired=lowest`) with restore-first uninstaller. |
| [`scripts/`](scripts) | Standard-user PowerShell installer ([`Install-PowerTray.ps1`](scripts/Install-PowerTray.ps1)) and restore-first uninstaller ([`Uninstall-PowerTray.ps1`](scripts/Uninstall-PowerTray.ps1)). |

---

## Installation Guide

**System Requirements:** Windows 11 x64 (or Windows 10 2004+ x64). No administrator account required.

### Option 1 — Native Windows Installer (Recommended for Everyone)
1. Go to [**GitHub Releases**](https://github.com/ramamoo3/Power-Tray-for-Windows/releases/latest).
2. Download **`PowerTray-Setup-<version>-x64.exe`** (self-contained Windows x64 — **no .NET runtime installation needed**; CI builds on **.NET 10 LTS**, supported through November 2028).
3. *(Optional)* Verify the download integrity and GitHub build provenance:
   ```powershell
   Get-FileHash .\PowerTray-Setup-1.3.1-x64.exe -Algorithm SHA256
   gh attestation verify .\PowerTray-Setup-1.3.1-x64.exe --repo ramamoo3/Power-Tray-for-Windows
   ```
4. Double-click **`PowerTray-Setup-1.3.1-x64.exe`** and follow the quick wizard:
   - Installs cleanly into `%LOCALAPPDATA%\Programs\PowerTray\` (no UAC prompt).
   - Creates a **Power Tray for Windows** Start Menu shortcut.
   - Registers in **Windows Settings → Apps → Installed Apps** for clean one-click uninstall.
   - Optional checkbox to start minimized in the tray with Windows.
5. On first launch, Power Tray opens in **Level 0 (Read-Only Monitoring)**. Review your live hardware metrics, then toggle **Power Control** on whenever you're ready to switch modes.

> **Note on Windows SmartScreen:** Because open-source releases are currently unsigned, Windows Defender SmartScreen may display *"Windows protected your PC"* on first run. Click **More info → Run anyway** (or verify `SHA256SUMS.txt` / build from source below).

### Option 2 — Portable ZIP (No Installation)
1. Download **`PowerTray-Portable-<version>-win-x64.zip`** from [**GitHub Releases**](https://github.com/ramamoo3/Power-Tray-for-Windows/releases/latest).
2. Extract anywhere and run **`PowerTray.exe`**.

### Option 3 — Build & Install Locally From Source
See [Building & Testing From Source](#building--testing-from-source) below, then run:
```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Install-PowerTray.ps1
```
This installs into `%LOCALAPPDATA%\Programs\PowerTray\`, creates a Start Menu shortcut, and registers **Power Tray for Windows** in **Windows Settings → Apps → Installed Apps**.

---

## Upgrading & Version Control

Power Tray for Windows follows **[Semantic Versioning (SemVer)](https://semver.org/)** (`MAJOR.MINOR.PATCH`):
- Every tagged release (`v1.0.0`, `v1.1.0`, `v1.2.0`, etc.) is built via [GitHub Actions (`.github/workflows/release.yml`)](.github/workflows/release.yml) with SHA-pinned actions, `-p:ContinuousIntegrationBuild=true`, build provenance attestation, the expanded static safety audit (`scripts/Test-StaticSafety.ps1`), installer fixture tests, and all unit tests.
- **Upgrading from `v1.1.0`:** Exit the running `v1.1.0` instance from the system tray first (it predates the `Local\PowerTray.RequestExit.<user>` graceful-exit event), then install `v1.2.0`. Your config in `%LOCALAPPDATA%\PowerTray\` is preserved and `recovery-journal.json` migrates cleanly to schema v2.

---

## Uninstalling & Emergency Restore

### Standard Uninstall
- Open **Windows Settings → Apps → Installed Apps → Power Tray for Windows → Uninstall** (or run [`scripts/Uninstall-PowerTray.ps1`](scripts/Uninstall-PowerTray.ps1)).
- **Safety guarantee:** The uninstaller automatically executes `PowerTray.Cli.exe restore --timeout-seconds 25` **before** removing binaries, restoring your original Windows power scheme, display refresh rate, and per-app HKCU GPU preferences.
- **Unreachable hardware override:** If a persistent setting (such as a Battery Care charge limit) cannot be reverted because the Razer HID device is absent or restore times out, the Inno uninstaller prompts with **No (Cancel, recommended)** vs. **Yes (Abandon restore and uninstall with warning)** (`/FORCEUNINSTALL` for silent mode), and `Uninstall-PowerTray.ps1` accepts `-ForceSkipFailedRestore`.
- User config/logs in `%LOCALAPPDATA%\PowerTray\` are preserved by default (pass `-RemoveUserData` to `Uninstall-PowerTray.ps1` to delete them too).

### Instant Emergency Restore (Anytime)
You can revert 100% of Power Tray's changes immediately in any of three ways:
1. Click **Restore** in the tray flyout or **Restore OEM Settings** in the right-click tray menu.
2. Run from PowerShell: `PowerTray.Cli.exe restore`
3. Open **Control Panel → Power Options** and select **Balanced** (your original plan is never modified or deleted).

---

## Operating Profiles & Adaptive Governor

All five profiles keep **`MaxProcessorPercent = 100%`** (zero CPU frequency capping):

| Profile | EPP (E / P-cores) | Boost Mode | Boost Policy | PCIe ASPM | Refresh Rate (if Auto-Switch On) | Battery (DC) Slot Policy | Allowed Sources |
|---|---|---|---|---|---|---|---|
| **Eco** | `85% / 85%` | `Disabled` | `0%` | Max Savings | `60 Hz` | Eco | All |
| **Portable** | `60% / 65%` | `EfficientEnabled` | `35%` | Max Savings | `60 Hz` | Portable | All |
| **Balanced** | `35% / 40%` | `EfficientEnabled` | `60%` | Moderate | Restores High Hz (`240 Hz` etc.) | Portable (when on AC) | All |
| **Compute** | `15% / 20%` | `Enabled` | `85%` | Off | Restores High Hz | Eco (never bleeds to DC) | Full OEM AC only |
| **Performance** | `0% / 0%` | `Aggressive` | `100%` | Off | Restores High Hz | Eco (never bleeds to DC) | Full OEM AC only |

### Adaptive Governor Rules
- **Battery** → `Eco` | **USB-C PD (`≤ 110W`)** → `Portable` | **Full OEM AC (light work)** → `Balanced`.
- **Full OEM AC + confirmed active AI workload** (e.g., `ollama` active runner / `llama-server` / `LM Studio` with awake dGPU for `≥ 5s`) → promotes to `Compute` and holds for `60s` between prompts so consecutive requests stay fast. Idle single-process `ollama serve` is explicitly ignored.
- **Sustained battery drain while plugged into USB-C** (`≥ 8W` rolling 30-second average) → automatically tightens EPP, Boost Mode, and Boost Policy in steps (`PowerConstrained`) using asymmetric hysteresis so it never oscillates.

---

## Command-Line Interface (`PowerTray.Cli.exe`)

| Command | Description |
|---|---|
| `PowerTray.Cli.exe --version` | Print installed version (`1.3.1`). |
| `PowerTray.Cli.exe probe --read-only [--json]` | Full read-only hardware, GPU, battery, display, and power-plan inventory (modifies nothing). |
| `PowerTray.Cli.exe status [--json]` | Live governor decision, unified power source/battery flow (class vs. flow), RAPL CPU watts, partial CPU+battery estimate (diagnostics only), temps, fans, and D0-only RTX/dGPU VRAM & holder processes. |
| `PowerTray.Cli.exe capabilities [--json]` | List verified, read-only, opt-in, and safety-disabled capabilities. |
| `PowerTray.Cli.exe battery [--json]` | Battery charge, signed flow rate, voltage, capacity, and estimated health. |
| `PowerTray.Cli.exe gpu status [--json]` | Wake-safe dGPU D-state plus live utilization %, VRAM, and active VRAM-holding processes when awake. |
| `PowerTray.Cli.exe gpu prefs [--json]` | List detected Win32 per-app HKCU GPU preferences and iGPU recommendations. |
| `PowerTray.Cli.exe profiles list [--json]` | Display all 5 Level 1 policies (EPP, Boost Mode, Boost Policy, ASPM). |
| `PowerTray.Cli.exe profile get` | Show current access level, pinned profile, and adaptive toggle. |
| `PowerTray.Cli.exe profile set <name>` | Apply `eco \| portable \| balanced \| compute \| performance` via `SafeCore` (requires Level 1). |
| `PowerTray.Cli.exe adaptive enable\|disable` | Toggle Adaptive Mode. |
| `PowerTray.Cli.exe diagnostics` | Print human-readable governor explanation and recovery journal state. |
| `PowerTray.Cli.exe export-diagnostics` | Print privacy-redacted JSON diagnostics for bug reports. |
| `PowerTray.Cli.exe restore [--timeout-seconds <N>]` | Restore original Windows power scheme, display refresh rate, and HKCU GPU preferences (default 25 s timeout). |

---

## Hardware Compatibility Matrix

| Capability | Any Windows 11 x64 Laptop | Verified Reference: Razer Blade 16 (2023, `RZ09-0483`, BIOS `2.02`) |
|---|---|---|
| Level 1 Windows Power Plans (`PERFEPP`/`PERFEPP1`/`PERFBOOSTMODE`/`PERFBOOSTPOL`) | ✅ Supported | ✅ Live-verified |
| Display Refresh-Rate Switching & Auto-Restore (`CDS_TEST`) | ✅ Supported (multi-Hz panels) | ✅ Live-verified (`60/75/100/120/240 Hz`) |
| Wake-Safe dGPU Sleep Detection + D0-Only Live % / VRAM / Holder Process | ✅ Supported (NVIDIA/AMD/Intel WDDM) | ✅ Live-verified (RTX 4080 + Intel UHD) |
| Per-App GPU Preferences + One-Click Everyday iGPU Optimizer | ✅ Supported | ✅ Live-verified |
| Standard-User RAPL CPU Package / Cores / iGPU Wattage | ✅ Intel/AMD CPUs exposing Windows Energy Meter | ✅ Live-verified (i9-13950HX) |
| Battery Rate, Health & Sign-Inversion Protection | ✅ Supported | ✅ Live-verified (incl. 60W USB-C quirk) |
| Read-Only CPU/GPU Temp + Dual Fan RPM + Auto EC Charger Wattage | ⚙️ ACPI Thermal Zone fallback | ✅ Live-verified (0x029F read-only `0x8x` HID) |
| Bounded Fan Speed + Watchdog, Battery Care (`50–100%`), Backlight, Lid Logo & Safe OEM Presets | ℹ️ Unavailable (no kernel drivers shipped) | ✅ Opt-in (`AllowAuditedOemHidControls`, OFF by default) |

---

## Building & Testing From Source

Requires [.NET 10 LTS SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (auto-detected; `.NET 8` and `.NET 6` SDKs also build cleanly locally) on Windows x64. Zero NuGet downloads required when building framework-dependent.

```powershell
git clone https://github.com/ramamoo3/Power-Tray-for-Windows.git
cd Power-Tray-for-Windows

# Build Release (.NET 10 LTS auto-detected; pass -p:PowerTrayBaseTfm=net10.0 explicitly if desired)
dotnet build PowerTray.sln -c Release

# Run all 153 automated unit, invariant, fuzz, watchdog, contrast, XAML, updater, and simulation tests
dotnet exec tests/PowerTray.Tests/bin/Release/net10.0/PowerTray.Tests.dll

# Publish portable binaries locally
dotnet publish src/PowerTray.App/PowerTray.App.csproj -c Release -o dist/PowerTray
dotnet publish src/PowerTray.Cli/PowerTray.Cli.csproj -c Release -o dist/PowerTray

# Install cleanly as a standard-user Windows app (Start Menu + Installed Apps)
powershell -ExecutionPolicy Bypass -File .\scripts\Install-PowerTray.ps1
```

To build the native Inno Setup `.exe` installer locally (requires [Inno Setup 6](https://jrsoftware.org/isinfo.php)):
```powershell
dotnet publish src/PowerTray.App/PowerTray.App.csproj -c Release -r win-x64 --self-contained true -o dist/publish-x64
dotnet publish src/PowerTray.Cli/PowerTray.Cli.csproj -c Release -r win-x64 --self-contained true -o dist/publish-x64
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\PowerTray.iss
```

---

## What We've Built vs. Public Roadmap

### Completed & Shipped (`v1.0.0` – `v1.3.1`)
- [x] Standard-user native Windows 11 tray flyout & 7-tab resizable Analytics Dashboard (live Light/Dark + Accent sync)
- [x] Zero-dependency `SafeCore` default-deny gate, atomic `RecoveryJournal`, `CrashGuard`, and hardware/BIOS `FingerprintCache`
- [x] 5 uncapped-clock operating profiles (`Eco`, `Portable`, `Balanced`, `Compute`, `Performance`) with separated AC/DC power slots and `PERFBOOSTPOL` tuning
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

### Scope of Restore, Hidden Watchdog & Safe Downgrade

- **Restore changes…** previews recorded resources and restores only Power Tray's own entries (verifying already-restored items without replay and keeping unavailable/mismatched/corrupt items pending for retry).
- **Hidden manual fan watchdog:** Supervised even when minimized (`≥82°C CPU`, `≥78°C GPU`, or `≥10s` stale on either sensor). No software can guarantee an Auto write after sudden power loss or forced termination; prewritten journal obligations reconcile on next launch.
- **Downgrade warning:** Do **not** downgrade to `v1.1.0` while a v2 recovery journal has pending/unresolved obligations. Run `PowerTray.Cli.exe restore` (exit code `0`) first.
- [x] Audited strictly read-only Razer Blade 16 (`0x029F`) EC thermal/fan/charger reader + universal ACPI fallback
- [x] Razer 60W USB-C ACPI battery sign-inversion protection (`BatteryRateSignResolver`)
- [x] Off-UI-thread background worker, 15s idle throttling, `CreateToolhelp32Snapshot`, batched `SparklineChart`, working-set trimming, S0ix sleep/resume HID cleanup, and `750 ms` USB-C debounce
- [x] Single-instance bring-to-front, dynamic right-click tray menu with checkmarks, rolling redacted diagnostic log (`2 MB` cap)
- [x] Native Inno Setup `.exe` installer, manifest-based PowerShell standard-user installer/uninstaller, GitHub Actions CI + attested tag-based Releases, and **153 automated tests** (+ 11 installer fixture tests)
- [x] **v1.2.0 — Safety Hardening, Accessibility, Version Badges & In-App Updater:** Dedicated `PowerTray.ThermalWatchdog` thread (`<= 2s` poll cap, firmware-only temp gating), deadlock-free `RecoveryJournal` v2 lock order, shutdown re-entry & `SessionEnding` budget guards, `ResumeAfterCancelledShutdown`, WCAG `>= 4.5:1` contrast with Windows 11 accent default, high-contrast keyboard focus rings, `<RadioButton>` mode selector, live watchdog / external EC Manual badges, `PbPrimaryButton` crash fix, clickable version badges + opt-in SHA-256-verified GitHub Releases updater, and `scripts/Test-StaticSafety.ps1`.
- [x] **v1.2.1 — Dense Single-Glance Tray Dashboard & Corner/Contrast Polish:** Removed buried accordions in `QuickFlyoutWindow` (`456 DIP` single-glance view), fixed `SizeChanged` taskbar edge re-anchoring (`ReanchorToTaskbar()`), fixed `PbInteractiveTile` dark-mode black text, switched to native Win11 DWM rounded corners/border (`DWMWA_BORDER_COLOR`), and moved the master `Power control` toggle + clickable version badge into the header bar.
- [x] **v1.2.2 — Live Audit Polish:** Extended Battery Care `0x0792` read-back polling to `4 s` with raw hex diagnostics, added `±0.2 W` AC trickle deadband, clarified Level 1 idle headline copy, and tokenized `DashboardWindow.xaml` typography to whole-pixel `PbFont*` tokens.
- [x] **v1.2.3 — Smooth Hidden Scrolling:** Hid visible scrollbars across all windows/dropdowns (`VerticalScrollBarVisibility="Hidden"`) and added global damped `PreviewMouseWheel` scrolling (`delta * 0.22`, clamped `±36 px/event`, innermost scrollable view).
- [x] **v1.2.4 — Power Breakdown, Live dGPU/VRAM Graphs & Compact Tray:** Added `Use:` / `In:` stats alongside the cumulative `+/- W` readout on Dashboard and Flyout, added D0-only wake-safe NVML GPU power/limit/temp monitoring, replaced the blind `dGPU Awake` tile with dual-series **dGPU** (`Usage %` + `Power %` line) and **VRAM** sparklines, compacted refresh-rate pills to single-line `60 / 120 / 240 Hz`, and removed keyboard backlight controls from the tray flyout (kept in Settings).
- [x] **v1.3.0 (Public Beta) — External Audit Hardening:** Migrated CI/Release to **.NET 10 LTS** (auto-detected via `Directory.Build.props`), eliminated `${{ ... }}` injection in `release.yml`, added `.github/CODEOWNERS` and golden call-site + 5-opcode enum gates in `scripts/Test-StaticSafety.ps1`, made the updater fail closed without a detached ECDSA P-256 signature (`SHA256SUMS.txt.sig`) with Inno-aware updates, narrowed CDN redirects, `ETag` caching & rate-limit fallback, added uninstaller timeout + explicit override escape hatches (`--timeout-seconds`, `-ForceSkipFailedRestore`, `/FORCEUNINSTALL`), wrapped `ExitApplicationCore` in a top-level crash/cleanup guard, added Synapse dual-EC coexistence advisory & external-Auto yield, fixed the fan-coordinator race test deterministically, and reconciled `SECURITY.md`, `README.md`, and `docs/SAFETY_AUDIT.md`.
- [x] **v1.3.1 (Public Beta) — Post-Audit Bugfix Pass:** Fixed NVML/PDH handle release when hidden to tray with `AdaptiveEnabled == false` and on `CollectInventory()`, removed bare `"nvml.dll"` DLL search-order fallback, enforced both-zone EC Auto verification + atomic `RecoveryJournal` clearing on external-Auto yield, hardened `BuildInnoUpdaterScript` (`/DIR=` + failure recovery relaunch), signaled `_shutdownSignal` in `ExitApplicationCore`'s `catch` path, flushed `Console.Error` on CLI restore timeout, and expanded the suite to **153 tests**.

### Planned Next (Roadmap)
- [ ] **v1.1 — Ultra-Lean Pure Win32 Tray Host:** Replace `UseWindowsForms=true` (`NotifyIcon`/`ContextMenuStrip`) with a pure Win32 `Shell_NotifyIconW` + native WPF menu to cut steady-state tray memory by another ~20–30 MB.
- [ ] **v1.1 — WinGet Distribution:** Submit official `winget` community manifest (`winget install ramamoo3.PowerTray`).
- [ ] **v1.2 — Multi-OEM Read-Only Sensor Backends:** Community-verified, strictly read-only EC/WMI thermal, fan, and charger telemetry plugins for additional laptop families (Razer Blade 14/15/18, Lenovo ThinkPad/Legion, Dell XPS, ASUS, Framework).
- [ ] **v1.2 — Per-Profile Custom Target Presets & Display Brightness Policies:** Optional user-editable profile targets and AC/USB-C/Battery brightness targets without overriding manual adjustments.
- [x] **v1.1.0 — Apple macOS Sequoia HIG Redesign & Expanded Control Center Tray:** Complete A-to-Z macOS Sequoia Light/Dark UI (`ThemeManager`, `App.xaml`, `SparklineChart`, `TrayMenuRenderer`, `QuickFlyoutWindow`, `DashboardWindow`) with inline Hz pills, collapsible Fan/Battery Care/Backlight drawer, and optional Windows Accent Color sync.
- [x] **v1.1.0 — Opt-In Audited Razer Blade 16 (`0x029F`) HID Controls:** Bounded fan speed (`2,000–5,000 RPM` + `≥82°C CPU / ≥78°C GPU` watchdog auto-revert to OEM Auto), Battery Care charge limit (`50–100%`), keyboard backlight, lid logo power, and safe OEM presets (`Silent`/`Balanced`/`Performance [AC]`).
- [x] **v1.1.0 — Startup Registry Sync & Log Cleanup:** Live `HKCU\...\Run\PowerTray` sync on startup and duplicate `[STARTUP]` log removal.
- [ ] **v1.3 — Code Signing:** Authenticode signing via open-source signing certificate (e.g., SignPath) to eliminate Windows SmartScreen warnings.

---

## Contributing & Security

- Read [`CONTRIBUTING.md`](CONTRIBUTING.md) before opening a pull request. All PRs must pass the automated CI safety audit (`0` NuGet dependencies, `AllowUnsafeBlocks = false`, `asInvoker`, `0` warnings, and all unit tests).
- Read [`SECURITY.md`](SECURITY.md) for our hardware safety commitments and how to report security/safety issues with redacted diagnostics.
- Additional engineering reports live in [`docs/SAFETY_AUDIT.md`](docs/SAFETY_AUDIT.md), [`docs/SAFETY_CHECKLIST.md`](docs/SAFETY_CHECKLIST.md), and [`docs/HARDWARE_REPORT.md`](docs/HARDWARE_REPORT.md).

---

## License & Acknowledgments

Licensed under the **[Apache License 2.0](LICENSE)**. See [`NOTICE`](NOTICE) for full third-party provenance and research attributions.
