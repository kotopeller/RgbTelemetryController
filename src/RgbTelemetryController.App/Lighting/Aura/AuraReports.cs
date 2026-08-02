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
    private const byte StartUpdateCommand = 0x35;
    private const byte SetColorsCommand = 0x36;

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

    /// <summary>Leaves the controller's own effect engine so written colours survive.</summary>
    public static byte[] StartUpdate()
    {
        var report = Create(StartUpdateCommand);
        report[2] = 0x00;
        report[3] = 0x00;
        report[4] = 0x00;
        report[5] = 0x01;
        return report;
    }

    /// <summary>One block of the flat LED stream, starting at <paramref name="offset"/> LEDs in.</summary>
    public static byte[] SetColors(byte offset, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count > MaximumColorsPerReport)
        {
            throw new ArgumentOutOfRangeException(
                nameof(colors),
                colors.Count,
                $"A colour report carries at most {MaximumColorsPerReport} colours.");
        }

        var report = Create(SetColorsCommand);
        report[2] = offset;
        report[3] = 0xFF;
        report[4] = 0x00;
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
