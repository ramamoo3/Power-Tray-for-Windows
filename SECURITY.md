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
- Zero Razer/OEM HID write commands in v1.0 (only 5 audited read-only `0x8x` GET queries on verified hardware).
- Zero forced Device Manager GPU disabling and zero NVML/D3D GPU contexts (`RenderMode.SoftwareOnly`).
- Zero custom fan curves or fan-speed overrides (cooling stays 100% under your laptop's OEM automatic controller).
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
