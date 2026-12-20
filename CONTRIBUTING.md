# Contributing to Power Tray for Windows

Thank you for helping make Windows laptop power management safer, quieter, and more transparent!

## Non-Negotiable Engineering & Safety Rules

Every pull request is automatically checked against these invariants in CI (`.github/workflows/ci.yml`):

1. **Standard User Only (`asInvoker`)**: No administrator elevation manifests or UAC prompts in core v1 functionality.
2. **Zero Third-Party NuGet Dependencies**: All production projects under `src/` must have zero `<PackageReference>` items.
3. **Memory Safety (`AllowUnsafeBlocks = false`)**: Zero `unsafe` code blocks; `TreatWarningsAsErrors = true`.
4. **No Level 3 Hardware Operations**: Pull requests that add raw MSR writes, WinRing0 or any kernel driver, voltage/undervolt/overclock controls, BIOS/EC flashing, custom fan curves, or Device Manager GPU disabling will not be accepted.
5. **Wake-Safe GPU Monitoring**: Never add NVML, Direct3D, Vulkan, or DXGI initialization paths that could wake a sleeping (`D3`) discrete GPU.
6. **Reversibility First**: Any new Windows setting write MUST pass through `SafeCore`, persist its original state into `RecoveryJournal` before mutating, verify by read-back, and restore cleanly in `SafeExecutor.RestoreAll()`.
7. **Zero Outbound Telemetry / Phone-Home**: No background network requests. External links (e.g. GitHub Releases) may only open in the user's browser on an explicit click.

## Local Development Workflow

```powershell
git clone https://github.com/ramamoo3/Power-Tray-for-Windows.git
cd Power-Tray-for-Windows

# Build (use -p:PowerTrayBaseTfm=net8.0 with .NET 8 SDK, or omit for .NET 6 SDK)
dotnet build PowerTray.sln -c Release -p:PowerTrayBaseTfm=net8.0

# Run the full 85-test suite
dotnet exec tests/PowerTray.Tests/bin/Release/net8.0/PowerTray.Tests.dll
```

## Contributing New Read-Only Laptop Sensor Support

Want to add read-only temperature, fan RPM, or charger wattage support for another laptop model?
1. Open a **Hardware / OEM Sensor Request** issue with your `PowerTray.Cli.exe probe --read-only` output.
2. Confirm any HID/WMI queries are **strictly read-only** (explicit compile-time GET allowlist) and verified not to wake a sleeping discrete GPU.
3. Add unit tests for packet layout, CRC/checksum validation, and response parsing in `tests/PowerTray.Tests/Program.cs`.
