using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.Core.Tests.Telemetry;

public sealed class TelemetryColorPolicyTests
{
    [Fact]
    public void System_temperature_uses_hotter_cpu_or_gpu()
    {
        var tracked = new TrackedTelemetry(
            new(55, MetricStatus.Valid), new(70, MetricStatus.Valid),
            new(10, MetricStatus.Valid), new(90, MetricStatus.Valid));

        var colors = TelemetryColorPolicy.CreateDefault().Map(tracked);

        Assert.Equal(new RgbColor(255, 255, 0), colors.SystemTemperature);
        Assert.Equal(new RgbColor(0, 255, 0), colors.CpuLoad);
        Assert.Equal(new RgbColor(255, 0, 0), colors.GpuLoad);
    }

    [Fact]
    public void One_missing_temperature_still_uses_the_readable_source()
    {
        var tracked = new TrackedTelemetry(
            new(null, MetricStatus.Missing), new(60, MetricStatus.Valid),
            new(20, MetricStatus.Valid), new(20, MetricStatus.Valid));

        Assert.Equal(new RgbColor(128, 255, 0), TelemetryColorPolicy.CreateDefault().Map(tracked).SystemTemperature);
    }

    [Fact]
    public void Both_temperatures_missing_makes_system_zone_purple()
    {
        var tracked = new TrackedTelemetry(
            new(null, MetricStatus.Missing), new(null, MetricStatus.Missing),
            new(20, MetricStatus.Valid), new(20, MetricStatus.Valid));

        Assert.Equal(RgbColor.DimPurple, TelemetryColorPolicy.CreateDefault().Map(tracked).SystemTemperature);
    }

    [Fact]
    public void Held_metrics_map_using_their_held_values()
    {
        var tracked = new TrackedTelemetry(
            new(50, MetricStatus.Held), new(55, MetricStatus.Held),
            new(50, MetricStatus.Held), new(90, MetricStatus.Held));

        var colors = TelemetryColorPolicy.CreateDefault().Map(tracked);

        Assert.Equal(new RgbColor(64, 255, 0), colors.SystemTemperature);
        Assert.Equal(RgbColor.Yellow, colors.CpuLoad);
        Assert.Equal(RgbColor.Red, colors.GpuLoad);
    }

    [Fact]
    public void Missing_cpu_load_only_makes_cpu_load_purple()
    {
        var tracked = new TrackedTelemetry(
            new(70, MetricStatus.Valid), new(60, MetricStatus.Valid),
            new(null, MetricStatus.Missing), new(90, MetricStatus.Valid));

        var colors = TelemetryColorPolicy.CreateDefault().Map(tracked);

        Assert.Equal(RgbColor.Yellow, colors.SystemTemperature);
        Assert.Equal(RgbColor.DimPurple, colors.CpuLoad);
        Assert.Equal(RgbColor.Red, colors.GpuLoad);
    }
}
