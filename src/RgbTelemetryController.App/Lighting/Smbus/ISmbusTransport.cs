namespace RgbTelemetryController.App.Lighting.Smbus;

public interface ISmbusTransport : IDisposable
{
    void WriteByte(byte address, byte register, byte value);

    byte ReadByte(byte address, byte register);
}
