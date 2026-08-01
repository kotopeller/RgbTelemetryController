using RgbTelemetryController.App.Lighting.Ene;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class EneDiscoveryTests
{
    [Fact]
    public void Controller_answering_with_the_signature_is_found()
    {
        var bus = new FakeSmbusTransport();
        SetSignature(bus, 0x4E, "AUMA0-E6K5");

        var controllers = EneDiscovery.FindControllers(bus);

        Assert.Equal(0x4E, Assert.Single(controllers).Address);
    }

    [Fact]
    public void Bus_without_a_matching_signature_yields_nothing()
    {
        var bus = new FakeSmbusTransport();

        var controllers = EneDiscovery.FindControllers(bus);

        Assert.Empty(controllers);
    }

    [Fact]
    public void Spd_addresses_are_never_probed()
    {
        var bus = new FakeSmbusTransport();

        _ = EneDiscovery.FindControllers(bus);

        Assert.DoesNotContain(bus.Writes, write => write.Address >= 0x50 && write.Address <= 0x57);
    }

    // The fake answers the data port according to the register most recently selected on
    // that address, so the signature is seeded one character per register.
    private static void SetSignature(FakeSmbusTransport bus, byte address, string signature)
    {
        for (var index = 0; index < signature.Length; index++)
        {
            bus.Registers[(address, (ushort)(EneRegisters.DeviceName + index))] = (byte)signature[index];
        }
    }
}
