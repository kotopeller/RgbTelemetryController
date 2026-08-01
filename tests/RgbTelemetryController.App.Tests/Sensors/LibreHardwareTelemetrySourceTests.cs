using RgbTelemetryController.App.Sensors;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Tests.Sensors;

public sealed class LibreHardwareTelemetrySourceTests
{
    [Fact]
    public async Task Nvml_fills_only_missing_gpu_values()
    {
        var lhm = new FakeLhmSnapshot(new RawTelemetry(60, null, 30, 70));
        var nvml = new FakeNvmlClient(55, 80);
        await using var source = new LibreHardwareTelemetrySource(lhm, nvml);

        Assert.Equal(new RawTelemetry(60, 55, 30, 70),
            await source.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Nvml_fills_both_gpu_readings_when_lhm_has_none()
    {
        var lhm = new FakeLhmSnapshot(new RawTelemetry(60, null, 30, null));
        var nvml = new FakeNvmlClient(55, 80);
        await using var source = new LibreHardwareTelemetrySource(lhm, nvml);

        Assert.Equal(new RawTelemetry(60, 55, 30, 80),
            await source.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Preserves_lhm_gpu_readings_when_nvml_is_available()
    {
        var lhm = new FakeLhmSnapshot(new RawTelemetry(60, 50, 30, 70));
        var nvml = new FakeNvmlClient(55, 80);
        await using var source = new LibreHardwareTelemetrySource(lhm, nvml);

        Assert.Equal(new RawTelemetry(60, 50, 30, 70),
            await source.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Retains_lhm_readings_when_nvml_is_unavailable()
    {
        var lhm = new FakeLhmSnapshot(new RawTelemetry(60, null, 30, null));
        var nvml = new FakeNvmlClient(available: false);
        await using var source = new LibreHardwareTelemetrySource(lhm, nvml);

        Assert.Equal(new RawTelemetry(60, null, 30, null),
            await source.ReadAsync(CancellationToken.None));
    }

    private sealed class FakeLhmSnapshot(RawTelemetry snapshot) : ILhmTelemetryReader
    {
        public RawTelemetry Read() => snapshot;

        public void Dispose()
        {
        }
    }

    private sealed class FakeNvmlClient : INvmlClient
    {
        private readonly bool _available;
        private readonly double _temperatureC;
        private readonly double _utilizationPercent;

        public FakeNvmlClient(double temperatureC = 0, double utilizationPercent = 0, bool available = true)
        {
            _temperatureC = temperatureC;
            _utilizationPercent = utilizationPercent;
            _available = available;
        }

        public bool TryReadGpu0(out double temperatureC, out double utilizationPercent)
        {
            temperatureC = _temperatureC;
            utilizationPercent = _utilizationPercent;
            return _available;
        }

        public void Dispose()
        {
        }
    }
}
