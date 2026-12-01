@echo off
rem Cree les archives de partage a cote du dossier sc-panel (voir outils\partager.ps1) :
rem - SC-Panel-vX.Y.Z.zip : pour les amis, raccourcis du jeu complets ;
rem - SC-Panel-vX.Y.Z-public.zip : pour une release publique, sans les textes du jeu.
rem Le dossier perso (ton jeton, ton certificat, tes reglages) n'est jamais inclus.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0outils\partager.ps1"
pause
