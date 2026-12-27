# Runs test-eco.ps1 on a simulated PC: every verdict, and the factory values of ECO put back.
$ErrorActionPreference = 'Stop'
$script = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'test-eco.ps1'))
function Set-Clipboard { param([Parameter(ValueFromPipeline)]$text) process { $script:copied = $text } }
$factory = @{ 0x01030000 = 75, 102; 0x01010000 = 65, 85; 0x01020000 = 55, 70; 0x01060000 = 35, 55; 0x02020000 = 55, 80; 0x02040000 = 20, 55; 0x020B0000 = 15, 0 }

function Test($label, $takes, $scene, $fan, $break, $want) {
    $sim = @{ Mode = 2; Time = 0; Values = @{}; Modes = @(); Writes = 0; Pressed = $false }
    foreach ($id in $factory.Keys) { $sim.Values[$id] = $factory[$id][0]; $sim.Values[$id -bor 0x100] = $factory[$id][0] }
    $power = {
        $limit = if ($sim.Mode -eq 2) { 80 } elseif ($takes -lt 0) { 55 } else { $sim.Values[0x02020000 -bor $takes] }
        [Math]::Min($scene, $limit)
    }
    $SimulatedPc = @{
        Known = { $true }; OnMains = { $break -ne 'battery' -or $sim.Time -lt 130 }
        Mode = { if ($break -eq 'fnq' -and $sim.Time -gt 130 -and -not $sim.Pressed) { $sim.Pressed = $true; $sim.Mode = 3 }; $sim.Mode }
        SetMode = { param($mode) $sim.Mode = $mode; $sim.Modes += $mode }
        Get = {
            param($id)
            switch ($id) { 0x05040000 { 72 } 0x05050000 { 69 } 0x04030001 { if ($sim.Mode -eq 1) { $fan } else { 3000 } } 0x04030002 { 2000 } default { $sim.Values[[int]$id] } }
        }
        Set = { param($id, $value) $sim.Values[[int]$id] = $value; $sim.Writes++ }
        Values = {
            foreach ($id in $factory.Keys) {
                [pscustomobject]@{ Id = [int64]($id -bor 0x100); Default = $factory[$id][0]; Min = 0; Max = 0 }
                [pscustomobject]@{ Id = [int64]($id -bor 0x200); Default = $factory[$id][1]; Min = 0; Max = 0 }
                [pscustomobject]@{ Id = [int64]($id -bor 0xFF00); Default = $factory[$id][1]; Min = 0; Max = 150 }
            }
        }
        Curves = {
            foreach ($mode in 1, 255) {
                [pscustomobject]@{ Mode = $mode; Sensor = 4; Rpm = 1700, 1900, 2100, 2300, 2500, 2900, 3400, 3700, 4400, 5400; Celsius = 50, 55, 60, 67, 72, 77, 85, 89, 92, 92 }
                [pscustomobject]@{ Mode = $mode; Sensor = 5; Rpm = 1600, 1800, 2100, 2200, 2700, 2900, 3500, 3700, 4600, 5400; Celsius = 40, 45, 50, 53, 56, 59, 63, 68, 74, 74 }
            }
        }
        Card = { [pscustomobject]@{ Watts = (& $power); Mhz = 2000; Load = $(if ($scene -lt 20) { 10 } else { 97 }) } }
        Wait = { param($seconds) $sim.Time += $seconds }; Beep = { }
    }
    $script:copied = ''
    Invoke-Expression $script
    if ($copied -notlike $want) { throw "FAILED $label : $copied" }
    foreach ($id in $sim.Values.Keys) { if ($sim.Values[$id] -ne $factory[$id -band 0xFFFF0000][0]) { throw "FAILED $label : value $id not put back" } }
    if ($sim.Mode -ne 1) { throw "FAILED $label : not in ECO at the end" }
    if ($sim.Modes | Where-Object { $_ -notin 1, 2 }) { throw "FAILED $label : forbidden mode" }
    if ($sim.Writes -eq 0) { throw "FAILED $label : nothing was written" }
    Write-Host "ok: $label" -ForegroundColor Cyan
}

Test 'accepted, quiet' 0 100 2300 '' 'OUI pour la puissance*sans le mode*OUI pour le ventilateur*'
Test 'accepted with the mode in the identifier' 0x100 100 2300 '' 'OUI pour la puissance*avec le mode*'
Test 'accepted, loud' 0 100 3700 '' 'OUI pour la puissance*NON pour le ventilateur*'
Test 'ignored' -1 100 2300 '' 'NON : ECO ignore*'
Test 'light scene' 0 50 2300 '' 'PAS DE R*sc*ne plus lourde*'
Test 'game not in front' 0 15 2300 '' 'PAS DE R*premier plan*'
Test 'battery' 0 100 2300 'battery' 'TEST INTERROMPU*batterie*'
Test 'Fn+Q' 0 100 2300 'fnq' 'TEST INTERROMPU*Fn+Q*'
