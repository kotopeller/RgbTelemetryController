using System.Text.Json.Serialization;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.Core.Configuration;

public enum ArgbChannel
{
    Strip1 = 1,
    Strip2 = 2,
    Strip3 = 3
}

public sealed record ChannelMapping
{
    public ArgbChannel Front { get; init; }

    public ArgbChannel WaterBlock { get; init; }

    public ArgbChannel Internal { get; init; }

    [JsonConstructor]
    public ChannelMapping(ArgbChannel front, ArgbChannel waterBlock, ArgbChannel @internal)
    {
        ArgbChannel[] values = [front, waterBlock, @internal];
        if (values.Any(value => !Enum.IsDefined(value)) || values.Distinct().Count() != 3)
        {
            throw new ArgumentException("ARGB channels must be valid and unique.");
        }

        (Front, WaterBlock, Internal) = (front, waterBlock, @internal);
    }
}

public sealed record ControllerConfig
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public OperatingMode LastMode { get; init; } = OperatingMode.Dynamic;

    public ChannelMapping? Channels { get; init; }

    public bool MotherboardEnabled { get; init; } = true;

    public double SampleIntervalSeconds { get; init; } = 1;

    public double SmoothingTimeConstantSeconds { get; init; } = 1.5;

    public int SensorHoldSeconds { get; init; } = 10;

    public int RecoverySampleCount { get; init; } = 2;

    public IReadOnlyList<GradientStop> TemperatureGradient { get; init; } = DefaultGradients.Temperature;

    public IReadOnlyList<GradientStop> LoadGradient { get; init; } = DefaultGradients.Load;

    public static ControllerConfig CreateDefault() => new();

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new ArgumentOutOfRangeException(nameof(SchemaVersion), "The configuration schema version must be 1.");
        }

        if (!Enum.IsDefined(LastMode))
        {
            throw new ArgumentOutOfRangeException(nameof(LastMode), "The operating mode must be valid.");
        }

        if (!double.IsFinite(SampleIntervalSeconds) || SampleIntervalSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SampleIntervalSeconds), "The sample interval must be finite and positive.");
        }

        if (!double.IsFinite(SmoothingTimeConstantSeconds) || SmoothingTimeConstantSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SmoothingTimeConstantSeconds), "The smoothing time constant must be finite and positive.");
        }

        if (SensorHoldSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SensorHoldSeconds), "The sensor hold duration cannot be negative.");
        }

        if (RecoverySampleCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(RecoverySampleCount), "At least one recovery sample is required.");
        }

        ValidateGradient(TemperatureGradient, nameof(TemperatureGradient));
        ValidateGradient(LoadGradient, nameof(LoadGradient));
    }

    private static void ValidateGradient(IReadOnlyList<GradientStop>? gradient, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(gradient, parameterName);
        _ = new PiecewiseGradient(gradient);
    }
}
