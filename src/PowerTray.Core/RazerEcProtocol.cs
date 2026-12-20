namespace PowerTray.Core;

/// <summary>
/// Strictly allowlisted READ-ONLY Razer Blade EC HID query opcodes.
/// Every command has bit 0x80 set (GET mirror). ZERO write/SET commands exist in Power Tray.
///
/// Protocol constants and 0x029F (Razer Blade 16 2023) response layouts audited against
/// sqmagellan/razer-ctl (MIT License, Copyright (c) 2024 Tarek Dakhran, 2026 sqmagellan).
/// </summary>
public enum RazerReadOnlyCommand : ushort
{
    /// <summary>0x0084 — Side-effect-free device mode read used solely to confirm the control HID interface.</summary>
    GetDeviceModeProbe = 0x0084,

    /// <summary>0x0d82 — Read active OEM performance preset and Auto/Manual fan mode (zone 1/2).</summary>
    GetPerfAndFanMode = 0x0d82,

    /// <summary>0x0d85 — Read EC CPU-side and GPU temperatures in °C without waking the discrete GPU.</summary>
    GetEcTemperatures = 0x0d85,

    /// <summary>0x0d88 — Read actual cooling fan tachometer speed in 100 RPM steps (zone 1/2).</summary>
    GetFanActualRpm = 0x0d88,

    /// <summary>0x078c — Read EC-reported charger type and rated wattage table code.</summary>
    GetPowerSource = 0x078c,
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
            RazerReadOnlyCommand.GetPerfAndFanMode or
            RazerReadOnlyCommand.GetEcTemperatures or
            RazerReadOnlyCommand.GetFanActualRpm or
            RazerReadOnlyCommand.GetPowerSource;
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
        report[7] = (byte)((ushort)command >> 8);  // command_class
        report[8] = (byte)((ushort)command & 0xFF);// command_id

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
    /// Parses 0x0d82 reply args `[_, zone, perfMode, fanMode]` into human-readable OEM labels.
    /// </summary>
    public static (string? PerfMode, string? FanMode) ParsePerfAndFanMode(ReadOnlySpan<byte> args)
    {
        if (args.Length < 4)
        {
            return (null, null);
        }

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
    /// Parses 0x078c charger table code into `(Kind, RatedWatts)` — strictly informational.
    /// </summary>
    public static (string Kind, int? Watts) ParsePowerSource(ReadOnlySpan<byte> args)
    {
        if (args.Length < 1)
        {
            return ("unknown", null);
        }

        byte code = args[0];
        string kind = code switch
        {
            0x00 => "battery",
            >= 0x01 and <= 0x07 => "usb-c",
            _ => "main",
        };

        int? watts = code switch
        {
            0x01 => 40,
            0x02 => 45,
            0x03 => 60,
            0x04 => 65,
            0x05 => 80,
            0x06 => 90,
            0x07 => 100,
            0x08 => 120,
            0x09 => 130,
            0x0A => 150,
            0x0B => 180,
            0x0C => 200,
            0x0D => 230,
            0x0E => 250,
            0x0F => 310,
            0x11 => 280,
            0x12 => 330,
            0x13 => 400,
            _ => null,
        };

        return (kind, watts);
    }
}
