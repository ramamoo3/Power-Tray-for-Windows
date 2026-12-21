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

## Dynamic fan curve tests

Short, attended tests on the same Blade 16 model used the installed Windows controller and temporary curves. The test build was labeled 1.3.1 locally before the v1.4.0 version bump. These results apply to the cooling code on this device only.

| Check | Observation |
|---|---|
| Increasing demand | A real CPU rise from 70°C to 71°C raised the shared target from 3,800 to 4,000 RPM. |
| GPU demand | At 70°C CPU and 51°C GPU, the GPU curve requested 4,000 RPM and the CPU curve requested 3,800 RPM. Both fans received the higher request. |
| Decreasing demand | As the CPU cooled from 72°C to 69°C, the target stepped down from 4,500 to 4,200 RPM after sustained lower demand. The tachometers reached 4,200 and 4,100 RPM. |
| Stalled worker | With the polling worker paused, the independent watchdog returned both zones to Auto in about 6.6 seconds. |
| Temperature cutoffs | Injected 82°C CPU and 78°C GPU readings separately triggered a real return to Auto. The laptop was not heated to either threshold. |
| Explicit release | **Return to Razer Auto** restored Balanced/Auto on both zones. No manual recovery remained pending. |

One session ended early when both zones switched to Auto externally. The app yielded. An isolated mode check was inconclusive, then six successive checks confirmed Balanced/Auto. Avoid competing fan utilities. These tests did not cover prolonged workloads, driver hangs or power loss. Use [attended sessions](../SECURITY.md) and confirm Auto before leaving the device.
