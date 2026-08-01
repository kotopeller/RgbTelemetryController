using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.Core.Tests.Configuration;

public sealed class ControllerConfigTests
{
    [Theory]
    [InlineData(double.Epsilon)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MaxValue)]
    public void Validate_rejects_sample_intervals_outside_safe_timer_bounds(double seconds)
    {
        var config = ControllerConfig.CreateDefault() with { SampleIntervalSeconds = seconds };

        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
    }

    [Theory]
    [InlineData(double.Epsilon)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MaxValue)]
    public void Validate_rejects_smoothing_constants_outside_safe_operational_bounds(double seconds)
    {
        var config = ControllerConfig.CreateDefault() with { SmoothingTimeConstantSeconds = seconds };

        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(int.MaxValue)]
    public void Validate_rejects_sensor_hold_durations_outside_safe_operational_bounds(int seconds)
    {
        var config = ControllerConfig.CreateDefault() with { SensorHoldSeconds = seconds };

        Assert.Throws<ArgumentOutOfRangeException>(config.Validate);
    }

    [Theory]
    [InlineData(0.001, 0.001, 1)]
    [InlineData(86400, 86400, 86400)]
    public void Validate_accepts_safe_timing_boundaries(
        double sampleIntervalSeconds,
        double smoothingSeconds,
        int holdSeconds)
    {
        var config = ControllerConfig.CreateDefault() with
        {
            SampleIntervalSeconds = sampleIntervalSeconds,
            SmoothingTimeConstantSeconds = smoothingSeconds,
            SensorHoldSeconds = holdSeconds
        };

        config.Validate();
    }
}
