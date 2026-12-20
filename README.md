<div align="center">
  <img src="assets/branding/powertray-icon-128.png" alt="Power Tray for Windows Logo" width="84" height="84" />
  <h1>Power Tray for Windows</h1>
  <p><strong>Performance without waste.</strong><br/>
  A lightweight, native, local-first Windows 11 system-tray power manager and live hardware analytics utility.</p>

  <p>
    <a href="https://github.com/ramamoo3/Power-Tray-for-Windows/releases"><img src="https://img.shields.io/github/v/release/ramamoo3/Power-Tray-for-Windows?style=flat-square&color=44D62C" alt="Latest Release" /></a>
    <a href="https://github.com/ramamoo3/Power-Tray-for-Windows/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/ramamoo3/Power-Tray-for-Windows/ci.yml?style=flat-square&label=CI%20%26%2085%20Tests" alt="CI Status" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-blue?style=flat-square" alt="Apache 2.0 License" /></a>
    <img src="https://img.shields.io/badge/Windows-11%20x64-0078D4?style=flat-square" alt="Windows 11 x64" />
    <img src="https://img.shields.io/badge/NuGet%20Dependencies-0-success?style=flat-square" alt="Zero Dependencies" />
    <img src="https://img.shields.io/badge/Admin%20Required-No%20(Standard%20User)-brightgreen?style=flat-square" alt="Standard User" />
  </p>
</div>

---

## Why Power Tray for Windows?

High-performance Windows laptops (gaming laptops and mobile workstations with HX-series CPUs and RTX discrete GPUs) often behave like plugged-in desktops even when you are simply browsing 80 Chrome tabs, using coding agents, chatting, or listening to music:

- Aggressive OEM defaults spike CPU boost constantly, heat up your lap, and spin fans loudly during light web work.
- Background tray utilities quietly hold a few megabytes of VRAM on your discrete GPU, preventing NVIDIA Optimus / AMD Switchable Graphics from letting the dGPU enter `D3` sleep.
- Plugging into a portable **60W–100W USB-C Power Delivery charger** can result in unexpected battery drain unless power policies, boost aggressiveness, display refresh rate, and per-app GPU routing are coordinated cleanly.
- Traditional OEM control suites consume hundreds of megabytes of background RAM, require cloud accounts, and lock you into opaque presets.

**Power Tray for Windows** bridges the gap between workstation hardware and cool, quiet everyday portability — **without ever touching voltages, overclocking, undervolting, BIOS/EC firmware, or installing risky kernel drivers**.

- **Native Windows 11 Look & Feel:** Follows your live Windows Light/Dark theme and Windows Accent Color automatically (inspired by PowerToys, Twinkle Tray, and G-Helper).
- **Zero Hardware Risk:** Runs strictly as a standard user (`asInvoker`), creates its own reversible `"Power Tray"` Windows power scheme (leaving your original `Balanced` plan untouched), and validates every single action through an independent default-deny `SafeCore` gate.
- **Zero Cloud, Zero Telemetry, Zero Third-Party Packages:** `0` external NuGet dependencies, `AllowUnsafeBlocks = false`, `TreatWarningsAsErrors = true`, and zero outbound network calls.

---

## Table of Contents

