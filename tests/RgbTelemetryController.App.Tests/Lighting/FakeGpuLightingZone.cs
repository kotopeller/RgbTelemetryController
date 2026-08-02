using RgbTelemetryController.App.Lighting.Vga;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Tests.Lighting;

internal sealed class FakeGpuLightingZone : IGpuLightingZone
{
    public List<RgbColor> Written { get; } = [];

    public bool Disposed { get; private set; }

    public void Write(RgbColor color) => Written.Add(color);

    public void Dispose() => Disposed = true;
}
