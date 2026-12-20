# Changelog

All notable changes to **Power Tray for Windows** are documented in this file.
This project adheres to [Semantic Versioning](https://semver.org/).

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
