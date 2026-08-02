namespace RgbTelemetryController.App.Lighting.Usb;

public interface IAuraUsbTransport : IDisposable
{
    void WriteReport(ReadOnlySpan<byte> report);

    int ReadReport(Span<byte> report);
}
