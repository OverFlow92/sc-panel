@echo off
rem Relit tout de suite les raccourcis par defaut de Star Citizen dans Data.p4k (lecture seule).
rem Le serveur le fait deja tout seul au lancement apres une mise a jour du jeu ; rien a installer.
rem Ajouter le dossier du jeu en argument s'il n'est pas trouve (ex. D:\Jeux\StarCitizen\LIVE).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0outils\extraire-raccourcis.ps1" %*
pause
