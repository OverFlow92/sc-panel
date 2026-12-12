# Desactive la telemetrie du jeu pour SC Panel : retire la variable d'environnement et coupe la lecture.
# Le panneau fonctionne alors exactement comme sans telemetrie (Game.log en secours).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$file = Join-Path (Join-Path $root 'perso') 'config.json'
[Environment]::SetEnvironmentVariable('GRPC_CLIENT_SERVER_ENABLED', $null, 'User')
if (Test-Path $file) {
    $config = [ordered]@{}
    $old = Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($p in $old.PSObject.Properties) { $config[$p.Name] = $p.Value }
    $config['telemetrie'] = 0
    [IO.File]::WriteAllText($file, ($config | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding $false))
}
Write-Host ''
Write-Host 'Telemetrie desactivee.' -ForegroundColor Yellow
Write-Host 'Quitte completement le launcher RSI puis relance-le, et relance SC Panel (Lancer.bat).'
