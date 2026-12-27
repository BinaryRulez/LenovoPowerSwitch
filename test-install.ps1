# Tests the real exe on Windows: install, window, second launch, reinstall, uninstall. Needs administrator rights.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
$installed = Join-Path $env:ProgramFiles 'LenovoPowerSwitch\LenovoPowerSwitch.exe'

function Invoke-App($path, $arguments) {
    $info = [Diagnostics.ProcessStartInfo]::new($path, $arguments)
    $info.UseShellExecute = $false
    $info.RedirectStandardError = $true
    $p = [Diagnostics.Process]::Start($info)
    if (-not $p.WaitForExit(60000)) { throw "'$arguments' did not finish" }
    if ($p.ExitCode -ne 0) { throw "'$arguments' failed with exit code $($p.ExitCode): $($p.StandardError.ReadToEnd())" }
}
function Assert($condition, $text) { if (-not $condition) { throw "FAILED: $text" }; Write-Host "ok: $text" }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
function Get-Window {
    $byName = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, 'LenovoPowerSwitch')
    [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children', $byName)
}

foreach ($pass in 1..2) { # the second pass replaces a running copy
    Invoke-App $Exe '--install --quiet'
    Start-Sleep 3
    Assert (@(Get-Process LenovoPowerSwitch).Count -eq 1) "running exactly once (pass $pass)"
    Assert ((Get-Process LenovoPowerSwitch).Path -eq $installed) 'the installed copy is the one running'
    $names = (Get-Window).FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }
    Write-Host "window: $($names -join ' | ')"
    foreach ($mode in 'ECO', 'Performance') { Assert ($names -contains $mode) "button $mode" }
}

$task = Get-ScheduledTask LenovoPowerSwitch
Assert ($task.Principal.RunLevel -eq 'Highest') 'task with administrator rights'
Assert ($task.Triggers[0].CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger') 'starts at logon'
Assert (-not $task.Settings.DisallowStartIfOnBatteries -and -not $task.Settings.StopIfGoingOnBatteries) 'also runs on battery'
Assert (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\LenovoPowerSwitch.lnk") 'Start menu shortcut'

(Get-Window).GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
Start-Sleep 1
Assert (-not (Get-Window) -and (Get-Process LenovoPowerSwitch)) 'closing the window keeps the program running'
Invoke-App $installed ''
Start-Sleep 1
Assert ((Get-Window) -and @(Get-Process LenovoPowerSwitch).Count -eq 1) 'a second launch opens the window'

Stop-Process -Name LenovoPowerSwitch
Start-Sleep 2
Invoke-App $installed ''
Start-Sleep 1
Assert (Get-Window) 'the shortcut starts it again after Quit'

Invoke-App $installed '--uninstall --quiet'
Assert (-not (Get-Process LenovoPowerSwitch -ErrorAction SilentlyContinue)) 'stopped'
Assert (-not (Test-Path (Split-Path $installed))) 'folder removed'
Assert (-not (Get-ScheduledTask LenovoPowerSwitch -ErrorAction SilentlyContinue)) 'task removed'
