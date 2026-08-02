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
    public void Direct_mode_unlocks_every_header_then_stops_the_effect_engine()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).EnableDirectMode();

        var commands = transport.Written.Select(report => report[1]).ToArray();
        Assert.Equal<byte[]>(
            [0x35, 0x36, 0x35, 0x36, 0x35, 0x36, 0x38, 0x38, 0x35, 0x35, 0x35],
            commands);
        Assert.Equal(0x00, transport.Written[7][2]);
        Assert.All(transport.Written[8..], report => Assert.Equal(AuraReports.DirectMode, report[5]));
    }

    [Fact]
    public void Channel_write_uses_the_captured_direct_command()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).WriteChannel(1, [RgbColor.Green]);

        var report = Assert.Single(transport.Written);
        Assert.Equal(0x40, report[1]);
        Assert.Equal(1 | AuraReports.LastChunkFlag, report[2]);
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
        Assert.Equal(2, blocks[0][2]);
        Assert.Equal(AuraReports.MaximumColorsPerReport, blocks[1][3]);
        Assert.Equal(2 | AuraReports.LastChunkFlag, blocks[1][2]);
    }
}

