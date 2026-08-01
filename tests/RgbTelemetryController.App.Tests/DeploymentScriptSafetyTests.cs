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
        Assert.Empty(AnalyzeInstall(script));
    }

    [Fact]
    public void Uninstall_compares_the_exact_marker_and_audits_every_recursive_deletion()
    {
        var script = ReadRepositoryFile("scripts", "uninstall.ps1");

        Assert.Contains("function Assert-OwnedInstall", script, StringComparison.Ordinal);
        Assert.Contains("$markerContent -cne $InstallMarkerContent", script, StringComparison.Ordinal);
        Assert.Empty(AnalyzeUninstall(script));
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

        Assert.NotEmpty(AnalyzeInstall(mutated));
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

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_detects_a_wrong_move_flag()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var moveIndex = script.IndexOf("[System.IO.Directory]::Move($stagingDir, $installDir)", StringComparison.Ordinal);
        Assert.True(moveIndex >= 0, "The staging deployment move is required for this mutation test.");

        var mutated = ReplaceFirstAfter(script, "$stagingMoved = $true", "$backupMoved = $true", moveIndex);

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_a_self_consistent_unrecognized_transition()
    {
        var script = NormalizeNewLines(ReadRepositoryFile("scripts", "install.ps1"));
        var moveIndex = script.IndexOf("[System.IO.Directory]::Move($stagingDir, $installDir)", StringComparison.Ordinal);
        Assert.True(moveIndex >= 0, "The staging deployment move is required for this mutation test.");

        var sequenceStart = script.LastIndexOf("Assert-NoReparseTree -Path $stagingDir", moveIndex, StringComparison.Ordinal);
        var destinationAuditStart = script.IndexOf("Assert-NoReparseTree -Path $installDir", moveIndex, StringComparison.Ordinal);
        Assert.True(sequenceStart >= 0 && destinationAuditStart >= 0, "The audited staging transition is required for this mutation test.");

        var sequenceEnd = FindLineEnd(script, destinationAuditStart);
        var sequence = script[sequenceStart..sequenceEnd];
        var selfConsistentUnknownTransition = sequence
            .Replace("$stagingDir", "$backupDir", StringComparison.Ordinal)
            .Replace("$installDir", "$stagingDir", StringComparison.Ordinal)
            .Replace("$stagingMoved", "$backupMoved", StringComparison.Ordinal);
        var mutated = script[..sequenceStart] + selfConsistentUnknownTransition + script[sequenceEnd..];

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_an_unknown_recursive_remove_operand()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = ReplaceFirst(
            script,
            "Remove-Item -LiteralPath $backupDir -Recurse -Force",
            "Remove-Item -LiteralPath $unknownDir -Recurse -Force");

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_an_extra_allowed_transition()
    {
        var script = NormalizeNewLines(ReadRepositoryFile("scripts", "install.ps1"));
        var moveIndex = script.IndexOf("[System.IO.Directory]::Move($stagingDir, $installDir)", StringComparison.Ordinal);
        Assert.True(moveIndex >= 0, "The staging deployment move is required for this mutation test.");

        var sequenceStart = script.LastIndexOf("Assert-NoReparseTree -Path $stagingDir", moveIndex, StringComparison.Ordinal);
        var destinationAuditStart = script.IndexOf("Assert-NoReparseTree -Path $installDir", moveIndex, StringComparison.Ordinal);
        Assert.True(sequenceStart >= 0 && destinationAuditStart >= 0, "The audited staging transition is required for this mutation test.");

        var sequenceEnd = FindLineEnd(script, destinationAuditStart);
        var sequence = script[sequenceStart..sequenceEnd];
        var mutated = script.Insert(sequenceEnd, $"{Environment.NewLine}{sequence}");

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_backup_substitution_for_staging_creation()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var creation = "New-Item -ItemType Directory -Path $stagingDir | Out-Null";
        var creationIndex = script.IndexOf(creation, StringComparison.Ordinal);
        Assert.True(creationIndex >= 0, "The staging directory creation is required for this mutation test.");

        var mutated = ReplaceFirstAfter(script, creation, "New-Item -ItemType Directory -Path $backupDir | Out-Null", creationIndex);
        mutated = ReplaceFirstAfter(
            mutated,
            "Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath",
            "Assert-NoReparseTree -Path $backupDir -TrustedRoot $localAppDataPath",
            creationIndex);

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_move_item_directory_deployment()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = ReplaceFirst(
            script,
            "[System.IO.Directory]::Move($stagingDir, $installDir)",
            "Move-Item -LiteralPath $stagingDir -Destination $installDir");

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_an_extra_noncanonical_directory_move()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = script + Environment.NewLine + "[IO.Directory]::Move($stagingDir, $installDir)";

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Theory]
    [InlineData("del -LiteralPath $unknownDir -Recurse -Force")]
    [InlineData("erase -LiteralPath $unknownDir -Recurse -Force")]
    [InlineData("rd -LiteralPath $unknownDir -Recurse -Force")]
    [InlineData("ri -LiteralPath $unknownDir -Recurse -Force")]
    [InlineData("rm -LiteralPath $unknownDir -Recurse -Force")]
    [InlineData("rmdir -LiteralPath $unknownDir -Recurse -Force")]
    [InlineData("mi -LiteralPath $stagingDir -Destination $installDir")]
    [InlineData("move -LiteralPath $stagingDir -Destination $installDir")]
    [InlineData("mv -LiteralPath $stagingDir -Destination $installDir")]
    [InlineData("ni -ItemType Directory -Path $unknownDir")]
    [InlineData("copy -LiteralPath $stagingDir -Destination $unknownDir -Recurse -Force")]
    [InlineData("cp -LiteralPath $stagingDir -Destination $unknownDir -Recurse -Force")]
    [InlineData("cpi -LiteralPath $stagingDir -Destination $unknownDir -Recurse -Force")]
    public void Static_safety_analyzer_rejects_builtin_filesystem_mutation_aliases(string mutation)
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = script + Environment.NewLine + mutation;

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Theory]
    [InlineData("Remove-Item -LiteralPath $unknownDir -Rec -Force")]
    [InlineData("Remove-Item -LiteralPath $unknownDir -R -Force")]
    [InlineData("Remove-Item -LiteralPath $unknownDir -Force")]
    [InlineData("Copy-Item -Destination $unknownDir -Rec -Force")]
    public void Static_safety_analyzer_rejects_abbreviated_or_missing_recursive_parameters(string mutation)
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = script + Environment.NewLine + mutation;

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Theory]
    [InlineData(
        "New-Item -ItemType Directory -Path $stagingDir | Out-Null",
        "New-Item -ItemType Directory -Path $stagingDir -WhatIf | Out-Null")]
    [InlineData(
        "Copy-Item -Destination $stagingDir -Recurse -Force",
        "Copy-Item -Destination $stagingDir -Recurse -Force -WhatIf")]
    [InlineData(
        "Remove-Item -LiteralPath $backupDir -Recurse -Force",
        "Remove-Item -LiteralPath $backupDir -Recurse -Force -WhatIf")]
    public void Static_safety_analyzer_rejects_unknown_mutation_parameters(string original, string replacement)
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = ReplaceFirst(script, original, replacement);

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_unrecognized_mutation_operands()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = ReplaceFirst(
            script,
            "Remove-Item -LiteralPath $backupDir -Recurse -Force",
            "Remove-Item -LiteralPath $backupDir $unknownDir -Recurse -Force");

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_a_type_indirected_directory_move()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = script + Environment.NewLine + "$directoryType::Move($stagingDir, $installDir)";

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Fact]
    public void Static_safety_analyzer_rejects_a_dynamic_member_invocation()
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = script + Environment.NewLine + "[System.IO.Directory]::$member($stagingDir, $installDir)";

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Theory]
    [InlineData("[System.IO.File]::Delete($installDir)")]
    [InlineData("[System.IO.File]::Copy($installDir, $backupDir)")]
    [InlineData("[System.IO.Directory]::CreateDirectory($installDir)")]
    [InlineData("(Get-Item -LiteralPath $installDir).MoveTo($backupDir)")]
    public void Static_safety_analyzer_rejects_other_filesystem_mutating_members(string mutation)
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = script + Environment.NewLine + mutation;

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    [Theory]
    [InlineData("Invoke-Expression 'Remove-Item -LiteralPath $unknownDir -Recurse -Force'")]
    [InlineData("iex 'Remove-Item -LiteralPath $unknownDir -Recurse -Force'")]
    [InlineData("$mutationCommand = 'Remove-Item'\n& $mutationCommand -LiteralPath $unknownDir -Recurse -Force")]
    [InlineData("Start-Process -FilePath 'powershell.exe' -ArgumentList '-Command', 'Remove-Item -LiteralPath $unknownDir -Recurse -Force'")]
    [InlineData("Start-Process 'cmd.exe' -ArgumentList '/c', 'rmdir $unknownDir /s /q'")]
    public void Static_safety_analyzer_rejects_dynamic_mutation_routes(string mutation)
    {
        var script = ReadRepositoryFile("scripts", "install.ps1");
        var mutated = script + Environment.NewLine + mutation;

        Assert.NotEmpty(AnalyzeInstall(mutated));
    }

    private static IReadOnlyList<string> AnalyzeInstall(string script) =>
        DeploymentScriptSafetyAnalyzer.FindUnsafeDeploymentSequences(script, DeploymentScriptKind.Install);

    private static IReadOnlyList<string> AnalyzeUninstall(string script) =>
        DeploymentScriptSafetyAnalyzer.FindUnsafeDeploymentSequences(script, DeploymentScriptKind.Uninstall);

    private static string NormalizeNewLines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static int FindLineEnd(string value, int startIndex)
    {
        var lineEnd = value.IndexOf('\n', startIndex);
        return lineEnd >= 0 ? lineEnd : value.Length;
    }

    private static string ReplaceFirst(string value, string oldValue, string newValue) =>
        ReplaceFirstAfter(value, oldValue, newValue, 0);

    private static string ReplaceFirstAfter(string value, string oldValue, string newValue, int startIndex)
    {
        var replacementIndex = value.IndexOf(oldValue, startIndex, StringComparison.Ordinal);
        Assert.True(replacementIndex >= 0, $"Expected mutation target was not found: {oldValue}");
        return value[..replacementIndex] + newValue + value[(replacementIndex + oldValue.Length)..];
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
