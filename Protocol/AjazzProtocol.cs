using System;
using System.Collections.Generic;

namespace AjazzQS87Driver.Protocol;

public enum ConnectionTransport
{
    None = 0,
    Wireless24G = 1,
    UsbWired = 2
}

public enum DeviceOnlineState
{
    Disconnected = 0,
    ReceiverSleeping = 1,
    OnlineAwake = 2
}

[Flags]
public enum ModifierFlags : byte
{
    None = 0,
    Ctrl = 1,
    Shift = 2,
    Alt = 4,
    Win = 8
}

public sealed class MacroActionStep
{
    public byte HidKeyCode { get; set; }
    public bool IsKeyUp { get; set; }
    public int DelayMs { get; set; } = 10;
}

/// <summary>
/// Deterministic packet encoder/decoder for AJAZZ QS87 (device_type=301 / kb-k600t)
/// 65-byte HID vendor protocol (Report ID 0x00 + 64-byte AA 55 CC 33 frame).
/// </summary>
public static class AjazzProtocol
{
    public const int ReportLength = 65;
    public const int PayloadLength = 64;
    public const int MacroChunkPayloadBytes = 54;
    public const int MaxMacroActions = 60;

    public const ushort VendorId = 0x1A2C;
    public const ushort PidWireless24G = 0x8FFF;
    public const ushort PidUsbWiredPrimary = 0xA032;
    public const ushort PidUsbWiredAlt = 0xAFFF;

    public const ushort VendorUsagePage = 0xFF02;
    public const ushort VendorUsage = 0x0002;
    public const ushort WakeNotifyUsagePage = 0xFF01;

    public const byte CmdMacroChunk0 = 0x00;
    public const byte CmdMacroChunk1 = 0x01;
    public const byte CmdMacroChunk2 = 0x02;
    public const byte CmdSingleKeyRemap = 0x04;
    public const byte CmdSleepTimeout = 0x0C;
    public const byte CmdDebounceLevel = 0x0D;
    public const byte CmdQueryBattery = 0x0E;
    public const byte CmdResetKeyboard = 0x0F;
    public const byte CmdFnSwitch = 0x10;

    private static byte[] CreateFrame(byte command)
    {
        var report = new byte[ReportLength];
        report[0] = 0x00; // HID Report ID
        report[1] = 0xAA;
        report[2] = 0x55;
        report[3] = 0xCC;
        report[4] = 0x33;
        report[5] = command;
        return report;
    }

    public static byte[] BuildQueryBattery() => CreateFrame(CmdQueryBattery);

    public static byte[] BuildResetKeyboard() => CreateFrame(CmdResetKeyboard);

    /// <summary>
    /// Builds command 0x04 single-key mapping packet.
    /// layer: 1 = Top layer, 2 = Fn layer.
    /// dstKeyCode: 0x00 = Disable, standard HID usage (0x04..0xE7), or firmware media/system code (0xE8..0xF9, 0xAF).
    /// </summary>
    public static byte[] BuildSingleKeyRemap(byte layer, byte srcKeyCode, byte dstKeyCode)
    {
        if (layer is < 1 or > 2)
            throw new ArgumentOutOfRangeException(nameof(layer), "Layer must be 1 (Top) or 2 (Fn).");

        var report = CreateFrame(CmdSingleKeyRemap);
        report[6] = layer;
        report[7] = srcKeyCode;
        report[8] = dstKeyCode;
        return report;
    }

    /// <summary>
    /// sleepValue: 1 = 5 min, 2 = 15 min, 3 = 30 min, 4 = Never sleep.
    /// </summary>
    public static byte[] BuildSleepTimeout(byte sleepValue)
    {
        var report = CreateFrame(CmdSleepTimeout);
        report[6] = Math.Clamp(sleepValue, (byte)1, (byte)4);
        return report;
    }

    /// <summary>
    /// debounceLevel: 1 = Level 1 (fastest), 2 = Level 2, 3 = Level 3 (most stable).
    /// </summary>
    public static byte[] BuildDebounceLevel(byte debounceLevel)
    {
        var report = CreateFrame(CmdDebounceLevel);
        report[6] = Math.Clamp(debounceLevel, (byte)1, (byte)3);
        return report;
    }

    public static byte[] BuildFnSwitch(bool fnLocked)
    {
        var report = CreateFrame(CmdFnSwitch);
        report[6] = fnLocked ? (byte)0x01 : (byte)0x00;
        return report;
    }

