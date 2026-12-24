# 17-Item Hardware Safety Verification Checklist (Before Enabling Auto-Start)

Software builds, automated tests, and static audits passed — complete these physical checks on your Blade 16 before turning on **Start with Windows**:

- [ ] 1. Launch `PowerTray.exe` in **Level 0 (Read-only)** — confirm tray flyout matches Windows Light/Dark & accent color and shows live battery/GPU/Hz.
- [ ] 2. Enable **Level 1 (Windows Safe Control)** — test **Portable** mode and verify Control Panel shows a separate `"Power Tray"` plan while `"Balanced"` stays intact.
- [ ] 3. Test **Restore OEM Settings** — confirm Windows returns to `"Balanced"`.
- [ ] 4. Unplugged battery operation stability (Eco mode).
- [ ] 5. 100W USB-C charger stability (Portable mode, declared `100W USB-C PD`).
- [ ] 6. 330 W OEM return clears USB drain restrictions. Verify Balanced and Performance.
- [ ] 6a. Confirm Eco on 60 W, Portable on 100 W and staged recovery after sustained drain.
- [ ] 7. Repeated charger plug/unplug transitions (no rapid mode flapping).
- [ ] 8. Modern Standby (S0ix) sleep & resume cycles (polling stops during sleep).
- [ ] 9. Hibernation & resume.
- [ ] 10. Cold boot & restart (confirm clean exit, no false CrashGuard lock).
- [ ] 11. With fans confirmed on OEM Auto, use a simulated device to verify interrupted-session recovery. Avoid forced termination during physical fan control.
- [ ] 12. 2-hour Chrome (60–100 tabs) + Antigravity + Codex session on 100W USB-C after routing browsers/agents to Intel UHD.
- [ ] 13. Local LLM workload (Ollama / LM Studio) on 330W adapter & return to Portable/Balanced afterward.
- [ ] 14. Independent temperature & wattage check (optional inline USB-C wattmeter) + guided **Compare cables (A/B/A)** session when investigating a `60 W` EC class reading.
- [ ] 15. Verify safe uninstall/upgrade in a disposable directory (or confirm `PowerTray.Cli.exe restore` returns exit `0` before uninstalling or downgrading).
- [ ] 16. On a supported Blade, verify both fan speeds and a short attended curve session, then choose **Return to Razer Auto** and confirm both zones. See the [reference tests](HARDWARE_REPORT.md#dynamic-fan-curve-tests).
- [ ] 17. Extended daily-use stability before considering optional auto-start.
