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

        var registers = ReconstructRegisters(bus.Writes);

        // Mapping.Front is Strip3, so the front colour must land at exactly the third header block.
        var frontBase = HeaderBase(ArgbChannel.Strip3);
        Assert.Equal(11, registers[frontBase]);
        Assert.Equal(12, registers[(ushort)(frontBase + 1)]);
        Assert.Equal(13, registers[(ushort)(frontBase + 2)]);

        // The other two headers (WaterBlock=Strip2, Internal=Strip1) stayed black, so a swap
        // that put the front colour on either of them would be caught here.
        Assert.Equal(0, registers[HeaderBase(ArgbChannel.Strip1)]);
        Assert.Equal(0, registers[HeaderBase(ArgbChannel.Strip2)]);

        // Guards against overlapping header blocks: three distinct bases, 360 registers apart.
        ushort[] bases = [HeaderBase(ArgbChannel.Strip1), HeaderBase(ArgbChannel.Strip2), HeaderBase(ArgbChannel.Strip3)];
        Assert.Equal(bases.Length, bases.Distinct().Count());
        Assert.Equal(360, bases[1] - bases[0]);
        Assert.Equal(360, bases[2] - bases[1]);
    }

    [Fact]
    public async Task Identify_paints_the_headers_red_green_blue()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);
        bus.Writes.Clear();

        await backend.IdentifyAsync(CancellationToken.None);

        var registers = ReconstructRegisters(bus.Writes);

        var strip1 = HeaderBase(ArgbChannel.Strip1);
        Assert.Equal(255, registers[strip1]);
        Assert.Equal(0, registers[(ushort)(strip1 + 1)]);
        Assert.Equal(0, registers[(ushort)(strip1 + 2)]);

        var strip2 = HeaderBase(ArgbChannel.Strip2);
        Assert.Equal(0, registers[strip2]);
        Assert.Equal(255, registers[(ushort)(strip2 + 1)]);
        Assert.Equal(0, registers[(ushort)(strip2 + 2)]);

        var strip3 = HeaderBase(ArgbChannel.Strip3);
        Assert.Equal(0, registers[strip3]);
        Assert.Equal(0, registers[(ushort)(strip3 + 1)]);
        Assert.Equal(255, registers[(ushort)(strip3 + 2)]);
    }

    // Reconstructs the 16-bit register address each data write (port 0x03) targeted, from the
    // interleaved register-select writes (port 0x00 = high byte, port 0x01 = low byte) that
    // precede every data byte. Later writes to the same register overwrite earlier ones.
    private static Dictionary<ushort, byte> ReconstructRegisters(IEnumerable<(byte Address, byte Register, byte Value)> writes)
    {
        var registers = new Dictionary<ushort, byte>();
        byte high = 0;
        byte low = 0;
        foreach (var write in writes)
        {
            switch (write.Register)
            {
                case 0x00:
                    high = write.Value;
                    break;
                case 0x01:
                    low = write.Value;
                    break;
                case 0x03:
                    registers[(ushort)((high << 8) | low)] = write.Value;
                    break;
            }
        }

        return registers;
    }

    private static ushort HeaderBase(ArgbChannel channel) =>
        (ushort)(EneRegisters.Colors + ((int)channel * 120 * 3));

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
