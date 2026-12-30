# Installs the real RTSS as the program does, then limits a real Direct3D 11 program while it runs. Windows PowerShell 5.1, administrator rights.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Game)
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom($Exe)
function New-Internal($name) { [Activator]::CreateInstance($assembly.GetType("LenovoPowerSwitch.$name"), $true) }
function Invoke-On($object, $method, $arguments = @()) { $object.GetType().GetMethod($method).Invoke($object, [object[]]$arguments) }
function Show-Rtss {
    Get-Process RTSS*, TestGame -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "  $($_.Name) $($_.Id) '$($_.MainWindowTitle)' $(@($_.Modules | Where-Object ModuleName -like 'RTSS*').ModuleName -join ',')" }
}
$folder = Join-Path $env:ProgramFiles 'LenovoPowerSwitch'
$created = -not (Test-Path $folder)
New-Item -ItemType Directory $folder -Force | Out-Null
$watch = New-Internal 'GameWatch'
$limit = New-Internal 'RtssFrameLimit'
function Read-Fps($seconds) {
    foreach ($second in 1..$seconds) { Start-Sleep 1; $reading = Invoke-On $watch 'Read' }
    $reading.GetType().GetField('Fps').GetValue($reading)
}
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
    $task = Invoke-On $limit 'Install'
    while (-not $task.IsCompleted -and $time.Elapsed.TotalMinutes -lt 5) { Start-Sleep 1 }
    if ($task.IsFaulted) {
        foreach ($address in 'https://ftp.nluug.nl/', 'https://ftp.nluug.nl/pub/games/PC/guru3d/afterburner/', 'http://ftp.nluug.nl/', 'https://www.guru3d.com/') {
            Write-Host "$address -> $(curl.exe -s -o NUL -m 15 -w '%{http_code} %{errormsg}' $address)"
        }
        throw "FAILED to install after $([int]$time.Elapsed.TotalSeconds) s: $($task.Exception.GetBaseException())"
    }
    if (-not $task.IsCompleted) { throw 'the installation does not end' }
    Write-Host "ok: installed in $([int]$time.Elapsed.TotalSeconds) s; $((Get-ChildItem $folder).Count) files left behind"
    Write-Host "limit at first: $(Invoke-On $limit 'Read')"
    Show-Rtss
    Invoke-On $limit 'Write' @(40)
    Invoke-On $limit 'Run'
    Start-Sleep 8
    if (-not $limit.IsRunning) { throw 'RTSS does not run' }
    Show-Rtss
    [void](Test-Fps '40 in a game that was already open' 38 42)
    Invoke-On $limit 'Write' @(25)
    if ((Invoke-On $limit 'Read') -ne 25) { throw 'not kept' }
    Test-Fps 'lowered to 25' 23.5 26.5
    Invoke-On $limit 'Write' @(60)
    Test-Fps 'raised to 60' 57 63
    Invoke-On $limit 'Write' @(0)
    Test-Fps 'taken away' 85 2000
    Stop-Process $process -Force; $process.WaitForExit()
    $process = Start-Process $Game '100 plain' -PassThru
    Test-Fps 'started again, no limit' 90 110
    Invoke-On $limit 'Write' @(40)
    Test-Fps '40 in a game started after RTSS' 38 42
}
finally {
    if (-not $process.HasExited) { Stop-Process $process -Force }
    $watch.Dispose()
    Get-Process RTSS* -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($created) { Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($failures) { throw "FAILED: $($failures -join '; ')" }