- [Key Features Built in v1.0.0](#key-features-built-in-v100)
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

## Key Features Built in v1.0.0

### 1. Compact System-Tray Quick Flyout (G-Helper-Style)
- Left-click the lightning-bolt tray icon from anywhere to view live power flow, CPU, RAM, discrete GPU status, display refresh rate, temperatures, and fan RPMs.
- Switch between **Eco**, **Portable**, **Balanced**, **Compute**, and **Performance** modes, toggle **Adaptive Mode**, pick your charger type (`Auto`, `100W USB-C PD`, `<100W USB-C`, `OEM Full-Power AC`), or switch display refresh rates in one click.
- **Dynamic Right-Click Tray Menu:** Shows a live status header (`AC/USB-C • Battery % • ±W • CPU W`), custom Light/Dark accent checkmarks on the active mode, Adaptive Mode toggle, Power Control pause/resume toggle, and instant **Restore OEM Settings**.
- **Single-Instance Bring-to-Front:** Re-launching Power Tray from the Start Menu brings up the existing Quick Panel silently instead of spawning duplicate instances or modal popups.

### 2. Full Task-Manager-Style Live Analytics Dashboard
Seven clean, resizable native Windows 11 views (`Analytics`, `Thermals & Fans`, `Power & Modes`, `GPU & Apps`, `Battery`, `Diagnostics`, `Settings`):
- **Live Signed Power Flow Chart:** Green (`▲ +W`) when positively charging, red (`▼ -W`) when discharging, neutral (`● 0.0 W`) when full or held at a charge cap — rendered via custom zero-GPU `DrawingContext` batched geometries (`SparklineChart`).
- **Live Battery Percentage Trend (`0–100%`):** Tracks session battery delta (`Start% → Now%`) alongside estimated remaining runtime and battery health estimates.
- **Hardware-Measured CPU Package Wattage (Standard User, Zero WinRing0):** Reads Windows 11's native `\Energy Meter(RAPL_Package0_PKG / PP0 / PP1)\Power` PDH counters to show live **CPU Package, CPU Cores, and iGPU watts**, plus a mathematically verified lower bound for charger input (`≥ CPU + Battery Charge W`).
- **Live CPU % / Effective GHz & Physical RAM Graphs:** Combines `GetSystemTimes`, `CallNtPowerInformation(ProcessorInformation)`, Task Manager's PDH `% Processor Performance` counter, and `GlobalMemoryStatusEx`.

### 3. Wake-Safe Discrete GPU Monitor & Exact Wake-Culprit Detection
- **100% Wake-Safe Baseline:** Uses Windows PnP `DEVPKEY_Device_PowerData` (`CM_POWER_DATA`) and `EnumDisplayDevicesW` to distinguish `Sleeping (D3)`, `Awake (D0)`, `Active (D0)`, and `External Display`. Power Tray forces `RenderMode.SoftwareOnly` before creating any WPF window and **never loads NVML or initializes Direct3D/DXGI**.
- **D0-Only Live GPU % + Dedicated VRAM + Culprit Processes:** **Strictly only** when `CM_POWER_DATA` confirms your discrete GPU is already awake in `D0`, Power Tray maps the adapter LUID via native WDDM `D3DKMTEnumAdapters2` and queries LUID-scoped DxgKrnl PDH counters to show:
  - Live GPU utilization % (Task Manager engine-max formula)
  - Dedicated VRAM used / total (e.g., `4 MB / 11.7 GB`)
  - **The exact processes holding VRAM on your dGPU** (e.g., `Held by: lghub_system_tray (5 MB)`) — immediately exposing hidden tray apps preventing GPU sleep!
  - The instant the dGPU enters `Sleeping (D3)`, all GPU PDH handles are closed immediately.
- **Per-App Graphics Preferences + One-Click *"Optimize Everyday Apps (iGPU)"*:** Auto-detects everyday Win32 apps (`Chrome`, `Edge`, `Brave`, `Firefox`, `Spotify`, `VS Code`, `Cursor`, `Antigravity`, `Discord`, `Slack`, `Notion`, `Obsidian`, `Logitech G HUB Tray`) while keeping local AI & 3D apps (`Ollama`, `LM Studio`, `Whisper Windows`, `Blender`, `Fusion 360`, games) untouched. Every HKCU registry change preserves extra Windows flags (e.g., `AutoHDREnable=0;`) and is 100% reversible via **Restore Defaults**.

### 4. Uncapped-Clock Power Control & Smart Display Refresh Switching
- **Zero Frequency Capping:** Every profile keeps `PROCTHROTTLEMAX = 100%` so your laptop never artificially caps peak CPU speed. Efficiency comes from tuning Windows' native Intel/AMD **Energy Performance Preference (`PERFEPP` & Hybrid P-core `PERFEPP1`)**, **Boost Mode (`PERFBOOSTMODE`)**, **Boost Policy (`PERFBOOSTPOL`)**, and **PCIe ASPM**.
- **AC vs. DC Policy Separation:** High-power profiles (`Compute`, `Performance`) **never** write aggressive settings into the Battery (DC) slot (DC always retains `Eco`), and `Balanced` on AC keeps `Portable` in the DC slot so unplugging stays cool immediately.
- **Auto-Switch & Auto-Restore Refresh Rate:** Opt-in display switching (`EnumDisplaySettingsEx` + `CDS_TEST` pre-validation) drops to `60 Hz` in `Eco`/`Portable` and **automatically restores your preferred high refresh rate (e.g. `240 Hz`)** when switching back to `Balanced`, `Compute`, or `Performance`.

### 5. Read-Only Thermals, Fan Tachometers & ACPI Battery Sign Protection
- **Razer Blade 16 (2023, `RZ09-0483`, PID `0x029F`) Read-Only EC Telemetry:** Uses a compile-time + runtime allowlist restricted exclusively to 5 audited HID `GET` (`0x8x`) opcodes (`0x0084`, `0x0d82`, `0x0d85`, `0x0d88`, `0x078c`) with zero EC write opcodes in the entire binary. Reads EC CPU/GPU temps (zero GPU wake), dual fan RPMs, OEM Auto/Manual fan mode (alerting you if fans are stuck at high manual RPM while cool), and negotiated USB-C vs. main OEM charger wattage.
- **Universal ACPI Fallback:** On all other Windows 11 laptops, falls back cleanly to documented Windows PDH ACPI Thermal Zones (`\Thermal Zone Information(*)\High Precision Temperature`).
- **ACPI Battery Sign-Inversion Protection (`BatteryRateSignResolver`):** Catches firmware quirks (such as Razer Blade 16 on 60W USB-C reporting positive unsigned `mW` while draining) by combining `IsOnAcPower`, `SystemBatteryState.Discharging`, and a rolling 30-second physical `RemainingCapacity (mWh)` trend (`±2 mWh` over `≥ 3s`).

### 6. Ultra-Low Background Footprint & Sleep/Resume Resilience
- **Off-UI-Thread Background Worker:** All Win32/HID/PDH/process work runs on a single serialized `BelowNormal` worker thread — zero UI stalls.
- **Idle & Tray Throttling:** Automatically relaxes polling to `15s` on user idle (`GetLastInputInfo`) or screen lock (`SessionLock`), pauses EC temp/fan queries when minimized to tray, replaces `Process.GetProcesses()` with zero-handle Win32 `CreateToolhelp32Snapshot`, caches static GPU/battery metadata, memoizes tray icons, renders only the visible dashboard tab, and trims idle WPF software backbuffer pages when hidden to tray.
- **Modern Standby (S0ix) & USB-C Debounce:** Closes USB HID handles cleanly on `Suspend`, re-opens fresh on `Resume`, and debounces rapid `PowerModes.StatusChange` USB-C PD renegotiation bursts (`750 ms`).

---

## Hardware Safety & Privilege Model

Power Tray enforces a strict, compile-time and runtime access hierarchy:

| Access Tier | Status in v1.0.0 | Scope |
|---|---|---|
| **Level 0 — Read-Only Monitoring** | **Default on first launch** | Hardware discovery, battery, RAPL CPU power, wake-safe dGPU state/VRAM, read-only EC/ACPI sensors, conflict detection, redacted diagnostics. **Writes zero Windows settings.** |
| **Level 1 — Windows Safe Control** | **Explicit user opt-in** | Separate duplicated `"Power Tray"` Windows power scheme (`PERFEPP`/`PERFEPP1`/`PERFBOOSTMODE`/`PERFBOOSTPOL`/`PCIE_ASPM`) or Balanced+Overlay, `CDS_TEST`-validated refresh rate, opt-in HKCU per-app GPU preferences. |
| **Level 2 — Audited OEM Controls** | **Disabled & Blocked** | Reserved boundary for future independently audited OEM controls (e.g., OEM charge limits). Rejected by `SafeCore` in v1.0.0. |
| **Level 3 — Direct Hardware / Risky Ops** | **Permanently Non-Existent** | **NEVER implemented:** raw MSRs, voltage control, undervolting, overclocking, BIOS/EC flashing, WinRing0/kernel drivers, Device Manager GPU disabling, custom fan curves, thermal protection disabling. |

### Defense-in-Depth Safeguards
1. **`SafeCore` Default-Deny Validation Gate:** Sits between the UI/Governor and every Windows backend. Blocks writes if Access Level ≠ Level 1, hardware/BIOS fingerprint changed, `RecoveryJournal` is unwritable, telemetry is stale, a conflicting active power controller (`ThrottleStop`, `Intel XTU UI`, `G-Helper`, `razer-ctl`) is running, or a high-power profile is requested on battery/limited USB-C.
2. **Atomic Write-Before-Apply `RecoveryJournal`:** Snapshots your original active Windows scheme, power overlays, display refresh rate, and raw HKCU GPU registry strings to `%LOCALAPPDATA%\PowerTray\recovery-journal.json` **before** applying any change, and verifies every write by read-back (rolling back immediately on mismatch).
3. **`CrashGuard` Anti-Bootloop Protection:** After 3 consecutive unclean exits, Power Tray automatically drops to **Level 0 Read-Only Monitoring** so it can never repeatedly apply a faulty policy.
4. **Coexistence Mode:** Detects OEM background services (`RazerAppEngine`, factory `XtuService`, etc.) read-only without ever stopping, disabling, or uninstalling them.
5. **Privacy-Redacted Rolling Logs:** Operational lifecycle logs (`%LOCALAPPDATA%\PowerTray\logs\powertray.log`, capped at `2 MB` + `.1` archive) and JSON diagnostic exports automatically strip your Windows username, hostname, and profile paths.

---

## System Architecture

```mermaid
flowchart TD
    UI["Presentation Layer<br/>PowerTray.App (WPF SoftwareOnly + Win32 Tray)<br/>QuickFlyout • 7-Tab Dashboard • CLI (PowerTray.Cli)"]
    CTRL["Application Control<br/>AppController (Single Background Worker • 750ms Debounce • S0ix)"]
    GOV["Policy & Governor Layer<br/>PowerTray.Governor (AdaptiveGovernor • DrainMonitor • Hysteresis)"]
    SAFE["Safety & Transactional Layer<br/>PowerTray.Safety (SafeCore Default-Deny • SafeExecutor • RecoveryJournal • CrashGuard)"]
    PLAT["Platform Abstractions<br/>PowerTray.Platform (Interfaces + In-Memory Mocks for 85 Unit Tests)"]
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
| [`tests/PowerTray.Tests`](tests/PowerTray.Tests) | Zero-dependency automated test runner executing **85 unit, invariant, 2,000-case fuzz, rollback, protocol, and simulation tests**. |
| [`installer/PowerTray.iss`](installer/PowerTray.iss) | Native Inno Setup 6 standard-user Windows installer script (`PrivilegesRequired=lowest`) with restore-first uninstaller. |
| [`scripts/`](scripts) | Standard-user PowerShell installer ([`Install-PowerTray.ps1`](scripts/Install-PowerTray.ps1)) and restore-first uninstaller ([`Uninstall-PowerTray.ps1`](scripts/Uninstall-PowerTray.ps1)). |

---

## Installation Guide

**System Requirements:** Windows 11 x64 (or Windows 10 2004+ x64). No administrator account required.

### Option 1 — Native Windows Installer (Recommended for Everyone)
1. Go to [**GitHub Releases**](https://github.com/ramamoo3/Power-Tray-for-Windows/releases/latest).
2. Download **`PowerTray-Setup-<version>-x64.exe`** (self-contained `.NET 8 LTS` — **no .NET runtime installation needed**).
3. *(Optional)* Verify the download integrity against **`SHA256SUMS.txt`**:
   ```powershell
   Get-FileHash .\PowerTray-Setup-1.0.0-x64.exe -Algorithm SHA256
   ```
4. Double-click **`PowerTray-Setup-1.0.0-x64.exe`** and follow the quick wizard:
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
- Every tagged release (`v1.0.0`, `v1.1.0`, etc.) is built reproducibly via [GitHub Actions (`.github/workflows/release.yml`)](.github/workflows/release.yml) after passing the static safety audit and all automated tests.
- **How to upgrade:** Download and run the newest `PowerTray-Setup-<version>-x64.exe` from [**Releases**](https://github.com/ramamoo3/Power-Tray-for-Windows/releases) (or click **Settings → Check GitHub Releases** inside the app — strictly user-clicked, zero automatic background checks). The installer gracefully stops the old version, upgrades binaries in place, preserves your config in `%LOCALAPPDATA%\PowerTray\`, and keeps your Start-with-Windows path valid.

---

## Uninstalling & Emergency Restore

### Standard Uninstall
- Open **Windows Settings → Apps → Installed Apps → Power Tray for Windows → Uninstall** (or run [`scripts/Uninstall-PowerTray.ps1`](scripts/Uninstall-PowerTray.ps1)).
- **Safety guarantee:** The uninstaller automatically executes `PowerTray.Cli.exe restore` **before** removing binaries, restoring your original Windows power scheme, display refresh rate, and per-app HKCU GPU preferences.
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
| `PowerTray.Cli.exe --version` | Print installed version (`1.0.0`). |
| `PowerTray.Cli.exe probe --read-only [--json]` | Full read-only hardware, GPU, battery, display, and power-plan inventory (modifies nothing). |
| `PowerTray.Cli.exe status [--json]` | Live governor decision, battery rate, RAPL CPU watts, verified min charger draw, temps, fans, and D0-only RTX/dGPU VRAM & holder processes. |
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
| `PowerTray.Cli.exe restore` | Restore original Windows power scheme, display refresh rate, and HKCU GPU preferences. |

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

---

## Building & Testing From Source

Requires [.NET 8 LTS SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or .NET 6 SDK) on Windows x64. Zero NuGet downloads required when building framework-dependent.

```powershell
git clone https://github.com/ramamoo3/Power-Tray-for-Windows.git
cd Power-Tray-for-Windows

# Build Release (with .NET 8 SDK pass -p:PowerTrayBaseTfm=net8.0; with .NET 6 SDK omit it)
dotnet build PowerTray.sln -c Release -p:PowerTrayBaseTfm=net8.0

# Run all 85 automated unit, invariant, fuzz, and simulation tests
dotnet exec tests/PowerTray.Tests/bin/Release/net8.0/PowerTray.Tests.dll

# Publish portable binaries locally
dotnet publish src/PowerTray.App/PowerTray.App.csproj -c Release -o dist/PowerTray -p:PowerTrayBaseTfm=net8.0
dotnet publish src/PowerTray.Cli/PowerTray.Cli.csproj -c Release -o dist/PowerTray -p:PowerTrayBaseTfm=net8.0

# Install cleanly as a standard-user Windows app (Start Menu + Installed Apps)
powershell -ExecutionPolicy Bypass -File .\scripts\Install-PowerTray.ps1
```

To build the native Inno Setup `.exe` installer locally (requires [Inno Setup 6](https://jrsoftware.org/isinfo.php)):
```powershell
dotnet publish src/PowerTray.App/PowerTray.App.csproj -c Release -r win-x64 --self-contained true -o dist/publish-x64 -p:PowerTrayBaseTfm=net8.0
dotnet publish src/PowerTray.Cli/PowerTray.Cli.csproj -c Release -r win-x64 --self-contained true -o dist/publish-x64 -p:PowerTrayBaseTfm=net8.0
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\PowerTray.iss
```

---

## What We've Built vs. Public Roadmap

### Completed & Shipped (`v1.0.0`)
- [x] Standard-user native Windows 11 tray flyout & 7-tab resizable Analytics Dashboard (live Light/Dark + Accent sync)
- [x] Zero-dependency `SafeCore` default-deny gate, atomic `RecoveryJournal`, `CrashGuard`, and hardware/BIOS `FingerprintCache`
- [x] 5 uncapped-clock operating profiles (`Eco`, `Portable`, `Balanced`, `Compute`, `Performance`) with separated AC/DC power slots and `PERFBOOSTPOL` tuning
- [x] Deterministic `AdaptiveGovernor` with asymmetric-hysteresis USB-C drain protection and modern Ollama v0.5+ active-runner detection
- [x] Auto-switch & auto-restore display refresh rate (`CDS_TEST` pre-validated)
- [x] Wake-safe dGPU D0/D3 monitor + D0-only WDDM/PDH live GPU %, Dedicated VRAM, and active VRAM-holding process detection
- [x] Expanded per-app GPU store + reversible one-click **Optimize Everyday Apps (iGPU)** button
- [x] Standard-user Windows RAPL CPU Package / Cores / iGPU wattage + verified minimum charger draw
- [x] Audited strictly read-only Razer Blade 16 (`0x029F`) EC thermal/fan/charger reader + universal ACPI fallback
- [x] Razer 60W USB-C ACPI battery sign-inversion protection (`BatteryRateSignResolver`)
- [x] Off-UI-thread background worker, 15s idle throttling, `CreateToolhelp32Snapshot`, batched `SparklineChart`, working-set trimming, S0ix sleep/resume HID cleanup, and `750 ms` USB-C debounce
- [x] Single-instance bring-to-front, dynamic right-click tray menu with checkmarks, rolling redacted diagnostic log (`2 MB` cap)
- [x] Native Inno Setup `.exe` installer, PowerShell standard-user installer/uninstaller, GitHub Actions CI + automated tag-based Releases, and **85 automated tests**

### Planned Next (Roadmap)
- [ ] **v1.1 — Ultra-Lean Pure Win32 Tray Host:** Replace `UseWindowsForms=true` (`NotifyIcon`/`ContextMenuStrip`) with a pure Win32 `Shell_NotifyIconW` + native WPF menu to cut steady-state tray memory by another ~20–30 MB.
- [ ] **v1.1 — WinGet Distribution:** Submit official `winget` community manifest (`winget install ramamoo3.PowerTray`).
- [ ] **v1.2 — Multi-OEM Read-Only Sensor Backends:** Community-verified, strictly read-only EC/WMI thermal, fan, and charger telemetry plugins for additional laptop families (Razer Blade 14/15/18, Lenovo ThinkPad/Legion, Dell XPS, ASUS, Framework).
- [ ] **v1.2 — Per-Profile Custom Target Presets & Display Brightness Policies:** Optional user-editable profile targets and AC/USB-C/Battery brightness targets without overriding manual adjustments.
- [ ] **v1.3 — Independently Audited Level 2 Opt-In Controls (Strict Safety Gate):** Separately audited, opt-in OEM battery charge threshold (e.g., 80% cap) and safe **"Return Fans to OEM Auto"** reset on explicitly verified firmware models — never custom fan curves, never undervolting/overclocking.
- [ ] **v1.3 — Code Signing:** Authenticode signing via open-source signing certificate (e.g., SignPath) to eliminate Windows SmartScreen warnings.

---

## Contributing & Security

- Read [`CONTRIBUTING.md`](CONTRIBUTING.md) before opening a pull request. All PRs must pass the automated CI safety audit (`0` NuGet dependencies, `AllowUnsafeBlocks = false`, `asInvoker`, `0` warnings, and all unit tests).
- Read [`SECURITY.md`](SECURITY.md) for our hardware safety commitments and how to report security/safety issues with redacted diagnostics.
- Additional engineering reports live in [`docs/SAFETY_AUDIT.md`](docs/SAFETY_AUDIT.md), [`docs/SAFETY_CHECKLIST.md`](docs/SAFETY_CHECKLIST.md), and [`docs/HARDWARE_REPORT.md`](docs/HARDWARE_REPORT.md).

---

## License & Acknowledgments

Licensed under the **[Apache License 2.0](LICENSE)**. See [`NOTICE`](NOTICE) for full third-party provenance and research attributions.
