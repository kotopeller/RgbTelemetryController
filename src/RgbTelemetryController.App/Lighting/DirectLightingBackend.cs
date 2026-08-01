using RgbTelemetryController.App.Lighting.Ene;
using RgbTelemetryController.App.Lighting.Smbus;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Lighting;

public sealed class DirectLightingBackend : ILightingBackend
{
    private const int MainboardLedCount = 4;

    private readonly Func<ISmbusTransport> _transportFactory;
    private ISmbusTransport? _transport;
    private EneController? _mainboard;

    public DirectLightingBackend(Func<ISmbusTransport> transportFactory)
    {
        ArgumentNullException.ThrowIfNull(transportFactory);
        _transportFactory = transportFactory;
    }

    public ValueTask AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_mainboard is not null)
        {
            return ValueTask.CompletedTask;
        }

        var transport = _transport ??= _transportFactory();
        var controllers = EneDiscovery.FindControllers(transport);
        _mainboard = controllers.Count > 0
            ? controllers[0]
            : throw new InvalidOperationException("No ENE lighting controller answered on the system SMBus.");

        _mainboard.EnableDirectMode();
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = RequireMainboard();
        IReadOnlyList<LightingDevice> devices = [new LightingDevice("Mainboard", MainboardLedCount)];
        return ValueTask.FromResult(devices);
    }

    public ValueTask ApplyAsync(LightingFrame frame, ChannelMapping mapping, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(mapping);
        cancellationToken.ThrowIfCancellationRequested();

        var mainboard = RequireMainboard();
        mainboard.WriteColors(EneRegisters.Colors, Repeat(frame.Motherboard, MainboardLedCount));
        mainboard.Commit();
        return ValueTask.CompletedTask;
    }

    public ValueTask IdentifyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = RequireMainboard();
        return ValueTask.CompletedTask;
    }

    public ValueTask BlackoutAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mainboard = RequireMainboard();
        mainboard.WriteColors(EneRegisters.Colors, Repeat(RgbColor.Black, MainboardLedCount));
        mainboard.Commit();
        return ValueTask.CompletedTask;
    }

    public ValueTask ReleaseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _mainboard = null;
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _mainboard = null;
        _transport?.Dispose();
        _transport = null;
        return ValueTask.CompletedTask;
    }

    private EneController RequireMainboard() =>
        _mainboard ?? throw new InvalidOperationException("The ENE lighting controller has not been acquired.");

    private static RgbColor[] Repeat(RgbColor color, int count)
    {
        var colors = new RgbColor[count];
        Array.Fill(colors, color);
        return colors;
    }
}