    /// <summary>
    /// Encodes a macro event's direction + delay into the firmware's 1-byte bitfield:
    /// Bit 7: 0 = Key Down, 1 = Key Up
    /// Bits 6..5: Scale (00 = 10ms, 01 = 50ms, 10 = 100ms, 11 = 1000ms)
    /// Bits 4..0: Count (1..31)
    /// </summary>
    public static byte EncodeMacroEventFlag(bool isKeyUp, int delayMs)
    {
        int clamped = Math.Clamp(delayMs, 0, 31000);
        int scale;
        int count;

        if (clamped <= 10)
        {
            scale = 0;
            count = 1;
        }
        else if (clamped <= 310)
        {
            scale = 0;
            count = Math.Clamp((clamped + 5) / 10, 1, 31);
        }
        else if (clamped <= 1550)
        {
            scale = 1;
            count = Math.Clamp((clamped + 25) / 50, 1, 31);
        }
        else if (clamped <= 3100)
        {
            // Fixes official DeviceDriver.exe bug at 0x42BF58 where bh/bl were transposed for 1550..3100ms
            scale = 2;
            count = Math.Clamp((clamped + 50) / 100, 1, 31);
        }
        else
        {
            scale = 3;
            count = Math.Clamp((clamped + 500) / 1000, 1, 31);
        }

        byte result = (byte)(((isKeyUp ? 1 : 0) << 7) | (scale << 5) | (count & 0x1F));
        return result;
    }

    /// <summary>
    /// Builds the 3 x 65-byte chunked reports (commands 0x00, 0x01, 0x02) for onboard macros & modifier shortcuts.
    /// </summary>
    public static byte[][] BuildMacroPackets(
        byte layer,
        byte srcKeyCode,
        byte repeatCount,
        IReadOnlyList<MacroActionStep> steps)
    {
        if (layer is < 1 or > 2)
            throw new ArgumentOutOfRangeException(nameof(layer));

        var macroBuf = new byte[MacroChunkPayloadBytes * 3]; // 162 bytes
        int count = Math.Min(steps.Count, MaxMacroActions);

        macroBuf[0] = layer;
        macroBuf[1] = srcKeyCode;
        macroBuf[2] = repeatCount == 0 ? (byte)1 : repeatCount;
        macroBuf[3] = (byte)count;

        for (int i = 0; i < count; i++)
        {
            var step = steps[i];
            macroBuf[4 + i * 2] = step.HidKeyCode;
            macroBuf[4 + i * 2 + 1] = EncodeMacroEventFlag(step.IsKeyUp, step.DelayMs);
        }

        var packets = new byte[3][];
        for (byte chunk = 0; chunk < 3; chunk++)
        {
            var report = CreateFrame(chunk); // 0x00, 0x01, 0x02
            Buffer.BlockCopy(
                macroBuf,
                chunk * MacroChunkPayloadBytes,
                report,
                6,
                MacroChunkPayloadBytes);
            packets[chunk] = report;
        }

        return packets;
    }

    /// <summary>
    /// Builds 3-packet hardware combo sequence for Ctrl/Shift/Alt/Win + Key (fixes official driver modifier-stripping bug).
    /// </summary>
    public static byte[][] BuildModifierComboPackets(
        byte layer,
        byte srcKeyCode,
        ModifierFlags modifiers,
        IReadOnlyList<byte> chordKeys)
    {
        var downOrder = new List<byte>(6);
        if (modifiers.HasFlag(ModifierFlags.Ctrl)) downOrder.Add(0xE0);  // Left Ctrl
        if (modifiers.HasFlag(ModifierFlags.Shift)) downOrder.Add(0xE1); // Left Shift
        if (modifiers.HasFlag(ModifierFlags.Alt)) downOrder.Add(0xE2);   // Left Alt
        if (modifiers.HasFlag(ModifierFlags.Win)) downOrder.Add(0xE3);   // Left Win

        foreach (var k in chordKeys)
        {
            if (k != 0 && !downOrder.Contains(k))
                downOrder.Add(k);
        }

        var steps = new List<MacroActionStep>(downOrder.Count * 2);
        foreach (var code in downOrder)
        {
            steps.Add(new MacroActionStep { HidKeyCode = code, IsKeyUp = false, DelayMs = 10 });
        }
        for (int i = downOrder.Count - 1; i >= 0; i--)
        {
            steps.Add(new MacroActionStep { HidKeyCode = downOrder[i], IsKeyUp = true, DelayMs = 10 });
        }

        return BuildMacroPackets(layer, srcKeyCode, repeatCount: 1, steps);
    }

