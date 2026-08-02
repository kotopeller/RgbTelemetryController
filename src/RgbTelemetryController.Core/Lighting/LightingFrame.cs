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

    /// <summary>The whole frame dimmed, so no zone can be left at full output by accident.</summary>
    public LightingFrame Scaled(int percent) => percent >= 100
        ? this
        : new(
            Front.Scale(percent),
            WaterBlock.Scale(percent),
            Internal.Scale(percent),
            Gpu.Scale(percent),
            Motherboard.Scale(percent));
}
