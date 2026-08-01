namespace RgbTelemetryController.App.Tests;

public sealed class DeploymentScriptSafetyTests
{
    [Fact]
    public void Install_uses_owned_staging_exact_markers_and_atomic_directory_moves()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");

        Assert.Contains("$reservedPublishMarker", script, StringComparison.Ordinal);
        Assert.Contains("Get-ChildItem -LiteralPath $publishPath.Path -Force -Recurse", script, StringComparison.Ordinal);
        Assert.Contains("Publish directory must not contain", script, StringComparison.Ordinal);
        Assert.Contains("Staging or backup directory already exists", script, StringComparison.Ordinal);
        Assert.Contains("New-Item -ItemType Directory -Path $stagingDir | Out-Null", script, StringComparison.Ordinal);
        Assert.Contains("function Assert-OwnedInstall", script, StringComparison.Ordinal);
        Assert.Contains("[System.IO.Directory]::Move($stagingDir, $installDir)", script, StringComparison.Ordinal);
        Assert.Contains("[System.IO.Directory]::Move($installDir, $backupDir)", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Move-Item -LiteralPath", script, StringComparison.Ordinal);
        Assert.Contains("Set-Content -LiteralPath $stagingMarker", script, StringComparison.Ordinal);
        Assert.Empty(ScriptSafetyAnalyzer.FindUnsafeDeploymentSequences(script));
    }

    [Fact]
    public void Uninstall_compares_the_exact_marker_and_audits_every_recursive_deletion()
    {
        var script = ReadRepositoryFile("scripts", "uninstall.ps1");

        Assert.Contains("function Assert-OwnedInstall", script, StringComparison.Ordinal);
        Assert.Contains("$markerContent -cne $InstallMarkerContent", script, StringComparison.Ordinal);
        Assert.Empty(ScriptSafetyAnalyzer.FindUnsafeDeploymentSequences(script));
    }

    [Fact]
    public void Static_safety_analyzer_detects_a_removed_post_create_audit()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var creation = "New-Item -ItemType Directory -Path $stagingDir | Out-Null";
        var creationIndex = script.IndexOf(creation, StringComparison.Ordinal);
        Assert.True(creationIndex >= 0, "The staging directory creation is required for this mutation test.");

        var auditStart = script.IndexOf("Assert-NoReparseTree", creationIndex, StringComparison.Ordinal);
        var auditEnd = script.IndexOf('\n', auditStart);
        var mutated = script.Remove(auditStart, auditEnd - auditStart + 1);

        Assert.NotEmpty(ScriptSafetyAnalyzer.FindUnsafeDeploymentSequences(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_detects_a_wrong_post_move_audit_operand()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var move = "[System.IO.Directory]::Move($stagingDir, $installDir)";
        var moveIndex = script.IndexOf(move, StringComparison.Ordinal);
        Assert.True(moveIndex >= 0, "The staging deployment move is required for this mutation test.");

        var auditStart = script.IndexOf("Assert-NoReparseTree -Path $installDir", moveIndex, StringComparison.Ordinal);
        var auditEnd = script.IndexOf('\n', auditStart);
        var mutated = script[..auditStart] + "Assert-NoReparseTree -Path $backupDir -TrustedRoot $localAppDataPath" + script[auditEnd..];

        Assert.NotEmpty(ScriptSafetyAnalyzer.FindUnsafeDeploymentSequences(mutated));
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
        public static IReadOnlyList<string> FindUnsafeDeploymentSequences(string script)
        {
            var lines = script.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var findings = new List<string>();

            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index].Trim();
                if (line.StartsWith("New-Item -ItemType Directory -Path $stagingDir", StringComparison.Ordinal) &&
                    !NextStatement(lines, index).StartsWith("Assert-NoReparseTree -Path $stagingDir ", StringComparison.Ordinal))
                {
                    findings.Add($"Line {index + 1}: staging creation is not immediately followed by its audit.");
                }

                if (TryParseDirectoryMove(line, out var source, out var destination) &&
                    (!PreviousStatement(lines, index, 2).StartsWith($"Assert-NoReparseTree -Path {source} ", StringComparison.Ordinal) ||
                     !PreviousStatement(lines, index).StartsWith($"Assert-NoReparseTree -Path {destination} ", StringComparison.Ordinal) ||
                     !NextStatement(lines, index).EndsWith("Moved = $true", StringComparison.Ordinal) ||
                     !NextStatement(lines, index, 2).StartsWith($"Assert-NoReparseTree -Path {destination} ", StringComparison.Ordinal)))
                {
                    findings.Add($"Line {index + 1}: directory move operands, flag, and destination audit are not ordered safely.");
                }

                if ((line.Contains("Copy-Item", StringComparison.Ordinal) || line.StartsWith("Remove-Item ", StringComparison.Ordinal)) &&
                    ExtractPathOperand(line) is { } path &&
                    !PreviousStatement(lines, index).StartsWith($"Assert-NoReparseTree -Path {path} ", StringComparison.Ordinal))
                {
                    findings.Add($"Line {index + 1}: recursive operation is not immediately preceded by a matching audit.");
                }
            }

            return findings;
        }

        private static bool TryParseDirectoryMove(string line, out string source, out string destination)
        {
            const string prefix = "[System.IO.Directory]::Move(";
            source = string.Empty;
            destination = string.Empty;
            if (!line.StartsWith(prefix, StringComparison.Ordinal) || !line.EndsWith(")", StringComparison.Ordinal))
            {
                return false;
            }

            var operands = line[prefix.Length..^1].Split(", ", StringSplitOptions.None);
            if (operands.Length != 2)
            {
                return false;
            }

            source = operands[0];
            destination = operands[1];
            return true;
        }

        private static string? ExtractPathOperand(string line)
        {
            foreach (var candidate in new[] { "$stagingDir", "$backupDir", "$installDir", "$settingsDir" })
            {
                if (line.Contains(candidate, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static string PreviousStatement(string[] lines, int index, int ordinal = 1)
        {
            var found = 0;
            for (var current = index - 1; current >= 0; current--)
            {
                var line = lines[current].Trim();
                if (line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal) && ++found == ordinal)
                {
                    return line;
                }
            }

            return string.Empty;
        }

        private static string NextStatement(string[] lines, int index, int ordinal = 1)
        {
            var found = 0;
            for (var current = index + 1; current < lines.Length; current++)
            {
                var line = lines[current].Trim();
                if (line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal) && ++found == ordinal)
                {
                    return line;
                }
            }

            return string.Empty;
        }
    }
}
