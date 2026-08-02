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
    public void Channel_write_sends_the_colours_then_the_commit_for_that_channel()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).WriteChannel(1, [RgbColor.Green]);

        Assert.Equal(2, transport.Written.Count);
        Assert.Equal(0x40, transport.Written[0][1]);
        Assert.Equal(1, transport.Written[0][2]);
        Assert.Equal<byte[]>([0, 255, 0], transport.Written[0][5..8]);
        Assert.Equal(0x3F, transport.Written[1][1]);
        Assert.Equal(1, transport.Written[1][2]);
    }

    [Fact]
    public void A_channel_longer_than_one_report_is_split_and_committed_once()
    {
        var transport = new FakeAuraUsbTransport();
        var colors = new RgbColor[AuraReports.MaximumColorsPerReport + 5];
        Array.Fill(colors, RgbColor.Blue);

        new AuraController(transport).WriteChannel(2, colors);

        var writes = transport.Written.Where(report => report[1] == 0x40).ToArray();
        var commits = transport.Written.Where(report => report[1] == 0x3F).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Single(commits);
        Assert.Equal(0, writes[0][3]);
        Assert.Equal(AuraReports.MaximumColorsPerReport, writes[0][4]);
        Assert.Equal(AuraReports.MaximumColorsPerReport, writes[1][3]);
        Assert.Equal(5, writes[1][4]);
    }
}
