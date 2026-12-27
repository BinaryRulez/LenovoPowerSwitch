# Checks on Windows that the exe reads the images per second of a real Direct3D 11 program. Windows PowerShell 5.1, administrator rights.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Game)
$ErrorActionPreference = 'Stop'
$type = [Reflection.Assembly]::LoadFrom($Exe).GetType('LenovoPowerSwitch.GameWatch')
# What "ECO Test" compares between two modes.
$around = [Activator]::CreateInstance($type.Assembly.GetType('LenovoPowerSwitch.Surroundings'), $true)
$values = $around.GetType().GetMethod('Snapshot').Invoke($around, @())
Write-Host "screen: $($around.ReadHz()) Hz, $($values.Count) values, Lenovo programs: $($around.LenovoPrograms() -join ', ')"
if ($values.Count -lt 5 -or $around.ReadHz() -lt 1) { throw 'FAILED: settings not read' }
if ($around.PauseLenovo().Count -ne 0) { throw 'FAILED: something was stopped' }
$around.ResumeLenovo($true)

$watch = [Activator]::CreateInstance($type, $true)
try {
    foreach ($rate in 30, 60, 100) {
        $process = Start-Process $Game $rate -PassThru
        try {
            foreach ($second in 1..8) {
                Start-Sleep 1
                $reading = $type.GetMethod('Read').Invoke($watch, @())
            }
            $name = $reading.GetType().GetField('Name').GetValue($reading)
            $fps = $reading.GetType().GetField('Fps').GetValue($reading)
            Write-Host "asked $rate, read $fps in '$name'"
            if ($name -ne 'testgame.exe' -or [Math]::Abs($fps - $rate) -gt 0.07 * $rate) { throw "FAILED at $rate FPS" }
            if (-not $type.GetMethod('IsOpen').Invoke($watch, @('testgame.exe'))) { throw 'FAILED: the game is not seen as open' }
        }
        finally { Stop-Process $process -Force; $process.WaitForExit() }
    }
    if ($type.GetMethod('IsOpen').Invoke($watch, @('testgame.exe'))) { throw 'FAILED: the closed game is seen as open' }
}
finally { $watch.Dispose() }
Write-Host 'ok'
