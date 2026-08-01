using RgbTelemetryController.App.Lighting.Smbus;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class SmbusAddressGuardTests
{
    [Theory]
    [InlineData(0x50)]
    [InlineData(0x53)]
    [InlineData(0x57)]
    public void Spd_addresses_are_rejected(byte address)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SmbusAddressGuard.ThrowIfForbidden(address));
    }

    [Fact]
    public void Addresses_above_the_seven_bit_range_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SmbusAddressGuard.ThrowIfForbidden(0x80));
    }

    [Theory]
    [InlineData(0x40)]
    [InlineData(0x4E)]
    [InlineData(0x4F)]
    [InlineData(0x58)] // boundary: first address above SPD ban
    [InlineData(0x67)]
    [InlineData(0x7F)] // boundary: top of 7-bit range
    public void Lighting_controller_addresses_are_allowed(byte address)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
    }
}
