namespace RgbTelemetryController.App.Tests;

public sealed class DeploymentScriptSafetyTests
{
    [Fact]
    public void Install_rejects_source_marker_and_uses_owned_staging_for_fresh_and_update_deployments()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");

        Assert.Contains("$reservedPublishMarker", script, StringComparison.Ordinal);
        Assert.Contains("Get-ChildItem -LiteralPath $publishPath.Path -Force -Recurse", script, StringComparison.Ordinal);
        Assert.Contains("Publish directory must not contain", script, StringComparison.Ordinal);
        Assert.Contains("$stagingDir", script, StringComparison.Ordinal);
        Assert.Contains("$backupDir", script, StringComparison.Ordinal);
        Assert.Contains("Staging or backup directory already exists", script, StringComparison.Ordinal);
        Assert.Contains("New-Item -ItemType Directory -Path $stagingDir | Out-Null", script, StringComparison.Ordinal);
        Assert.Contains("function Assert-OwnedInstall", script, StringComparison.Ordinal);
        Assert.Contains("Move-Item -LiteralPath $stagingDir -Destination $installDir", script, StringComparison.Ordinal);
        Assert.Contains("Move-Item -LiteralPath $installDir -Destination $backupDir", script, StringComparison.Ordinal);
        Assert.Contains("Set-Content -LiteralPath $stagingMarker", script, StringComparison.Ordinal);
        Assert.Empty(ScriptSafetyAnalyzer.FindUnauditedRecursiveOperations(script));
    }

    [Fact]
    public void Uninstall_compares_the_exact_marker_and_audits_every_recursive_deletion()
    {
        var script = ReadRepositoryFile("scripts", "uninstall.ps1");

        Assert.Contains("function Assert-OwnedInstall", script, StringComparison.Ordinal);
        Assert.Contains("$markerContent -cne $InstallMarkerContent", script, StringComparison.Ordinal);
        Assert.Empty(ScriptSafetyAnalyzer.FindUnauditedRecursiveOperations(script));
    }

    [Fact]
    public void Static_safety_analyzer_detects_a_removed_post_move_audit()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var move = "Move-Item -LiteralPath $stagingDir -Destination $installDir";
        var moveIndex = script.IndexOf(move, StringComparison.Ordinal);
        Assert.True(moveIndex >= 0, "The staging deployment move is required for this mutation test.");

        var auditStart = script.IndexOf("Assert-NoReparseTree", moveIndex, StringComparison.Ordinal);
        Assert.True(auditStart >= 0, "The deployment move must be followed by an audit.");
        var auditEnd = script.IndexOf('\n', auditStart);
        var mutated = script.Remove(auditStart, auditEnd - auditStart + 1);

        Assert.NotEmpty(ScriptSafetyAnalyzer.FindUnauditedRecursiveOperations(mutated));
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

    private static class ScriptSafetyAnalyzer
    {
        public static IReadOnlyList<string> FindUnauditedRecursiveOperations(string script)
        {
            var lines = script.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var findings = new List<string>();

            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index].Trim();
                if (line.Contains("Copy-Item", StringComparison.Ordinal) || line.StartsWith("Remove-Item ", StringComparison.Ordinal))
                {
                    if (!PreviousStatement(lines, index).StartsWith("Assert-NoReparseTree ", StringComparison.Ordinal))
                    {
                        findings.Add($"Line {index + 1}: recursive operation is not immediately preceded by an audit.");
                    }
                }

                if (line.StartsWith("Move-Item ", StringComparison.Ordinal) &&
                    !NextStatement(lines, index).StartsWith("Assert-NoReparseTree ", StringComparison.Ordinal))
                {
                    findings.Add($"Line {index + 1}: move is not immediately followed by an audit.");
                }
            }

            return findings;
        }

        private static string PreviousStatement(string[] lines, int index)
        {
            for (var current = index - 1; current >= 0; current--)
            {
                var line = lines[current].Trim();
                if (line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
                {
                    return line;
                }
            }

            return string.Empty;
        }

        private static string NextStatement(string[] lines, int index)
        {
            for (var current = index + 1; current < lines.Length; current++)
            {
                var line = lines[current].Trim();
                if (line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
                {
                    return line;
                }
            }

            return string.Empty;
        }
    }
}
