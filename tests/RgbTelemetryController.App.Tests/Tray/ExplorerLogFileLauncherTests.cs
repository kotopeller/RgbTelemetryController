using RgbTelemetryController.App.Tray;

namespace RgbTelemetryController.App.Tests.Tray;

public sealed class ExplorerLogFileLauncherTests
{
    [Fact]
    public void Existing_log_file_is_selected()
    {
        var logFilePath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.log");
        File.WriteAllText(logFilePath, "entry");
        try
        {
            Assert.Equal(
                $"/select,\"{logFilePath}\"",
                ExplorerLogFileLauncher.ResolveExplorerArguments(logFilePath));
        }
        finally
        {
            File.Delete(logFilePath);
        }
    }

    [Fact]
    public void Missing_log_file_opens_the_closest_existing_directory()
    {
        var existingDirectory = Path.GetFullPath(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar));
        var logFilePath = Path.Combine(existingDirectory, $"{Guid.NewGuid():N}", "logs", "controller.log");

        Assert.Equal(
            $"\"{existingDirectory}\"",
            ExplorerLogFileLauncher.ResolveExplorerArguments(logFilePath));
    }
}
