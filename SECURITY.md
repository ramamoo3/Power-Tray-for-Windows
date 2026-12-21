# Security & Hardware Safety Policy

## Release Maturity (Public Beta)

Power Tray for Windows is currently a **Public Beta**. Hardware-specific verification covers a single reference laptop (**Razer Blade 16 2023, `RZ09-0483`, BIOS `2.02`**). Automated tests run against fakes and temporary directories; physical multi-machine verification and the 17-item [`docs/SAFETY_CHECKLIST.md`](docs/SAFETY_CHECKLIST.md) remain ongoing. Releases are not yet Authenticode-signed or detached-ECDSA-signed.

## Core Safety Commitments

**Power Tray for Windows** is architected around a strict **Hardware Safety Directive**:

- Runs exclusively as a standard user (`asInvoker`). Zero administrator elevation required or requested.
- Zero custom or third-party kernel drivers (no WinRing0 or equivalent).
- Zero third-party NuGet packages (`0` external runtime dependencies).
- Zero `unsafe` code blocks (`AllowUnsafeBlocks = false`).
- Zero raw MSR, register, voltage, overclocking, or undervolting operations.
- Zero CPU or GPU frequency capping (`PROCTHROTTLEMAX = 100%` on all profiles).
- Zero BIOS or embedded-controller firmware flashing or firmware image modification.
- Zero Razer/OEM HID writes by default. Opt-in controls (`AllowAuditedOemHidControls`, OFF by default) are restricted strictly to 5 compile-time-allowlisted and CI-audited standard-user opcodes (`0x0d02`, `0x0d01`, `0x0712`, `0x0303`, `0x0300`) on verified Razer Blade 16 (`VID_1532 PID_029F`) only — excluding `0x0004` Driver mode, `0x0d07` boost/overclock, and `0x070f` PMC bitfield. **Note:** Battery Care (`0x0712`) persists inside EC firmware until explicitly reset; if you uninstall while the HID device is unavailable, the uninstaller warns and requires explicit override.
- Zero forced Device Manager GPU disabling and zero Direct3D GPU contexts (`RenderMode.SoftwareOnly`). Read-only `nvml.dll` power/temperature telemetry is loaded **strictly** while `CM_POWER_DATA` confirms an awake `D0` NVIDIA discrete GPU and the UI is visible; `nvmlShutdown()` is called immediately on `D3` sleep, hidden background polling, suspend, or dispose.
- Zero manual `0 RPM` fan shutoff and zero unguarded fan overrides: manual fan speed (only when explicitly opted in on `0x029F`) is bounded to `2,000–5,000 RPM` and guarded by `OemThermalWatchdog`, which automatically reverts fans to OEM `Auto` at `≥ 82 °C` CPU, `≥ 78 °C` GPU, missing/disabled temp telemetry (`≥ 10 s`), Sleep/Resume, Restore, or clean exit. Because manual RPM is intended for cool light workloads, reverting to Auto under heavy load is **intentional** — Power Tray does not auto-re-enter manual mode afterward.
- Zero background network calls by default, zero cloud accounts, and zero usage telemetry uploads. The **only** network code is the opt-in GitHub Releases update checker (`AutoCheckForUpdates` defaults to `false`, with `ETag` caching and redirect fallback when rate-limited). Automatic in-app installation **fails closed** until a detached ECDSA P-256 signing public key is pinned and releases ship `SHA256SUMS.txt.sig`.
- Zero modification or deletion of your original Windows power schemes or OEM services. Note that if you enable opt-in Razer OEM HID controls while Razer Synapse is running, avoid changing fan, preset, or battery-limit settings in both tools simultaneously; Power Tray yields supervision if an external controller switches fans back to Auto.
- Default-deny `SafeCore` gate validates every write before execution; `RecoveryJournal` v2 records rollback state atomically; `CrashGuard` drops to Level 0 after 3 unclean exits.
- First launch always defaults to **Level 0 (Read-Only Monitoring)**.

## Emergency Restore

If you ever observe unexpected power behavior or a failed rollback:

1. Click **Restore** in Power Tray's Quick Panel (or right-click tray → **Restore OEM Settings**), or run:
   ```powershell
   PowerTray.Cli.exe restore
   ```
   *(Supports `--timeout-seconds <N>`, default `25`.)*
2. Alternatively, open **Control Panel → Power Options** and select **Balanced** (Power Tray never modifies or deletes your original power plan).

## Reporting a Security or Safety Issue

Please open a GitHub Security Advisory (or issue) on [Power-Tray-for-Windows](https://github.com/ramamoo3/Power-Tray-for-Windows) and include redacted diagnostics generated via:
```powershell
PowerTray.Cli.exe export-diagnostics
```
*(Usernames, machine names, and local profile paths are stripped automatically.)*
