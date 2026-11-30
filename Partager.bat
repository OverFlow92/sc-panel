@echo off
rem Cree SC-Panel-vX.Y.Z.zip (a cote du dossier sc-panel), pret a partager sur n'importe quel PC.
rem - Le dossier perso (ton jeton, ton certificat, tes reglages) n'est jamais inclus.
rem - raccourcis-jeu.json (et raccourcis-jeu-PTU.json...) sont inclus, pour que les joueurs sans Node.js aient tout le panneau.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$src = (Resolve-Path '%~dp0').Path.TrimEnd('\');" ^
  "$version = if (Test-Path (Join-Path $src 'version.txt')) { (Get-Content (Join-Path $src 'version.txt') -Raw).Trim() } else { 'dev' };" ^
  "$data = Join-Path $src 'raccourcis-jeu.json';" ^
  "if (Get-Command node -ErrorAction SilentlyContinue) { Write-Host 'Mise a jour des raccourcis du jeu...'; & node (Join-Path $src 'outils\extraire-raccourcis.js') }" ^
  "if (-not (Test-Path $data)) { Write-Host 'ATTENTION : raccourcis-jeu.json absent, le panneau partage fonctionnera en mode degrade.' -ForegroundColor Yellow }" ^
  "$dst = Join-Path (Split-Path $src) ('SC-Panel-v' + $version + '.zip');" ^
  "$tmp = Join-Path $env:TEMP 'sc-panel-partage';" ^
  "Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue;" ^
  "$dir = New-Item -ItemType Directory (Join-Path $tmp 'sc-panel');" ^
  "Get-ChildItem $src -Force | Where-Object { $_.Name -notin 'perso', '.git', 'token.txt', 'cert.pfx' -and $_.Extension -ne '.zip' } | Copy-Item -Destination $dir -Recurse;" ^
  "Compress-Archive -Path $dir -DestinationPath $dst -Force;" ^
  "Remove-Item $tmp -Recurse -Force;" ^
  "Write-Host ('Archive creee : ' + $dst) -ForegroundColor Green;" ^
  "Write-Host 'Mise a jour chez un ami : decompresser par-dessus son dossier sc-panel ; son dossier perso est conserve.'"
pause
