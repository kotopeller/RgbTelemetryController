param(
    [switch]$RemoveSettings
)

$ErrorActionPreference = 'Stop'

$taskName = 'RgbTelemetryController'
if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
}

Get-Process -Name 'RgbTelemetryController.App' -ErrorAction SilentlyContinue |
    Stop-Process -ErrorAction Stop

$localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrWhiteSpace($localAppData)) {
    throw 'LocalApplicationData could not be resolved.'
}

$localAppDataPath = [IO.Path]::GetFullPath($localAppData)
$programsDirectory = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath 'Programs'))
$installDir = [IO.Path]::GetFullPath((Join-Path -Path $programsDirectory -ChildPath 'RgbTelemetryController'))
$programsPrefix = $programsDirectory.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $installDir.StartsWith($programsPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The resolved install directory is outside LocalAppData\\Programs.'
}

if (Test-Path -LiteralPath $installDir) {
    Remove-Item -LiteralPath $installDir -Recurse -Force
}

if ($RemoveSettings) {
    $settingsDir = [IO.Path]::GetFullPath((Join-Path -Path $localAppDataPath -ChildPath 'RgbTelemetryController'))
    $localAppDataPrefix = $localAppDataPath.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $settingsDir.StartsWith($localAppDataPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The resolved settings directory is outside LocalAppData.'
    }

    if (Test-Path -LiteralPath $settingsDir) {
        Remove-Item -LiteralPath $settingsDir -Recurse -Force
    }
}
