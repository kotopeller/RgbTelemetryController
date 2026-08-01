using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.Core.Telemetry;

public sealed record TrackedTelemetry(
    TrackedMetric CpuPackage,
    TrackedMetric GpuCore,
    TrackedMetric CpuLoad,
    TrackedMetric GpuLoad);

public sealed record MetricColors(
    RgbColor SystemTemperature,
    RgbColor CpuLoad,
    RgbColor GpuLoad);

public sealed class TelemetryColorPolicy
{
    private readonly PiecewiseGradient _temperatureGradient;
    private readonly PiecewiseGradient _loadGradient;

    private TelemetryColorPolicy(PiecewiseGradient temperatureGradient, PiecewiseGradient loadGradient)
    {
        _temperatureGradient = temperatureGradient;
        _loadGradient = loadGradient;
    }

    public static TelemetryColorPolicy CreateDefault() =>
        new(new PiecewiseGradient(DefaultGradients.Temperature), new PiecewiseGradient(DefaultGradients.Load));

    public static TelemetryColorPolicy Create(ControllerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        return new(
            new PiecewiseGradient(config.TemperatureGradient),
            new PiecewiseGradient(config.LoadGradient));
    }

    public MetricColors Map(TrackedTelemetry tracked) =>
        new(MapSystemTemperature(tracked.CpuPackage, tracked.GpuCore), MapLoad(tracked.CpuLoad), MapLoad(tracked.GpuLoad));

    private RgbColor MapSystemTemperature(TrackedMetric cpuPackage, TrackedMetric gpuCore)
    {
        if (IsMissing(cpuPackage) || IsMissing(gpuCore))
        {
            return RgbColor.DimPurple;
        }

        return _temperatureGradient.Map(Math.Max(cpuPackage.Value!.Value, gpuCore.Value!.Value));
    }

    private RgbColor MapLoad(TrackedMetric load) =>
        IsMissing(load) ? RgbColor.DimPurple : _loadGradient.Map(load.Value!.Value);

    private static bool IsMissing(TrackedMetric metric) =>
        metric.Status == MetricStatus.Missing || metric.Value is null;
}
