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
            AuraReports.DirectModeRequest(),
            AuraReports.DirectWrite(0, 0, [RgbColor.Red]),
            AuraReports.Commit(0)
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
    public void Direct_mode_request_carries_its_documented_payload()
    {
        Assert.Equal<byte[]>([0xEC, 0x52, 0x53, 0x00, 0x01], AuraReports.DirectModeRequest()[..5]);
    }

    [Fact]
    public void Direct_write_carries_channel_start_count_then_rgb_triples()
    {
        var report = AuraReports.DirectWrite(2, 7, [new RgbColor(1, 2, 3), new RgbColor(4, 5, 6)]);

        Assert.Equal<byte[]>([0xEC, 0x40, 2, 7, 2, 1, 2, 3, 4, 5, 6], report[..11]);
        Assert.All(report[11..], value => Assert.Equal(0, value));
    }

    [Fact]
    public void Direct_write_refuses_more_colours_than_one_report_holds()
    {
        var tooMany = new RgbColor[AuraReports.MaximumColorsPerReport + 1];

        Assert.Throws<ArgumentOutOfRangeException>(() => AuraReports.DirectWrite(0, 0, tooMany));
    }

    [Fact]
    public void Commit_names_its_channel()
    {
        Assert.Equal<byte[]>([0xEC, 0x3F, 3, 0xFF], AuraReports.Commit(3)[..4]);
    }
}
