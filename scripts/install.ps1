param(
    [Parameter(Mandatory)]
    [string]$PublishDirectory
)

$ErrorActionPreference = 'Stop'

function Assert-TrustedPath {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string]$TrustedRoot
    )

    $trustedRootPath = [IO.Path]::GetFullPath($TrustedRoot)
    $candidatePath = [IO.Path]::GetFullPath($Path)
    $rootPrefix = if ($trustedRootPath.EndsWith([string][IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        $trustedRootPath
    } else {
        $trustedRootPath + [IO.Path]::DirectorySeparatorChar
    }
    if (-not $candidatePath.Equals($trustedRootPath, [StringComparison]::OrdinalIgnoreCase) -and
        -not $candidatePath.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path is outside the trusted root: $candidatePath"
    }

    $currentPath = $trustedRootPath
    $relativePath = [IO.Path]::GetRelativePath($trustedRootPath, $candidatePath)
    foreach ($component in $relativePath.Split([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar), [StringSplitOptions]::RemoveEmptyEntries)) {
        if (Test-Path -LiteralPath $currentPath) {
            $currentItem = Get-Item -LiteralPath $currentPath -Force
            if (($currentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reparse points are not permitted in the trusted path: $currentPath"
            }
        }

        $currentPath = Join-Path -Path $currentPath -ChildPath $component
    }

    if (Test-Path -LiteralPath $currentPath) {
        $currentItem = Get-Item -LiteralPath $currentPath -Force
        if (($currentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Reparse points are not permitted in the trusted path: $currentPath"
        }
    }
}

function Assert-NoReparseTree {
    param(
        [Parameter(Mandatory)]
        [string]$Path,
        [Parameter(Mandatory)]
        [string]$TrustedRoot
    )

    Assert-TrustedPath -Path $Path -TrustedRoot $TrustedRoot
    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    $item = Get-Item -LiteralPath $Path -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Reparse points are not permitted in recursive operations: $Path"
    }

    if ($item.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $item.FullName -Force) {
            Assert-NoReparseTree -Path $child.FullName -TrustedRoot $TrustedRoot
        }
    }
}

$publishPath = Resolve-Path -LiteralPath $PublishDirectory
if (-not (Test-Path -LiteralPath $publishPath.Path -PathType Container)) {
    throw "Publish directory does not exist: $PublishDirectory"
}
Assert-NoReparseTree -Path $publishPath.Path -TrustedRoot $publishPath.Path

$sourceExe = Join-Path -Path $publishPath.Path -ChildPath 'RgbTelemetryController.App.exe'
if (-not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) {
    throw "Publish directory must contain RgbTelemetryController.App.exe."
}

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrWhiteSpace($localAppData)) {
    throw 'LocalApplicationData could not be resolved.'
}

$localAppDataPath = [IO.Path]::GetFullPath($localAppData)
$programsDirectory = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath 'Programs'))
$installDir = [IO.Path]::GetFullPath((Join-Path -Path $programsDirectory -ChildPath 'RgbTelemetryController'))
$installMarker = Join-Path -Path $installDir -ChildPath '.rgb-telemetry-controller-install'
Assert-NoReparseTree -Path $programsDirectory -TrustedRoot $localAppDataPath
Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath

New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
Get-ChildItem -LiteralPath $publishPath.Path -Force | Copy-Item -Destination $installDir -Recurse -Force

$installedExe = [IO.Path]::GetFullPath((Join-Path -Path $installDir -ChildPath 'RgbTelemetryController.App.exe'))
Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
if (-not (Test-Path -LiteralPath $installedExe -PathType Leaf)) {
    throw 'The installed executable was not found after copying the publish directory.'
}
Set-Content -LiteralPath $installMarker -Value 'RgbTelemetryController install marker v1' -NoNewline

$taskName = 'RgbTelemetryController'
$currentUser = [Security.Principal.WindowsIdentity]::GetCurrent().Name
if ([string]::IsNullOrWhiteSpace($currentUser)) {
    throw 'The current interactive user could not be resolved.'
}

$action = New-ScheduledTaskAction -Execute $installedExe
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
$principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType InteractiveToken -RunLevel Highest
$task = New-ScheduledTask -Action $action -Trigger $trigger -Principal $principal
Register-ScheduledTask -TaskName $taskName -InputObject $task -Force | Out-Null
Start-ScheduledTask -TaskName $taskName
