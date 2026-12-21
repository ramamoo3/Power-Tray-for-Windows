namespace PowerTray.Core;

/// <summary>
/// Strictly allowlisted READ-ONLY Razer Blade EC HID query opcodes.
/// Every command has bit 0x80 set (GET mirror). Audited opt-in write commands live separately
/// in <see cref="RazerAuditedWriteCommand"/> and are gated by SafeCore.
///
/// Protocol constants and 0x029F (Razer Blade 16 2023) response layouts audited against
/// sqmagellan/razer-ctl (MIT License, Copyright (c) 2024 Tarek Dakhran, 2026 sqmagellan).
/// </summary>
public enum RazerReadOnlyCommand : ushort
{
    /// <summary>0x0084 — Side-effect-free device mode read used solely to confirm the control HID interface.</summary>
    GetDeviceModeProbe = 0x0084,

    /// <summary>0x0d81 — Read manual fan RPM setpoint in 100 RPM steps (zone 1/2; read zone 2 on 0x029F).</summary>
    GetFanSetpoint = 0x0d81,

    /// <summary>0x0d82 — Read active OEM performance preset and Auto/Manual fan mode (zone 1/2).</summary>
    GetPerfAndFanMode = 0x0d82,

    /// <summary>0x0d85 — Read EC CPU-side and GPU temperatures in °C without waking the discrete GPU.</summary>
    GetEcTemperatures = 0x0d85,

    /// <summary>0x0d88 — Read actual cooling fan tachometer speed in 100 RPM steps (zone 1/2).</summary>
    GetFanActualRpm = 0x0d88,

    /// <summary>0x078c — Read EC-reported charger type and rated wattage table code.</summary>
    GetPowerSource = 0x078c,

    /// <summary>0x0792 — Read Battery Health Optimizer (charge limit) byte.</summary>
    GetBatteryCareLimit = 0x0792,

    /// <summary>0x0383 — Read keyboard backlight brightness (0..255) in Normal mode.</summary>
    GetKeyboardBrightness = 0x0383,

    /// <summary>0x0380 — Read lid logo power state (0 = off, 1 = on).</summary>
    GetLidLogoPower = 0x0380,
}

/// <summary>
/// Strictly allowlisted opt-in Razer Blade 16 (2023, PID 0x029F) SET opcodes.
/// Explicitly EXCLUDES device mode (0x0004), CPU/GPU boost/overclock (0x0d07),
/// power mode control bitfield (0x070f), BIOS/EC flash, voltages, and unknown opcodes.
/// </summary>
public enum RazerAuditedWriteCommand : ushort
{
    /// <summary>0x0d02 — Set safe OEM perf preset (Silent/Balanced/Performance) and fan mode (Auto/Manual).</summary>
    SetPerfAndFanMode = 0x0d02,

    /// <summary>0x0d01 — Set bounded manual fan RPM (2000..5000 RPM, 100 RPM steps, never 0).</summary>
    SetFanManualRpm = 0x0d01,

    /// <summary>0x0712 — Set Battery Care hardware charge limit (50..99% or 0x50 off/100%).</summary>
    SetBatteryCareLimit = 0x0712,

    /// <summary>0x0303 — Set keyboard backlight brightness (0..255) in Normal mode (preserves Fn keys).</summary>
    SetKeyboardBrightness = 0x0303,

    /// <summary>0x0300 — Set lid logo power (0 = off, 1 = on).</summary>
    SetLidLogoPower = 0x0300,
}

/// <summary>
/// Safe non-overclocking OEM performance presets permitted on verified Razer Blade 16 (0x029F).
/// Explicitly excludes Custom (4) and Hyperboost (7).
/// </summary>
public enum RazerSafePerfPreset : byte
{
    Balanced = 0,
    Performance = 2,
    Silent = 5,
}

public enum RazerResponseStatus : byte
{
    New = 0x00,
    Busy = 0x01,
    Successful = 0x02,
    Failure = 0x03,
    Timeout = 0x04,
    NotSupported = 0x05,
    Mismatch = 0xFF,
}

