# Enregistre le mot de passe de telemetrie du jeu (Star Citizen 5.0 et suivants).
# Le jeu l'affiche dans ses options (Game, "Telemetry Passphrase"). Le panneau en a besoin pour
# lire la telemetrie. Il est garde dans perso\telemetrie.key, chiffre pour ton compte Windows
# (DPAPI) : illisible sur un autre PC. Il n'est jamais affiche ni partage.
$ErrorActionPreference = 'Stop'
$perso = Join-Path (Split-Path -Parent $PSScriptRoot) 'perso'
$file = Join-Path $perso 'telemetrie.key'
Write-Host ''
Write-Host 'Mot de passe de telemetrie du jeu (options du jeu > "Telemetry Passphrase").'
Write-Host '  - Copie-le, puis appuie juste sur Entree : il est pris dans le presse-papiers.'
Write-Host '  - Ou tape-le ici (il reste masque), puis Entree.'
Write-Host ''
$secure = Read-Host 'Mot de passe' -AsSecureString
$plain = (New-Object System.Net.NetworkCredential('', $secure)).Password
$plain = ($plain -replace '[\x00-\x1F\x7F]', '').Trim()
if (-not $plain) { $plain = ([string](Get-Clipboard -Raw)).Trim() }
if (-not $plain -or $plain.Length -gt 1000 -or $plain -notmatch '^[\x20-\x7E]+$') {
    Write-Host 'Rien d''enregistre : le texte est vide ou ne ressemble pas a un mot de passe.' -ForegroundColor Yellow
    exit 1
}
if (-not (Test-Path $perso)) { New-Item -ItemType Directory $perso | Out-Null }
$enc = ConvertTo-SecureString $plain -AsPlainText -Force | ConvertFrom-SecureString
[IO.File]::WriteAllText($file, $enc)
Write-Host ("Enregistre ({0} caracteres). Pris en compte tout seul en quelques secondes." -f $plain.Length) -ForegroundColor Green
Write-Host 'Si tu regeneres le mot de passe dans le jeu, relance ce script.'
