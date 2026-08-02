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
    private const byte ModeCommand = 0x35;
    private const byte HeaderConfigCommand = 0x36;
    private const byte EffectEngineCommand = 0x38;
    private const byte DirectWriteCommand = 0x40;
    private const byte ApplyCommand = 0x3F;
    private const byte ApplyMagic = 0x55;
    private const byte HeaderConfigMarker = 0x71;
    private const int HeaderConfigMarkerOffset = 17;

    /// <summary>The mode that hands a header's colours over to the host.</summary>
    public const byte DirectMode = 0xFF;

    /// <summary>The mode the vendor software selects while it configures the headers.</summary>
    public const byte ConfigMode = 0x05;

    /// <summary>Marks the last colour report of a channel; the controller latches on it.</summary>
    public const byte LastChunkFlag = 0x80;

    public static byte[] FirmwareRequest() => Create(FirmwareCommand);

    public static byte[] ConfigTableRequest() => Create(ConfigTableCommand);

    /// <summary>Selects the lighting mode. <see cref="DirectMode"/> must be set once per header.</summary>
    public static byte[] ModeRequest(byte mode)
    {
        var report = Create(ModeCommand);
        report[2] = 0x01;
        report[5] = mode;
        return report;
    }

    /// <summary>
    /// Unlocks one of the three addressable headers. The mask and the marker position both
    /// step with the header index, exactly as the vendor software sends them.
    /// </summary>
    public static byte[] HeaderConfigRequest(int header)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(header);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(header, HeaderCount);

        var report = Create(HeaderConfigCommand);
        report[3] = (byte)(0x10 << header);
        report[HeaderConfigMarkerOffset + (header * 3)] = HeaderConfigMarker;
        return report;
    }

    /// <summary>Starts or stops the firmware effect engine that otherwise owns the strips.</summary>
    public static byte[] EffectEngineRequest(bool running)
    {
        var report = Create(EffectEngineCommand);
        report[2] = running ? (byte)0x01 : (byte)0x00;
        report[3] = 0x01;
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
    public static byte[] DirectWrite(byte channel, byte offset, IReadOnlyList<RgbColor> colors, bool last = false)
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
        report[2] = last ? (byte)(channel | LastChunkFlag) : channel;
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

    /// <summary>The board exposes three addressable headers plus its own onboard zone.</summary>
    public const int HeaderCount = 3;

    public static int MaximumColorsPerReport => (Length - ColorOffset) / 3;

    private static byte[] Create(byte command)
    {
        var report = new byte[Length];
        report[0] = ReportId;
        report[1] = command;
        return report;
    }
}

