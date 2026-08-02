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

/// <summary>
/// Decides when to re-enumerate after the graphics card fails to show up. The library lists
/// hardware once, when it is opened, and at boot this application can win the race against the
/// display driver and come up with no GPU at all. Retries are spaced out and bounded, so a
/// machine that genuinely has no supported card stops paying for them.
/// </summary>
internal sealed class MissingGpuRetry
{
    private const int ReadsBetweenAttempts = 10;
    private const int MaximumAttempts = 6;

    private int _readsWithoutGpu;
    private int _attempts;

    public bool ShouldReopen(bool gpuPresent)
    {
        if (gpuPresent)
        {
            _readsWithoutGpu = 0;
            return false;
        }

        _readsWithoutGpu++;
        if (_readsWithoutGpu % ReadsBetweenAttempts != 0 || _attempts >= MaximumAttempts)
        {
            return false;
        }

        _attempts++;
        return true;
    }
}

internal sealed class LhmTelemetryReader : ILhmTelemetryReader
{
    private readonly Computer _computer;
    private readonly MissingGpuRetry _missingGpu = new();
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

            if (_missingGpu.ShouldReopen(HasGpu()))
            {
                _computer.Close();
                _computer.Open();
            }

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

    private bool HasGpu() => _computer.Hardware.Any(hardware =>
        hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel);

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
