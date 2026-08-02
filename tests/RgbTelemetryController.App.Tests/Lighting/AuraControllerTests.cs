using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class AuraControllerTests
{
    [Fact]
    public void Firmware_read_sends_the_request_and_decodes_the_answer()
    {
        var transport = new FakeAuraUsbTransport();
        var response = new byte[AuraReports.Length];
        response[0] = AuraReports.ReportId;
        response[1] = 0x02;
        "AUMA0-E6K5"u8.CopyTo(response.AsSpan(2));
        transport.Responses.Enqueue(response);

        var firmware = new AuraController(transport).ReadFirmware();

        Assert.Equal(0x82, Assert.Single(transport.Written)[1]);
        Assert.Equal("AUMA0-E6K5", firmware);
    }

    [Fact]
    public void Direct_mode_is_requested_with_its_documented_payload()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).EnableDirectMode();

        Assert.Equal<byte[]>([0xEC, 0x52, 0x53, 0x00, 0x01], Assert.Single(transport.Written)[..5]);
    }

    [Fact]
    public void Frame_write_starts_the_update_then_streams_the_colours()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).WriteFrame([RgbColor.Green]);

        Assert.Equal(2, transport.Written.Count);
        Assert.Equal(0x35, transport.Written[0][1]);
        Assert.Equal(0x36, transport.Written[1][1]);
        Assert.Equal(0, transport.Written[1][2]);
        Assert.Equal<byte[]>([0, 255, 0], transport.Written[1][5..8]);
    }

    [Fact]
    public void A_frame_longer_than_one_report_is_split_by_offset()
    {
        var transport = new FakeAuraUsbTransport();
        var colors = new RgbColor[AuraReports.MaximumColorsPerReport + 5];
        Array.Fill(colors, RgbColor.Blue);

        new AuraController(transport).WriteFrame(colors);

        var blocks = transport.Written.Where(report => report[1] == 0x36).ToArray();
        Assert.Equal(2, blocks.Length);
        Assert.Equal(0, blocks[0][2]);
        Assert.Equal(AuraReports.MaximumColorsPerReport, blocks[1][2]);
        Assert.Single(transport.Written, report => report[1] == 0x35);
    }
}
