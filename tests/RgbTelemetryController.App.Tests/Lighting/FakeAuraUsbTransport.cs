using RgbTelemetryController.App.Lighting.Usb;

namespace RgbTelemetryController.App.Tests.Lighting;

internal sealed class FakeAuraUsbTransport : IAuraUsbTransport
{
    public List<byte[]> Written { get; } = [];

    public Queue<byte[]> Responses { get; } = [];

    public bool Disposed { get; private set; }

    public void WriteReport(ReadOnlySpan<byte> report) => Written.Add(report.ToArray());

    public int ReadReport(Span<byte> report)
    {
        if (Responses.Count == 0)
        {
            return 0;
        }

        var response = Responses.Dequeue();
        var length = Math.Min(report.Length, response.Length);
        response.AsSpan(0, length).CopyTo(report);
        return length;
    }

    public void Dispose() => Disposed = true;
}
