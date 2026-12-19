@echo off
rem Enregistre le mot de passe de telemetrie du jeu (5.0 et suivants). Voir le README, section Telemetrie.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0outils\motdepasse-telemetrie.ps1"
pause
