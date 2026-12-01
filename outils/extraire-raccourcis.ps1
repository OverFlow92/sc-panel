# Relit tout de suite les raccourcis par defaut de Star Citizen dans Data.p4k (lecture seule).
# Le serveur le fait deja tout seul au lancement apres une mise a jour du jeu : cet outil sert a
# forcer la relecture, ou a preparer les fichiers avant Partager.bat. Rien a installer (pas de Node).
#   extraire-raccourcis.ps1                                 tous les canaux installes (LIVE, PTU...)
#   extraire-raccourcis.ps1 'D:\Jeux\StarCitizen\PTU'       un canal, ou le dossier StarCitizen
# LIVE -> raccourcis-jeu.json ; autre canal -> raccourcis-jeu-PTU.json (etc.).
# Fichier en ASCII pur (PowerShell 5.1 lit les scripts sans BOM en ANSI).
param([string[]]$Jeu)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$channels = 'LIVE', 'PTU', 'EPTU', 'HOTFIX', 'TECH-PREVIEW'

# Un dossier de canal (avec Data.p4k), ou le dossier StarCitizen qui les contient.
function Get-Channels([string]$p) {
    $p = $p.Trim().Replace('/', '\')
    if (-not $p) { return @() }
    if (Test-Path (Join-Path $p 'Data.p4k')) { return @($p) }
    return @($channels | ForEach-Object { Join-Path $p $_ } | Where-Object { Test-Path (Join-Path $_ 'Data.p4k') })
}

# Ordre : argument, perso\config.json ("jeu"), puis emplacements courants et dossiers notes par le lanceur RSI.
$dirs = @()
foreach ($p in @($Jeu)) { if ($p) { $dirs += Get-Channels $p } }
$configFile = Join-Path $root 'perso\config.json'
if ($dirs.Count -eq 0 -and -not $Jeu -and (Test-Path $configFile)) {
    try {
        $config = Get-Content $configFile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($p in @($config.jeu)) { if ($p) { $dirs += Get-Channels ([string]$p) } }
    } catch { Write-Host ('perso\config.json illisible : ' + $_.Exception.Message) -ForegroundColor Yellow }
}
if ($dirs.Count -eq 0 -and -not $Jeu) {
    $candidates = @()
    foreach ($drive in Get-PSDrive -PSProvider FileSystem) {
        foreach ($tail in 'Program Files\Roberts Space Industries\StarCitizen', 'Roberts Space Industries\StarCitizen', 'StarCitizen') {
            $candidates += Join-Path $drive.Root $tail
        }
    }
    $launcherLog = Join-Path $env:APPDATA 'rsilauncher\logs\log.log'
    if (Test-Path $launcherLog) {
        try {
            $text = Get-Content $launcherLog -Raw -ErrorAction Stop
            foreach ($m in [regex]::Matches($text, '([A-Za-z]:\\\\[^",]*?\\\\StarCitizen)\\\\(LIVE|PTU|EPTU|HOTFIX|TECH-PREVIEW)')) {
                $candidates += $m.Groups[1].Value.Replace('\\', '\')
            }
        } catch { }
    }
    foreach ($c in $candidates) { $dirs += Get-Channels $c }
}
$dirs = @($dirs | ForEach-Object { (Resolve-Path $_).Path } | Sort-Object -Unique)
if ($dirs.Count -eq 0) {
    Write-Host 'Data.p4k introuvable. Indique le dossier du jeu en argument (ex. D:\Jeux\StarCitizen\LIVE),' -ForegroundColor Yellow
    Write-Host 'ou dans perso\config.json : { "jeu": "D:/Jeux/StarCitizen" }' -ForegroundColor Yellow
    exit 1
}

# Meme code que le serveur (classe GameShortcuts de ScPanel.cs).
Add-Type -TypeDefinition (Get-Content (Join-Path $root 'ScPanel.cs') -Raw -Encoding UTF8)
$failed = 0
foreach ($dir in $dirs) {
    $channel = (Split-Path $dir -Leaf).ToUpperInvariant()
    try {
        $summary = [GameShortcuts]::Extract($root, $dir)
        Write-Host ('[' + $channel + '] ' + $summary) -ForegroundColor Green
        Write-Host ('  ecrit dans ' + [GameShortcuts]::Target($root, $dir))
    } catch {
        $inner = $_.Exception
        while ($inner.InnerException) { $inner = $inner.InnerException }
        Write-Host ('[' + $channel + '] ECHEC : ' + $inner.Message) -ForegroundColor Red
        $failed++
    }
}
if ($failed) { exit 1 }
