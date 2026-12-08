# Cree les archives de partage de SC Panel, a cote du dossier sc-panel :
#   SC-Panel-vX.Y.Z.zip          pour les amis : raccourcis du jeu complets (libelles francais compris)
#   SC-Panel-vX.Y.Z-public.zip   pour une diffusion publique (release GitHub) : raccourcis sans les
#                                textes de CIG (libelles, noms de categories). Touches et types d'appui
#                                restent : le panneau marche pareil, seul le catalogue montre des noms techniques.
# Le dossier perso (jeton, certificat, reglages) n'est jamais inclus.
$ErrorActionPreference = 'Stop'
$src = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path.TrimEnd('\')
$versionFile = Join-Path $src 'version.txt'
$version = if (Test-Path $versionFile) { (Get-Content $versionFile -Raw).Trim() } else { 'dev' }

# Raccourcis relus dans le jeu installe sur ce PC (sans Node), pour que les deux archives soient a jour.
Write-Host 'Mise a jour des raccourcis du jeu...'
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $src 'outils\extraire-raccourcis.ps1')
$shortcuts = @(Get-ChildItem $src -Filter 'raccourcis-jeu*.json')
if ($shortcuts.Count -eq 0) {
    Write-Host 'ATTENTION : aucun raccourcis-jeu.json, le panneau partage fonctionnera en mode degrade.' -ForegroundColor Yellow
}

function New-Archive([string]$name, [bool]$public) {
    $dst = Join-Path (Split-Path $src) $name
    $tmp = Join-Path $env:TEMP ('sc-panel-partage-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    $dir = New-Item -ItemType Directory (Join-Path $tmp 'sc-panel')
    Get-ChildItem $src -Force |
        Where-Object { $_.Name -notin 'perso', '.git', 'token.txt', 'cert.pfx', '__pycache__', 'presentation', 'docs' -and $_.Extension -notin '.zip', '.tmp' } |
        Copy-Item -Destination $dir -Recurse
    if ($public) {
        foreach ($f in Get-ChildItem $dir -Filter 'raccourcis-jeu*.json') {
            $data = Get-Content $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($p in $data.actions.PSObject.Properties) {
                $a = $p.Value
                $a.PSObject.Properties.Remove('label')
                $a.PSObject.Properties.Remove('group')
            }
            $data | Add-Member -NotePropertyName 'public' -NotePropertyValue $true -Force
            $json = $data | ConvertTo-Json -Depth 6 -Compress
            [System.IO.File]::WriteAllText($f.FullName, $json, (New-Object System.Text.UTF8Encoding($false)))
        }
    }
    # Pas de Compress-Archive ni de ZipFile.CreateFromDirectory : sous Windows PowerShell 5.1, ils
    # ecrivent des chemins avec \ , que Linux decompresse mal. On ecrit chaque entree avec des / (norme ZIP).
    Add-Type -AssemblyName System.IO.Compression
    if (Test-Path $dst) { Remove-Item $dst -Force }
    $zipStream = [System.IO.File]::Open($dst, [System.IO.FileMode]::CreateNew)
    $zip = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $base = (Resolve-Path $tmp).Path.TrimEnd('\') + '\'
        foreach ($file in Get-ChildItem $tmp -Recurse -File -Force) {
            $name = $file.FullName.Substring($base.Length).Replace('\', '/')
            $entry = $zip.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $file.LastWriteTime
            $out = $entry.Open()
            $in = [System.IO.File]::OpenRead($file.FullName)
            try { $in.CopyTo($out) } finally { $in.Dispose(); $out.Dispose() }
        }
    } finally { $zip.Dispose(); $zipStream.Dispose() }
    Remove-Item $tmp -Recurse -Force
    Write-Host ('Archive creee : ' + $dst) -ForegroundColor Green
}

New-Archive ('SC-Panel-v' + $version + '.zip') $false
New-Archive ('SC-Panel-v' + $version + '-public.zip') $true
Write-Host ''
Write-Host ('Pour les amis : SC-Panel-v' + $version + '.zip (complet).')
Write-Host 'Pour une release publique : la version -public (sans les textes du jeu).'
Write-Host 'Mise a jour chez un ami : decompresser par-dessus son dossier sc-panel ; son dossier perso est conserve.'
