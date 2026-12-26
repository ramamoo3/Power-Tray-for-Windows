# Hardware Report

## Adaptive USB-C power

### 1.6.4 reconnect comparison · 26 December 2026

One Blade 16 (2023), the same 100 W USB-C charger and cable, Power Tray minimized, Adaptive enabled. The laptop was awake on battery before each connection. The right side was tested first after a longer battery interval. The left followed about a minute on battery. Each observation starts at the first Windows AC-online sample.

| Port | Reported class | Start → end | Change over ~107 s | Average net battery flow | Final minute |
| --- | --- | --- | --- | --- | --- |
| Right | 100 W | 60.768 → 60.630 Wh | −0.138 Wh | −4.65 W | 0 W |
| Left | 100 W | 60.014 → 60.969 Wh | +0.955 Wh | +32.12 W | +40.17 W |

Both ports initially lost energy. The right stabilized within the window and lost another 0.016 Wh before unplugging. The left gained charge and Portable returned to 35% boost. Both reported OEM Auto. Neither produced a latch warning. Sustained loss was covered by replay and simulation.

Net flow uses the change in stored energy divided by elapsed time. The tests had no inline meter and workloads were uncontrolled. One run per side cannot diagnose a port fault or establish a universal port preference.

### 1.5.1 light workload

On 24 December 2026, a local 1.5.1 build on the Blade 16 held Portable at 35% during a five-minute light workload. All 101 samples reported the 100 W USB-C class, 60 Hz and OEM Auto. Stored battery energy held at 63.679 Wh. CPU package power averaged 8.9 W. Median CPU-side EC temperature was 59°C and fans ran at 2,200 and 2,100 RPM.

The charger class does not measure delivered watts. Results depend on the supply and workload. An earlier candidate reduced boost to 30% during compilation and recovered to 35%, with a net loss of 47 mWh over five minutes. Repeated discharge bursts and interrupted power-plan writes were tested in simulation.

## Reference device (read-only probe)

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
