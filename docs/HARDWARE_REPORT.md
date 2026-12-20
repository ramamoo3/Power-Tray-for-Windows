# Hardware Report — Reference Device (Read-Only Probe)

Captured via `PowerTray.Cli.exe probe --read-only` (zero settings modified):

| Property | Verified Value |
|---|---|
| Manufacturer / Model | `Razer Blade 16 - RZ09-0483` |
| Baseboard / BIOS | `SO690` / BIOS `2.02` (`09/19/2023`) |
| OS | Windows 11 `26H2` (`Build 26300.10075`, X64) |
| CPU | `13th Gen Intel(R) Core(TM) i9-13950HX` |
| CPU Topology | `24 cores (8 P / 16 E), 32 logical` |
| iGPU | `Intel(R) UHD Graphics` (`31.0.101.4146`) — `AwakeD0Idle` |
| dGPU | `NVIDIA GeForce RTX 4080 Laptop GPU` (`32.0.16.2147`) — **`AwakeD0Idle` (no external display attached)** |
| Display | `2560x1600 @ 60 Hz` (supports `60, 75, 100, 120, 240 Hz`) |
| Razer USB HID | `VID_1532 PID_029F` (read-only; untouched) |
| Power Scheme | `* Balanced` (`381b4222-f694-41f0-9685-ff5bb260df2e`) |
| Battery (probe snapshot) | `80%`, `AC Online`, `0.0 W (no net change; near 80% cap)`, `80,527 mWh` full charge capacity |
| Razer Installed Services | 10 services installed (Chroma SDK, Elevation, Game Manager 3, Update, `RzActionSvc`); 0 matched running names during probe; all left untouched |
| App GPU Preferences Found | `chrome`, `Antigravity`, `Microsoft Edge` → `LetWindowsDecide` (**recommended: Power saving / Intel UHD**); `AcCoreConsole` → `HighPerformanceDiscrete` |
