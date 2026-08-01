using RgbTelemetryController.App.Lighting.Ene;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class EneControllerTests
{
    private const byte Address = 0x4E;

    [Fact]
    public void Register_write_selects_the_register_then_writes_the_value()
    {
        var bus = new FakeSmbusTransport();
        var controller = new EneController(bus, Address);

        controller.WriteRegister(0x8020, 0x01);

        Assert.Equal(
            [(Address, (byte)0x00, (byte)0x80), (Address, (byte)0x01, (byte)0x20), (Address, (byte)0x03, (byte)0x01)],
            bus.Writes);
    }

    [Fact]
    public void Register_read_selects_the_register_then_reads_the_data_port()
    {
        var bus = new FakeSmbusTransport();
        bus.Reads[(Address, 0x81)] = 0x41;
        var controller = new EneController(bus, Address);

        var value = controller.ReadRegister(0x1000);

        Assert.Equal(0x41, value);
        Assert.Equal(
            [(Address, (byte)0x00, (byte)0x10), (Address, (byte)0x01, (byte)0x00)],
            bus.Writes);
    }

    [Fact]
    public void Colors_are_written_as_red_green_blue_triples()
    {
        var bus = new FakeSmbusTransport();
        var controller = new EneController(bus, Address);

        controller.WriteColors(0x8000, [new RgbColor(1, 2, 3), new RgbColor(4, 5, 6)]);

        var data = bus.Writes.Where(write => write.Register == 0x03).Select(write => write.Value).ToArray();
        Assert.Equal<byte[]>([1, 2, 3, 4, 5, 6], data);
    }

    [Fact]
    public void Direct_mode_and_commit_write_their_registers()
    {
        var bus = new FakeSmbusTransport();
        var controller = new EneController(bus, Address);

        controller.EnableDirectMode();
        controller.Commit();

        var selections = bus.Writes.Where(write => write.Register != 0x03).ToArray();
        Assert.Contains(((byte)Address, (byte)0x00, (byte)0x80), selections);
        Assert.Contains(((byte)Address, (byte)0x01, (byte)0x20), selections);
        Assert.Contains(((byte)Address, (byte)0x01, (byte)0xA0), selections);
    }
}
