using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.Core.Tests.Color;

public sealed class PiecewiseGradientTests
{
    private static readonly PiecewiseGradient Temperature = new(
    [
        new(35, new(0, 0, 255)),
        new(50, new(0, 255, 0)),
        new(70, new(255, 255, 0)),
        new(85, new(255, 0, 0))
    ]);

    [Theory]
    [InlineData(20, 0, 0, 255)]
    [InlineData(35, 0, 0, 255)]
    [InlineData(50, 0, 255, 0)]
    [InlineData(85, 255, 0, 0)]
    [InlineData(100, 255, 0, 0)]
    public void Map_clamps_and_returns_stops(double value, byte r, byte g, byte b) =>
        Assert.Equal(new RgbColor(r, g, b), Temperature.Map(value));

    [Fact]
    public void Map_interpolates_between_stops() =>
        Assert.Equal(new RgbColor(128, 255, 0), Temperature.Map(60));

    [Fact]
    public void Constructor_rejects_empty_stops() =>
        Assert.Throws<ArgumentException>(() => new PiecewiseGradient([]));

    [Fact]
    public void Constructor_rejects_duplicate_stop_values() =>
        Assert.Throws<ArgumentException>(() => new PiecewiseGradient(
        [
            new(35, new(0, 0, 255)),
            new(35, new(0, 255, 0))
        ]));

    [Fact]
    public void Constructor_rejects_decreasing_stop_values() =>
        Assert.Throws<ArgumentException>(() => new PiecewiseGradient(
        [
            new(50, new(0, 0, 255)),
            new(35, new(0, 255, 0))
        ]));

    [Fact]
    public void Constructor_rejects_nan_stop_values() =>
        Assert.Throws<ArgumentException>(() => new PiecewiseGradient(
        [
            new(double.NaN, new(0, 0, 255)),
            new(50, new(0, 255, 0))
        ]));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Map_rejects_non_finite_inputs_directly(double value) =>
        Assert.Throws<ArgumentException>(() => Temperature.Map(value));
}
