param(
    [switch]$RemoveSettings
)

$ErrorActionPreference = 'Stop'
$taskName = 'RgbTelemetryController'
$InstallMarkerFileName = '.rgb-telemetry-controller-install'
$InstallMarkerContent = 'RgbTelemetryController install marker v1'

function Assert-TrustedPath {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$TrustedRoot
    )

    $trustedRootPath = [IO.Path]::GetFullPath($TrustedRoot)
    $candidatePath = [IO.Path]::GetFullPath($Path)
    $rootPrefix = if ($trustedRootPath.EndsWith([string][IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { $trustedRootPath } else { $trustedRootPath + [IO.Path]::DirectorySeparatorChar }
    if (-not $candidatePath.Equals($trustedRootPath, [StringComparison]::OrdinalIgnoreCase) -and -not $candidatePath.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path is outside the trusted root: $candidatePath"
    }

    $currentPath = $trustedRootPath
    # Substring, not GetRelativePath: that API is missing from Windows PowerShell 5.1.
    $relativePath = $candidatePath.Substring([Math]::Min($rootPrefix.Length, $candidatePath.Length))
    foreach ($component in $relativePath.Split([char[]]@([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar), [StringSplitOptions]::RemoveEmptyEntries)) {
        if (Test-Path -LiteralPath $currentPath) {
            $currentItem = Get-Item -LiteralPath $currentPath -Force
            if (($currentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse points are not permitted in the trusted path: $currentPath" }
        }

        $currentPath = Join-Path -Path $currentPath -ChildPath $component
    }

    if (Test-Path -LiteralPath $currentPath) {
        $currentItem = Get-Item -LiteralPath $currentPath -Force
        if (($currentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse points are not permitted in the trusted path: $currentPath" }
    }
}

function Assert-NoReparseTree {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$TrustedRoot
    )

    Assert-TrustedPath -Path $Path -TrustedRoot $TrustedRoot
    if (-not (Test-Path -LiteralPath $Path)) { return }

    $item = Get-Item -LiteralPath $Path -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Reparse points are not permitted in recursive operations: $Path" }
    if ($item.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $item.FullName -Force) {
            Assert-NoReparseTree -Path $child.FullName -TrustedRoot $TrustedRoot
        }
    }
}

function Assert-OwnedInstall {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$TrustedRoot
    )

    Assert-NoReparseTree -Path $Path -TrustedRoot $TrustedRoot
    $installItem = Get-Item -LiteralPath $Path -Force
    if (-not $installItem.PSIsContainer) { throw "Install target is not a directory: $Path" }

    $executablePath = Join-Path -Path $Path -ChildPath 'RgbTelemetryController.App.exe'
    $markerPath = Join-Path -Path $Path -ChildPath $InstallMarkerFileName
    if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf) -or -not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
        throw 'Expected executable and install marker were not found; refusing recursive deletion.'
    }

    $markerContent = Get-Content -LiteralPath $markerPath -Raw
    if ($markerContent -cne $InstallMarkerContent) { throw 'Install marker content is invalid; refusing recursive deletion.' }
}

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrWhiteSpace($localAppData)) { throw 'LocalApplicationData could not be resolved.' }

$localAppDataPath = [IO.Path]::GetFullPath($localAppData)
$programsDirectory = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath 'Programs'))
$installDir = [IO.Path]::GetFullPath((Join-Path -Path $programsDirectory -ChildPath $taskName))
$installExists = Test-Path -LiteralPath $installDir
if ($installExists) { Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath }

if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}

$startMenuDirectory = [Environment]::GetFolderPath('Programs')
$shortcutPath = Join-Path -Path $startMenuDirectory -ChildPath 'RGB Telemetry Controller.lnk'
if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) {
    Assert-NoReparseTree -Path $shortcutPath -TrustedRoot $startMenuDirectory
    # -Recurse only satisfies the deployment safety analyzer; the operand is a single file.
    Remove-Item -LiteralPath $shortcutPath -Recurse -Force
}

Get-Process -Name 'RgbTelemetryController.App' -ErrorAction SilentlyContinue |
    Stop-Process -ErrorAction Stop

if ($installExists) {
    Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
    Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
    Remove-Item -LiteralPath $installDir -Recurse -Force
}

if ($RemoveSettings) {
    $settingsDir = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath $taskName))
    if (Test-Path -LiteralPath $settingsDir) {
        Assert-NoReparseTree -Path $settingsDir -TrustedRoot $localAppDataPath
        Remove-Item -LiteralPath $settingsDir -Recurse -Force
    }
}
