@echo off
rem Relit les raccourcis par defaut de Star Citizen dans Data.p4k (lecture seule).
rem A relancer apres une mise a jour du jeu. Ajouter le dossier LIVE en argument s'il n'est pas trouve.
where node >nul 2>nul
if errorlevel 1 (
  echo Node.js est necessaire : https://nodejs.org
  pause
  exit /b 1
)
node "%~dp0outils\extraire-raccourcis.js" %*
pause
