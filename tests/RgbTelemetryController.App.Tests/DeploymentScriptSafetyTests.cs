namespace RgbTelemetryController.App.Tests;

public sealed class DeploymentScriptSafetyTests
{
    [Fact]
    public void Install_audits_reparse_points_before_copying_and_writes_a_marker_after_copying()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");

        Assert.Contains("function Assert-TrustedPath", script, StringComparison.Ordinal);
        Assert.Contains("function Assert-NoReparseTree", script, StringComparison.Ordinal);
        AssertBefore(
            script,
            "Assert-NoReparseTree -Path $programsDirectory -TrustedRoot $localAppDataPath",
            "Copy-Item");
        AssertBefore(
            script,
            "Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath",
            "Copy-Item");
        AssertBefore(script, "Copy-Item", "Set-Content -LiteralPath $installMarker");
    }

    [Fact]
    public void Uninstall_requires_owned_marker_and_reaudits_before_recursive_deletion()
    {
        var script = ReadRepositoryFile("scripts", "uninstall.ps1");

        Assert.Contains("$installMarker", script, StringComparison.Ordinal);
        Assert.Contains("Expected executable and install marker", script, StringComparison.Ordinal);
        AssertBefore(
            script,
            "Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath",
            "Remove-Item -LiteralPath $installDir -Recurse -Force");
        AssertBefore(
            script,
            "Assert-NoReparseTree -Path $settingsDir -TrustedRoot $localAppDataPath",
            "Remove-Item -LiteralPath $settingsDir -Recurse -Force");
    }

    private static void AssertBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"Missing required script content: {first}");
        Assert.True(secondIndex >= 0, $"Missing required script content: {second}");
        Assert.True(firstIndex < secondIndex, $"Expected '{first}' to precede '{second}'.");
    }

    private static string ReadRepositoryFile(params string[] pathSegments)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine([directory.FullName, .. pathSegments]);
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }
        }

        throw new FileNotFoundException($"Could not find {Path.Combine(pathSegments)} from the test output directory.");
    }
}
