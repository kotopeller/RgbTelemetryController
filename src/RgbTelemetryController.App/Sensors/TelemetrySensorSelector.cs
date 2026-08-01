using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Sensors;

public sealed record HardwareSensorReading(
    string HardwareType,
    string SensorType,
    string Name,
    double? Value);

public static class TelemetrySensorSelector
{
    public static RawTelemetry Select(IEnumerable<HardwareSensorReading> sensors)
    {
        ArgumentNullException.ThrowIfNull(sensors);

        var readings = sensors as IReadOnlyCollection<HardwareSensorReading> ?? sensors.ToArray();
        var cpuPackage = FindValue(readings, "Cpu", "Temperature", "CPU Package");

        return new RawTelemetry(
            cpuPackage ?? FindValue(readings, "Cpu", "Temperature", "Core Max"),
            FindValue(readings, "GpuNvidia", "Temperature", "GPU Core"),
            FindValue(readings, "Cpu", "Load", "CPU Total"),
            FindValue(readings, "GpuNvidia", "Load", "GPU Core"));
    }

    private static double? FindValue(
        IEnumerable<HardwareSensorReading> readings,
        string hardwareType,
        string sensorType,
        string name)
    {
        foreach (var reading in readings)
        {
            if (reading.Value.HasValue
                && string.Equals(reading.HardwareType, hardwareType, StringComparison.Ordinal)
                && string.Equals(reading.SensorType, sensorType, StringComparison.Ordinal)
                && string.Equals(reading.Name, name, StringComparison.Ordinal))
            {
                return reading.Value;
            }
        }

        return null;
    }
}
