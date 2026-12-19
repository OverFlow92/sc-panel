@echo off
rem Double-clic pour lancer le panneau. Ajouter -DryRun pour tester sans envoyer de touches.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0sc-panel.ps1" %*
rem Arret normal : la fenetre se ferme. En cas d'erreur, elle reste ouverte pour lire le message.
if not "%errorlevel%"=="0" pause
