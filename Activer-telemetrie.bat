@echo off
rem Active la telemetrie du jeu (lecture seule). Voir le README, section Telemetrie.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0outils\activer-telemetrie.ps1"
pause
