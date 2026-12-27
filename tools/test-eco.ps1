# Legion Pro 5 16ARX8 : ECO garde-t-il son ventilateur quand on lui donne les puissances d'Équilibré ?
# Mesure les watts réels de la carte graphique pendant un jeu, puis remet les valeurs d'usine d'ECO.
# N'écrit jamais la table de ventilation. Ne passe jamais en mode personnalisé (255) ni extrême (224).
& {
    $ErrorActionPreference = 'Stop'
    $url = 'https://raw.githubusercontent.com/BinaryRulez/LenovoPowerSwitch/claude/project-thread-k9f7nb/tools/test-eco.ps1'
    $eco = 1; $balanced = 2; $custom = 255
    # Mêmes identifiants que l'application (src/PowerLimits.cs).
    $limits = [ordered]@{
        'CPU pic' = 0x01030000; 'CPU pointe' = 0x01010000; 'CPU seul' = 0x01020000; 'CPU en jeu' = 0x01060000
        'GPU puissance' = 0x02020000; 'GPU marge secteur' = 0x02040000; 'GPU vers CPU' = 0x020B0000
    }

    $pc = $SimulatedPc # seulement pour les tests
    if (-not $pc) {
        $admin = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        if (-not $admin) {
            Write-Host 'Accepte la demande de Windows : le test continue dans une nouvelle fenêtre.'
            Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoProfile', '-NoExit', '-ExecutionPolicy', 'Bypass', '-Command', "irm '$url' | iex"
            return
        }
        Add-Type -AssemblyName System.Management, System.Windows.Forms
        $find = {
            param($class)
            @([Management.ManagementClass]::new('root\WMI', $class, $null).GetInstances())
        }
        $zone = @(& $find 'LENOVO_GAMEZONE_DATA')[0]
        $other = @(& $find 'LENOVO_OTHER_METHOD')[0]
        $bios = Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
        $call = {
            param($object, $method, $values)
            $in = $null
            if ($values) {
                $in = $object.GetMethodParameters($method)
                foreach ($key in $values.Keys) { $in.SetPropertyValue($key, [uint32]$values[$key]) }
            }
            $object.InvokeMethod($method, $in, $null)
        }
        $pc = @{
            Known  = { $bios.SystemProductName -match '^82W[MS]' -and $bios.BIOSVersion -like 'LPCN*' -and $zone -and $other }
            OnMains = { [Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus -ne 'Offline' }
            Mode   = { [int](& $call $zone 'GetSmartFanMode').GetPropertyValue('Data') }
            SetMode = { param($mode) $null = & $call $zone 'SetSmartFanMode' @{ Data = $mode } }
            Get    = { param($id) [int](& $call $other 'GetFeatureValue' @{ IDs = $id }).GetPropertyValue('Value') }
            Set    = { param($id, $value) $null = & $call $other 'SetFeatureValue' @{ IDs = $id; value = $value } }
            Values = { & $find 'LENOVO_CAPABILITY_DATA_01' | ForEach-Object { [pscustomobject]@{ Id = [int64]$_['IDs']; Default = [int]$_['DefaultValue']; Min = [int]$_['MinValue']; Max = [int]$_['MaxValue'] } } }
            Curves = { & $find 'LENOVO_FAN_TABLE_DATA' | ForEach-Object { [pscustomobject]@{ Mode = [int]$_['Mode']; Sensor = [int]$_['Sensor_ID']; Rpm = [int[]]$_['FanTable_Data']; Celsius = [int[]]$_['SensorTable_Data'] } } }
            Card   = {
                $text = & "$env:SystemRoot\System32\nvidia-smi.exe" --query-gpu=power.draw,clocks.gr,utilization.gpu --format=csv,noheader,nounits
                $parts = "$(@($text)[0])".Split(',') | ForEach-Object { [double]::Parse($_.Trim(), [Globalization.CultureInfo]::InvariantCulture) }
                [pscustomobject]@{ Watts = $parts[0]; Mhz = $parts[1]; Load = $parts[2] }
            }
            Wait   = { param($seconds) Start-Sleep -Milliseconds (1000 * $seconds) }
            Beep   = { [Console]::Beep(880, 300) }
        }
    }

    $changeMode = {
        param($mode)
        if ($mode -ne $eco -and $mode -ne $balanced) { throw "Mode $mode interdit dans ce test." }
        & $pc.SetMode $mode
        foreach ($try in 1..15) {
            if ((& $pc.Mode) -eq $mode) { return }
            & $pc.Wait 0.2
        }
        throw 'Le PC a gardé son mode.'
    }
    # Moyenne sur la seconde moitié de l'étape.
    $measure = {
        param($name, $mode, $seconds)
        Write-Host "$name ($seconds s)..."
        $samples = @()
        for ($t = 0; $t -lt $seconds; $t += 3) {
            & $pc.Wait 2.5 # et environ 0,5 s de lecture
            if (-not (& $pc.OnMains)) { throw 'Le PC est sur batterie.' }
            if ((& $pc.Mode) -ne $mode) { throw 'Le mode a changé pendant le test (Fn+Q, Vantage ou LenovoPowerSwitch).' }
            $card = & $pc.Card
            $s = [pscustomobject]@{
                Watts = $card.Watts; Mhz = $card.Mhz; Load = $card.Load
                Cpu = & $pc.Get 0x05040000; Gpu = & $pc.Get 0x05050000
                Fan = [Math]::Max((& $pc.Get 0x04030001), (& $pc.Get 0x04030002))
            }
            if ($s.Gpu -gt 87 -or $s.Cpu -gt 100) { throw "Trop chaud : CPU $($s.Cpu) °C, GPU $($s.Gpu) °C." }
            $samples += $s
        }
        $half = $samples | Select-Object -Last ([Math]::Ceiling($samples.Count / 2))
        $mean = [ordered]@{ Etape = $name }
        foreach ($key in 'Watts', 'Mhz', 'Load', 'Cpu', 'Gpu', 'Fan') { $mean[$key] = [Math]::Round(($half | Measure-Object $key -Average).Average) }
        [pscustomobject]$mean
    }
    # Vitesse prévue par la courbe que le PC publie pour un mode ; 0 si elle manque.
    $expected = {
        param($mode, $cpu, $gpu)
        $rpm = 0
        foreach ($curve in $curves | Where-Object { $_.Mode -eq $mode -and $_.Sensor -in 4, 5 -and $_.Rpm.Count -gt 0 -and $_.Rpm.Count -eq $_.Celsius.Count }) {
            $celsius = if ($curve.Sensor -eq 4) { $cpu } else { $gpu }
            $speed = $curve.Rpm[0]
            for ($i = 0; $i -lt $curve.Rpm.Count; $i++) { if ($celsius -ge $curve.Celsius[$i]) { $speed = $curve.Rpm[$i] } }
            $rpm = [Math]::Max($rpm, $speed)
        }
        $rpm
    }

    if (-not (& $pc.Known)) { Write-Host 'Ce test est prévu seulement pour les Legion 82WM et 82WS (BIOS LPCN).'; return }
    if (-not (& $pc.OnMains)) { Write-Host 'Branche le PC sur secteur, puis relance.'; return }
    if ((& $pc.Mode) -notin 1, 2, 3) { Write-Host 'Clique sur ECO dans LenovoPowerSwitch (Perso et « sur mesure » doivent être arrêtés), puis relance.'; return }
    $null = & $pc.Card # échoue tout de suite sans pilote NVIDIA

    $rows = @(& $pc.Values); $curves = @(& $pc.Curves)
    $plan = foreach ($name in $limits.Keys) {
        $id = $limits[$name]
        $of = { param($mode) $rows | Where-Object { $_.Id -eq ($id -bor ($mode -shl 8)) } | Select-Object -First 1 }
        $e = & $of $eco; $b = & $of $balanced; $c = & $of $custom
        if (-not $e -or -not $b -or -not $c) { continue }
        if (@($e.Default, $b.Default | Where-Object { $_ -lt $c.Min -or $_ -gt $c.Max }).Count) { continue } # hors de la plage du PC
        [pscustomobject]@{ Name = $name; Id = $id; Eco = $e.Default; Balanced = $b.Default }
    }
    if (-not ($plan | Where-Object Name -eq 'GPU puissance')) { Write-Host 'Le PC ne donne pas la puissance de sa carte graphique : test impossible.'; return }

    Write-Host "`nLe test dure environ 5 minutes. Ne ferme pas cette fenêtre : Ctrl+C l'arrête proprement."
    Write-Host 'Reviens MAINTENANT dans le jeu, sur une scène fixe, et n''y touche plus. Un bip annonce la fin.'
    & $pc.Wait 25

    $written = @(); $steps = @(); $read = ''; $way = ''; $problem = $null
    try {
        & $changeMode $eco
        $steps += $first = & $measure 'ECO normal' $eco 75

        # Deux façons de nommer un réglage : sans le mode (comme l'application), ou avec le mode ECO (comme les tables du PC).
        foreach ($form in 0, ($eco -shl 8)) {
            foreach ($p in $plan) {
                $written += [pscustomobject]@{ Id = $p.Id -bor $form; Value = $p.Eco } # avant : à remettre dans tous les cas
                try { & $pc.Set ($p.Id -bor $form) $p.Balanced } catch { } # refusé : la valeur relue et les watts le diront
            }
            $read = ($plan | ForEach-Object { "$($_.Name) $(try { & $pc.Get ($_.Id -bor $form) } catch { '?' })/$($_.Balanced)" }) -join ', '
            $way = if ($form) { 'identifiants avec le mode' } else { 'identifiants sans le mode' }
            $raised = & $measure "ECO + puissances d'Équilibré, $way" $eco 60
            $gain = $raised.Watts - $first.Watts
            $works = $gain -ge [Math]::Max(5, 0.08 * $first.Watts)
            if ($works) { $raised = & $measure "ECO + puissances d'Équilibré, ventilateur stabilisé" $eco 120 }
            $steps += $raised
            Write-Host "  relu/demandé : $read"
            if ($works) { break }
        }
    }
    catch { $problem = $_.Exception.Message }
    finally {
        # D'abord remettre ECO comme avant, même après Ctrl+C.
        foreach ($w in $written) { try { & $pc.Set $w.Id $w.Value } catch { } }
        try { & $changeMode $balanced; & $changeMode $eco }
        catch { Write-Host 'Clique sur Équilibré puis sur ECO dans LenovoPowerSwitch : le retour à ECO n''a pas été confirmé.' }
        if ($written) { Write-Host 'Valeurs d''usine d''ECO remises.' }
    }

    if (-not $problem) {
        try {
            & $changeMode $balanced
            $steps += $reference = & $measure 'Équilibré, pour comparer' $balanced 75
        }
        catch { $problem = $_.Exception.Message }
        finally { try { & $changeMode $eco } catch { } }
    }

    if ($problem) { $verdict = "TEST INTERROMPU : $problem" }
    elseif ($first.Load -lt 50) { $verdict = 'PAS DE RÉPONSE : la carte graphique ne travaillait presque pas. Le jeu doit rester au premier plan.' }
    elseif ($works) {
        $loud = & $expected $custom $raised.Cpu $raised.Gpu
        $verdict = "OUI pour la puissance : en restant en ECO, la carte graphique passe de $($first.Watts) à $($raised.Watts) W ($way).`n"
        $verdict += if (-not $loud) { "Ventilateur : $($raised.Fan) tr/min, contre $($first.Fan) avant. Le PC ne donne pas la courbe du mode Perso pour comparer." }
        elseif ($raised.Fan -le $loud - 250) { "OUI pour le ventilateur : $($raised.Fan) tr/min, alors que Perso irait à $loud tr/min aux mêmes températures." }
        else { "NON pour le ventilateur : $($raised.Fan) tr/min, autant que Perso aux mêmes températures ($loud tr/min)." }
    }
    elseif ($reference.Watts - $first.Watts -lt [Math]::Max(5, 0.08 * $first.Watts)) {
        $verdict = "PAS DE RÉPONSE : même Équilibré ne consomme pas plus ici ($($first.Watts) W contre $($reference.Watts) W). Il faut une scène plus lourde, sans V-Sync ni limite de FPS."
    }
    else { $verdict = "NON : ECO ignore ces puissances, avec les deux façons d'écrire ($($first.Watts) W, contre $($reference.Watts) W en Équilibré)." }

    $table = $steps | ForEach-Object { "$($_.Etape) : $($_.Watts) W, $($_.Mhz) MHz, charge $($_.Load) %, CPU $($_.Cpu) °C, GPU $($_.Gpu) °C, ventilateur $($_.Fan) (courbe ECO $(& $expected $eco $_.Cpu $_.Gpu), Perso $(& $expected $custom $_.Cpu $_.Gpu))" }
    $lines = $curves | Where-Object { $_.Mode -in $eco, $custom } | ForEach-Object { "Courbe mode $($_.Mode) capteur $($_.Sensor) : $($_.Celsius -join ' ') °C -> $($_.Rpm -join ' ')" }
    $report = (@($verdict, '') + $table + "Relu/demandé : $read" + $lines) -join "`r`n"
    Write-Host "`n$report`n" -ForegroundColor Green
    try { $report | Set-Clipboard; Write-Host 'Ce résultat est déjà copié : colle-le dans la conversation.' } catch { }
    & $pc.Beep
}