    /// <summary>
    /// Strictly validates and parses a 0x0E battery/status response report.
    /// Rejects zeroed timeout buffers so sleeping wireless receivers never overwrite battery to 0%.
    /// </summary>
    public static bool TryParseBatteryResponse(
        ReadOnlySpan<byte> report,
        out int batteryPercent,
        out byte rawStatus,
        out ConnectionTransport transport)
    {
        batteryPercent = 0;
        rawStatus = 0;
        transport = ConnectionTransport.None;

        ReadOnlySpan<byte> payload;
        if (report.Length >= 65 && report[0] == 0x00 && report[1] == 0xAA)
        {
            payload = report.Slice(1, 64);
        }
        else if (report.Length >= 64 && report[0] == 0xAA)
        {
            payload = report.Slice(0, 64);
        }
        else
        {
            return false;
        }

        if (payload[0] != 0xAA || payload[1] != 0x55 || payload[2] != 0xCC || payload[3] != 0x33)
            return false;

        if (payload[4] != CmdQueryBattery)
            return false;

        byte pct = payload[5];
        byte status = payload[6];

        // Status 0x00 means wireless offline / uninitialized; valid percentage is 0..100
        if (pct > 100 || status == 0x00)
            return false;

        batteryPercent = pct;
        rawStatus = status;
        transport = status == 0x03 ? ConnectionTransport.UsbWired : ConnectionTransport.Wireless24G;
        return true;
    }

    public static string RunSelfTests()
    {
        var log = new List<string>();

        // 1. Battery query packet & parser test
        var q = BuildQueryBattery();
        if (q.Length != 65 || q[0] != 0x00 || q[1] != 0xAA || q[4] != 0x33 || q[5] != 0x0E)
            throw new InvalidOperationException("QueryBattery packet header mismatch.");

        // Reject all-zero timeout buffer (official driver bug!)
        var zeroBuf = new byte[65];
        if (TryParseBatteryResponse(zeroBuf, out _, out _, out _))
            throw new InvalidOperationException("Zeroed timeout buffer must be rejected!");

        // Accept valid live response: 00-AA-55-CC-33-0E-5B-01
        var liveSim = new byte[65];
        liveSim[1] = 0xAA; liveSim[2] = 0x55; liveSim[3] = 0xCC; liveSim[4] = 0x33;
        liveSim[5] = 0x0E; liveSim[6] = 0x5B; liveSim[7] = 0x01;
        if (!TryParseBatteryResponse(liveSim, out int pct, out byte st, out var tr) ||
            pct != 91 || st != 0x01 || tr != ConnectionTransport.Wireless24G)
        {
            throw new InvalidOperationException("Valid 91% 2.4G response failed to parse.");
        }
        log.Add("[PASS] 0x0E battery query & strict parser (rejects timeout zeros, parses 0x5B=91%)");

        // 2. Single key remap test (F13/K45 0x64 -> Calculator 0xF2 on Top layer)
        var remap = BuildSingleKeyRemap(1, 0x64, 0xF2);
        if (remap[5] != 0x04 || remap[6] != 0x01 || remap[7] != 0x64 || remap[8] != 0xF2)
            throw new InvalidOperationException("SingleKeyRemap packet mismatch.");
        log.Add("[PASS] 0x04 single/media key remap packet (0x64 -> 0xF2 Calculator)");

        // 3. Hardware Ctrl+A combo test (must match firmware bytes: E0 01 04 01 04 81 E0 81)
        var ctrlA = BuildModifierComboPackets(1, 0x3A, ModifierFlags.Ctrl, new byte[] { 0x04 });
        var p0 = ctrlA[0];
        if (p0[5] != 0x00 ||
            p0[6] != 0x01 || p0[7] != 0x3A || p0[8] != 0x01 || p0[9] != 0x04 ||
            p0[10] != 0xE0 || p0[11] != 0x01 ||
            p0[12] != 0x04 || p0[13] != 0x01 ||
            p0[14] != 0x04 || p0[15] != 0x81 ||
            p0[16] != 0xE0 || p0[17] != 0x81)
        {
            throw new InvalidOperationException("Ctrl+A 3-chunk hardware combo byte sequence mismatch.");
        }
        log.Add("[PASS] 0x00..0x02 3-chunk hardware modifier combo (Ctrl+A matches E0 01 04 01 04 81 E0 81)");

        // 4. Sleep & Debounce & FnSwitch
        var sleep = BuildSleepTimeout(3);
        var deb = BuildDebounceLevel(1);
        var fn = BuildFnSwitch(true);
        if (sleep[5] != 0x0C || sleep[6] != 0x03 || deb[5] != 0x0D || deb[6] != 0x01 || fn[5] != 0x10 || fn[6] != 0x01)
            throw new InvalidOperationException("System config packet mismatch.");
        log.Add("[PASS] 0x0C sleep, 0x0D debounce, 0x10 Fn switch packets verified");

        return string.Join(Environment.NewLine, log);
    }
}