/// <summary>
/// Pure, OS-independent wire encoder/decoder for Razer's 91-byte HID Feature Report
/// (1-byte Report ID 0x00 + 90-byte packet). 100% unit-testable without physical hardware.
/// </summary>
public static class RazerEcProtocol
{
    public const ushort RazerVendorId = 0x1532;

    /// <summary>Hardware-verified Blade 16 (2023, RZ09-0483) USB Product ID.</summary>
    public const ushort Blade162023ProductId = 0x029F;

    public const int PacketWireSize = 90;
    public const int HidFeatureReportSize = 91; // 1-byte Report ID + 90-byte packet
    public const int MaxArgsSize = 80;
    public const byte DefaultTransactionId = 0x1F;

    /// <summary>Hardware-measured Blade 16 (2023, 0x029F) manual fan RPM envelope.</summary>
    public const int Blade16MinManualRpm = 2000;
    public const int Blade16MaxManualRpm = 5000;
    public const int Blade16RpmStep = 100;

    /// <summary>Hardware-verified Blade 16 (2023, 0x029F) Battery Care (BHO) threshold bounds.</summary>
    public const int BatteryCareMinPercent = 50;
    public const int BatteryCareMaxPercent = 100;
    public const byte BatteryCareWireDisabled = 0x50;
    public const byte BatteryCareWireEnabledFlag = 0x80;

    /// <summary>
    /// Verifies that a command is strictly on the compiled read-only GET allowlist (bit 0x80 set).
    /// </summary>
    public static bool IsAllowedReadOnlyCommand(RazerReadOnlyCommand command)
    {
        ushort raw = (ushort)command;
        if ((raw & 0x0080) != 0x0080)
        {
            return false;
        }

        return command is
            RazerReadOnlyCommand.GetDeviceModeProbe or
            RazerReadOnlyCommand.GetFanSetpoint or
            RazerReadOnlyCommand.GetPerfAndFanMode or
            RazerReadOnlyCommand.GetEcTemperatures or
            RazerReadOnlyCommand.GetFanActualRpm or
            RazerReadOnlyCommand.GetPowerSource or
            RazerReadOnlyCommand.GetBatteryCareLimit or
            RazerReadOnlyCommand.GetKeyboardBrightness or
            RazerReadOnlyCommand.GetLidLogoPower;
    }
    // Production HID transport has a narrower allowlist than the historical codec.
    public static bool IsCoolingWrite(RazerAuditedWriteCommand command) =>
        command is RazerAuditedWriteCommand.SetPerfAndFanMode or RazerAuditedWriteCommand.SetFanManualRpm;


    /// <summary>
    /// Verifies that a write command is strictly on the compiled opt-in audited SET allowlist (bit 0x80 clear).
    /// </summary>
    public static bool IsAllowedAuditedWriteCommand(RazerAuditedWriteCommand command)
    {
        ushort raw = (ushort)command;
        if ((raw & 0x0080) != 0)
        {
            return false;
        }

        return command is
            RazerAuditedWriteCommand.SetPerfAndFanMode or
            RazerAuditedWriteCommand.SetFanManualRpm or
            RazerAuditedWriteCommand.SetBatteryCareLimit or
            RazerAuditedWriteCommand.SetKeyboardBrightness or
            RazerAuditedWriteCommand.SetLidLogoPower;
    }

    /// <summary>
    /// Builds a 91-byte Windows HID Feature Report with Report ID 0x00 at [0],
    /// transaction ID 0x1F at [2], and XOR checksum at [89] covering indices [3..89).
    /// </summary>
    public static byte[] BuildRequestReport(RazerReadOnlyCommand command, ReadOnlySpan<byte> args)
    {
        if (!IsAllowedReadOnlyCommand(command))
        {
            throw new InvalidOperationException($"Refused non-allowlisted Razer HID command 0x{(ushort)command:X4}.");
        }

        return BuildPacketReport((ushort)command, args);
    }

