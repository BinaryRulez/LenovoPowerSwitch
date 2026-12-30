# Installs the real RTSS as the program does, then limits a real Direct3D 11 program while it runs. Windows PowerShell 5.1, administrator rights.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Game)
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom($Exe)
function New-Internal($name) { [Activator]::CreateInstance($assembly.GetType("LenovoPowerSwitch.$name"), $true) }
function Invoke-On($object, $method, $arguments = @()) { $object.GetType().GetMethod($method).Invoke($object, [object[]]@($arguments | ForEach-Object { $_.PSObject.BaseObject })) }
function Show-Rtss {
    Get-Process RTSS*, TestGame -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "  $($_.Name) $($_.Id) '$($_.MainWindowTitle)' $(@($_.Modules | Where-Object ModuleName -like 'RTSS*').ModuleName -join ',')" }
}
$folder = Join-Path $env:ProgramFiles 'LenovoPowerSwitch'
$created = -not (Test-Path $folder)
New-Item -ItemType Directory $folder -Force | Out-Null
$watch = New-Internal 'GameWatch'
$limit = New-Internal 'RtssFrameLimit'
function Read-Fps($seconds) {
    foreach ($second in 1..$seconds) {
        Start-Sleep 1
        $reading = Invoke-On $watch 'Read'
        [void](Invoke-On $limiter 'Add' @($reading)) # as the program does
    }
    $reading.GetType().GetField('Fps').GetValue($reading)
}
$settings = Join-Path $folder 'test-limit.txt'
$parts = New-Object 'object[]' 4
$parts[0] = $limit.PSObject.BaseObject; $parts[1] = [string]$settings
$parts[2] = [Func[string, bool]] { $true }; $parts[3] = [Func[DateTime]] { [DateTime]::UtcNow }
$limiter = $assembly.GetType('LenovoPowerSwitch.FpsLimiter').GetConstructors()[0].Invoke($parts)
$failures = @()
function Test-Fps($text, $low, $high) {
    $fps = Read-Fps 7
    $good = $fps -ge $low -and $fps -le $high
    Write-Host "$(if ($good) { 'ok' } else { 'FAILED' }): $text, read $([Math]::Round($fps, 1)) FPS"
    if (-not $good) { $script:failures += $text; Show-Rtss }
}
$process = Start-Process $Game '100 plain' -PassThru
try {
    Test-Fps 'no limit' 90 110
    $time = [Diagnostics.Stopwatch]::StartNew()
    [void](Invoke-On $limiter 'Set' @($true, 40))
    while (-not $limiter.Status.Available -and $time.Elapsed.TotalMinutes -lt 5) {
        Start-Sleep 1
        $reason = Invoke-On $limiter 'FollowInstall'
        if ($reason) { throw "FAILED to install: $reason" }
        if ("$($limiter.Status.State)" -eq 'Waiting') {
            # The mirror of Guru3D is sometimes down, whatever the program does.
            Write-Host '::warning::RTSS could not be downloaded here: its installation and the limit were not checked.'
            return
        }
    }
    if (-not $limiter.Status.Available) { throw 'the installation does not end' }
    Write-Host "ok: installed in $([int]$time.Elapsed.TotalSeconds) s"
    [void](Read-Fps 15)
    if (-not $limit.IsRunning) { throw 'RTSS does not run' }
    Test-Fps '40 in a game that was already open, just after the installation' 38 42
    if ("$($limiter.Status.State)" -ne 'Held') { $failures += "state $($limiter.Status.State)" }
    [void](Invoke-On $limiter 'Set' @($true, 25))
    Test-Fps 'lowered to 25' 23.5 26.5
    [void](Invoke-On $limiter 'Set' @($true, 60))
    Test-Fps 'raised to 60' 57 63
    Get-Process RTSS* | Stop-Process -Force
    [void](Read-Fps 7)
    if ("$($limiter.Status.State)" -ne 'Closed') { $failures += "state $($limiter.Status.State) once closed" }
    [void](Invoke-On $limiter 'Set' @($false, 40))
    [void](Invoke-On $limiter 'Set' @($true, 40))
    [void](Read-Fps 15)
    Test-Fps '40 after RTSS was closed, then the switch turned off and on' 38 42
    [void](Invoke-On $limiter 'Set' @($false, 40))
    Test-Fps 'taken away' 85 2000
    Stop-Process $process -Force; $process.WaitForExit()
    $process = Start-Process $Game '100 plain' -PassThru
    Test-Fps 'started again, no limit' 90 110
    [void](Invoke-On $limiter 'Set' @($true, 40))
    Test-Fps '40 in a game started after RTSS' 38 42
}
finally {
    if (-not $process.HasExited) { Stop-Process $process -Force }
    $watch.Dispose()
    Get-Process RTSS* -ErrorAction SilentlyContinue | Stop-Process -Force
    Remove-Item $settings -ErrorAction SilentlyContinue
    if ($created) { Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($failures) { throw "FAILED: $($failures -join '; ')" }
