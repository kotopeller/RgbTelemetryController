using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Aura;

/// <summary>
/// Encodes the fixed-length reports the Aura USB controller speaks. Every report is
/// 65 bytes and starts with the report id.
/// </summary>
public static class AuraReports
{
    public const byte ReportId = 0xEC;
    public const int Length = 65;

    private const byte FirmwareCommand = 0x82;
    private const byte ConfigTableCommand = 0xB0;
    private const byte DirectModeCommand = 0x52;
    private const byte DirectWriteCommand = 0x40;
    private const byte ApplyCommand = 0x3F;
    private const byte ApplyMagic = 0x55;

    public static byte[] FirmwareRequest() => Create(FirmwareCommand);

    public static byte[] ConfigTableRequest() => Create(ConfigTableCommand);

    public static byte[] DirectModeRequest()
    {
        var report = Create(DirectModeCommand);
        report[2] = 0x53;
        report[3] = 0x00;
        report[4] = 0x01;
        return report;
    }

    /// <summary>Applies everything written since the last apply. The magic byte is from the capture.</summary>
    public static byte[] Apply()
    {
        var report = Create(ApplyCommand);
        report[2] = ApplyMagic;
        return report;
    }

    /// <summary>
    /// Colours for one channel, starting <paramref name="offset"/> LEDs in. Layout taken from a
    /// capture of the vendor software: command, channel, offset, count, then red/green/blue each.
    /// </summary>
    public static byte[] DirectWrite(byte channel, byte offset, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count > MaximumColorsPerReport)
        {
            throw new ArgumentOutOfRangeException(
                nameof(colors),
                colors.Count,
                $"A colour report carries at most {MaximumColorsPerReport} colours.");
        }

        var report = Create(DirectWriteCommand);
        report[2] = channel;
        report[3] = offset;
        report[4] = (byte)colors.Count;
        for (var index = 0; index < colors.Count; index++)
        {
            var position = ColorOffset + (index * 3);
            report[position] = colors[index].R;
            report[position + 1] = colors[index].G;
            report[position + 2] = colors[index].B;
        }

        return report;
    }

    public const int ColorOffset = 5;

    public static int MaximumColorsPerReport => (Length - ColorOffset) / 3;

    private static byte[] Create(byte command)
    {
        var report = new byte[Length];
        report[0] = ReportId;
        report[1] = command;
        return report;
    }
}

