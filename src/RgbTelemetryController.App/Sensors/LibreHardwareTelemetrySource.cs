using LibreHardwareMonitor.Hardware;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Sensors;

public sealed class LibreHardwareTelemetrySource : IHardwareTelemetrySource
{
    private readonly object _sync = new();
    private readonly ILhmTelemetryReader _lhm;
    private readonly INvmlClient _nvml;
    private bool _disposed;

    public LibreHardwareTelemetrySource()
        : this(new LhmTelemetryReader(), new NvmlClient())
    {
    }

    internal LibreHardwareTelemetrySource(ILhmTelemetryReader lhm, INvmlClient nvml)
    {
        ArgumentNullException.ThrowIfNull(lhm);
        ArgumentNullException.ThrowIfNull(nvml);

        _lhm = lhm;
        _nvml = nvml;
    }

    public ValueTask<RawTelemetry> ReadAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            var telemetry = _lhm.Read();
            if ((telemetry.GpuCoreC is not null && telemetry.GpuLoadPercent is not null)
                || !_nvml.TryReadGpu0(out var temperatureC, out var utilizationPercent))
            {
                return ValueTask.FromResult(telemetry);
            }

            return ValueTask.FromResult(telemetry with
            {
                GpuCoreC = telemetry.GpuCoreC ?? temperatureC,
                GpuLoadPercent = telemetry.GpuLoadPercent ?? utilizationPercent
            });
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            try
            {
                _lhm.Dispose();
            }
            finally
            {
                _nvml.Dispose();
            }

            return ValueTask.CompletedTask;
        }
    }
}

internal interface ILhmTelemetryReader : IDisposable
{
    RawTelemetry Read();
}

internal sealed class LhmTelemetryReader : ILhmTelemetryReader
{
    private readonly Computer _computer;
    private readonly object _sync = new();
    private bool _disposed;

    public LhmTelemetryReader()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true
        };
        _computer.Open();
    }

    public RawTelemetry Read()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var readings = new List<HardwareSensorReading>();
            foreach (var hardware in _computer.Hardware)
            {
                UpdateAndCollect(hardware, readings);
            }

            return TelemetrySensorSelector.Select(readings);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _computer.Close();
        }
    }

    private static void UpdateAndCollect(IHardware hardware, ICollection<HardwareSensorReading> readings)
    {
        hardware.Update();
        foreach (var sensor in hardware.Sensors)
        {
            readings.Add(new HardwareSensorReading(
                hardware.HardwareType.ToString(),
                sensor.SensorType.ToString(),
                sensor.Name,
                sensor.Value));
        }

        foreach (var subHardware in hardware.SubHardware)
        {
            UpdateAndCollect(subHardware, readings);
        }
    }
}
