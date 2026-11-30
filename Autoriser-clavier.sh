#!/bin/sh
# SC Panel sous Linux : autorise ton compte a utiliser le clavier virtuel /dev/uinput.
# A lancer une seule fois :  sh Autoriser-clavier.sh   (demande ton mot de passe sudo)
# Ce que ca fait, et rien d'autre :
#   1. charge le module uinput maintenant et a chaque demarrage ;
#   2. donne au groupe "input" le droit d'ecrire dans /dev/uinput (regle udev) ;
#   3. ajoute ton compte au groupe "input".
# Pour annuler : supprime /etc/udev/rules.d/60-sc-panel-uinput.rules et /etc/modules-load.d/sc-panel-uinput.conf.
set -e
USER_NAME="$(id -un)"
echo "Autorisation de /dev/uinput pour $USER_NAME (mot de passe sudo demande)..."
sudo modprobe uinput
echo uinput | sudo tee /etc/modules-load.d/sc-panel-uinput.conf >/dev/null
echo 'KERNEL=="uinput", SUBSYSTEM=="misc", MODE="0660", GROUP="input", OPTIONS+="static_node=uinput"' \
  | sudo tee /etc/udev/rules.d/60-sc-panel-uinput.rules >/dev/null
getent group input >/dev/null || sudo groupadd input
sudo usermod -aG input "$USER_NAME"
sudo udevadm control --reload-rules
sudo udevadm trigger --name-match=uinput || true
echo
echo "C'est fait. Ferme ta session et reconnecte-toi (ou redemarre), puis lance :  sh Lancer.sh"