    /// <summary>
    /// Builds a 91-byte Windows HID Feature Report for an allowlisted opt-in write command,
    /// enforcing strict per-command argument invariants before any bytes leave memory.
    /// </summary>
    public static byte[] BuildAuditedWriteReport(RazerAuditedWriteCommand command, ReadOnlySpan<byte> args)
    {
        if (!IsAllowedAuditedWriteCommand(command))
        {
            throw new InvalidOperationException($"Refused non-allowlisted Razer HID write command 0x{(ushort)command:X4}.");
        }

        switch (command)
        {
            case RazerAuditedWriteCommand.SetPerfAndFanMode:
                if (args.Length != 4 ||
                    args[0] != 0x01 ||
                    args[1] is not (1 or 2) ||
                    args[2] is not (0 or 2 or 5) ||
                    args[3] is not (0 or 1))
                {
                    throw new ArgumentException("Invalid args for 0x0d02 SetPerfAndFanMode (expected [1, zone 1|2, perf 0|2|5, fan 0|1]).", nameof(args));
                }
                break;

            case RazerAuditedWriteCommand.SetFanManualRpm:
                if (args.Length != 3 ||
                    args[0] != 0x00 ||
                    args[1] is not (1 or 2) ||
                    args[2] < (Blade16MinManualRpm / Blade16RpmStep) ||
                    args[2] > (Blade16MaxManualRpm / Blade16RpmStep))
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(args),
                        $"Invalid args for 0x0d01 SetFanManualRpm (zone 1|2, RPM {Blade16MinManualRpm}..{Blade16MaxManualRpm} in {Blade16RpmStep} RPM steps).");
                }
                break;

            case RazerAuditedWriteCommand.SetBatteryCareLimit:
                if (args.Length != 1)
                {
                    throw new ArgumentException("Invalid args length for 0x0712 SetBatteryCareLimit (expected 1 byte).", nameof(args));
                }
                byte b = args[0];
                bool validDisabled = b == BatteryCareWireDisabled;
                bool validEnabled = (b & BatteryCareWireEnabledFlag) != 0 && (b & 0x7F) is >= BatteryCareMinPercent and <= 99;
                if (!validDisabled && !validEnabled)
                {
                    throw new ArgumentOutOfRangeException(nameof(args), $"Invalid Battery Care wire byte 0x{b:X2}.");
                }
                break;

            case RazerAuditedWriteCommand.SetKeyboardBrightness:
                if (args.Length != 3 || args[0] != 0x01 || args[1] != 0x05)
                {
                    throw new ArgumentException("Invalid args for 0x0303 SetKeyboardBrightness (expected [1, 5, 0..255]).", nameof(args));
                }
                break;

