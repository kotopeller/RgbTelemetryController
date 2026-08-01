using RgbTelemetryController.App.Lighting.Smbus;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Ene;

public sealed class EneController
{
    private const byte RegisterHighPort = 0x00;
    private const byte RegisterLowPort = 0x01;
    private const byte DataWritePort = 0x03;
    private const byte DataReadPort = 0x81;

    private readonly ISmbusTransport _transport;
    private readonly byte _address;

    public EneController(ISmbusTransport transport, byte address)
    {
        ArgumentNullException.ThrowIfNull(transport);
        SmbusAddressGuard.ThrowIfForbidden(address);
        _transport = transport;
        _address = address;
    }

    public byte Address => _address;

    public void WriteRegister(ushort register, byte value)
    {
        SelectRegister(register);
        _transport.WriteByte(_address, DataWritePort, value);
    }

    public byte ReadRegister(ushort register)
    {
        SelectRegister(register);
        return _transport.ReadByte(_address, DataReadPort);
    }

    public string ReadSignature(int length)
    {
        var characters = new char[length];
        for (var index = 0; index < length; index++)
        {
            characters[index] = (char)ReadRegister((ushort)(EneRegisters.DeviceName + index));
        }

        return new string(characters);
    }

    public void EnableDirectMode() => WriteRegister(EneRegisters.DirectMode, 0x01);

    public void WriteColors(ushort baseRegister, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        for (var index = 0; index < colors.Count; index++)
        {
            var offset = (ushort)(baseRegister + (index * 3));
            WriteRegister(offset, colors[index].R);
            WriteRegister((ushort)(offset + 1), colors[index].G);
            WriteRegister((ushort)(offset + 2), colors[index].B);
        }
    }

    public void Commit() => WriteRegister(EneRegisters.Apply, 0x01);

    private void SelectRegister(ushort register)
    {
        _transport.WriteByte(_address, RegisterHighPort, (byte)(register >> 8));
        _transport.WriteByte(_address, RegisterLowPort, (byte)(register & 0xFF));
    }
}
