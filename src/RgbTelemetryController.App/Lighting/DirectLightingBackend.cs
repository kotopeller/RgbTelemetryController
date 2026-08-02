using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.App.Lighting.Usb;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Lighting;

/// <summary>
/// Drives the board's Aura controller over its HID interface, with no vendor software in the
/// loop. Direct mode is taken once on acquire and held; every frame is plain colour writes.
/// </summary>
public sealed class DirectLightingBackend : ILightingBackend
{
    private const int MainboardLedCount = 4;
    private const int HeaderLedCount = 120;
    private const byte MainboardChannel = 4;

    private readonly Func<IAuraUsbTransport> _transportFactory;
    private IAuraUsbTransport? _transport;
    private AuraController? _controller;

    public DirectLightingBackend(Func<IAuraUsbTransport> transportFactory)
    {
        ArgumentNullException.ThrowIfNull(transportFactory);
        _transportFactory = transportFactory;
    }

    public ValueTask AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_controller is not null)
        {
            return ValueTask.CompletedTask;
        }

        _transport ??= _transportFactory();
        var controller = new AuraController(_transport);
        controller.EnableDirectMode();
        _controller = controller;
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = RequireController();
        IReadOnlyList<LightingDevice> devices =
        [
            new LightingDevice("Mainboard", MainboardLedCount),
            new LightingDevice("Header 1", HeaderLedCount),
            new LightingDevice("Header 2", HeaderLedCount),
            new LightingDevice("Header 3", HeaderLedCount)
        ];
        return ValueTask.FromResult(devices);
    }

    public ValueTask ApplyAsync(LightingFrame frame, ChannelMapping mapping, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(mapping);
        cancellationToken.ThrowIfCancellationRequested();

        var controller = RequireController();
        controller.WriteChannel(MainboardChannel, Repeat(frame.Motherboard, MainboardLedCount));
        controller.WriteChannel(Channel(mapping.Front), Repeat(frame.Front, HeaderLedCount));
        controller.WriteChannel(Channel(mapping.WaterBlock), Repeat(frame.WaterBlock, HeaderLedCount));
        controller.WriteChannel(Channel(mapping.Internal), Repeat(frame.Internal, HeaderLedCount));
        return ValueTask.CompletedTask;
    }

    public ValueTask IdentifyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var controller = RequireController();
        controller.WriteChannel(Channel(ArgbChannel.Strip1), Repeat(RgbColor.Red, HeaderLedCount));
        controller.WriteChannel(Channel(ArgbChannel.Strip2), Repeat(RgbColor.Green, HeaderLedCount));
        controller.WriteChannel(Channel(ArgbChannel.Strip3), Repeat(RgbColor.Blue, HeaderLedCount));
        return ValueTask.CompletedTask;
    }

    public ValueTask BlackoutAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var controller = RequireController();
        controller.WriteChannel(MainboardChannel, Repeat(RgbColor.Black, MainboardLedCount));
        foreach (var strip in new[] { ArgbChannel.Strip1, ArgbChannel.Strip2, ArgbChannel.Strip3 })
        {
            controller.WriteChannel(Channel(strip), Repeat(RgbColor.Black, HeaderLedCount));
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask ReleaseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _controller = null;
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _controller = null;
        _transport?.Dispose();
        _transport = null;
        return ValueTask.CompletedTask;
    }

    private AuraController RequireController() =>
        _controller ?? throw new InvalidOperationException("The Aura lighting controller has not been acquired.");

    /// <summary>The configuration numbers the headers from one; the controller numbers them from zero.</summary>
    private static byte Channel(ArgbChannel channel) => (byte)((int)channel - 1);

    private static RgbColor[] Repeat(RgbColor color, int count)
    {
        var colors = new RgbColor[count];
        Array.Fill(colors, color);
        return colors;
    }
}
