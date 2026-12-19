# Active la telemetrie du jeu pour SC Panel (lecture seule, facultative).
# 1. Variable d'environnement utilisateur GRPC_CLIENT_SERVER_ENABLED=true : le jeu ouvre alors
#    une API locale (127.0.0.1:2942) que le panneau lit sans rien envoyer au jeu.
# 2. "telemetrie": 2942 dans perso\config.json : le panneau va lire cette API.
# Rien n'est installe. Pour revenir en arriere : Desactiver-telemetrie.bat.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$perso = Join-Path $root 'perso'
$file = Join-Path $perso 'config.json'
[Environment]::SetEnvironmentVariable('GRPC_CLIENT_SERVER_ENABLED', 'true', 'User')
if (-not (Test-Path $perso)) { New-Item -ItemType Directory $perso | Out-Null }
$config = [ordered]@{}
if (Test-Path $file) {
    $old = Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($p in $old.PSObject.Properties) { $config[$p.Name] = $p.Value }
}
$config['telemetrie'] = 2942
$json = ($config | ConvertTo-Json -Depth 10)
[IO.File]::WriteAllText($file, $json, (New-Object Text.UTF8Encoding $false))
Write-Host ''
Write-Host 'Telemetrie activee.' -ForegroundColor Green
Write-Host 'Pour que le jeu la prenne en compte :'
Write-Host '  1. quitte COMPLETEMENT le launcher RSI (icone pres de l''horloge > Quitter),'
Write-Host '  2. relance le launcher puis le jeu,'
Write-Host '  3. relance SC Panel (Lancer.bat).'
Write-Host ''
Write-Host 'Star Citizen 5.0 et suivants, dans les options du jeu (Comms, FOIP, VR & Head Tracking) :'
Write-Host '  - Game Telemetry et Game Telemetry Actions sur Oui ;'
Write-Host '  - copie Game Telemetry Passphrase dans le panneau : menu Options > Mot de passe de telemetrie.'
