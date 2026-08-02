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
    public void Channel_write_uses_the_captured_direct_command()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).WriteChannel(1, [RgbColor.Green]);

        var report = Assert.Single(transport.Written);
        Assert.Equal(0x40, report[1]);
        Assert.Equal(1, report[2]);
        Assert.Equal<byte[]>([0, 255, 0], report[5..8]);
    }

    [Fact]
    public void A_channel_longer_than_one_report_is_split_by_offset()
    {
        var transport = new FakeAuraUsbTransport();
        var colors = new RgbColor[AuraReports.MaximumColorsPerReport + 5];
        Array.Fill(colors, RgbColor.Blue);

        new AuraController(transport).WriteChannel(2, colors);

        var blocks = transport.Written.Where(report => report[1] == 0x40).ToArray();
        Assert.Equal(2, blocks.Length);
        Assert.Equal(0, blocks[0][3]);
        Assert.Equal(AuraReports.MaximumColorsPerReport, blocks[1][3]);
    }
}

