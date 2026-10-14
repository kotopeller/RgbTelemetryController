using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.App.Lighting.Usb;
using RgbTelemetryController.App.Lighting.Vga;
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
    private readonly Func<IGpuLightingZone?> _gpuZoneFactory;
    private IAuraUsbTransport? _transport;
    private IGpuLightingZone? _gpuZone;
    private AuraController? _controller;

    public DirectLightingBackend(Func<IAuraUsbTransport> transportFactory)
        : this(transportFactory, () => null)
    {
    }

    /// <summary>
    /// The graphics card sits on a controller of its own, and on machines without ASUS's library
    /// it cannot be reached at all, so its zone is optional.
    /// </summary>
    public DirectLightingBackend(Func<IAuraUsbTransport> transportFactory, Func<IGpuLightingZone?> gpuZoneFactory)
    {
        ArgumentNullException.ThrowIfNull(transportFactory);
        ArgumentNullException.ThrowIfNull(gpuZoneFactory);
        _transportFactory = transportFactory;
        _gpuZoneFactory = gpuZoneFactory;
    }

    public ValueTask AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_controller is not null)
        {
            return ValueTask.CompletedTask;
        }

        _transport ??= _transportFactory();
        _gpuZone ??= _gpuZoneFactory();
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
        _gpuZone?.Write(frame.Gpu);
        return ValueTask.CompletedTask;
    }

    public ValueTask IdentifyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var controller = RequireController();
        foreach (var strip in IdentificationPalette.Channels)
        {
            controller.WriteChannel(Channel(strip), Repeat(IdentificationPalette.ColorFor(strip), HeaderLedCount));
        }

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

        _gpuZone?.Write(RgbColor.Black);
        return ValueTask.CompletedTask;
    }

    public ValueTask ReleaseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The next acquire starts from nothing: a fresh handle, direct mode taken again and the
        // card put back on its static effect. After sleep the controllers have lost that state
        // while the old handle still accepts writes, so keeping it would paint into the void.
        return DisposeAsync();
    }

    public ValueTask DisposeAsync()
    {
        _controller = null;
        _transport?.Dispose();
        _transport = null;
        _gpuZone?.Dispose();
        _gpuZone = null;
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
