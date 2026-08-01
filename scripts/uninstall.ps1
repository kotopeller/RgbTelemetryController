param(
    [switch]$RemoveSettings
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

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrWhiteSpace($localAppData)) {
    throw 'LocalApplicationData could not be resolved.'
}

$localAppDataPath = [IO.Path]::GetFullPath($localAppData)
$programsDirectory = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath 'Programs'))
$installDir = [IO.Path]::GetFullPath((Join-Path -Path $programsDirectory -ChildPath 'RgbTelemetryController'))
$installedExe = Join-Path -Path $installDir -ChildPath 'RgbTelemetryController.App.exe'
$installMarker = Join-Path -Path $installDir -ChildPath '.rgb-telemetry-controller-install'
$installExists = Test-Path -LiteralPath $installDir
if ($installExists) {
    Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
    if (-not (Test-Path -LiteralPath $installedExe -PathType Leaf) -or
        -not (Test-Path -LiteralPath $installMarker -PathType Leaf)) {
        throw 'Expected executable and install marker were not found; refusing recursive deletion.'
    }
}

$taskName = 'RgbTelemetryController'
if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}

Get-Process -Name 'RgbTelemetryController.App' -ErrorAction SilentlyContinue |
    Stop-Process -ErrorAction Stop

if ($installExists) {
    if (-not (Test-Path -LiteralPath $installedExe -PathType Leaf) -or
        -not (Test-Path -LiteralPath $installMarker -PathType Leaf)) {
        throw 'Expected executable and install marker changed; refusing recursive deletion.'
    }

    Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
    Remove-Item -LiteralPath $installDir -Recurse -Force
}

if ($RemoveSettings) {
    $settingsDir = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath 'RgbTelemetryController'))
    if (Test-Path -LiteralPath $settingsDir) {
        Assert-NoReparseTree -Path $settingsDir -TrustedRoot $localAppDataPath
        Remove-Item -LiteralPath $settingsDir -Recurse -Force
    }
}
