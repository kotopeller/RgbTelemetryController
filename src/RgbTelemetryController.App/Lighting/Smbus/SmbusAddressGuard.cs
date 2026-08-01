namespace RgbTelemetryController.App.Lighting.Smbus;

public static class SmbusAddressGuard
{
    private const byte SpdFirst = 0x50;
    private const byte SpdLast = 0x57;
    private const byte MaximumAddress = 0x7F;

    // Writing into the SPD range corrupts memory configuration, so the ban lives
    // below every caller rather than in each of them.
    public static void ThrowIfForbidden(byte address)
    {
        if (address >= SpdFirst && address <= SpdLast)
        {
            throw new ArgumentOutOfRangeException(
                nameof(address),
                address,
                "SMBus addresses 0x50-0x57 are memory SPD and must never be accessed.");
        }

        if (address > MaximumAddress)
        {
            throw new ArgumentOutOfRangeException(
                nameof(address),
                address,
                "SMBus addresses are 7-bit.");
        }
    }
}
