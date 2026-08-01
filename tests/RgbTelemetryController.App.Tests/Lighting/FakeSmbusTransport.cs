using RgbTelemetryController.App.Lighting.Smbus;

namespace RgbTelemetryController.App.Tests.Lighting;

internal sealed class FakeSmbusTransport : ISmbusTransport
{
    public List<(byte Address, byte Register, byte Value)> Writes { get; } = [];

    public Dictionary<(byte Address, byte Register), byte> Reads { get; } = [];

    public bool Disposed { get; private set; }

    public void WriteByte(byte address, byte register, byte value)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        Writes.Add((address, register, value));
    }

    public byte ReadByte(byte address, byte register)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        return Reads.TryGetValue((address, register), out var value) ? value : (byte)0xFF;
    }

    public void Dispose() => Disposed = true;
}
