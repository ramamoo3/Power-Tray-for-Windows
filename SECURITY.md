# Security & Hardware Safety Policy

## Windows controls and opt-in Razer cooling

Power Tray runs as a standard user. Monitoring is the default. Windows power plans, Windows power mode overlays, supported display refresh rates and per-application GPU preferences require explicit permission. These choices can affect performance, heat and battery life.

- Enable read-only EC temperatures and tachometers independently of fan control. Only the Razer Blade 16 (2023, PID 0x029F) adapter is supported. The live HID transport accepts the built-in fan mode and preset command and the bounded fan target command. No charge-limit or lighting commands are available. Old write permissions do not transfer.
- The project excludes overclocking, undervolting, firmware changes, BIOS writes, direct register or voltage access, hardware power limit changes and kernel driver installation. Manufacturer thermal protection remains outside the app.
- Windows thermal counters and read-only per-process counters (`PROCESS_QUERY_LIMITED_INFORMATION`, paused when hidden) are used when available. GPU monitoring uses read-only Windows data and optional NVML telemetry when the device is eligible. Missing readings stay unavailable.
- Update checks use GitHub. Starting with `v1.6.3`, in-app updates require a valid detached ECDSA P-256 signature (`SHA256SUMS.txt.sig`) verified against the pinned public key in `ReleaseUpdateService.cs` **before** downloading or running any package, plus SHA-256 checksum verification; unsigned or tampered releases always fail closed. Review diagnostics before sharing them. A structured export removes local executable paths but may still identify hardware or software.

## Recovery and upgrades

Fixed and dynamic fan targets are for attended use only. The watchdog requests Razer Auto for both zones at 82°C CPU, 78°C GPU, or 10 seconds without a fresh reading from either sensor. These are software cutoffs, not certified device limits. Thermal monitoring continues when the tray is hidden. A manual target never resumes automatically.

A dynamic session stores only the CPU and GPU points in settings. It uses the same opt-in, device checks, RPM limits and recovery journal as fixed mode. Each automatic change verifies both manual modes and the previous zone 2 setpoint before updating the targets. It never writes the manual mode command to resume a lost session. A missing input or a stalled curve worker (six seconds) requests Auto independently of the general ten-second temperature timeout.

A blocked driver, disconnection, process termination, sleep or power loss can prevent the Auto command. Never rely on a software watchdog surviving those events. Confirm Auto before leaving the laptop or closing a previous build. If release is unconfirmed, check fan mode using Razer Synapse. Keep the journal. The next launch attempts recovery of recorded manual overrides. Legacy battery-limit and lighting journal entries from older pre-v1.4.0 builds are cleared during Restore with an advisory to verify them in Razer Synapse so upgrades and uninstalls are never trapped.

Close the tray and run `PowerTray.Cli.exe restore` to pause automatic control and restore recorded Windows settings. An unreadable record, an unexpected machine or display or an external GPU preference edit can defer recovery. Resolve the condition before retrying. A nonzero exit status means removal should stop. Forcing uninstall may leave changes in place.

The static audit restricts native HID calls to the thermal reader. Automated checks use simulations. Before distributing the build, confirm actual temperature and tachometer readings, both zones in Auto, manual release, sleep and resume on the exact supported device.

## Reporting a Security or Safety Issue

Please open a GitHub Security Advisory (or issue) on [Power-Tray-for-Windows](https://github.com/ramamoo3/Power-Tray-for-Windows) and include redacted diagnostics generated via:
```powershell
PowerTray.Cli.exe export-diagnostics
```
*(Usernames, machine names, local profile paths, and non-allowlisted local application paths/names are stripped automatically.)*
