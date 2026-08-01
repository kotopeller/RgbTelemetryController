namespace RgbTelemetryController.App.Runtime;

public interface IProcessSnapshotSource
{
    IReadOnlyList<string> GetProcessNames();
}

public sealed class ConflictDetector(IProcessSnapshotSource processSnapshotSource)
{
    private readonly IProcessSnapshotSource _processSnapshotSource =
        processSnapshotSource ?? throw new ArgumentNullException(nameof(processSnapshotSource));

    public string? GetConflict()
    {
        foreach (var processName in _processSnapshotSource.GetProcessNames())
        {
            if (string.IsNullOrWhiteSpace(processName))
            {
                continue;
            }

            var executableBaseName = Path.GetFileNameWithoutExtension(processName.Trim());
            if (IsKnownConflict(executableBaseName))
            {
                return processName;
            }
        }

        return null;
    }

    private static bool IsKnownConflict(string executableBaseName) =>
        // LightingService.exe is the AURA Service that aura.sdk.1 itself runs on: never a conflict.
        executableBaseName.StartsWith("iCUE", StringComparison.OrdinalIgnoreCase) ||
        executableBaseName.StartsWith("ArmouryCrate", StringComparison.OrdinalIgnoreCase) ||
        executableBaseName.Equals("Aura", StringComparison.OrdinalIgnoreCase) ||
        executableBaseName.StartsWith("AuraService", StringComparison.OrdinalIgnoreCase) ||
        executableBaseName.StartsWith("AuraCreator", StringComparison.OrdinalIgnoreCase) ||
        executableBaseName.StartsWith("AuraWallpaper", StringComparison.OrdinalIgnoreCase);
}
