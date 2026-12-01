# Contribuer à SC Panel

Merci de vouloir améliorer le panneau. Toute proposition est la bienvenue : correction, nouveau bouton, onglet, traduction, idée.

## Comment proposer une modification

1. Décris ce que tu veux changer et pourquoi : un ticket (« issue ») sur le dépôt, ou un message à l'auteur.
2. Envoie ta modification : une « pull request » sur le dépôt, ou les fichiers modifiés si vous partagez autrement.
3. **Chaque modification est relue par l'auteur avant d'être intégrée.** Il peut demander des ajustements, ou la refuser si elle ne va pas dans le sens du projet.
4. Une fois intégrée, ta contribution est créditée dans [CONTRIBUTORS.md](CONTRIBUTORS.md), avec une ligne qui décrit ton apport.

## Ce que tu acceptes en contribuant

En envoyant une contribution, tu confirmes que :

- tu en es l'auteur, ou tu as le droit de la partager ;
- tu acceptes qu'elle soit diffusée avec le projet sous sa licence ([LICENSE.md](LICENSE.md), PolyForm Noncommercial 1.0.0) ;
- tu accordes à l'auteur du projet le droit de l'utiliser, la modifier et la diffuser sous d'autres conditions, y compris commerciales. Tu restes crédité, et ce droit ne retire rien de ce que tu peux faire toi-même avec ton propre code.

Ce dernier point permet à l'auteur d'accorder une licence commerciale avec contrepartie sans devoir recontacter chaque contributeur.

## Règles du projet

- **Rien qui bloque les commandes d'armes**, même en zone d'armistice : les zones de sécurité ne sont pas fiables, il faut toujours pouvoir se défendre.
- **Pas de molette de souris** dans les boutons.
- Aucune lecture de la mémoire du jeu ni injection de code : le panneau lit seulement les fichiers que le jeu écrit (Game.log, réglages de touches) et simule le clavier.
- Ne pas inclure de contenu appartenant à CIG (logos, images, textes du jeu) dans le dépôt. `raccourcis-jeu.json` se génère chez chacun : le serveur le lit dans le `Data.p4k` du joueur (classe `GameShortcuts` de `ScPanel.cs`, et son équivalent dans `sc-panel-linux.py` ; les deux doivent produire le même fichier).
- Tester en mode simulation (`Lancer.bat -DryRun`) avant de proposer une modification.
