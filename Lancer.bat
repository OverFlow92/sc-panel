@echo off
rem Double-clic pour lancer le panneau. Ajouter -DryRun pour tester sans envoyer de touches.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0sc-panel.ps1" %*
pause
