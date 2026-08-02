using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.Core.Tests.Lighting;

public sealed class BrightnessTests
{
    [Theory]
    [InlineData(100, 200)]
    [InlineData(50, 100)]
    [InlineData(25, 50)]
    [InlineData(0, 0)]
    public void Scaling_reduces_every_channel_by_the_same_fraction(int percent, byte expected)
    {
        var scaled = new RgbColor(200, 200, 200).Scale(percent);

        Assert.Equal(new RgbColor(expected, expected, expected), scaled);
    }

    [Fact]
    public void Scaling_keeps_the_hue_it_was_given()
    {
        var scaled = new RgbColor(255, 128, 0).Scale(50);

        Assert.Equal(new RgbColor(128, 64, 0), scaled);
    }

    [Fact]
    public void A_dimmed_frame_dims_every_zone_including_the_card()
    {
        var frame = new LightingFrame(
            new RgbColor(100, 100, 100),
            new RgbColor(100, 100, 100),
            new RgbColor(100, 100, 100),
            new RgbColor(100, 100, 100),
            new RgbColor(100, 100, 100));

        var dimmed = frame.Scaled(25);

        Assert.All(dimmed.AllColors, color => Assert.Equal(new RgbColor(25, 25, 25), color));
    }

    [Fact]
    public void Full_brightness_leaves_the_frame_untouched()
    {
        var frame = new LightingFrame(
            RgbColor.Red, RgbColor.Green, RgbColor.Blue, RgbColor.Yellow, RgbColor.Black);

        Assert.Same(frame, frame.Scaled(100));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void A_brightness_outside_the_range_is_rejected_by_the_configuration(int percent)
    {
        var config = new ControllerConfig { BrightnessPercent = percent };

        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
    }
}
