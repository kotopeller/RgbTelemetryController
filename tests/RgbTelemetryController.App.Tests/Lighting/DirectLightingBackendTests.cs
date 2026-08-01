using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.App.Lighting.Ene;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class DirectLightingBackendTests
{
    private static readonly ChannelMapping Mapping =
        new(ArgbChannel.Strip3, ArgbChannel.Strip2, ArgbChannel.Strip1);

    [Fact]
    public async Task Acquire_without_a_controller_fails_with_a_named_reason()
    {
        var bus = new FakeSmbusTransport();
        await using var backend = new DirectLightingBackend(() => bus);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await backend.AcquireAsync(CancellationToken.None));

        Assert.Contains("ENE", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mainboard_colour_is_written_and_committed()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);
        bus.Writes.Clear();

        var frame = new LightingFrame(
            RgbColor.Black, RgbColor.Black, RgbColor.Black, RgbColor.Black, new RgbColor(9, 8, 7));
        await backend.ApplyAsync(frame, Mapping, CancellationToken.None);

        var data = bus.Writes.Where(write => write.Register == 0x03).Select(write => write.Value).ToArray();
        Assert.Contains<byte>(9, data);
        Assert.Contains<byte>(8, data);
        Assert.Contains<byte>(7, data);
    }

    [Fact]
    public async Task Disposing_releases_the_transport()
    {
        var bus = CreateBusWithController();
        var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);

        await backend.DisposeAsync();

        Assert.True(bus.Disposed);
    }

    // The fake answers the data port according to the register most recently selected on
    // that address, so the signature is seeded one character per register (see EneDiscoveryTests).
    private static FakeSmbusTransport CreateBusWithController()
    {
        var bus = new FakeSmbusTransport();
        bus.Registers[(0x4E, EneRegisters.DeviceName)] = (byte)'A';
        bus.Registers[(0x4E, (ushort)(EneRegisters.DeviceName + 1))] = (byte)'U';
        return bus;
    }
}
