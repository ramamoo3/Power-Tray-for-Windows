---
name: Hardware / OEM Sensor Request
about: Request read-only EC sensor support or report compatibility on a laptop model
title: "[Hardware] "
labels: enhancement
---

## Laptop Information
- **Manufacturer & Model:**
- **BIOS Version:**
- **CPU / GPU:**

## What Works Today (Level 0 & Level 1)
- [ ] Battery rate & health telemetry
- [ ] Wake-safe dGPU D0/D3 sleep detection + VRAM holders
- [ ] Windows power plan switching (`Power Tray` duplicated scheme)
- [ ] Display refresh-rate switching
- [ ] Windows RAPL CPU package wattage

## Read-Only Probe Output
Run `PowerTray.Cli.exe probe --read-only` (modifies zero settings):
```text
```
