using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Lighting;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.Core.Tests.Lighting;

public sealed class LightingPolicyTests
{
    [Theory]
    [InlineData(OperatingMode.Dynamic, false)]
    [InlineData(OperatingMode.InteriorOnly, true)]
    public void Front_blackout_matches_mode(OperatingMode mode, bool black)
    {
        var colors = new MetricColors(new(1, 2, 3), new(4, 5, 6), new(7, 8, 9));
        var frame = LightingPolicy.Build(mode, colors, true);

        Assert.Equal(black ? RgbColor.Black : colors.SystemTemperature, frame.Front);
    }

    [Fact]
    public void Dynamic_maps_every_enabled_zone_to_its_metric_color()
    {
        var colors = new MetricColors(new(1, 2, 3), new(4, 5, 6), new(7, 8, 9));

        var frame = LightingPolicy.Build(OperatingMode.Dynamic, colors, true);

        Assert.Equal(colors.SystemTemperature, frame.Front);
        Assert.Equal(colors.CpuLoad, frame.WaterBlock);
        Assert.Equal(colors.SystemTemperature, frame.Internal);
        Assert.Equal(colors.GpuLoad, frame.Gpu);
        Assert.Equal(colors.SystemTemperature, frame.Motherboard);
    }

    [Fact]
    public void All_off_blacks_every_zone()
    {
        var colors = new MetricColors(new(1, 2, 3), new(4, 5, 6), new(7, 8, 9));

        Assert.All(LightingPolicy.Build(OperatingMode.AllOff, colors, true).AllColors,
            color => Assert.Equal(RgbColor.Black, color));
    }

    [Theory]
    [InlineData(OperatingMode.Dynamic)]
    [InlineData(OperatingMode.InteriorOnly)]
    [InlineData(OperatingMode.AllOff)]
    public void Disabled_motherboard_is_black_in_every_mode(OperatingMode mode)
    {
        var colors = new MetricColors(new(1, 2, 3), new(4, 5, 6), new(7, 8, 9));

        Assert.Equal(RgbColor.Black, LightingPolicy.Build(mode, colors, false).Motherboard);
    }
}
