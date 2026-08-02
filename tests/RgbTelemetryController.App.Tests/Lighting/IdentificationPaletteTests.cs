using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class IdentificationPaletteTests
{
    [Fact]
    public async Task What_identification_paints_is_what_the_palette_names()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);
        transport.Written.Clear();

        await backend.IdentifyAsync(CancellationToken.None);

        foreach (var channel in IdentificationPalette.Channels)
        {
            var report = transport.Written.First(report =>
                report[1] == 0x40 && (report[2] & ~AuraReports.LastChunkFlag) == (int)channel - 1);
            var painted = new RgbColor(report[5], report[6], report[7]);
            Assert.Equal(IdentificationPalette.ColorFor(channel), painted);
        }
    }

    [Theory]
    [InlineData(ArgbChannel.Strip1, "Red")]
    [InlineData(ArgbChannel.Strip2, "Green")]
    [InlineData(ArgbChannel.Strip3, "Blue")]
    public void Each_channel_is_named_after_the_colour_it_is_painted(ArgbChannel channel, string name)
    {
        Assert.Equal(name, IdentificationPalette.NameFor(channel));
    }
}
