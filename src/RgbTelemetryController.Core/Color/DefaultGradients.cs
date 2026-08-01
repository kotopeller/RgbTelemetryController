namespace RgbTelemetryController.Core.Color;

public static class DefaultGradients
{
    public static IReadOnlyList<GradientStop> Temperature { get; } =
    [
        new(35, RgbColor.Blue),
        new(50, RgbColor.Green),
        new(70, RgbColor.Yellow),
        new(85, RgbColor.Red)
    ];

    public static IReadOnlyList<GradientStop> Load { get; } =
    [
        new(10, RgbColor.Green),
        new(50, RgbColor.Yellow),
        new(90, RgbColor.Red)
    ];
}
