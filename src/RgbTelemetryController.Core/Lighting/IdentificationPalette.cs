using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.Core.Lighting;

/// <summary>
/// The colours identification paints on the headers. The user picks a zone by the colour they
/// can see, never by a strip number, so the backend and the dialog read from here alone.
/// </summary>
public static class IdentificationPalette
{
    public static IReadOnlyList<ArgbChannel> Channels { get; } =
        [ArgbChannel.Strip1, ArgbChannel.Strip2, ArgbChannel.Strip3];

    public static RgbColor ColorFor(ArgbChannel channel) => channel switch
    {
        ArgbChannel.Strip1 => RgbColor.Red,
        ArgbChannel.Strip2 => RgbColor.Green,
        ArgbChannel.Strip3 => RgbColor.Blue,
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown ARGB channel.")
    };

    public static string NameFor(ArgbChannel channel) => channel switch
    {
        ArgbChannel.Strip1 => "Red",
        ArgbChannel.Strip2 => "Green",
        ArgbChannel.Strip3 => "Blue",
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown ARGB channel.")
    };
}
