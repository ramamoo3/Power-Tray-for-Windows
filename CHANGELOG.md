# Changelog

All notable changes to **Power Tray for Windows** are documented in this file.
This project adheres to [Semantic Versioning](https://semver.org/).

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
