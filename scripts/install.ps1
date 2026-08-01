param(
    [Parameter(Mandatory)]
    [string]$PublishDirectory
)

$ErrorActionPreference = 'Stop'

$publishPath = Resolve-Path -LiteralPath $PublishDirectory
if (-not (Test-Path -LiteralPath $publishPath.Path -PathType Container)) {
    throw "Publish directory does not exist: $PublishDirectory"
}

$sourceExe = Join-Path -Path $publishPath.Path -ChildPath 'RgbTelemetryController.App.exe'
if (-not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) {
    throw "Publish directory must contain RgbTelemetryController.App.exe."
}

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrWhiteSpace($localAppData)) {
    throw 'LocalApplicationData could not be resolved.'
}

$programsDirectory = Join-Path -Path $localAppData -ChildPath 'Programs'
$installDir = Join-Path -Path $programsDirectory -ChildPath 'RgbTelemetryController'
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Get-ChildItem -LiteralPath $publishPath.Path -Force | Copy-Item -Destination $installDir -Recurse -Force

$installedExe = [IO.Path]::GetFullPath((Join-Path -Path $installDir -ChildPath 'RgbTelemetryController.App.exe'))
if (-not (Test-Path -LiteralPath $installedExe -PathType Leaf)) {
    throw 'The installed executable was not found after copying the publish directory.'
}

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
