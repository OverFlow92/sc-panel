@echo off
rem Cree SC-Panel.zip (a cote du dossier sc-panel) pour le donner a un ami.
rem Ton jeton (token.txt) et ton certificat (cert.pfx) ne sont pas inclus : ils seront recrees chez lui.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$src = (Resolve-Path '%~dp0').Path.TrimEnd('\');" ^
  "$dst = Join-Path (Split-Path $src) 'SC-Panel.zip';" ^
  "$tmp = Join-Path $env:TEMP 'sc-panel-partage';" ^
  "Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue;" ^
  "$dir = New-Item -ItemType Directory (Join-Path $tmp 'sc-panel');" ^
  "Get-ChildItem $src | Where-Object { $_.Name -notin 'token.txt', 'cert.pfx' } | Copy-Item -Destination $dir -Recurse;" ^
  "Compress-Archive -Path $dir -DestinationPath $dst -Force;" ^
  "Remove-Item $tmp -Recurse -Force;" ^
  "Write-Host ('Archive creee : ' + $dst)"
pause
