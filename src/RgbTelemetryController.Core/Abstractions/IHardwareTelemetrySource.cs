using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.Core.Abstractions;

public interface IHardwareTelemetrySource : IAsyncDisposable
{
    ValueTask<RawTelemetry> ReadAsync(CancellationToken cancellationToken);
}
