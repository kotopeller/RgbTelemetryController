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
    private const byte CommitCommand = 0x3F;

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

    public static byte[] DirectWrite(byte channel, byte start, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count > MaximumColorsPerReport)
        {
            throw new ArgumentOutOfRangeException(
                nameof(colors),
                colors.Count,
                $"A direct write carries at most {MaximumColorsPerReport} colours.");
        }

        var report = Create(DirectWriteCommand);
        report[2] = channel;
        report[3] = start;
        report[4] = (byte)colors.Count;
        for (var index = 0; index < colors.Count; index++)
        {
            var offset = ColorOffset + (index * 3);
            report[offset] = colors[index].R;
            report[offset + 1] = colors[index].G;
            report[offset + 2] = colors[index].B;
        }

        return report;
    }

    public static byte[] Commit(byte channel)
    {
        var report = Create(CommitCommand);
        report[2] = channel;
        report[3] = 0xFF;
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
