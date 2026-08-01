namespace RgbTelemetryController.App.Lighting.Ene;

public static class EneRegisters
{
    public const ushort DeviceName = 0x1000;
    public const ushort Colors = 0x8000;
    public const ushort DirectMode = 0x8020;
    public const ushort Apply = 0x80A0;
}
