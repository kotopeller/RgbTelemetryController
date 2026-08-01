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
        var moves = ast.FindAll(
                node => node is InvokeMemberExpressionAst invocation && IsDirectoryMove(invocation),
                searchNestedScriptBlocks: true)
            .Cast<InvokeMemberExpressionAst>();

        foreach (var move in moves)
        {
            var line = move.Extent.StartLineNumber;
            if (!TryGetExactDirectoryMove(move, out var source, out var destination))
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
            if (!TryGetStatementSequence(move, out var statements, out var statementIndex) ||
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
        var recursiveCopyCount = 0;

        var commands = ast.FindAll(node => node is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>();
        foreach (var command in commands)
        {
            var commandName = command.GetCommandName();
            if (CommandEquals(commandName, "Move-Item"))
            {
                findings.Add($"Line {command.Extent.StartLineNumber}: Move-Item is forbidden for directory deployment.");
                continue;
            }

            if (CommandEquals(commandName, "New-Item"))
            {
                AnalyzeDirectoryCreation(command, creationRules, creationOccurrences, findings);
                continue;
            }

            if (CommandEquals(commandName, "Remove-Item") && ContainsParameter(command, "Recurse"))
            {
                AnalyzeRecursiveRemoval(command, removalRules, removalOccurrences, findings);
                continue;
            }

            if (CommandEquals(commandName, "Copy-Item") && ContainsParameter(command, "Recurse"))
            {
                recursiveCopyCount++;
                AnalyzeRecursiveCopy(command, kind, findings);
            }
        }

        AddCountFindings("directory creation", creationRules, creationOccurrences, findings, rule => $"${rule.Path}");
        AddCountFindings("recursive removal", removalRules, removalOccurrences, findings, rule => $"${rule.Path}");

        var expectedCopyCount = kind == DeploymentScriptKind.Install ? 1 : 0;
        if (recursiveCopyCount != expectedCopyCount)
        {
            findings.Add($"Recursive Copy-Item occurrence count is {recursiveCopyCount}; expected {expectedCopyCount}.");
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
            IsExactAudit(statements[statementIndex - 1], "Assert-NoReparseTree", path) &&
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

    private static bool IsDirectoryMove(InvokeMemberExpressionAst invocation) =>
        invocation.Static &&
        invocation.Expression is TypeExpressionAst type &&
        (string.Equals(type.TypeName.FullName, "Directory", StringComparison.OrdinalIgnoreCase) ||
         type.TypeName.FullName.EndsWith(".Directory", StringComparison.OrdinalIgnoreCase)) &&
        invocation.Member is StringConstantExpressionAst member &&
        string.Equals(member.Value, "Move", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetExactDirectoryMove(
        InvokeMemberExpressionAst invocation,
        out string source,
        out string destination)
    {
        source = string.Empty;
        destination = string.Empty;
        if (invocation.Expression is not TypeExpressionAst type ||
            !string.Equals(type.TypeName.FullName, "System.IO.Directory", StringComparison.OrdinalIgnoreCase) ||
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

    private static bool IsExactAudit(StatementAst statement, string commandName, string path)
    {
        if (!TryGetSingleCommand(statement, out var command) ||
            !CommandEquals(command.GetCommandName(), commandName) ||
            command.CommandElements.Count != 5 ||
            !TryGetSingleParameterVariable(command, "Path", out var actualPath) ||
            !TryGetSingleParameterVariable(command, "TrustedRoot", out var trustedRoot))
        {
            return false;
        }

        return VariableEquals(actualPath, path) && VariableEquals(trustedRoot, TrustedRootVariable);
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

    private static bool ContainsParameter(CommandAst command, string parameterName) =>
        command.CommandElements
            .OfType<CommandParameterAst>()
            .Any(parameter => string.Equals(parameter.ParameterName, parameterName, StringComparison.OrdinalIgnoreCase));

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

    private sealed record RemovalRule(string Path, int ExpectedCount, bool RequiresOwnershipAudit) : IOccurrenceRule;
}
