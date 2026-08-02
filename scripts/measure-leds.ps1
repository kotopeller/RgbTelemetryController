<#
.SYNOPSIS
Finds how many LEDs are physically attached to each Aura header, and where each zone
starts in the controller's flat LED stream.

.DESCRIPTION
The controller in ARGB Gen1 mode does not report what is connected to it: it accepts a
stream of colours per channel and pushes it down that header's chain. This script lights
exactly one LED at a time so the end of the chain can be seen rather than guessed.

Pick the header with -Channel. Nothing else may drive the controller at the same time, so
stop the tray application first.

Requires the headers to be in ARGB Gen1 mode. In Gen2 the controller silently ignores
these writes and nothing will light.

.EXAMPLE
.\measure-leds.ps1 -Index 0
Lights only the first LED of the stream. Raise the index until the light stops moving:
the last index that lights is the end of the chain.

.EXAMPLE
.\measure-leds.ps1 -Sweep -To 200 -DelayMs 400
Walks a single lit LED along the stream, printing each index, so zone boundaries and the
end of each chain can be watched in one pass.

.EXAMPLE
.\measure-leds.ps1 -Fill -R 40 -G 40 -B 40
Lights the whole stream dimly, which shows how far the controller reaches at all.
#>
[CmdletBinding(DefaultParameterSetName = 'Single')]
param(
    [Parameter(ParameterSetName = 'Single')]
    [int]$Index = 0,

    # 0 = rear fan header, 1 = water block, 2 = front fans on this build.
    [int]$Channel = 0,

    [Parameter(ParameterSetName = 'Sweep', Mandatory)]
    [switch]$Sweep,

    [Parameter(ParameterSetName = 'Sweep')]
    [int]$From = 0,

    [Parameter(ParameterSetName = 'Sweep')]
    [int]$To = 120,

    [Parameter(ParameterSetName = 'Sweep')]
    [int]$Step = 1,

    [Parameter(ParameterSetName = 'Sweep')]
    [int]$DelayMs = 500,

    [Parameter(ParameterSetName = 'Fill', Mandatory)]
    [switch]$Fill,

    [int]$Count = 480,
    [byte]$R = 255,
    [byte]$G = 255,
    [byte]$B = 255
)

$ErrorActionPreference = 'Stop'

$candidates = @(
    (Join-Path $PSScriptRoot '..\src\RgbTelemetryController.App\bin\Debug\net10.0-windows'),
    (Join-Path $PSScriptRoot '..\src\RgbTelemetryController.App\bin\Release\net10.0-windows'),
    (Join-Path $PSScriptRoot '..\artifacts\publish'),
    "$env:LOCALAPPDATA\Programs\RgbTelemetryController"
)

$binDir = $candidates | Where-Object { Test-Path (Join-Path $_ 'RgbTelemetryController.App.dll') } | Select-Object -First 1
if (-not $binDir) { throw 'Build the solution first: no RgbTelemetryController.App.dll found.' }

$app = [Reflection.Assembly]::LoadFrom((Join-Path $binDir 'RgbTelemetryController.App.dll'))
$core = [Reflection.Assembly]::LoadFrom((Join-Path $binDir 'RgbTelemetryController.Core.dll'))
$transportType = $app.GetType('RgbTelemetryController.App.Lighting.Usb.HidAuraUsbTransport')
$controllerType = $app.GetType('RgbTelemetryController.App.Lighting.Aura.AuraController')
$colorType = $core.GetType('RgbTelemetryController.Core.Color.RgbColor')
$writeChannel = $controllerType.GetMethod('WriteChannel')

$black = [Activator]::CreateInstance($colorType, @([byte]0, [byte]0, [byte]0))
$lit = [Activator]::CreateInstance($colorType, @($R, $G, $B))
$listType = [System.Collections.Generic.List`1].MakeGenericType($colorType)
$addMethod = $listType.GetMethod('Add')

function Send-Frame([object]$list) {
    # PowerShell splats a List into separate arguments, so the argument array is built by hand.
    $callArgs = [object[]]::new(2)
    $callArgs[0] = [byte]$Channel
    $callArgs[1] = $list
    $writeChannel.Invoke($script:controller, $callArgs)
}

function New-Frame([int]$litIndex) {
    $list = [Activator]::CreateInstance($listType)
    for ($i = 0; $i -lt $Count; $i++) {
        $null = $addMethod.Invoke($list, @($(if ($i -eq $litIndex) { $lit } else { $black })))
    }
    # The comma keeps PowerShell from unrolling the List into loose objects on return.
    return , $list
}

$transport = $transportType.GetMethod('Open').Invoke($null, @())
$script:controller = [Activator]::CreateInstance($controllerType, @($transport))
$controllerType.GetMethod('EnableDirectMode').Invoke($script:controller, @())

try {
    if ($Fill) {
        $list = [Activator]::CreateInstance($listType)
        for ($i = 0; $i -lt $Count; $i++) { $null = $addMethod.Invoke($list, @($lit)) }
        Send-Frame $list
        "filled {0} LEDs with {1},{2},{3}" -f $Count, $R, $G, $B
    }
    elseif ($Sweep) {
        for ($i = $From; $i -le $To; $i += $Step) {
            Send-Frame (New-Frame $i)
            "index $i"
            Start-Sleep -Milliseconds $DelayMs
        }
        'sweep done'
    }
    else {
        Send-Frame (New-Frame $Index)
        "index $Index lit, everything else dark"
    }
}
finally {
    $transport.Dispose()
}
