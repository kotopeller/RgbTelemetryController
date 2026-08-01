using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.Core.Lighting;

public sealed record LightingFrame(
    RgbColor Front,
    RgbColor WaterBlock,
    RgbColor Internal,
    RgbColor Gpu,
    RgbColor Motherboard)
{
    public IEnumerable<RgbColor> AllColors => [Front, WaterBlock, Internal, Gpu, Motherboard];
}
