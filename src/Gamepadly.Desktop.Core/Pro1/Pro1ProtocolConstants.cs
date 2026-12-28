using System.Buffers.Binary;
using Gamepadly.Desktop.Core.Rumble;

namespace Gamepadly.Desktop.Core.Pro1;

/// <summary>
/// Read-only protocol constants and packet builders for Nintendo Switch Pro Controller (057E:2009)
/// over both USB-C and Classic Bluetooth HID. Strictly never emits Flash/NVRAM write commands.
/// </summary>
public static class Pro1ProtocolConstants
{
    public const ushort VendorId = 0x057E;
    public const ushort ProductId = 0x2009;

    // Input Report IDs
    public const byte InputReportSubcommandReply = 0x21;
    public const byte InputReportStandardFull = 0x30;
    public const byte InputReportSimpleHid = 0x3F;
    public const byte InputReportUsbReply = 0x81;

    // Output Report IDs
    public const byte OutputReportSubcommand = 0x01;
    public const byte OutputReportRumbleOnly = 0x10;
    public const byte OutputReportUsbCommand = 0x80;

    // USB proprietary handshake commands (USB-C only; Classic Bluetooth skips 0x80)
    public const byte UsbCmdRequestMac = 0x01;
    public const byte UsbCmdHandshake = 0x02;
    public const byte UsbCmdDisableTimeout = 0x04;
    public const byte UsbCmdEnableTimeout = 0x05;

    // Read-only / session-only Subcommands (0x01)
    public const byte SubcmdRequestDeviceInfo = 0x02;
    public const byte SubcmdSetInputReportMode = 0x03;
    public const byte SubcmdSetHciState = 0x06;
    public const byte SubcmdSpiFlashRead = 0x10;
    public const byte SubcmdSetPlayerLights = 0x30;
    public const byte SubcmdEnableImu = 0x40;
    public const byte SubcmdEnableVibration = 0x48;

    // SubcmdSetHciState (0x06) session states (never writes Flash/NVRAM or pairing keys)
    public const byte HciStateDisconnect = 0x00;

    // Read-only SPI factory and user calibration regions
    public const uint SpiFactoryImuCalAddress = 0x6020;
    public const byte SpiFactoryImuCalLength = 24;
    public const uint SpiFactoryStickCalAddress = 0x603D;
    public const byte SpiFactoryStickCalLength = 18;
    public const uint SpiUserStickCalAddress = 0x8010;
    public const byte SpiUserStickCalLength = 22;

    public const int UsbReportLength = 64;
    public const int BluetoothReportLength = 49;

    public static byte[] BuildUsbCommandReport(byte usbCmd, int reportLength = UsbReportLength)
    {
        int len = Math.Max(2, reportLength);
        byte[] report = new byte[len];
        report[0] = OutputReportUsbCommand;
        report[1] = usbCmd;
        return report;
    }

    public static bool TryBuildSubcommandReport(
        byte packetNum,
        byte subcmd,
        ReadOnlySpan<byte> args,
        int reportLength,
        out byte[] report)
    {
        int required = 11 + args.Length;
        if (reportLength < required)
        {
            report = [];
            return false;
        }

        report = new byte[reportLength];
        report[0] = OutputReportSubcommand;
        report[1] = (byte)(packetNum & 0x0F);
        XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair.CopyTo(report.AsSpan(2, 8));
        report[10] = subcmd;
        if (!args.IsEmpty)
        {
            args.CopyTo(report.AsSpan(11));
        }
        return true;
    }

    public static byte[] BuildSubcommandReport(
        byte packetNum,
        byte subcmd,
        ReadOnlySpan<byte> args,
        int reportLength = BluetoothReportLength)
    {
        int len = Math.Max(11 + args.Length, reportLength);
        TryBuildSubcommandReport(packetNum, subcmd, args, len, out byte[] report);
        return report;
    }

    public static bool TryBuildSpiReadSubcommand(
        byte packetNum,
        uint address,
        byte length,
        int reportLength,
        out byte[] report)
    {
        Span<byte> args = stackalloc byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(args.Slice(0, 4), address);
        args[4] = Math.Min(length, (byte)29);
        return TryBuildSubcommandReport(packetNum, SubcmdSpiFlashRead, args, reportLength, out report);
    }

    public static byte[] BuildSpiReadSubcommand(
        byte packetNum,
        uint address,
        byte length,
        int reportLength = BluetoothReportLength)
    {
        Span<byte> args = stackalloc byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(args.Slice(0, 4), address);
        args[4] = Math.Min(length, (byte)29);
        return BuildSubcommandReport(packetNum, SubcmdSpiFlashRead, args, reportLength);
    }

    public static byte[] BuildRumbleReport(
        byte packetNum,
        ReadOnlySpan<byte> rumble8,
        int reportLength = BluetoothReportLength)
    {
        int len = Math.Max(10, reportLength);
        byte[] report = new byte[len];
        report[0] = OutputReportRumbleOnly;
        report[1] = (byte)(packetNum & 0x0F);
        if (rumble8.Length >= 8)
        {
            rumble8.Slice(0, 8).CopyTo(report.AsSpan(2, 8));
        }
        else
        {
            XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair.CopyTo(report.AsSpan(2, 8));
        }
        return report;
    }

    public static byte[] BuildNeutralRumbleReport(byte packetNum, int reportLength = BluetoothReportLength) =>
        BuildRumbleReport(packetNum, XboxRumbleToHdRumbleSynthesizer.Pro1NeutralPair, reportLength);

    /// <summary>
    /// Builds a session-only HCI disconnect/sleep subcommand (0x01, subcmd 0x06, arg 0x00)
    /// that tells a Bluetooth Switch 1 Pro to drop its active wireless link and enter sleep mode
    /// without touching Flash/NVRAM or Windows pairing records.
    /// </summary>
    public static bool TryBuildDisconnectBluetoothSubcommand(
        byte packetNum,
        int reportLength,
        out byte[] report) =>
        TryBuildSubcommandReport(packetNum, SubcmdSetHciState, [HciStateDisconnect], reportLength, out report);

    public static byte[] BuildDisconnectBluetoothSubcommand(
        byte packetNum,
        int reportLength = BluetoothReportLength) =>
        BuildSubcommandReport(packetNum, SubcmdSetHciState, [HciStateDisconnect], reportLength);
}
