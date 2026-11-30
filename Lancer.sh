#!/bin/sh
# SC Panel sous Linux : lance le serveur (equivalent de Lancer.bat).
#   sh Lancer.sh             envoie vraiment les touches au jeu
#   sh Lancer.sh --dry-run   simulation, sans toucher au jeu
cd "$(dirname "$0")" || exit 1
if ! command -v python3 >/dev/null 2>&1; then
  echo "Python 3 est necessaire (deja installe sur presque toutes les distributions)."
  echo "  Debian/Ubuntu : sudo apt install python3     Fedora : sudo dnf install python3     Arch : sudo pacman -S python"
  exit 1
fi
exec python3 sc-panel-linux.py "$@"
