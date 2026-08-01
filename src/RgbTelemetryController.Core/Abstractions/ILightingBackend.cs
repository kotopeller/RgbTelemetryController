using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.Core.Abstractions;

public sealed record LightingDevice(string Name, int LightCount);

public interface ILightingBackend : IAsyncDisposable
{
    ValueTask AcquireAsync(CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken);

    ValueTask ApplyAsync(LightingFrame frame, ChannelMapping mapping, CancellationToken cancellationToken);

    ValueTask IdentifyAsync(CancellationToken cancellationToken);

    ValueTask BlackoutAsync(CancellationToken cancellationToken);

    ValueTask ReleaseAsync(CancellationToken cancellationToken);
}
