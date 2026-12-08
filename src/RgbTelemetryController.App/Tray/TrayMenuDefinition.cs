using System.Globalization;
using RgbTelemetryController.App.Runtime;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tray;

public static class TrayMenuDefinition
{
    public static IReadOnlyList<TrayMenuEntry> Entries { get; } =
    [
        new("Dynamic", TrayMenuCommand.Dynamic),
        new("Interior only", TrayMenuCommand.InteriorOnly),
        new("All off", TrayMenuCommand.AllOff),
        new(null, null),
        new("Brightness 25%", TrayMenuCommand.Brightness, 25),
        new("Brightness 50%", TrayMenuCommand.Brightness, 50),
        new("Brightness 75%", TrayMenuCommand.Brightness, 75),
        new("Brightness 100%", TrayMenuCommand.Brightness, 100),
        new(null, null),
        new("Identify ARGB channels", TrayMenuCommand.Identify),
        new("Open log", TrayMenuCommand.OpenLog),
        new(null, null),
        new("Exit", TrayMenuCommand.Exit)
    ];

    public static IReadOnlyList<string?> Labels { get; } =
        Entries.Select(entry => entry.Label).ToArray();

    /// <summary>The brightness levels the menu offers, in the order they appear.</summary>
    public static IReadOnlyList<int> BrightnessLevels { get; } =
        Entries.Where(entry => entry.Command == TrayMenuCommand.Brightness)
            .Select(entry => entry.Value!.Value)
            .ToArray();
}

public sealed record TrayMenuEntry(string? Label, TrayMenuCommand? Command, int? Value = null);

public enum TrayMenuCommand
{
    Dynamic,
    InteriorOnly,
    AllOff,
    Brightness,
    Identify,
    OpenLog,
    Exit
}

public static class TrayTooltip
{
    public const int MaximumLength = 63;

    public static string Format(ControllerRuntimeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var mode = state.Mode switch
        {
            OperatingMode.Dynamic => "Dynamic",
            OperatingMode.InteriorOnly => "Interior only",
            OperatingMode.AllOff => "All off",
            _ => "Unknown"
        };
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{mode}\nCPU  {Metric(state.CpuPackageC)}°C · {Metric(state.CpuLoadPercent)}%\nGPU  {Metric(state.GpuCoreC)}°C · {Metric(state.GpuLoadPercent)}%");
        return text[..Math.Min(text.Length, MaximumLength)];
    }

    private static string Metric(double? value) =>
        value is null ? "--" : Math.Round(value.Value).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Tags a brightness menu item, so a level cannot be confused with an operating mode.</summary>
public readonly record struct BrightnessLevel(int Percent);
