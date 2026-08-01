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

    [Fact]
    public async Task Front_colour_goes_to_the_mapped_header()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);
        bus.Writes.Clear();

        var frame = new LightingFrame(
            new RgbColor(11, 12, 13), RgbColor.Black, RgbColor.Black, RgbColor.Black, RgbColor.Black);
        await backend.ApplyAsync(frame, Mapping, CancellationToken.None);

        // Mapping.Front is Strip3, so the third header block.
        var expectedBase = 0x8000 + (3 * 120 * 3);
        Assert.Contains(bus.Writes, write => write.Register == 0x01 && write.Value == (byte)(expectedBase & 0xFF));
    }

    [Fact]
    public async Task Identify_paints_the_headers_red_green_blue()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);
        bus.Writes.Clear();

        await backend.IdentifyAsync(CancellationToken.None);

        var data = bus.Writes.Where(write => write.Register == 0x03).Select(write => write.Value).ToArray();
        Assert.Equal<byte[]>([255, 0, 0], data[..3]);
        Assert.Equal<byte[]>([0, 255, 0], data[(120 * 3)..((120 * 3) + 3)]);
        Assert.Equal<byte[]>([0, 0, 255], data[(240 * 3)..((240 * 3) + 3)]);
    }

    [Fact]
    public async Task Enumerate_reports_the_mainboard_and_three_headers()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);

        var devices = await backend.EnumerateAsync(CancellationToken.None);

        Assert.Equal(["Mainboard", "Header 1", "Header 2", "Header 3"], devices.Select(device => device.Name));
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
