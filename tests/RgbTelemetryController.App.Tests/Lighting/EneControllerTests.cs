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

        // Verify register selections: for base 0x8000 with two colors, expect selections for 0x8000-0x8005
        var selections = bus.Writes.Where(write => write.Register != 0x03).ToArray();
        var expectedSelections = new[]
        {
            (Address, (byte)0x00, (byte)0x80), // 0x8000 high
            (Address, (byte)0x01, (byte)0x00), // 0x8000 low
            (Address, (byte)0x00, (byte)0x80), // 0x8001 high
            (Address, (byte)0x01, (byte)0x01), // 0x8001 low
            (Address, (byte)0x00, (byte)0x80), // 0x8002 high
            (Address, (byte)0x01, (byte)0x02), // 0x8002 low
            (Address, (byte)0x00, (byte)0x80), // 0x8003 high
            (Address, (byte)0x01, (byte)0x03), // 0x8003 low
            (Address, (byte)0x00, (byte)0x80), // 0x8004 high
            (Address, (byte)0x01, (byte)0x04), // 0x8004 low
            (Address, (byte)0x00, (byte)0x80), // 0x8005 high
            (Address, (byte)0x01, (byte)0x05), // 0x8005 low
        };
        Assert.Equal(expectedSelections, selections);

        // Verify data values: should be 1,2,3,4,5,6 written to data port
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

        // Verify the full ordered sequence:
        // EnableDirectMode writes 0x01 to register 0x8020:
        //   - Select high: (Address, 0x00, 0x80)
        //   - Select low: (Address, 0x01, 0x20)
        //   - Write data: (Address, 0x03, 0x01)
        // Commit writes 0x01 to register 0x80A0:
        //   - Select high: (Address, 0x00, 0x80)
        //   - Select low: (Address, 0x01, 0xA0)
        //   - Write data: (Address, 0x03, 0x01)
        var expectedWrites = new[]
        {
            (Address, (byte)0x00, (byte)0x80), // DirectMode select high
            (Address, (byte)0x01, (byte)0x20), // DirectMode select low
            (Address, (byte)0x03, (byte)0x01), // DirectMode write value
            (Address, (byte)0x00, (byte)0x80), // Apply select high
            (Address, (byte)0x01, (byte)0xA0), // Apply select low
            (Address, (byte)0x03, (byte)0x01), // Apply write value
        };
        Assert.Equal(expectedWrites, bus.Writes);
    }
}
