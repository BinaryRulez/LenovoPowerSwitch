# Checks on Windows that the exe reads the images per second of a real Direct3D 11 program. Windows PowerShell 5.1, administrator rights.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Game)
$ErrorActionPreference = 'Stop'
$type = [Reflection.Assembly]::LoadFrom($Exe).GetType('LenovoPowerSwitch.GameWatch')
# The progress shown on top of the game: it must not take the keyboard, nor be taken for the game.
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$any = [Reflection.BindingFlags]'Instance, Public, NonPublic'
function New-Internal($name) { [Activator]::CreateInstance($type.Assembly.GetType("LenovoPowerSwitch.$name"), $true) }
function Set-Field($object, $name, $value) { $object.GetType().GetField($name, $any).SetValue($object, $value) }
$target = New-Internal 'TargetStatus'
Set-Field $target 'Learning' $true
Set-Field $target 'Step' 'Effet de : processeur en jeu'
Set-Field $target 'Progress' 0.42
Set-Field $target 'SecondsLeft' 540
$status = New-Internal 'Status'
Set-Field $status 'Target' $target
$overlay = [Activator]::CreateInstance($type.Assembly.GetType('LenovoPowerSwitch.Overlay'), [object[]]@([single]1))

$watch = [Activator]::CreateInstance($type, $true)
try {
    foreach ($rate in 30, 60, 100) {
        $process = Start-Process $Game $rate -PassThru
        try {
            foreach ($second in 1..8) {
                Start-Sleep 1
                $overlay.GetType().GetMethod('ShowStatus').Invoke($overlay, @($status))
                [Windows.Forms.Application]::DoEvents()
                $reading = $type.GetMethod('Read').Invoke($watch, @())
            }
            $name = $reading.GetType().GetField('Name').GetValue($reading)
            $fps = $reading.GetType().GetField('Fps').GetValue($reading)
            Write-Host "asked $rate, read $fps in '$name'"
            $area = [Windows.Forms.Screen]::PrimaryScreen.Bounds
            $picture = [Drawing.Bitmap]::new($area.Width, $area.Height)
            $graphics = [Drawing.Graphics]::FromImage($picture)
            $graphics.CopyFromScreen(0, 0, 0, 0, $picture.Size)
            $picture.Save("$PSScriptRoot\overlay.png")
            if (-not $overlay.Visible) { throw 'FAILED: the progress is not shown' }
            if ($name -ne 'testgame.exe' -or [Math]::Abs($fps - $rate) -gt 0.07 * $rate) { throw "FAILED at $rate FPS" }
            if (-not $type.GetMethod('IsOpen').Invoke($watch, @('testgame.exe'))) { throw 'FAILED: the game is not seen as open' }
        }
        finally { Stop-Process $process -Force; $process.WaitForExit() }
    }
    if ($type.GetMethod('IsOpen').Invoke($watch, @('testgame.exe'))) { throw 'FAILED: the closed game is seen as open' }
}
finally { $watch.Dispose(); $overlay.Dispose() }
Write-Host 'ok'
