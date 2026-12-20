# Security & Hardware Safety Policy

## Core Safety Commitments

**Power Tray for Windows** is architected around a strict **Hardware Safety Directive**:

- Runs exclusively as a standard user (`asInvoker`). Zero administrator elevation required or requested.
- Zero custom or third-party kernel drivers (no WinRing0 or equivalent).
- Zero third-party NuGet packages (`0` external runtime dependencies).
- Zero `unsafe` code blocks (`AllowUnsafeBlocks = false`).
- Zero raw MSR, register, voltage, overclocking, or undervolting operations.
- Zero CPU or GPU frequency capping (`PROCTHROTTLEMAX = 100%` on all profiles).
- Zero BIOS or embedded-controller firmware modifications or writes.
- Zero Razer/OEM HID writes by default. Opt-in controls (`AllowAuditedOemHidControls`, OFF by default) are restricted strictly to 5 compile-time-allowlisted standard-user opcodes (`0x0d02`, `0x0d01`, `0x0712`, `0x0303`, `0x0300`) on verified Razer Blade 16 (`VID_1532 PID_029F`) only — excluding `0x0004` Driver mode, `0x0d07` boost/overclock, and `0x070f` PMC bitfield.
- Zero forced Device Manager GPU disabling and zero NVML/D3D GPU contexts (`RenderMode.SoftwareOnly`).
- Zero manual `0 RPM` fan shutoff and zero unguarded fan overrides: manual fan speed (only when explicitly opted in on `0x029F`) is bounded to `2,000–5,000 RPM` and guarded by `OemThermalWatchdog`, which automatically reverts fans to OEM `Auto` at `≥ 82 °C` CPU, `≥ 78 °C` GPU, missing/disabled temp telemetry (`≥ 10 s`), Sleep/Resume, Restore, or clean exit.
- Zero background network calls, zero cloud accounts, and zero usage telemetry uploads.
- Zero modification or deletion of your original Windows power schemes or OEM services.
- Default-deny `SafeCore` gate validates every write before execution; `RecoveryJournal` records rollback state atomically; `CrashGuard` drops to Level 0 after 3 unclean exits.
- First launch always defaults to **Level 0 (Read-Only Monitoring)**.

## Emergency Restore

If you ever observe unexpected power behavior or a failed rollback:

1. Click **Restore** in Power Tray's Quick Panel (or right-click tray → **Restore OEM Settings**), or run:
   ```powershell
   PowerTray.Cli.exe restore
   ```
2. Alternatively, open **Control Panel → Power Options** and select **Balanced** (Power Tray never modifies or deletes your original power plan).

## Reporting a Security or Safety Issue

Please open a GitHub Security Advisory (or issue) on [Power-Tray-for-Windows](https://github.com/ramamoo3/Power-Tray-for-Windows) and include redacted diagnostics generated via:
```powershell
PowerTray.Cli.exe export-diagnostics
```
*(Usernames, machine names, and local profile paths are stripped automatically.)*