            case RazerAuditedWriteCommand.SetLidLogoPower:
                if (args.Length != 3 || args[0] != 0x01 || args[1] != 0x04 || args[2] > 1)
                {
                    throw new ArgumentException("Invalid args for 0x0300 SetLidLogoPower (expected [1, 4, 0|1]).", nameof(args));
                }
                break;
        }

        return BuildPacketReport((ushort)command, args);
    }

    private static byte[] BuildPacketReport(ushort command, ReadOnlySpan<byte> args)
    {
        if (args.Length > MaxArgsSize)
        {
            throw new ArgumentOutOfRangeException(nameof(args), $"Args length {args.Length} exceeds {MaxArgsSize}.");
        }

        var report = new byte[HidFeatureReportSize];
        report[0] = 0x00; // Report ID
        report[1] = (byte)RazerResponseStatus.New; // status = 0x00
        report[2] = DefaultTransactionId;          // transaction id = 0x1F
        report[3] = 0x00;                          // remaining_packets LE low
        report[4] = 0x00;                          // remaining_packets LE high
        report[5] = 0x00;                          // protocol_type = 0x00
        report[6] = (byte)args.Length;             // data_size
        report[7] = (byte)(command >> 8);          // command_class
        report[8] = (byte)(command & 0xFF);        // command_id

        args.CopyTo(report.AsSpan(9, args.Length));
        report[89] = ComputePacketCrc(report.AsSpan(1, PacketWireSize));
        report[90] = 0x00; // reserved
        return report;
    }

    /// <summary>
    /// Standard Razer XOR checksum over bytes [2..88) of the 90-byte packet
    /// (everything after status &amp; transaction id, up to the CRC byte).
    /// </summary>
    public static byte ComputePacketCrc(ReadOnlySpan<byte> packet90)
    {
        if (packet90.Length < PacketWireSize)
        {
            throw new ArgumentException("Packet must be 90 bytes.", nameof(packet90));
        }

        byte crc = 0;
        for (int i = 2; i < 88; i++)
        {
            crc ^= packet90[i];
        }
        return crc;
    }

    /// <summary>
    /// Validates a 91-byte HID Feature Report reply against its 91-byte request.
    /// Matches sqmagellan/razer-ctl's `Packet::classify_response` semantics on 0x029F.
    /// </summary>
    public static bool TryValidateResponse(
        ReadOnlySpan<byte> request91,
        ReadOnlySpan<byte> response91,
        out RazerResponseStatus status,
        out byte[] args80)
    {
        args80 = Array.Empty<byte>();
        status = RazerResponseStatus.Mismatch;

        if (request91.Length != HidFeatureReportSize || response91.Length != HidFeatureReportSize)
        {
            return false;
        }

        // Verify transaction id, command_class, and command_id match our request.
        if (response91[2] != request91[2] ||
            response91[7] != request91[7] ||
            response91[8] != request91[8])
        {
            return false;
        }

        ushort cmd = (ushort)((request91[7] << 8) | request91[8]);
        byte dataSize = response91[6];
        if (dataSize > MaxArgsSize)
        {
            return false;
        }
        if (cmd == (ushort)RazerReadOnlyCommand.GetPerfAndFanMode && dataSize < 4)
        {
            return false;
        }

        bool remainingMatches = response91[3] == request91[3] && response91[4] == request91[4];

        // Hardware-verified 0x029F quirk: 0x0d85 legitimately replies with remaining_packets [0x00, 0x03],
        // and 0x078c replies with [0x00, 0x02].
        bool remainingAllowed = remainingMatches ||
            cmd == (ushort)RazerReadOnlyCommand.GetEcTemperatures ||
            cmd == (ushort)RazerReadOnlyCommand.GetPowerSource;

        if (!remainingAllowed)
        {
            return false;
        }

        byte rawStatus = response91[1];
        status = rawStatus switch
        {
            0x01 => RazerResponseStatus.Busy,
            0x02 => RazerResponseStatus.Successful,
            0x03 => RazerResponseStatus.Failure,
            0x04 => RazerResponseStatus.Timeout,
            0x05 => RazerResponseStatus.NotSupported,
            _ => RazerResponseStatus.Mismatch,
        };

        if (status != RazerResponseStatus.Successful)
        {
            return false;
        }

        // Keep mismatched zone payloads out of all downstream parsers, including legacy ones.
        if (cmd == (ushort)RazerReadOnlyCommand.GetPerfAndFanMode &&
            (request91[6] < 2 || request91[10] != response91[10]))
        {
            status = RazerResponseStatus.Mismatch;
            return false;
        }

        args80 = response91.Slice(9, MaxArgsSize).ToArray();
        return true;
    }

    /// <summary>
    /// Parses 0x0d85 reply args `[2, cpu_c, gpu_c]`. Rejects unknown layouts and out-of-range sentinel bytes (0 / 255).
    /// </summary>
    public static bool TryParseEcTemperatures(ReadOnlySpan<byte> args, out int? cpuTempC, out int? gpuTempC)
    {
        cpuTempC = null;
        gpuTempC = null;
        if (args.Length < 3 || args[0] != 2)
        {
            return false;
        }

        cpuTempC = IsBelievableTempC(args[1]) ? args[1] : null;
        gpuTempC = IsBelievableTempC(args[2]) ? args[2] : null;
        return cpuTempC.HasValue || gpuTempC.HasValue;
    }

    public static bool IsBelievableTempC(int celsius) => celsius is >= 1 and <= 125;

    /// <summary>
    /// Parses 0x0d88 actual fan tachometer reply (`args[1] == expectedZone`, `args[2] * 100` RPM).
    /// </summary>
    public static bool TryParseFanActualRpm(ReadOnlySpan<byte> args, byte expectedZone, out int rpm)
    {
        rpm = 0;
        if (args.Length < 3 || args[1] != expectedZone)
        {
            return false;
        }

        int parsed = args[2] * 100;
        if (parsed < 0 || parsed > 6800)
        {
            return false;
        }

        rpm = parsed;
        return true;
    }

    /// <summary>
    /// Filters the empirically documented 0x029F sparse single-zone 0x0d88 glitch
    /// (where ~3 in 10 sparse reads report a bogus value on one fan while the other is steady).
    /// </summary>
    public static (int? Fan1, int? Fan2) FilterTransientFanGlitch(
        int? rawFan1,
        int? rawFan2,
        int? prevFan1,
        int? prevFan2)
    {
        int? f1 = rawFan1;
        int? f2 = rawFan2;

        // If one zone drops instantaneously to 0 while the twin fan is >= 1800 RPM AND the previous sample
        // for this fan was also >= 1800 RPM, hold the previous sample for one tick rather than drawing a false 0-RPM spike.
        if (f1 == 0 && f2 is >= 1800 && prevFan1 is >= 1800)
        {
            f1 = prevFan1;
        }
        if (f2 == 0 && f1 is >= 1800 && prevFan2 is >= 1800)
        {
            f2 = prevFan2;
        }

        return (f1, f2);
    }

    /// <summary>
    /// Parses 0x0d82 reply args `[_, zone, perfMode, fanMode]` while strictly validating
    /// `args[1] == expectedZone` so a Zone 1 reply can never satisfy a Zone 2 verification.
    /// </summary>
    public static bool TryParsePerfAndFanMode(
        ReadOnlySpan<byte> args,
        byte expectedZone,
        out string? perfMode,
        out string? fanMode)
    {
        perfMode = null;
        fanMode = null;
        if (args.Length < 4 || args[1] != expectedZone)
        {
            return false;
        }

        (perfMode, fanMode) = ParsePerfAndFanModeCore(args);
        return perfMode is not null || fanMode is not null;
    }

    /// <summary>
    /// Parses 0x0d82 reply args `[_, zone, perfMode, fanMode]` into human-readable OEM labels.
    /// Prefer <see cref="TryParsePerfAndFanMode"/> when verifying a specific fan zone.
    /// </summary>
    public static (string? PerfMode, string? FanMode) ParsePerfAndFanMode(ReadOnlySpan<byte> args)
    {
        if (args.Length < 4)
        {
            return (null, null);
        }

        return ParsePerfAndFanModeCore(args);
    }

    private static (string? PerfMode, string? FanMode) ParsePerfAndFanModeCore(ReadOnlySpan<byte> args)
    {
        string? perf = args[2] switch
        {
            0 => "Balanced",
            1 or 2 => "Performance",
            3 or 6 => "Battery",
            4 => "Custom",
            5 => "Silent",
            7 => "Hyperboost",
            _ => null,
        };

        string? fan = args[3] switch
        {
            0 or 2 => "Auto",
            1 => "Manual",
            _ => null,
        };

        return (perf, fan);
    }

    /// <summary>
    /// Parses 0x078c charger table code into `(Kind, RatedWatts)` — strictly informational firmware class,
    /// NOT a decoded USB-PD contract or live measured input. Unmapped codes and empty input return ("unknown", null).
    /// </summary>
    public static (string Kind, int? Watts) ParsePowerSource(ReadOnlySpan<byte> args)
    {
        var (kind, watts, _) = ParsePowerSourceDetailed(args);
        return (kind, watts);
    }

    public static (string Kind, int? Watts, byte? RawCode) ParsePowerSourceDetailed(ReadOnlySpan<byte> args)
    {
        if (args.Length < 1)
        {
            return ("unknown", null, null);
        }

        byte code = args[0];
        return code switch
        {
            0x00 => ("battery", null, code),
            0x01 => ("usb-c", 40, code),
            0x02 => ("usb-c", 45, code),
            0x03 => ("usb-c", 60, code),
            0x04 => ("usb-c", 65, code),
            0x05 => ("usb-c", 80, code),
            0x06 => ("usb-c", 90, code),
            0x07 => ("usb-c", 100, code),
            0x08 => ("main", 120, code),
            0x09 => ("main", 130, code),
            0x0A => ("main", 150, code),
            0x0B => ("main", 180, code),
            0x0C => ("main", 200, code),
            0x0D => ("main", 230, code),
            0x0E => ("main", 250, code),
            0x0F => ("main", 310, code),
            0x11 => ("main", 280, code),
            0x12 => ("main", 330, code),
            0x13 => ("main", 400, code),
            _ => ("unknown", null, code),
        };
    }

    /// <summary>
    /// Encodes a Battery Care charge limit percentage (50..100; 100 = disabled / 0x50).
    /// </summary>
    public static byte EncodeBatteryCareByte(int percent)
    {
        if (percent is < BatteryCareMinPercent or > BatteryCareMaxPercent)
        {
            throw new ArgumentOutOfRangeException(nameof(percent), percent, $"Battery care limit must be {BatteryCareMinPercent}..{BatteryCareMaxPercent}%.");
        }

        return percent == BatteryCareMaxPercent
            ? BatteryCareWireDisabled
            : (byte)(BatteryCareWireEnabledFlag | percent);
    }

    /// <summary>
    /// Decodes a 0x0792 Battery Care wire byte into 50..100% (bit 7 clear or 0xE4 decodes as 100%).
    /// </summary>
    public static bool TryParseBatteryCareByte(byte wireByte, out int percent)
    {
        percent = BatteryCareMaxPercent;
        if ((wireByte & BatteryCareWireEnabledFlag) == 0)
        {
            percent = BatteryCareMaxPercent;
            return true;
        }

        int value = wireByte & 0x7F;
        if (value >= BatteryCareMaxPercent)
        {
            percent = BatteryCareMaxPercent;
            return true;
        }

        if (value < BatteryCareMinPercent)
        {
            return false;
        }

        percent = value;
        return true;
    }

    /// <summary>
    /// Parses 0x0d81 manual fan setpoint reply (`args[1] == expectedZone`, `args[2] * 100` RPM).
    /// </summary>
    public static bool TryParseFanSetpointRpm(ReadOnlySpan<byte> args, byte expectedZone, out int rpm)
    {
        rpm = 0;
        if (args.Length < 3 || args[1] != expectedZone)
        {
            return false;
        }

        int parsed = args[2] * Blade16RpmStep;
        if (parsed < 0 || parsed > 6800)
        {
            return false;
        }

        rpm = parsed;
        return true;
    }

    /// <summary>
    /// Encodes keyboard backlight brightness percent (0..100) to EC wire byte (0..255).
    /// </summary>
    public static byte EncodeKeyboardBrightnessByte(int percent)
    {
        if (percent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(percent), percent, "Keyboard brightness must be 0..100%.");
        }

        return (byte)Math.Round(percent * 255.0 / 100.0);
    }

    /// <summary>
    /// Parses 0x0383 keyboard backlight reply (`args[1] == 5`, `args[2]` in 0..255).
    /// </summary>
    public static bool TryParseKeyboardBrightnessPercent(ReadOnlySpan<byte> args, out int percent)
    {
        percent = 0;
        if (args.Length < 3 || args[1] != 5)
        {
            return false;
        }

        percent = (int)Math.Clamp(Math.Round(args[2] * 100.0 / 255.0), 0, 100);
        return true;
    }

    /// <summary>
    /// Parses 0x0380 lid logo power reply (`args[1] == 4`, `args[2]` is 0 = off or 1 = on).
    /// </summary>
    public static bool TryParseLidLogoPower(ReadOnlySpan<byte> args, out bool isOn)
    {
        isOn = false;
        if (args.Length < 3 || args[1] != 4 || args[2] > 1)
        {
            return false;
        }

        isOn = args[2] == 1;
        return true;
    }

    /// <summary>
    /// Maps an OEM preset label from 0x0d82 into a safe non-overclocking preset enum value.
    /// </summary>
    public static bool TryMapSafePerfPreset(string? label, out RazerSafePerfPreset preset)
    {
        preset = RazerSafePerfPreset.Balanced;
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        if (label.Equals("Silent", StringComparison.OrdinalIgnoreCase))
        {
            preset = RazerSafePerfPreset.Silent;
            return true;
        }

        if (label.Equals("Balanced", StringComparison.OrdinalIgnoreCase))
        {
            preset = RazerSafePerfPreset.Balanced;
            return true;
        }

        if (label.Equals("Performance", StringComparison.OrdinalIgnoreCase))
        {
            preset = RazerSafePerfPreset.Performance;
            return true;
        }

        return false;
    }
}
