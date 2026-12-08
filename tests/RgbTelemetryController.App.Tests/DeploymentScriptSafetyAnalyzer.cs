using System.Management.Automation.Language;

namespace RgbTelemetryController.App.Tests;

internal enum DeploymentScriptKind
{
    Install,
    Uninstall,
}

internal static class DeploymentScriptSafetyAnalyzer
{
    private const string TrustedRootVariable = "localAppDataPath";

    private static readonly IReadOnlyDictionary<string, string> FilesystemMutationAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["del"] = "Remove-Item",
            ["erase"] = "Remove-Item",
            ["rd"] = "Remove-Item",
            ["ri"] = "Remove-Item",
            ["rm"] = "Remove-Item",
            ["rmdir"] = "Remove-Item",
            ["mi"] = "Move-Item",
            ["move"] = "Move-Item",
            ["mv"] = "Move-Item",
            ["ni"] = "New-Item",
            ["copy"] = "Copy-Item",
            ["cp"] = "Copy-Item",
            ["cpi"] = "Copy-Item",
        };

    private static readonly HashSet<string> ForbiddenDynamicCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "Invoke-Expression",
        "iex",
        "Start-Process",
        "saps",
        "start",
    };

    private static readonly HashSet<string> ShellHostCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd",
        "cmd.exe",
        "powershell",
        "powershell.exe",
        "pwsh",
        "pwsh.exe",
    };

    private static readonly HashSet<string> FilesystemMutationMembers = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppendAllLines",
        "AppendAllLinesAsync",
        "AppendAllText",
        "AppendAllTextAsync",
        "AppendText",
        "Copy",
        "CopyTo",
        "Create",
        "CreateAsSymbolicLink",
        "CreateDirectory",
        "CreateHardLink",
        "CreateSubdirectory",
        "CreateSymbolicLink",
        "CreateText",
        "Decrypt",
        "Delete",
        "DeleteDirectory",
        "DeleteFile",
        "Encrypt",
        "ExtractToDirectory",
        "ExtractToFile",
        "Move",
        "MoveTo",
        "Open",
        "OpenHandle",
        "OpenWrite",
        "Replace",
        "SetAccessControl",
        "SetAttributes",
        "SetCreationTime",
        "SetCreationTimeUtc",
        "SetCurrentDirectory",
        "SetLastAccessTime",
        "SetLastAccessTimeUtc",
        "SetLastWriteTime",
        "SetLastWriteTimeUtc",
        "SetLength",
        "SetUnixFileMode",
        "Write",
        "WriteAllBytes",
        "WriteAllBytesAsync",
        "WriteAllLines",
        "WriteAllLinesAsync",
        "WriteAllText",
        "WriteAllTextAsync",
        "WriteAsync",
        "WriteByte",
    };

    private static readonly CommandParameterRule[] NewItemParameters =
    [
        new("ItemType", RequiresArgument: true),
        new("Path", RequiresArgument: true),
        new("Force", RequiresArgument: false),
    ];

    private static readonly CommandParameterRule[] CopyItemParameters =
    [
        new("Destination", RequiresArgument: true),
        new("Recurse", RequiresArgument: false),
        new("Force", RequiresArgument: false),
    ];

    private static readonly CommandParameterRule[] MoveItemParameters =
    [
        new("LiteralPath", RequiresArgument: true),
        new("Destination", RequiresArgument: true),
    ];

    private static readonly CommandParameterRule[] RemoveItemParameters =
    [
        new("LiteralPath", RequiresArgument: true),
        new("Recurse", RequiresArgument: false),
        new("Force", RequiresArgument: false),
    ];

    private static readonly MoveRule[] InstallMoveRules =
    [
        new("stagingDir", "installDir", "stagingMoved", 2),
        new("installDir", "backupDir", "backupMoved", 1),
        new("backupDir", "installDir", "rollbackMoved", 1),
    ];

    private static readonly CreationRule[] InstallCreationRules =
    [
        new("programsDirectory", 1),
        new("stagingDir", 1),
    ];

    private static readonly RemovalRule[] InstallRemovalRules =
    [
        new("backupDir", 1, RequiresOwnershipAudit: true),
        new("installDir", 2, RequiresOwnershipAudit: true),
        new("stagingDir", 1, RequiresOwnershipAudit: false),
    ];

    private static readonly RemovalRule[] UninstallRemovalRules =
    [
        new("installDir", 1, RequiresOwnershipAudit: true),
        new("settingsDir", 1, RequiresOwnershipAudit: false),
        new("shortcutPath", 1, RequiresOwnershipAudit: false, TrustedRoot: "startMenuDirectory"),
    ];

    public static IReadOnlyList<string> FindUnsafeDeploymentSequences(string script, DeploymentScriptKind kind)
    {
        ArgumentNullException.ThrowIfNull(script);

        var ast = Parser.ParseInput(script, out _, out var parseErrors);
        var findings = parseErrors
            .Select(error => $"Line {error.Extent.StartLineNumber}: PowerShell parse error: {error.Message}")
            .ToList();

        var moveRules = kind == DeploymentScriptKind.Install ? InstallMoveRules : [];
        var creationRules = kind == DeploymentScriptKind.Install ? InstallCreationRules : [];
        var removalRules = kind == DeploymentScriptKind.Install ? InstallRemovalRules : UninstallRemovalRules;

        AnalyzeDirectoryMoves(ast, moveRules, findings);
        AnalyzeCommands(ast, kind, creationRules, removalRules, findings);

        return findings;
    }

    private static void AnalyzeDirectoryMoves(
        ScriptBlockAst ast,
        IReadOnlyList<MoveRule> rules,
        List<string> findings)
    {
        var occurrences = rules.ToDictionary(rule => rule, _ => 0);
        var invocations = ast.FindAll(
                node => node is InvokeMemberExpressionAst,
                searchNestedScriptBlocks: true)
            .Cast<InvokeMemberExpressionAst>();

        foreach (var invocation in invocations)
        {
            var line = invocation.Extent.StartLineNumber;
            if (invocation.Member is not StringConstantExpressionAst member)
            {
                findings.Add($"Line {line}: dynamic member invocation is forbidden in deployment scripts.");
                continue;
            }

            if (!FilesystemMutationMembers.Contains(member.Value))
            {
                continue;
            }

            if (!string.Equals(member.Value, "Move", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add($"Line {line}: filesystem-mutating member {member.Value} is forbidden.");
                continue;
            }

            if (!TryGetExactDirectoryMove(invocation, out var source, out var destination))
            {
                findings.Add($"Line {line}: Directory.Move must be an exact two-variable System.IO.Directory transition statement.");
                continue;
            }

            var rule = rules.SingleOrDefault(candidate =>
                VariableEquals(candidate.Source, source) && VariableEquals(candidate.Destination, destination));
            if (rule is null)
            {
                findings.Add($"Line {line}: unrecognized Directory.Move transition ${source} -> ${destination}.");
                continue;
            }

            occurrences[rule]++;
            if (!TryGetStatementSequence(invocation, out var statements, out var statementIndex) ||
                statementIndex < 2 ||
                statementIndex + 2 >= statements.Count ||
                !IsExactAudit(statements[statementIndex - 2], "Assert-NoReparseTree", source) ||
                !IsExactAudit(statements[statementIndex - 1], "Assert-NoReparseTree", destination) ||
                !IsExactBooleanAssignment(statements[statementIndex + 1], rule.Flag, value: true) ||
                !IsExactAudit(statements[statementIndex + 2], "Assert-NoReparseTree", destination))
            {
                findings.Add(
                    $"Line {line}: ${source} -> ${destination} must have exact source/destination audits, " +
                    $"an immediate ${rule.Flag} = $true assignment, and a matching destination audit.");
            }
        }

        AddCountFindings("Directory.Move transition", rules, occurrences, findings, rule =>
            $"${rule.Source} -> ${rule.Destination} with ${rule.Flag}");
    }

    private static void AnalyzeCommands(
        ScriptBlockAst ast,
        DeploymentScriptKind kind,
        IReadOnlyList<CreationRule> creationRules,
        IReadOnlyList<RemovalRule> removalRules,
        List<string> findings)
    {
        var creationOccurrences = creationRules.ToDictionary(rule => rule, _ => 0);
        var removalOccurrences = removalRules.ToDictionary(rule => rule, _ => 0);
        var copyItemCount = 0;

        var commands = ast.FindAll(node => node is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>();
        foreach (var command in commands)
        {
            var commandName = command.GetCommandName();
            if (string.IsNullOrWhiteSpace(commandName))
            {
                findings.Add($"Line {command.Extent.StartLineNumber}: dynamic command invocation is forbidden.");
                continue;
            }

            var commandLeafName = GetCommandLeafName(commandName);
            if (FilesystemMutationAliases.TryGetValue(commandLeafName, out var canonicalAliasTarget))
            {
                findings.Add(
                    $"Line {command.Extent.StartLineNumber}: filesystem mutation alias {commandLeafName} is forbidden; " +
                    $"use {canonicalAliasTarget}.");
                continue;
            }

            if (ForbiddenDynamicCommands.Contains(commandLeafName))
            {
                findings.Add($"Line {command.Extent.StartLineNumber}: dynamic command {commandLeafName} is forbidden.");
                continue;
            }

            if (ShellHostCommands.Contains(commandLeafName))
            {
                findings.Add($"Line {command.Extent.StartLineNumber}: shell host invocation {commandLeafName} is forbidden.");
                continue;
            }

            if (!CommandEquals(commandName, commandLeafName) && IsCanonicalMutationCommand(commandLeafName))
            {
                findings.Add(
                    $"Line {command.Extent.StartLineNumber}: qualified filesystem mutation command {commandName} is forbidden; " +
                    $"use {commandLeafName} exactly.");
                continue;
            }

            if (CommandEquals(commandName, "Move-Item"))
            {
                ValidateMutationCommand(command, "Move-Item", MoveItemParameters, findings);
                findings.Add($"Line {command.Extent.StartLineNumber}: Move-Item is forbidden for directory deployment.");
                continue;
            }

            if (CommandEquals(commandName, "New-Item"))
            {
                ValidateMutationCommand(command, "New-Item", NewItemParameters, findings);
                AnalyzeDirectoryCreation(command, creationRules, creationOccurrences, findings);
                continue;
            }

            if (CommandEquals(commandName, "Remove-Item"))
            {
                ValidateMutationCommand(command, "Remove-Item", RemoveItemParameters, findings);
                AnalyzeRecursiveRemoval(command, removalRules, removalOccurrences, findings);
                continue;
            }

            if (CommandEquals(commandName, "Copy-Item"))
            {
                ValidateMutationCommand(command, "Copy-Item", CopyItemParameters, findings);
                copyItemCount++;
                AnalyzeRecursiveCopy(command, kind, findings);
            }
        }

        AddCountFindings("directory creation", creationRules, creationOccurrences, findings, rule => $"${rule.Path}");
        AddCountFindings("recursive removal", removalRules, removalOccurrences, findings, rule => $"${rule.Path}");

        var expectedCopyCount = kind == DeploymentScriptKind.Install ? 1 : 0;
        if (copyItemCount != expectedCopyCount)
        {
            findings.Add($"Copy-Item occurrence count is {copyItemCount}; expected {expectedCopyCount}.");
        }
    }

    private static void ValidateMutationCommand(
        CommandAst command,
        string commandName,
        IReadOnlyList<CommandParameterRule> allowedParameters,
        List<string> findings)
    {
        var line = command.Extent.StartLineNumber;
        if (command.InvocationOperator != TokenKind.Unknown)
        {
            findings.Add($"Line {line}: {commandName} must be invoked directly without a call or dot operator.");
        }

        var consumedElements = new HashSet<int> { 0 };
        var parameterOccurrences = allowedParameters.ToDictionary(rule => rule.Name, _ => 0, StringComparer.OrdinalIgnoreCase);

        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            if (command.CommandElements[index] is not CommandParameterAst parameter)
            {
                continue;
            }

            consumedElements.Add(index);
            var rule = allowedParameters.SingleOrDefault(candidate =>
                string.Equals(candidate.Name, parameter.ParameterName, StringComparison.OrdinalIgnoreCase));
            if (rule is null)
            {
                findings.Add(
                    $"Line {line}: {commandName} parameter -{parameter.ParameterName} is abbreviated or not allowlisted.");
                continue;
            }

            parameterOccurrences[rule.Name]++;
            if (rule.RequiresArgument)
            {
                if (parameter.Argument is null)
                {
                    if (index + 1 < command.CommandElements.Count &&
                        command.CommandElements[index + 1] is not CommandParameterAst)
                    {
                        consumedElements.Add(index + 1);
                    }
                    else
                    {
                        findings.Add($"Line {line}: {commandName} parameter -{rule.Name} requires an operand.");
                    }
                }
            }
            else if (parameter.Argument is not null)
            {
                findings.Add($"Line {line}: {commandName} switch -{rule.Name} must not have an argument.");
            }
        }

        foreach (var parameter in parameterOccurrences.Where(pair => pair.Value > 1))
        {
            findings.Add($"Line {line}: {commandName} parameter -{parameter.Key} occurs more than once.");
        }

        for (var index = 1; index < command.CommandElements.Count; index++)
        {
            if (!consumedElements.Contains(index))
            {
                findings.Add(
                    $"Line {line}: {commandName} has an unrecognized operand {command.CommandElements[index].Extent.Text}.");
            }
        }
    }

    private static void AnalyzeDirectoryCreation(
        CommandAst command,
        IReadOnlyList<CreationRule> rules,
        IDictionary<CreationRule, int> occurrences,
        List<string> findings)
    {
        var line = command.Extent.StartLineNumber;
        if (!TryGetSingleParameterConstant(command, "ItemType", out var itemType) ||
            !string.Equals(itemType, "Directory", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add($"Line {line}: New-Item must declare -ItemType Directory exactly.");
            return;
        }

        if (!TryGetSingleParameterVariable(command, "Path", out var path))
        {
            findings.Add($"Line {line}: directory New-Item has an unknown or missing -Path variable.");
            return;
        }

        var rule = rules.SingleOrDefault(candidate => VariableEquals(candidate.Path, path));
        if (rule is null)
        {
            findings.Add($"Line {line}: directory New-Item path ${path} is not allowlisted.");
            return;
        }

        occurrences[rule]++;
        if (!TryGetStatementSequence(command, out var statements, out var statementIndex) ||
            statementIndex + 1 >= statements.Count ||
            !IsExactAudit(statements[statementIndex + 1], "Assert-NoReparseTree", path))
        {
            findings.Add($"Line {line}: directory creation for ${path} is not immediately followed by its exact audit.");
        }
    }

    private static void AnalyzeRecursiveRemoval(
        CommandAst command,
        IReadOnlyList<RemovalRule> rules,
        IDictionary<RemovalRule, int> occurrences,
        List<string> findings)
    {
        var line = command.Extent.StartLineNumber;
        if (!TryGetSingleParameterVariable(command, "LiteralPath", out var path))
        {
            findings.Add($"Line {line}: recursive Remove-Item has an unknown or missing -LiteralPath variable.");
            return;
        }

        var rule = rules.SingleOrDefault(candidate => VariableEquals(candidate.Path, path));
        if (rule is null)
        {
            findings.Add($"Line {line}: recursive Remove-Item path ${path} is not allowlisted.");
            return;
        }

        occurrences[rule]++;
        var hasExactSwitches = HasSingleParameter(command, "Recurse") && HasSingleParameter(command, "Force");
        var hasSequence = TryGetStatementSequence(command, out var statements, out var statementIndex) &&
            statementIndex >= (rule.RequiresOwnershipAudit ? 2 : 1) &&
            IsExactAudit(statements[statementIndex - 1], "Assert-NoReparseTree", path, rule.TrustedRoot) &&
            (!rule.RequiresOwnershipAudit || IsExactAudit(statements[statementIndex - 2], "Assert-OwnedInstall", path));

        if (!hasExactSwitches || !hasSequence)
        {
            var requiredSequence = rule.RequiresOwnershipAudit
                ? "matching ownership and reparse audits"
                : "a matching reparse audit";
            findings.Add($"Line {line}: recursive removal of ${path} requires {requiredSequence} immediately before it.");
        }
    }

    private static void AnalyzeRecursiveCopy(
        CommandAst command,
        DeploymentScriptKind kind,
        List<string> findings)
    {
        var line = command.Extent.StartLineNumber;
        if (kind != DeploymentScriptKind.Install ||
            !TryGetSingleParameterVariable(command, "Destination", out var destination) ||
            !VariableEquals(destination, "stagingDir") ||
            !HasSingleParameter(command, "Recurse") ||
            !HasSingleParameter(command, "Force") ||
            !TryGetStatementSequence(command, out var statements, out var statementIndex) ||
            statementIndex < 1 ||
            !IsExactAudit(statements[statementIndex - 1], "Assert-NoReparseTree", "stagingDir"))
        {
            findings.Add($"Line {line}: recursive Copy-Item must target $stagingDir immediately after its exact audit.");
        }
    }

    private static bool TryGetExactDirectoryMove(
        InvokeMemberExpressionAst invocation,
        out string source,
        out string destination)
    {
        source = string.Empty;
        destination = string.Empty;
        if (!invocation.Static ||
            invocation.Expression is not TypeExpressionAst type ||
            !string.Equals(type.TypeName.FullName, "System.IO.Directory", StringComparison.OrdinalIgnoreCase) ||
            invocation.Member is not StringConstantExpressionAst member ||
            !string.Equals(member.Value, "Move", StringComparison.OrdinalIgnoreCase) ||
            invocation.Arguments.Count != 2 ||
            !TryGetVariableName(invocation.Arguments[0], out source) ||
            !TryGetVariableName(invocation.Arguments[1], out destination) ||
            invocation.Parent is not CommandExpressionAst commandExpression ||
            !ReferenceEquals(commandExpression.Expression, invocation) ||
            commandExpression.Parent is not PipelineAst pipeline ||
            pipeline.PipelineElements.Count != 1 ||
            pipeline.PipelineElements[0] != commandExpression)
        {
            return false;
        }

        return true;
    }

    private static bool IsExactAudit(
        StatementAst statement,
        string commandName,
        string path,
        string trustedRootVariable = TrustedRootVariable)
    {
        if (!TryGetSingleCommand(statement, out var command) ||
            !CommandEquals(command.GetCommandName(), commandName) ||
            command.CommandElements.Count != 5 ||
            !TryGetSingleParameterVariable(command, "Path", out var actualPath) ||
            !TryGetSingleParameterVariable(command, "TrustedRoot", out var trustedRoot))
        {
            return false;
        }

        return VariableEquals(actualPath, path) && VariableEquals(trustedRoot, trustedRootVariable);
    }

    private static bool IsExactBooleanAssignment(StatementAst statement, string variable, bool value)
    {
        if (statement is not AssignmentStatementAst assignment ||
            assignment.Operator != TokenKind.Equals ||
            !TryGetVariableName(assignment.Left, out var actualVariable) ||
            !VariableEquals(actualVariable, variable) ||
            assignment.Right is not CommandExpressionAst commandExpression ||
            !TryGetVariableName(commandExpression.Expression, out var assignedValue))
        {
            return false;
        }

        return VariableEquals(assignedValue, value ? "true" : "false");
    }

    private static bool TryGetSingleCommand(StatementAst statement, out CommandAst command)
    {
        command = null!;
        if (statement is not PipelineAst pipeline ||
            pipeline.PipelineElements.Count != 1 ||
            pipeline.PipelineElements[0] is not CommandAst singleCommand)
        {
            return false;
        }

        command = singleCommand;
        return true;
    }

    private static bool TryGetStatementSequence(
        Ast node,
        out IReadOnlyList<StatementAst> statements,
        out int statementIndex)
    {
        for (Ast? current = node; current is not null; current = current.Parent)
        {
            if (current is not StatementAst statement)
            {
                continue;
            }

            statements = statement.Parent switch
            {
                StatementBlockAst block => block.Statements,
                NamedBlockAst block => block.Statements,
                _ => null!,
            };

            if (statements is null)
            {
                continue;
            }

            for (var index = 0; index < statements.Count; index++)
            {
                if (ReferenceEquals(statements[index], statement))
                {
                    statementIndex = index;
                    return true;
                }
            }
        }

        statements = [];
        statementIndex = -1;
        return false;
    }

    private static bool TryGetSingleParameterVariable(CommandAst command, string parameterName, out string variable)
    {
        variable = string.Empty;
        return TryGetSingleParameterArgument(command, parameterName, out var argument) &&
               TryGetVariableName(argument, out variable);
    }

    private static bool TryGetSingleParameterConstant(CommandAst command, string parameterName, out string value)
    {
        value = string.Empty;
        if (!TryGetSingleParameterArgument(command, parameterName, out var argument) ||
            argument is not StringConstantExpressionAst constant)
        {
            return false;
        }

        value = constant.Value;
        return true;
    }

    private static bool TryGetSingleParameterArgument(
        CommandAst command,
        string parameterName,
        out CommandElementAst argument)
    {
        argument = null!;
        var matchCount = 0;
        for (var index = 0; index < command.CommandElements.Count; index++)
        {
            if (command.CommandElements[index] is not CommandParameterAst parameter ||
                !string.Equals(parameter.ParameterName, parameterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matchCount++;
            if (parameter.Argument is not null)
            {
                argument = parameter.Argument;
            }
            else if (index + 1 < command.CommandElements.Count &&
                     command.CommandElements[index + 1] is not CommandParameterAst)
            {
                argument = command.CommandElements[index + 1];
            }
        }

        return matchCount == 1 && argument is not null;
    }

    private static bool TryGetVariableName(Ast expression, out string variable)
    {
        variable = string.Empty;
        if (expression is not VariableExpressionAst variableExpression)
        {
            return false;
        }

        variable = variableExpression.VariablePath.UserPath;
        return variable.Length > 0;
    }

    private static bool HasSingleParameter(CommandAst command, string parameterName) =>
        command.CommandElements
            .OfType<CommandParameterAst>()
            .Count(parameter => string.Equals(parameter.ParameterName, parameterName, StringComparison.OrdinalIgnoreCase)) == 1;

    private static string GetCommandLeafName(string commandName)
    {
        var separatorIndex = Math.Max(commandName.LastIndexOf('\\'), commandName.LastIndexOf('/'));
        return separatorIndex >= 0 ? commandName[(separatorIndex + 1)..] : commandName;
    }

    private static bool IsCanonicalMutationCommand(string commandName) =>
        CommandEquals(commandName, "New-Item") ||
        CommandEquals(commandName, "Copy-Item") ||
        CommandEquals(commandName, "Move-Item") ||
        CommandEquals(commandName, "Remove-Item");

    private static bool CommandEquals(string? actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static bool VariableEquals(string actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static void AddCountFindings<TRule>(
        string operation,
        IReadOnlyList<TRule> rules,
        IReadOnlyDictionary<TRule, int> occurrences,
        List<string> findings,
        Func<TRule, string> describe)
        where TRule : notnull, IOccurrenceRule
    {
        foreach (var rule in rules)
        {
            var actual = occurrences[rule];
            if (actual != rule.ExpectedCount)
            {
                findings.Add($"{operation} {describe(rule)} occurs {actual} times; expected {rule.ExpectedCount}.");
            }
        }
    }

    private interface IOccurrenceRule
    {
        int ExpectedCount { get; }
    }

    private sealed record MoveRule(string Source, string Destination, string Flag, int ExpectedCount) : IOccurrenceRule;

    private sealed record CreationRule(string Path, int ExpectedCount) : IOccurrenceRule;

    private sealed record RemovalRule(
        string Path,
        int ExpectedCount,
        bool RequiresOwnershipAudit,
        string TrustedRoot = TrustedRootVariable) : IOccurrenceRule;

    private sealed record CommandParameterRule(string Name, bool RequiresArgument);
}
