using RgbTelemetryController.App.Lighting.Smbus;

namespace RgbTelemetryController.App.Tests.Lighting;

internal sealed class FakeSmbusTransport : ISmbusTransport
{
    private const byte RegisterHighPort = 0x00;
    private const byte RegisterLowPort = 0x01;
    private const byte DataReadPort = 0x81;

    private readonly Dictionary<byte, byte> _pendingHighByte = [];
    private readonly Dictionary<byte, ushort> _selectedRegister = [];

    public List<(byte Address, byte Register, byte Value)> Writes { get; } = [];

    public Dictionary<(byte Address, byte Register), byte> Reads { get; } = [];

    // Answers register-addressed reads (data port 0x81) according to the register most
    // recently selected on that address, so callers can seed per-register values instead
    // of a single fixed value per (address, port) pair.
    public Dictionary<(byte Address, ushort Register), byte> Registers { get; } = [];

    public bool Disposed { get; private set; }

    public void WriteByte(byte address, byte register, byte value)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        Writes.Add((address, register, value));

        if (register == RegisterHighPort)
        {
            _pendingHighByte[address] = value;
        }
        else if (register == RegisterLowPort && _pendingHighByte.TryGetValue(address, out var high))
        {
            _selectedRegister[address] = (ushort)((high << 8) | value);
        }
    }

    public byte ReadByte(byte address, byte register)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        if (register == DataReadPort
            && _selectedRegister.TryGetValue(address, out var selected)
            && Registers.TryGetValue((address, selected), out var registerValue))
        {
            return registerValue;
        }

        return Reads.TryGetValue((address, register), out var value) ? value : (byte)0xFF;
    }

    public void Dispose() => Disposed = true;
}
