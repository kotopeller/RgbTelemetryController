param(
    [Parameter(Mandatory)]
    [string]$PublishDirectory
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
        throw 'Expected executable and install marker were not found; refusing to treat this directory as application-owned.'
    }

    $markerContent = Get-Content -LiteralPath $markerPath -Raw
    if ($markerContent -cne $InstallMarkerContent) { throw 'Install marker content is invalid; refusing to treat this directory as application-owned.' }
}

$publishPath = Resolve-Path -LiteralPath $PublishDirectory
if (-not (Test-Path -LiteralPath $publishPath.Path -PathType Container)) { throw "Publish directory does not exist: $PublishDirectory" }
Assert-NoReparseTree -Path $publishPath.Path -TrustedRoot $publishPath.Path

$reservedPublishMarker = Get-ChildItem -LiteralPath $publishPath.Path -Force -Recurse | Where-Object { $_.Name -ieq $InstallMarkerFileName } | Select-Object -First 1
if ($null -ne $reservedPublishMarker) { throw "Publish directory must not contain $InstallMarkerFileName." }
$sourceExe = Join-Path -Path $publishPath.Path -ChildPath 'RgbTelemetryController.App.exe'
if (-not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) { throw 'Publish directory must contain RgbTelemetryController.App.exe.' }

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrWhiteSpace($localAppData)) { throw 'LocalApplicationData could not be resolved.' }

$localAppDataPath = [IO.Path]::GetFullPath($localAppData)
$programsDirectory = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath 'Programs'))
Assert-TrustedPath -Path $programsDirectory -TrustedRoot $localAppDataPath
if (-not (Test-Path -LiteralPath $programsDirectory)) {
    New-Item -ItemType Directory -Path $programsDirectory -Force | Out-Null
    Assert-NoReparseTree -Path $programsDirectory -TrustedRoot $localAppDataPath
}

$installDir = [IO.Path]::GetFullPath((Join-Path -Path $programsDirectory -ChildPath $taskName))
$isUpdate = Test-Path -LiteralPath $installDir
if ($isUpdate) {
    Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
} else {
    Assert-TrustedPath -Path $installDir -TrustedRoot $localAppDataPath
}

# An update renames the install directory, which Windows refuses while the
# tray app still holds its files, so stop the running instance first.
if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
}

Get-Process -Name 'RgbTelemetryController.App' -ErrorAction SilentlyContinue |
    Stop-Process -ErrorAction Stop

$exitDeadline = (Get-Date).AddSeconds(15)
while ((Get-Process -Name 'RgbTelemetryController.App' -ErrorAction SilentlyContinue) -and (Get-Date) -lt $exitDeadline) {
    Start-Sleep -Milliseconds 250
}

if (Get-Process -Name 'RgbTelemetryController.App' -ErrorAction SilentlyContinue) {
    throw 'A running RgbTelemetryController instance could not be stopped; close it and retry.'
}

$stagingDir = [IO.Path]::GetFullPath((Join-Path -Path $programsDirectory -ChildPath "$taskName.staging.$([Guid]::NewGuid().ToString('N'))"))
$backupDir = [IO.Path]::GetFullPath((Join-Path -Path $programsDirectory -ChildPath "$taskName.backup.$([Guid]::NewGuid().ToString('N'))"))
$stagingMarker = Join-Path -Path $stagingDir -ChildPath $InstallMarkerFileName
Assert-TrustedPath -Path $stagingDir -TrustedRoot $localAppDataPath
Assert-TrustedPath -Path $backupDir -TrustedRoot $localAppDataPath
if ((Test-Path -LiteralPath $stagingDir) -or (Test-Path -LiteralPath $backupDir)) {
    throw 'Staging or backup directory already exists; refusing to reuse it.'
}

