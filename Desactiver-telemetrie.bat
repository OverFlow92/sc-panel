@echo off
rem Desactive la telemetrie du jeu. Voir le README, section Telemetrie.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0outils\desactiver-telemetrie.ps1"
pause
