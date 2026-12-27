# Installe ou met à jour LenovoPowerSwitch :
#
#   irm https://github.com/BinaryRulez/LenovoPowerSwitch/releases/latest/download/install.ps1 | iex
#
# Windows demande une fois les droits administrateur, nécessaires pour changer le mode du PC.

& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $url = 'https://github.com/BinaryRulez/LenovoPowerSwitch/releases/latest/download/LenovoPowerSwitch.exe'
    $setup = Join-Path ([IO.Path]::GetTempPath()) ("LenovoPowerSwitch-{0}.exe" -f [Guid]::NewGuid().ToString('N'))
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $setup
    try {
        $process = Start-Process $setup '--install' -Verb RunAs -PassThru
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Echec de l'installation (code $($process.ExitCode))." }
    }
    finally { Remove-Item $setup -Force -ErrorAction SilentlyContinue }
    Write-Host "LenovoPowerSwitch est en place : icone L pres de l'horloge." -ForegroundColor Green
}
