using RgbTelemetryController.App.Sensors;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Tests.Sensors;

public sealed class TelemetrySensorSelectorTests
{
    [Fact]
    public void Selects_cpu_package_total_load_and_gpu_core()
    {
        HardwareSensorReading[] sensors =
        [
            new("Cpu", "Temperature", "Core Max", 62),
            new("Cpu", "Temperature", "CPU Package", 58),
            new("Cpu", "Load", "CPU Total", 40),
            new("GpuNvidia", "Temperature", "GPU Core", 55),
            new("GpuNvidia", "Load", "GPU Core", 75)
        ];

        Assert.Equal(new RawTelemetry(58, 55, 40, 75), TelemetrySensorSelector.Select(sensors));
    }

    [Fact]
    public void Uses_core_max_when_cpu_package_is_unavailable()
    {
        HardwareSensorReading[] sensors =
        [
            new("Cpu", "Temperature", "Core Max", 62),
            new("Cpu", "Load", "CPU Total", 40)
        ];

        Assert.Equal(new RawTelemetry(62, null, 40, null), TelemetrySensorSelector.Select(sensors));
    }

    [Fact]
    public void Returns_null_for_unavailable_gpu_readings()
    {
        HardwareSensorReading[] sensors =
        [
            new("Cpu", "Temperature", "CPU Package", 58),
            new("Cpu", "Load", "CPU Total", 40),
            new("GpuAmd", "Temperature", "GPU Core", 55),
            new("GpuNvidia", "Load", "Memory", 75)
        ];

        Assert.Equal(new RawTelemetry(58, null, 40, null), TelemetrySensorSelector.Select(sensors));
    }
}
