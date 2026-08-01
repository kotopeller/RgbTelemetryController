namespace RgbTelemetryController.Core.Telemetry;

public sealed record RawTelemetry(
    double? CpuPackageC,
    double? GpuCoreC,
    double? CpuLoadPercent,
    double? GpuLoadPercent);
