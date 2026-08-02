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

    public void EnableDirectMode() => _transport.WriteReport(AuraReports.DirectModeRequest());

    /// <summary>
    /// Writes the whole LED stream: one start-of-update, then as many colour reports as
    /// the stream needs. The controller addresses its zones as one flat sequence.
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

            _transport.WriteReport(AuraReports.DirectWrite(channel, (byte)written, slice));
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
