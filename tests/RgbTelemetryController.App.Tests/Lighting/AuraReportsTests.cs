using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class AuraReportsTests
{
    [Fact]
    public void Every_report_is_65_bytes_and_starts_with_the_report_id()
    {
        byte[][] reports =
        [
            AuraReports.FirmwareRequest(),
            AuraReports.ConfigTableRequest(),
            AuraReports.ModeRequest(AuraReports.DirectMode),
            AuraReports.HeaderConfigRequest(0),
            AuraReports.EffectEngineRequest(running: false),
            AuraReports.Apply(),
            AuraReports.DirectWrite(1, 0, [RgbColor.Red])
        ];

        Assert.All(reports, report =>
        {
            Assert.Equal(AuraReports.Length, report.Length);
            Assert.Equal(AuraReports.ReportId, report[0]);
        });
    }

    [Fact]
    public void Firmware_and_config_requests_use_their_documented_commands()
    {
        Assert.Equal(0x82, AuraReports.FirmwareRequest()[1]);
        Assert.Equal(0xB0, AuraReports.ConfigTableRequest()[1]);
    }

    [Fact]
    public void Mode_request_carries_the_captured_payload()
    {
        Assert.Equal<byte[]>([0xEC, 0x35, 0x01, 0x00, 0x00, 0xFF], AuraReports.ModeRequest(AuraReports.DirectMode)[..6]);
    }

    [Theory]
    [InlineData(0, 0x10, 17)]
    [InlineData(1, 0x20, 20)]
    [InlineData(2, 0x40, 23)]
    public void Header_config_steps_its_mask_and_marker_with_the_header(int header, byte mask, int marker)
    {
        var report = AuraReports.HeaderConfigRequest(header);

        Assert.Equal<byte[]>([0xEC, 0x36, 0x00, mask], report[..4]);
        Assert.Equal(0x71, report[marker]);
        Assert.Single(report[4..], value => value != 0);
    }

    [Fact]
    public void Effect_engine_is_stopped_and_started_by_the_same_command()
    {
        Assert.Equal<byte[]>([0xEC, 0x38, 0x01, 0x01], AuraReports.EffectEngineRequest(running: true)[..4]);
        Assert.Equal<byte[]>([0xEC, 0x38, 0x00, 0x01], AuraReports.EffectEngineRequest(running: false)[..4]);
    }

    [Fact]
    public void The_last_colour_report_of_a_channel_is_flagged()
    {
        Assert.Equal(0x02, AuraReports.DirectWrite(2, 0, [RgbColor.Red])[2]);
        Assert.Equal(0x82, AuraReports.DirectWrite(2, 0, [RgbColor.Red], last: true)[2]);
    }

    [Fact]
    public void Apply_carries_the_captured_magic_byte()
    {
        Assert.Equal<byte[]>([0xEC, 0x3F, 0x55], AuraReports.Apply()[..3]);
    }

    [Fact]
    public void Colour_report_carries_channel_offset_count_then_rgb_triples()
    {
        var report = AuraReports.DirectWrite(1, 7, [new RgbColor(1, 2, 3), new RgbColor(4, 5, 6)]);

        Assert.Equal<byte[]>([0xEC, 0x40, 1, 7, 2, 1, 2, 3, 4, 5, 6], report[..11]);
        Assert.All(report[11..], value => Assert.Equal(0, value));
    }

    [Fact]
    public void Direct_write_refuses_more_colours_than_one_report_holds()
    {
        var tooMany = new RgbColor[AuraReports.MaximumColorsPerReport + 1];

        Assert.Throws<ArgumentOutOfRangeException>(() => AuraReports.DirectWrite(1, 0, tooMany));
    }

}


