using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Vga;

/// <summary>The graphics card's lighting, which lives on its own controller.</summary>
public interface IGpuLightingZone : IDisposable
{
    void Write(RgbColor color);
}
