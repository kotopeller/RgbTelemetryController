using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.Core.Lighting;

public static class LightingPolicy
{
    public static LightingFrame Build(OperatingMode mode, MetricColors colors, bool motherboardEnabled)
    {
        LightingFrame frame = mode switch
        {
            OperatingMode.Dynamic => new(colors.SystemTemperature, colors.CpuLoad, colors.SystemTemperature, colors.GpuLoad, colors.SystemTemperature),
            OperatingMode.InteriorOnly => new(RgbColor.Black, colors.CpuLoad, colors.SystemTemperature, colors.GpuLoad, colors.SystemTemperature),
            OperatingMode.AllOff => new(RgbColor.Black, RgbColor.Black, RgbColor.Black, RgbColor.Black, RgbColor.Black),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
        };

        return motherboardEnabled ? frame : frame with { Motherboard = RgbColor.Black };
    }
}