$stagingCreated = $false
$stagingMoved = $false
$backupMoved = $false
$rollbackMoved = $false
try {
    New-Item -ItemType Directory -Path $stagingDir | Out-Null
    Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath
    $stagingCreated = $true
    Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath
    Get-ChildItem -LiteralPath $publishPath.Path -Force | Where-Object { $_.Name -ine $InstallMarkerFileName } | Copy-Item -Destination $stagingDir -Recurse -Force

    Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath
    $stagedExe = Join-Path -Path $stagingDir -ChildPath 'RgbTelemetryController.App.exe'
    if (-not (Test-Path -LiteralPath $stagedExe -PathType Leaf)) { throw 'The staged executable was not found after copying the publish directory.' }
    Set-Content -LiteralPath $stagingMarker -Value $InstallMarkerContent -NoNewline
    Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath
    Assert-OwnedInstall -Path $stagingDir -TrustedRoot $localAppDataPath

    if (-not $isUpdate) {
        Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath
        Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
        [System.IO.Directory]::Move($stagingDir, $installDir)
        $stagingMoved = $true
        Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
        $stagingCreated = $false
        Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
    } else {
        try {
            Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
            Assert-NoReparseTree -Path $backupDir -TrustedRoot $localAppDataPath
            [System.IO.Directory]::Move($installDir, $backupDir)
            $backupMoved = $true
            Assert-NoReparseTree -Path $backupDir -TrustedRoot $localAppDataPath
            Assert-OwnedInstall -Path $backupDir -TrustedRoot $localAppDataPath

            Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath
            Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
            [System.IO.Directory]::Move($stagingDir, $installDir)
            $stagingMoved = $true
            Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
            $stagingCreated = $false
            Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath

            Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
            Assert-OwnedInstall -Path $backupDir -TrustedRoot $localAppDataPath
            Assert-NoReparseTree -Path $backupDir -TrustedRoot $localAppDataPath
            Remove-Item -LiteralPath $backupDir -Recurse -Force
            $backupMoved = $false
        } catch {
            if ($backupMoved -and (Test-Path -LiteralPath $backupDir)) {
                Assert-OwnedInstall -Path $backupDir -TrustedRoot $localAppDataPath
                if ($stagingMoved -and (Test-Path -LiteralPath $installDir)) {
                    Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
                    Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
                    Remove-Item -LiteralPath $installDir -Recurse -Force
                }

                Assert-NoReparseTree -Path $backupDir -TrustedRoot $localAppDataPath
                Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
                [System.IO.Directory]::Move($backupDir, $installDir)
                $rollbackMoved = $true
                Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
                Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
                $backupMoved = $false
            }

            throw
        }
    }
} catch {
    if ($stagingMoved -and -not $isUpdate -and (Test-Path -LiteralPath $installDir)) {
        Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
        Assert-NoReparseTree -Path $installDir -TrustedRoot $localAppDataPath
        Remove-Item -LiteralPath $installDir -Recurse -Force
    } elseif ($stagingCreated -and (Test-Path -LiteralPath $stagingDir)) {
        Assert-NoReparseTree -Path $stagingDir -TrustedRoot $localAppDataPath
        Remove-Item -LiteralPath $stagingDir -Recurse -Force
    }

    throw
}

$installedExe = Join-Path -Path $installDir -ChildPath 'RgbTelemetryController.App.exe'
Assert-OwnedInstall -Path $installDir -TrustedRoot $localAppDataPath
$currentUser = [Security.Principal.WindowsIdentity]::GetCurrent().Name
if ([string]::IsNullOrWhiteSpace($currentUser)) { throw 'The current interactive user could not be resolved.' }

$action = New-ScheduledTaskAction -Execute $installedExe
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
$principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Highest
# The tray app is meant to stay resident; the default 72-hour limit would kill it.
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$task = New-ScheduledTask -Action $action -Trigger $trigger -Principal $principal -Settings $settings
Register-ScheduledTask -TaskName $taskName -InputObject $task -Force | Out-Null

# A shortcut straight to the exe would start it without administrator rights and the CPU
# temperature would read "--"; running the task starts it elevated, without a UAC prompt.
$shortcutPath = Join-Path -Path ([Environment]::GetFolderPath('Programs')) -ChildPath 'RGB Telemetry Controller.lnk'
$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
$shortcut.TargetPath = Join-Path -Path $env:SystemRoot -ChildPath 'System32\schtasks.exe'
$shortcut.Arguments = "/run /tn $taskName"
$shortcut.IconLocation = $installedExe
$shortcut.WindowStyle = 7
$shortcut.Save()

Start-ScheduledTask -TaskName $taskName
