using System.Text;
using RgbTelemetryController.App.Lighting.Usb;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Aura;

/// <summary>
/// Drives one Aura USB controller: identity queries, direct mode, and zone colours.
/// A channel carrying more colours than fit in one report is written in several.
/// </summary>
public sealed class AuraController
{
    private const int FirmwareOffset = 2;
    private const int FirmwareLength = 16;

    private readonly IAuraUsbTransport _transport;

    public AuraController(IAuraUsbTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public string ReadFirmware() =>
        Encoding.ASCII.GetString(Request(AuraReports.FirmwareRequest()), FirmwareOffset, FirmwareLength)
            .TrimEnd('\0', ' ');

    public byte[] ReadConfigTable() => Request(AuraReports.ConfigTableRequest());

    /// <summary>
    /// Takes the strips away from the firmware effect engine. The sequence is the vendor's:
    /// unlock each header, stop the engine, then select direct mode once per header. Selecting
    /// direct mode again later blanks whatever is already on the strips, so this runs once.
    /// </summary>
    public void EnableDirectMode()
    {
        for (var header = 0; header < AuraReports.HeaderCount; header++)
        {
            _transport.WriteReport(AuraReports.ModeRequest(AuraReports.ConfigMode));
            _transport.WriteReport(AuraReports.HeaderConfigRequest(header));
        }

        _transport.WriteReport(AuraReports.EffectEngineRequest(running: true));
        _transport.WriteReport(AuraReports.EffectEngineRequest(running: false));

        for (var header = 0; header < AuraReports.HeaderCount; header++)
        {
            _transport.WriteReport(AuraReports.ModeRequest(AuraReports.DirectMode));
        }
    }

    /// <summary>
    /// Writes one channel as a run of colour reports, twenty LEDs at a time. The controller
    /// latches the channel when it sees the last-chunk flag, so no separate apply is needed.
    /// </summary>
    public void WriteChannel(byte channel, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);

        var written = 0;
        while (written < colors.Count)
        {
            var count = Math.Min(AuraReports.MaximumColorsPerReport, colors.Count - written);
            var slice = new RgbColor[count];
            for (var index = 0; index < count; index++)
            {
                slice[index] = colors[written + index];
            }

            var last = written + count >= colors.Count;
            _transport.WriteReport(AuraReports.DirectWrite(channel, (byte)written, slice, last));
            written += count;
        }
    }

    /// <summary>Pushes everything written since the last call to the LEDs.</summary>
    public void Apply() => _transport.WriteReport(AuraReports.Apply());

    private byte[] Request(byte[] report)
    {
        _transport.WriteReport(report);
        var response = new byte[AuraReports.Length];
        response[0] = AuraReports.ReportId;
        _ = _transport.ReadReport(response);
        return response;
    }
}
