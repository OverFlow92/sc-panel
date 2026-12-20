<p align="center"><img src="docs/images/logo-sc-panel.svg" alt="SC Panel" width="96"></p>

# SC Panel : un panneau tactile maison pour Star Citizen

Ta tablette ou ton téléphone devient un panneau de boutons. Chaque bouton envoie une touche au PC, comme si tu l'avais tapée au clavier, ou demande directement l'action au jeu (Star Citizen 5.0 et suivants).

Rien à installer : le serveur tourne avec PowerShell, déjà présent sur Windows, ou avec Python 3 sous Linux (voir « Sous Linux »). La tablette n'a besoin que d'un navigateur. Le panneau suit le LIVE comme le PTU.

**[Télécharger la dernière version](../../releases/latest)** · version 1.8.4 · Windows et Linux · licence non commerciale

<p align="center">
  <img src="docs/images/tablette-vol-drake.jpg" alt="Onglet Vol sur tablette" width="49%">
  <img src="docs/images/tablette-quantique-crusader.jpg" alt="Onglet Télémétrie pendant un voyage quantique" width="49%">
</p>
<p align="center">
  <img src="docs/images/mobile-contrat-origin.jpg" alt="Contrat suivi et performances sur téléphone" width="24%">
  <img src="docs/images/mobile-emotes-greys.jpg" alt="Onglet Emotes sur téléphone" width="24%">
  <img src="docs/images/tablette-modes-rsi.jpg" alt="Onglet Modes sur tablette" width="49%">
</p>

En bref :

- **Plus d'une centaine de boutons sans touche à assigner** : avec la 5.0, train, portes, modes, saut quantique, assistances de vol, emotes… passent directement par le jeu (voir [Télémétrie du jeu](#télémétrie-du-jeu-facultative)).
- **L'état réel du vaisseau** : voyants calés sur le jeu, cockpit, voyage quantique, contrat suivi et performances.
- **Tes touches, pas les nôtres** : le panneau lit les raccourcis officiels du jeu et tes réglages perso. Chaque bouton envoie exactement la touche, le clic ou la molette que tu as dans le jeu.
- **Touches manquantes ajoutées sans rien casser** : une action sans touche reçoit une combinaison Alt ou Alt Gr libre ; tes touches existantes ne sont jamais modifiées (voir « Écrire les raccourcis dans le jeu »).
- **LIVE et PTU** : en version 5 et plus, le jeu ignore `actionmaps.xml` au démarrage ; le panneau passe alors par un profil chargé en jeu (`pp_rebindkeys`), sans redémarrer.
- **Adapté au vaisseau** : onglets Minage et Recyclage automatiques, couleur du fabricant, curseur molette pour la puissance du laser.

## Démarrage

1. Double-clique sur `Lancer.bat`.
   - La première fois, Windows demande d'autoriser PowerShell dans le pare-feu : coche **Réseaux privés**.
2. La console affiche une adresse du type `http://192.168.1.20:8765/?t=1a2b3c4d`. Ouvre-la sur la tablette, qui doit être sur le même Wi-Fi.
3. Lance Star Citizen et garde la fenêtre du jeu au premier plan. Les touches partent vers la fenêtre active.

Pour tester sans risque, lance le serveur en mode simulation : il affiche les touches au lieu de les envoyer.

```bash
Lancer.bat -DryRun
```

Conseils pour la tablette :

- Ajoute la page à l'écran d'accueil (menu Partager → « Sur l'écran d'accueil ») pour l'avoir en plein écran.
- Le bouton **☀** garde l'écran allumé tant que la page est ouverte : bleu quand le maintien est actif, orange quand il n'a pas pu démarrer. Le navigateur ne l'autorise qu'en HTTPS. Le serveur ouvre donc une seconde adresse sur le port suivant (`https://192.168.1.20:8766`) :
  1. En HTTP, touche **☀** : la page bascule sur l'adresse HTTPS.
  2. Le navigateur affiche un avertissement, car le certificat est créé par le panneau lui-même (`perso/cert.pfx`). Choisis **Paramètres avancés**, puis **Continuer**. Il peut le redemander de temps en temps.
  3. Mets cette adresse en favori.

  Si l'écran s'éteint quand même, allonge le délai de mise en veille dans les réglages de l'appareil.

### Installer le panneau comme une appli (facultatif)

Une fois installé, le panneau s'ouvre en plein écran depuis une icône, sans barre d'adresse ni avertissement de certificat. Dans le panneau : **⚙ → Installer l'appli sur cet appareil…**, qui donne le pas-à-pas pour Android, iPhone/iPad et PC.

- Au lancement, le serveur crée une **autorité** propre à ton PC (`perso/autorite.cer`). Tu l'installes une fois sur chaque appareil, qui fait alors confiance au panneau. Elle signe le certificat HTTPS du panneau, refait tout seul quand l'IP du PC change ou avant son expiration : rien à refaire sur la tablette.
- Compare l'empreinte affichée par la page d'installation avec la ligne **AUTORITÉ** de la fenêtre du PC.
- **Sécurité** : l'autorité est limitée aux adresses du réseau local (192.168.x, 10.x, 172.16-31.x, Tailscale 100.64-127.x). Elle ne peut garantir aucun site internet, même si sa clé était volée. Sa clé (`perso/autorite.key`) est chiffrée pour ton compte Windows et n'est jamais partagée. Tu peux retirer l'autorité de l'appareil quand tu veux.
- Après avoir installé l'autorité sur Android, **ferme complètement Chrome** puis rouvre-le : sinon il garde l'ancien certificat en mémoire et refuse d'installer l'appli.
- Si le PC est éteint, l'appli affiche « Le PC ne répond pas » avec un bouton Réessayer.
- Serveur Windows seulement pour l'instant.

## PTU, EPTU et autres canaux du jeu

Le panneau trouve tout seul les canaux installés (LIVE, PTU, EPTU, HOTFIX, TECH-PREVIEW), sur tous les disques et dans les dossiers notés par le lanceur RSI. Il suit le `Game.log` écrit le plus récemment : lance le PTU, le panneau bascule dessus en quelques secondes et se recharge, avec les raccourcis et les réglages perso du PTU. Hors LIVE, le bandeau affiche le canal et sa version (ex. `PTU 5.0.2`).

Le serveur lit les raccourcis par défaut de chaque canal dans son `Data.p4k` : `raccourcis-jeu.json` pour le LIVE, `raccourcis-jeu-PTU.json` pour le PTU, etc. Il le fait tout seul au lancement, en arrière-plan, quand le fichier manque ou que le jeu a été mis à jour depuis ; la console affiche alors « raccourcis PTU a jour ». La lecture prend environ une seconde par canal et ne modifie pas le jeu.

## Sous Linux

Pour Star Citizen lancé via Wine, Proton, Lutris ou LUG Helper. Il faut seulement Python 3, déjà présent sur presque toutes les distributions.

1. `sh Lancer.sh`, puis ouvre l'adresse affichée sur la tablette, comme sous Windows. Le panneau envoie les touches par un clavier virtuel (`/dev/uinput`), vu comme un vrai clavier sous X11 comme sous Wayland. Sur la plupart des distributions récentes (Ubuntu, Fedora...), une session ouverte sur le PC y a déjà droit.
2. Seulement si la console affiche « Impossible d'ouvrir /dev/uinput » : `sh Autoriser-clavier.sh` une fois (demande le mot de passe sudo), puis ferme ta session et reconnecte-toi. Ce script donne à ton compte le droit d'utiliser le clavier virtuel, rien d'autre.

Le jeu est cherché dans les préfixes Wine courants (`~/Games/star-citizen`, `~/.wine`, Steam/Proton, Lutris). Sinon : `sh Lancer.sh --game-log "/chemin/vers/StarCitizen/LIVE/Game.log"`. Simulation sans toucher au jeu : `sh Lancer.sh --dry-run`. L'adresse HTTPS (écran toujours allumé) demande `openssl`, presque toujours installé.

Même panneau, même dossier `perso`, mêmes fonctions que sous Windows (canaux, journal, écriture des raccourcis, relecture des raccourcis par défaut dans `Data.p4k`). Avec Python 3.14 ou plus récent, cette relecture prend une seconde ; avant 3.14, Python n'a pas de décompresseur zstd et le panneau utilise le sien, plus lent (quelques secondes par canal, en arrière-plan, seulement après une mise à jour du jeu). En cas d'échec, la console l'indique et le panneau garde les fichiers fournis par l'archive.

## Sur téléphone

Sur un téléphone, et sur tout écran couché (tablette, PC), le panneau passe tout seul en **console** : onglets à gauche, boutons en colonnes qui remplissent l'écran. Le texte grandit avec l'écran. Sur un grand écran de PC, les infos du jeu restent affichées en haut, et chaque bouton montre aussi sa touche. Une tablette ou un PC debout garde la disposition classique. Un téléphone debout garde la console : les onglets passent dans une barre en bas (à faire glisser), et les colonnes se rangent en grille deux par deux.

Si la détection se trompe, ajoute `&vue=console` ou `&vue=tablette` à l'adresse. Le choix est mémorisé, et `&vue=auto` revient à la détection automatique.

- Touche la ligne d'état (« Armistice · UEE ») pour afficher le lieu et la dernière notification.
- Le bouton **⛶** passe en plein écran, ce qui libère la hauteur prise par la barre du navigateur.
- **Vol** : un tableau de bord en quatre colonnes, dans l'ordre d'un vol. Systèmes, Pilotage, Navigation et Écrans, puis Atterrissage, avec au plus quatre rangées par colonne.
- **Énergie** : une colonne par système, avec max, +, − et min dans le même ordre.
- **MFD** : un pavé 3×3 de navigation, comme celui de la caméra.
- **Emotes** : les catégories à gauche (en haut sur un téléphone debout), leurs emotes à droite.
- **Caméra** : le sélecteur **Charger / Sauver / Optique** change le pavé de gauche. L'onglet s'ouvre sur Optique, et y revient après chaque sauvegarde pour éviter d'écraser une vue par erreur. Pour changer ce pavé par défaut, modifie `DEFAULT_PANEL` dans `panel.html` (`'load'`, `'save'` ou `'optics'`).
- Quand une page défile (Perso par exemple), pose le doigt entre les boutons : un doigt posé sur un bouton envoie sa touche.

## Fonctionnement des boutons

- **Normal** : la touche est enfoncée tant que ton doigt reste sur le bouton. Un tap donne un appui court, un appui long donne un maintien (postcombustion, quantique, etc.).
- **`toggle`** : envoie la même chose qu'un bouton normal, mais allume ou éteint un voyant sur la tablette. Le jeu ne renvoie aucune information, donc le voyant peut se désynchroniser. Le bouton **↺** les éteint tous.
- **`confirm`** : il faut deux taps en moins de 3 s (éjection, autodestruction). Le bouton clignote en rouge entre les deux.
- **`tap`** : envoie toujours un appui court, même si tu laisses le doigt dessus. Beaucoup d'actions du jeu (train, VTOL, découplé…) ignorent une touche maintenue plus de 0,25 s.
- **`"tap": true`** sur un bouton `toggle` : même appui court, en gardant le voyant.
- **`long`** : un simple tap maintient la touche pendant `ms` millisecondes. C'est ce qu'utilisent les actions « (maintenir) » du jeu.
- **`double`** : envoie une double frappe (Poussée min / max).

Sécurités intégrées :

- Si la tablette se met en veille ou perd le Wi-Fi, le PC relâche toutes les touches au bout de 3 s.
- Le bouton **Relâcher** fait la même chose tout de suite.

## Bandeau d'infos (lu dans le `Game.log`)

Sous les onglets, la tablette affiche ce que le jeu écrit dans son journal :

- **Armistice / Hors armistice** et **Espace surveillé / Hors surveillance**, d'après les notifications du HUD.
- **Juridiction** actuelle (microTech, Rough & Ready, UEE, Hors juridiction…).
- **Lieu** : le dernier lieu connu, relevé quand tu ouvres un inventaire (station, ville). Le jeu ne l'écrit pas à chaque déplacement, d'où le « il y a X min ».
- La **dernière notification** du HUD : nouvel objectif, mission terminée, calibration quantique…

- **À bord** : le vaisseau où tu te trouves et son propriétaire. Quand tu montes à bord, le jeu te fait rejoindre le canal de comms du vaisseau, et il te le fait quitter à la descente.

C'est purement informatif : aucun bouton n'est bloqué, même en zone d'armistice.

### Onglet automatique

Quand tu montes à bord d'un vaisseau, la tablette passe sur l'onglet **Vol**. Quand tu en descends, elle passe sur **Emotes**. Ça ne se produit qu'au moment où tu montes ou descends : entre-temps, tu peux choisir un onglet à la main sans qu'il soit écrasé. Le bouton **Auto** en haut active ou coupe cette fonction.

Pour choisir d'autres onglets, modifie la ligne `"auto"` de `layout.json` : `{ "onBoard": "Vol", "offBoard": "Emotes" }`.

Le jeu n'écrit rien quand tu t'assois dans un siège, seulement quand tu quittes le siège pilote. L'onglet ne peut donc pas suivre tes allers-retours entre le siège et la soute. Avec la [télémétrie](#télémétrie-du-jeu-facultative) activée, l'onglet suit au contraire le siège pilote en temps réel, et le journal ne sert plus que de secours.

Le journal est trouvé automatiquement s'il est dans un emplacement d'installation habituel ou dans un dossier noté par le lanceur RSI, pour chaque canal installé (voir « PTU, EPTU et autres canaux du jeu »). Sinon, indique son chemin :

```bash
Lancer.bat -GameLog "D:\Jeux\Roberts Space Industries\StarCitizen\LIVE\Game.log"
```

Les textes reconnus sont ceux du jeu en français. Les noms de stations connus sont traduits (Port Tressler, CRU-L1 Ambitious Dream…). Les autres s'affichent sous une forme approchée, avec le code brut au survol. Tu peux compléter la liste `STATIONS` au début du script de `panel.html`.

## Télémétrie du jeu (facultative)

Star Citizen (depuis la version 4.10) peut ouvrir sur ton PC une petite interface locale qui décrit l'état de ton vaisseau et de ton personnage : alimentation, moteurs, boucliers, armes, train, vitesse, altitude, carburant, santé… SC Panel sait la lire avec son serveur Windows (`Lancer.bat`), sans rien installer de plus. **Elle est désactivée par défaut.** Sans elle, le panneau marche exactement comme avant, avec le `Game.log`.

Ce qu'elle ajoute :

- **Boutons éclairés selon l'état réel** du vaisseau (alimentation, moteurs, boucliers, armes, découplé, train, DAV, ailes, phares), même si tu les changes au clavier ou au joystick.
- **Alarmes** dans un bandeau rouge visible sur tous les onglets : système coupé, voyant majeur, boost critique, hydrogène ou carburant quantique bas, santé, oxygène, soif ou faim basses.
- Onglet **Télémétrie** (tableau de bord, et données brutes) et onglet **Voyants** (panneau d'annonciateurs façon MFD, avec compas, vitesse, altitudes, vitesse verticale, G et jauges). Les deux s'ajoutent depuis le menu des onglets facultatifs.
- **Onglet automatique** plus précis : il suit le siège pilote en direct.

### Activer

1. Double-clique sur **`Activer-telemetrie.bat`**. Il pose la variable d'environnement `GRPC_CLIENT_SERVER_ENABLED=true` pour ton compte Windows, et ajoute `"telemetrie": 2942` dans `perso/config.json`. La variable reste nécessaire avec Star Citizen 5.0 (vérifié en décembre 2026), même si la documentation de CIG ne cite que l'option du jeu.
2. **Quitte complètement le launcher RSI** : clic droit sur son icône près de l'horloge, puis Quitter. Fermer la fenêtre ne suffit pas, car le launcher ne relit pas les variables d'environnement tant qu'il tourne.
3. Relance le launcher, puis le jeu, puis SC Panel (`Lancer.bat`).
4. **Depuis Star Citizen 5.0**, règle aussi les options du jeu, rubrique « Comms, FOIP, VR & Head Tracking ». Leurs noms s'affichent parfois sous la forme entre parenthèses :
   - **Game Telemetry** (`@pause_OptionsGameTelemetryEnabled`) : Oui ;
   - **Game Telemetry Actions** (`@pause_OptionsGameTelemetryTriggerActions`) : Oui, pour les boutons « direct » et l'onglet Modes ;
   - **Game Telemetry Debug Info** (`@pause_OptionsGameTelemetryDebugInfo`) : Oui, pour le cadre Performances (facultatif) ;
   - **Local Services Access** (`@pause_OptionsLocalServicesAccess`) : laisse « Local Only ».
5. **Le jeu demande un mot de passe** : il est juste en dessous, **Game Telemetry Passphrase** (`@pause_OptionsGameTelemetryPassphrase`). Saisis-le dans le panneau : **⚙ → Mot de passe de télémétrie…**. Il est pris en compte tout de suite, sans relancer, et le panneau te dit si le jeu l'accepte. **Si tu le régénères dans le jeu, saisis le nouveau au même endroit.** Il est gardé sur ton PC dans `perso/telemetrie.key`, chiffré pour ton compte Windows, et n'est jamais réaffiché. On peut aussi l'enregistrer depuis le PC avec `Mot-de-passe-telemetrie.bat`.

L'onglet **Télémétrie** indique « en direct » quand tout marche, et « refusée par le jeu » si le mot de passe manque ou est faux. **`Desactiver-telemetrie.bat`** fait l'inverse : il retire la variable et coupe la lecture. Là aussi, quitte complètement le launcher puis relance-le.

### Ce que fait SC Panel, et ce qu'il ne fait pas

- **Tout reste sur ton PC.** Le panneau lit l'état que le jeu publie sur `127.0.0.1:2942`.
- **Boutons « direct » (5.0 et suivants).** Si l'option « Game Telemetry Actions » du jeu est sur Oui, le jeu donne la liste des actions qu'il accepte de déclencher sans touche. Les boutons concernés affichent « direct » : plus besoin de leur assigner une touche. Un appui = une action, sans répétition ni enchaînement.
- **Les autres boutons restent au clavier** : le jeu n'accepte pas tout (MFD, carte, contre-mesures, postcombustion, frein…). Pour tout garder au clavier : **⚙ → Envoi des actions → Clavier**, ou l'option du jeu sur Non.
- Depuis la 5.0, le jeu publie aussi les boucliers, la coque, les portes, le mode NAV / SCM, le mode actif (combat, scan, minage, quantique…) et le **voyage quantique** : destination, distance et temps restant s'affichent dans l'onglet Télémétrie et dans le bandeau. Le même onglet montre le **contrat suivi** et les **performances** (images/s, carte graphique, mémoire vidéo, ping, serveur), si « Game Telemetry Debug Info » est sur Oui dans les options du jeu. Le lieu, la juridiction et l'armistice viennent aussi du jeu. Il ne publie toujours pas l'énergie attribuée à chaque module.
- La télémétrie dépend du jeu : un patch peut la retirer ou la changer. Elle était par exemple absente d'un build PTU 5.0 de décembre 2026. Le panneau retombe alors simplement sur le `Game.log`.

> **Avertissement.** Depuis la 5.0, cette interface se règle dans les options du jeu, et Cloud Imperium Games la documente : [Telemetry API](https://developers.robertsspaceindustries.com/sc/sdk/5.0.0/telemetry/). Elle peut changer à chaque version du jeu. CIG demande de ne pas automatiser le jeu ni chercher un avantage injuste : SC Panel n'envoie une action que lorsque tu touches un bouton, et respecte les refus du jeu. Il ne modifie ni le jeu ni ses fichiers pour s'en servir. Tu l'actives **à tes propres risques**, et tu peux la désactiver à tout moment avec `Desactiver-telemetrie.bat`.

Les noms et numéros des champs viennent du jeu lui-même ; SC Panel n'en garde que ce qu'il faut pour lire l'état, et n'embarque aucun fichier tiers. Merci à **SpartanWolf723**, qui a documenté le schéma de cette interface (d'après les travaux de **Mallachi** et de **ShipBit**). **La fonction télémétrie sera retirée si CIG le demande.**

## Onglet Caméra

Tous les boutons envoient F4 + la touche du jeu. F4 et Z activent les commandes de caméra tant qu'ils sont maintenus : le serveur enfonce donc F4 avant l'autre touche et le relâche après.

- **Déplacer** et **Optique** : 150 ms avant, 100 ms après (`LayerLeadMs` et `LayerTailMs` dans `ScPanel.cs`, relance le serveur après les avoir changés).
- **Charger**, **Sauvegarder**, **Supprimer** et **Réinitialiser** : ces appuis brefs ont besoin de plus de marge, réglée par `"layerPress": { "lead": 500, "tail": 200 }` en haut de `layout.json`. Recharger la page suffit.

- **Impr. écran** : envoie la touche seule, sans F4.
- **Charger une vue** : appui de 150 ms sur le pavé numérique (`ms` dans `layout.json`).
- **Sauvegarder une vue** : même touche, maintenue 1,5 s (réglable avec `ms` dans `layout.json`).
- **Déplacer** et **Optique** : la caméra bouge tant que ton doigt reste sur le bouton.
- **Modificateurs** : garde le doigt sur F4 ou Z et bouge la souris. Un appui bref sur F4 change de vue, comme au clavier.

## Modifier le panneau : `layout.json`

```json
{ "label": "Train", "keys": "n", "mode": "toggle" }
{ "label": "Demande atterrissage", "keys": "lalt+n" }
{ "label": "Éjection", "keys": "ralt+y", "color": "danger", "confirm": true }
{ "label": "Quantique", "keys": "b", "mode": "long", "ms": 1500 }
```

- `color` : `accent` (bleu), `warn` (orange) ou `danger` (rouge).
- Disposition sur téléphone, réglée par groupe : `"column": 3` place le groupe dans la 3e colonne, et plusieurs groupes peuvent partager une colonne. `"grid": 2` range ses boutons sur deux colonnes. Sur un bouton, `"wide": true` le fait occuper toute la largeur du groupe, et `"big": true` agrandit son texte. Dans un groupe sur deux colonnes, le texte des boutons est un peu plus petit. Sans `column`, la page garde une colonne par groupe.
- Après une modification, recharge simplement la page sur la tablette. Inutile de relancer le serveur.

Noms de touches disponibles :

- Lettres `a` à `z`, chiffres `0` à `9`, `f1` à `f12` (F13 à F24 existent pour Windows, mais Star Citizen les ignore).
- Modificateurs : `lalt` `ralt` `lctrl` `rctrl` `lshift` `rshift`.
- `space` `tab` `enter` `esc` `backspace` `insert` `delete` `home` `end` `pgup` `pgdn` `up` `down` `left` `right` `printscreen`.
- Pavé numérique : `np0` à `np9`, `npplus` `npminus` `npmultiply` `npdivide` `npenter` `npperiod`.
- Ponctuation : `minus` `equals` `lbracket` `rbracket` `semicolon` `apostrophe` `grave` `backslash` `comma` `period` `slash`.
- Souris : `mouse1` (gauche), `mouse2` (droit), `mouse3` (molette).
- Touches absentes des claviers français : `scrolllock` `npequals` `kana` `ro` `henkan` `muhenkan` `yen` `abntc2`.

Résultats des tests dans Star Citizen :

- **Ignorées** : F13 à F24, les touches japonaises / brésiliennes et `Num =`.
- **Reconnue mais déjà utilisée par le jeu** : Arrêt défil.
- **Combinaisons acceptées** : pavé numérique avec Ctrl droit, Alt gauche, AltGr ou Maj droite.

**Clavier AZERTY** : les noms désignent la *position* d'une touche sur un clavier QWERTY, c'est-à-dire le nom que Star Citizen affiche dans ses options. Par exemple, `a` correspond à la touche marquée Q sur ton clavier. Recopie le nom affiché par le jeu.

## Boutons liés aux actions du jeu

Un bouton peut désigner une action de Star Citizen plutôt qu'une touche :

```json
{ "label": "Flight Ready", "action": "spaceship_general/v_flightready", "keys": "ralt+r" }
```

Le panneau cherche alors la touche lui-même, dans cet ordre :

1. **Tes réglages perso** : le fichier `actionmaps.xml` du jeu, relu à chaque chargement de la page. Si tu changes un raccourci dans le jeu, recharge simplement la page.
2. **Les raccourcis par défaut** : `raccourcis-jeu.json`, extrait de l'archive du jeu (`Data.p4k`). Après une mise à jour de Star Citizen, le serveur le relit tout seul à son lancement. Pour forcer la relecture sans relancer le serveur, double-clique sur `Extraire-raccourcis.bat` (rien à installer), puis recharge la page.
3. **La touche écrite dans `keys`**, si l'action n'a aucune touche dans le jeu. Le bouton s'affiche alors en pointillés orange avec un « ! ». Il envoie quand même sa touche : dans les options du jeu, clique sur l'action, puis appuie sur le bouton du panneau pour l'enregistrer.

Le type d'appui (bref, maintenu, double) suit aussi ce que le jeu attend, sauf si `mode` est précisé. `"mode": "momentary"` garde un appui qui dure tant que le doigt reste posé (c'est le cas de l'autodestruction).

À l'ouverture, un message indique les boutons à assigner. Ceux d'origine sont les tourelles à distance 1 à 3, la puissance du laser de minage et l'espacement du rayon de recyclage : le jeu ne leur donne aucune touche par défaut. Ils utilisent Maj droite + F1 à F7.

Le nom d'une action et son libellé français se trouvent dans `raccourcis-jeu.json`.

### Écrire les raccourcis dans le jeu

Plutôt que d'assigner à la main chaque bouton « à assigner », menu ⚙ > **Écrire les raccourcis dans le jeu…** :

1. Vérifie la liste : la fenêtre indique le canal visé (LIVE, PTU...), chaque action et la touche qui lui sera donnée. Si la touche prévue est déjà prise dans le jeu, une touche libre est choisie et signalée.
2. **Écrire dans le jeu** :
   - jeu fermé : l'ancien `actionmaps.xml` est sauvegardé dans `perso\sauvegardes` (20 dernières), puis les touches sont ajoutées. Le panneau relit ensuite le fichier et confirme le nombre de raccourcis bien écrits ;
   - dans tous les cas, un **profil de contrôle** `SC-Panel.xml` est créé dans `user\client\0\controls\mappings` (tes réglages + les touches du panneau). Jeu lancé, seul ce profil est écrit.
3. **Charger le profil en jeu** : console du jeu (touche ²), `pp_rebindkeys SC-Panel`, ou le bouton **Envoyer au jeu** de la fenêtre qui s'ouvre (Windows : il ouvre la console, tape la commande et la referme ; le panneau confirme quand le Game.log indique le chargement).
   - **Version 5 et plus** (PTU 5.0, vérifié le 8 déc. 2026) : le jeu n'applique plus `actionmaps.xml` au démarrage, il recharge ses touches ailleurs et écrase le fichier. Le panneau n'y écrit donc plus : seul le profil compte.
   - Les **commandes cachées** (absentes du menu du jeu, ex. Mode AR) chargées par profil ne sont pas gardées d'une session à l'autre : leurs boutons affichent « profil, à recharger ».
   - Bouton **⟲ LIVE** du bandeau : copie tes touches du LIVE dans un profil `SC-Panel-LIVE` (l'original n'est jamais modifié), à charger de la même façon, par exemple sur le PTU.
4. **Restaurer la sauvegarde** remet `actionmaps.xml` tel qu'il était avant la dernière écriture.

Seules les actions sans touche utilisable sont modifiées ; manette et joystick ne sont jamais touchés. En simulation (`-DryRun`), tout se passe sur des copies dans `perso` (`actionmaps-simulation.xml`, `SC-Panel-simulation.xml`, `sauvegardes-simulation`) : les vrais fichiers du jeu ne sont pas modifiés.

## Catalogue des actions et onglet Favoris

**⚙ → Catalogue des actions…** liste les quelque 1 060 actions de Star Citizen, avec leur nom français, leur catégorie, ta touche (perso ou par défaut) et le type d'appui. Tape quelques mots pour chercher (« train », « bouclier », « tourelle »…). La mention « déjà dans le panneau » indique les actions qui ont déjà un bouton.

- **☆ / ★** : ajoute l'action à l'onglet **Favoris**, ou l'en retire. Les favoris sont propres à chaque appareil.
- **{ }** : copie la ligne à coller dans `layout.json` pour ajouter le bouton pour de bon, sur tous les appareils.

Une action sans touche dans le jeu reçoit une combinaison libre (AltGr ou Alt gauche + F1…F12, etc.), marquée « ! » : assigne-la une fois dans les options du jeu. L'autodestruction, l'éjection, la sortie d'urgence et le délestage demandent toujours deux appuis.

Le catalogue montre tout ce que le jeu permet d'assigner, mais certaines actions sont des restes d'anciennes versions ou ne marchent que dans un contexte précis (tourelle, mode minage…). Seul un essai en jeu le confirme.

## Onglet Modes

Il regroupe des commandes envoyées **directement au jeu**, sans touche à assigner, avec un voyant calé sur l'état réel quand le jeu le donne :

- **Mode actif** : vol, combat, scan, quantique, minage, recyclage, ravitaillement ;
- **Navigation** : SCM, NAV, engager le saut, amarrage, verrouiller les portes ;
- **Assistances de vol** : G-safe, ESP, limiteur, proximité, compensations de gravité et de vent, stabilité, croisière.

L'onglet apparaît quand le jeu accepte les actions directes (Star Citizen 5.0 et suivants, « Game Telemetry Actions » sur Oui, voir [Télémétrie du jeu](#télémétrie-du-jeu-facultative)). Dans `layout.json`, `"direct": true` sur une page lui donne ce comportement.

## Onglet MFD

Pilote les écrans du cockpit depuis la tablette, avec un pavé 3×3 comme celui de la caméra :

```
 ◀ Vue      ↑      Vue ▶
   ←    Principal    →
 Écran G.   ↓    Écran D.
```

- **Flèches** : déplacent la sélection dans l'écran (Ctrl droit + Page préc. / Page suiv. / Origine / Fin).
- **◀ Vue / Vue ▶** : changent la vue de l'écran sélectionné (Alt gauche + Q / E par défaut).
- **Principal, Écran G., Écran D.** : choisissent l'écran à piloter.
- **Afficher la vue** : État perso, État cible, Scan, Réseau de ressources, Configuration, Communications, S.C.V.I., Diagnostics.
- **Réparer tout**.

Le jeu ne donne aucune touche par défaut à ces actions, sauf ◀ Vue et Vue ▶. Les autres ont une combinaison de secours (Ctrl droit, Maj droite ou AltGr + touche F…), à ajouter d'un coup avec ⚙ > **Écrire les raccourcis dans le jeu…**, ou une par une dans les options du jeu. Aucune ne passe par F6 ni F11 (voir `"eviter"` dans « Dossier perso »).

## Onglet Carte

Pour la carte stellaire (F2) et le mode scan, avec des touches que le menu du jeu n'affiche pas :

- **Carte stellaire** : tracer ou effacer la route, épingler, ma position, carte locale, aller à la sélection, retour, toute la zone, actions QT.
- **Parcourir la carte** : section et zone précédentes ou suivantes.
- **Scanner** : onglets, pages et contacts du mode scan.

Le catalogue (⚙) marque ces actions « cachée du menu », et celles qui n'ont qu'un nom anglais en jeu « nom anglais en jeu ».

## Onglet Journal

À gauche, le **contrat suivi** (Star Citizen 5.0, télémétrie activée) et les totaux de la session : durée, missions terminées, gains, dépenses en boutique, sauts quantiques de ton vaisseau et blessures. Ces totaux se remettent à zéro au lancement suivant du jeu.

À droite, le journal : missions et objectifs, argent, groupe et amis, hangar, vaisseaux, santé, zones. Il se remplit **même quand l'onglet n'est pas ouvert**, avec le jeu en français ou en anglais, tant que SC Panel tourne sur le PC. S'il démarre après le jeu, il relit la session depuis le début. Des filtres trient l'affichage ; « Tout » laisse de côté les passages de zone. Sous Windows, les 600 derniers événements sont gardés d'une session à l'autre dans `perso/journal.txt`.

Quand le jeu affiche une **invitation de groupe, une demande d'ami ou un contrat partagé**, une fenêtre s'ouvre sur le panneau, quel que soit l'onglet, avec le nom du joueur et les boutons **Accepter** et **Refuser**. Elle se ferme quand le jeu retire la demande. Les boutons envoient la touche du jeu : sa fenêtre doit être au premier plan sur le PC. Les mêmes boutons, plus **Ignorer**, restent dans l'onglet Journal.

## Couleurs par constructeur

En montant dans un vaisseau, le panneau prend la couleur de son constructeur : RSI (bleu), Anvil (vert), Aegis (acier), Drake (orange), MISC (sarcelle), Origin (or), Crusader (bleu ciel), Argo (jaune). À pied, ou pour un autre constructeur, il reste bleu. Le rouge, l'orange des boutons à maintenir et le vert des voyants ne changent jamais.

Dans **⚙ → Couleurs**, tu peux imposer une palette ou revenir sur **Auto**.

**⚙ → Style → MFD** donne au panneau l'allure d'un écran de cockpit : boutons à angles coupés, cadres en équerre, lignes de balayage et police d'affichage. Il suit la couleur du constructeur. **Standard** revient au style d'origine. Le choix est mémorisé sur chaque appareil. Les teintes se règlent dans `THEMES`, au début du script de `panel.html`.

**⚙ → Animations** : onde ou balayage à l'appui, jauge qui se remplit pendant un appui long, bandes de danger sur une action armée, transition entre onglets. Chaque constructeur a son caractère : Drake saccadé, Origin lent et doux, Aegis net, etc. **Complètes**, **Discrètes** (seulement la jauge et l'alerte danger) ou **Aucune**, mémorisé sur chaque appareil. Une animation ne retarde jamais l'envoi de la touche.

## Onglets Minage et Recyclage

Le bouton **⚙** (rubrique Onglets) affiche ou masque ces deux onglets. Le choix est mémorisé sur chaque appareil.

Le bouton rouge **Override command**, à côté d'Auto, affiche d'un coup tous les onglets masqués, quel que soit le réglage de ⚙. Il sert de secours en cas de bug. Il devient rouge plein quand il est actif, et un second appui revient au réglage de ⚙. Une page devient masquable avec `"optional": true` dans `layout.json`.

## Tourelle à distance (onglet Combat)

- **Tourelle 1, 2, 3** : entre dans la tourelle correspondante depuis ton poste. À assigner dans le jeu (voir plus haut).
- **◀ Précédente / Suivante ▶** : passe à la tourelle voisine quand tu es déjà dans une tourelle (A et D par défaut).
- **Sortir**, **Recentrer** (à maintenir) et **Stabilisation** (gyroscope).

## Onglet Emotes

Les 40 emotes du jeu, rangées en 7 catégories (Salutations, Bonne humeur, Mauvaise humeur, Provocation, Communication, Pause, Signaux), chacune avec son icône. Les catégories sont à gauche (en haut sur un téléphone debout), et le panneau retient la dernière ouverte.

Chaque touche Ctrl droit + pavé numérique sert deux fois : un appui simple pour une emote, un double appui (« × 2 ») pour une autre. Tes propres assignations passent en premier ; pour les emotes sans touche, menu ⚙ > **Écrire les raccourcis dans le jeu…** les ajoute, double appui compris.

## Assigner une combinaison libre (onglet Perso)

Les boutons de l'onglet **Perso** envoient des combinaisons libres : AltGr + pavé numérique et Maj droite + pavé numérique. Ctrl droit + pavé numérique sert aux emotes. Pour assigner un bouton Perso :

1. Dans le jeu, clique sur l'action à associer.
2. Appuie sur le bouton de la tablette : le jeu enregistre la combinaison.
3. Renomme le bouton dans `layout.json`.

Tu obtiens ainsi tes propres commandes sans conflit avec le clavier.

## Dossier perso

Tout ce qui est propre à ton installation vit dans le dossier `perso`, créé au premier lancement. Les mises à jour n'y touchent jamais.

- `token.txt` : ton jeton (le favori de ta tablette en dépend).
- `cert.pfx` : ton certificat HTTPS, signé par ton autorité et refait automatiquement (sous Linux : `cert.pem` et `key.pem`).
- `autorite.cer` et `autorite.key` : ton autorité locale, pour [installer le panneau comme une appli](#installer-le-panneau-comme-une-appli-facultatif). Ne partage jamais `autorite.key`.
- `sauvegardes/` : les copies de `actionmaps.xml` faites avant chaque écriture des raccourcis dans le jeu.
- `config.json` (facultatif) : l'emplacement du jeu, si le panneau ne le trouve pas tout seul. Il accepte le dossier `StarCitizen` (tous ses canaux), un dossier de canal ou un `Game.log`, et prime sur la recherche automatique. Il peut aussi contenir `"telemetrie"` (voir [Télémétrie du jeu](#télémétrie-du-jeu-facultative)). Mets des `/` ou double les `\` :

```json
{ "jeu": "D:/Jeux/Roberts Space Industries/StarCitizen" }
```

  Sous Linux : `{ "jeu": "~/Games/star-citizen/drive_c/Program Files/Roberts Space Industries/StarCitizen" }`. Si le chemin est faux, la console le signale et la recherche automatique prend le relais.
- `layout.json` (facultatif) : tes pages et boutons à toi. Une page portant le même nom qu'une page officielle la remplace, une page nouvelle s'ajoute, et `"masquer"` cache des onglets officiels :

```json
{
  "masquer": ["VR"],
  "pages": [
    { "name": "Mes boutons", "groups": [ { "name": "Raccourcis", "buttons": [
      { "label": "Portes", "action": "seat_general/v_toggle_all_doors" }
    ] } ] }
  ]
}
```

`"eviter"` liste des combinaisons que le panneau n'enverra jamais, parce qu'un autre logiciel les intercepte ou que le jeu les détourne. Par défaut `["*+f6", "*+f11"]` : toute combinaison avec F6 (prise par Steliverse ; F6 seul reste utilisé) ou avec F11 (le jeu y réagit même avec un modificateur en basculant le curseur souris, ce qui bloque le pilotage). Une action du jeu sur une touche évitée passe sur la touche de secours du bouton, marquée « à assigner ».

Si ce fichier contient une erreur, le panneau le signale au chargement et l'ignore. Les favoris (☆ du catalogue) et les réglages de ⚙ sont, eux, mémorisés sur chaque appareil.

## Donner le panneau à un ami

1. Double-clique sur `Partager.bat` : il crée deux archives à côté du dossier `sc-panel`, jamais avec ton dossier `perso`. Les raccourcis sont d'abord relus dans ton jeu, pour que l'archive soit à jour.
   - `SC-Panel-vX.Y.Z.zip` : pour les amis, avec les raccourcis du jeu complets (libellés français compris).
   - `SC-Panel-vX.Y.Z-public.zip` : pour une diffusion publique (release GitHub). Les raccourcis gardent les touches et les types d'appui, mais pas les textes du jeu (libellés, catégories), qui appartiennent à CIG. Le panneau marche pareil ; seul le catalogue affiche des noms techniques (« Toggle all doors »), avec des catégories propres au panneau.
2. Ton ami décompresse l'archive où il veut, puis double-clique sur `Lancer.bat`. Au premier lancement, Windows demande d'autoriser PowerShell dans le pare-feu : il doit cocher **Réseaux privés**. Sous Linux, il lance `sh Lancer.sh` (voir « Sous Linux »).
3. Il ouvre l'adresse affichée sur sa tablette ou son téléphone, sur le même Wi-Fi que son PC.

Rien à installer chez lui : PowerShell est fourni avec Windows, et les raccourcis du jeu sont dans l'archive. Au lancement, son serveur les relit dans sa propre copie du jeu si elle est plus récente, ou si l'archive était la version publique (sans les libellés) : il retrouve ainsi les noms français. Le panneau trouve tout seul son `Game.log` et ses réglages de touches, et crée son jeton et son certificat.

**Mettre à jour** : il ferme le serveur, décompresse la nouvelle archive par-dessus son dossier `sc-panel` (en remplaçant les fichiers), puis relance `Lancer.bat`. Son dossier `perso` est conservé. Le numéro de version s'affiche dans la fenêtre du serveur et en bas du menu ⚙.

Pour une nouvelle version, augmente le numéro dans `version.txt` avant de lancer `Partager.bat`.

## En cas de problème

- **La tablette n'arrive pas à se connecter** : vérifie le pare-feu Windows (règle pour PowerShell sur le réseau privé) et que les deux appareils sont sur le même réseau.
- **« ECHEC SendInput » dans la console** : le jeu tourne en administrateur. Lance `Lancer.bat` en administrateur aussi.
- **Jeton invalide** : le jeton se trouve dans `perso/token.txt`. Supprime ce fichier pour en générer un nouveau.
- **« SC Panel tourne déjà sur ce PC »** : un serveur est déjà ouvert (regarde dans la barre des tâches). Utilise-le, ou ferme-le avant de relancer.
- **La souris ne pilote plus le vaisseau** : appuie sur F11 (bascule du curseur dans le jeu). Le panneau n'envoie jamais de combinaison avec F11.
- **Le bandeau montre le mauvais canal (LIVE au lieu du PTU)** : le panneau suit le `Game.log` modifié le plus récemment ; il bascule quelques secondes après le lancement du canal.
- **Linux : « Impossible d'ouvrir /dev/uinput »** : lance une fois `sh Autoriser-clavier.sh`, puis reconnecte-toi.

## Tes données et contact

- **Ce que SC Panel lit** : le `Game.log`, tes réglages de touches, les raccourcis par défaut du jeu et, si tu l'actives, la télémétrie locale (état du vaisseau et du personnage, lieu, contrat suivi, solde UEC, performances).
- **À quoi ça sert** : afficher ces informations sur ton panneau et choisir les bonnes touches. Rien d'autre.
- **Où ça va** : de ton PC à tes propres appareils, sur ton réseau local. SC Panel n'envoie rien à son auteur ni à un site internet, sans compte ni statistiques. L'adresse `https://` chiffre l'échange avec la tablette.
- **Ce qui est gardé** : le journal des derniers événements (`perso/journal.txt`), tes réglages, ton jeton et ton mot de passe de télémétrie (chiffré), dans le dossier `perso` du PC. Le navigateur de chaque appareil garde aussi le jeton et tes préférences d'affichage. Pour tout effacer : supprime le dossier `perso` et les données du site dans le navigateur.
- **Une question, un problème ?** Ouvre une [issue sur GitHub](https://github.com/OverFlow92/sc-panel/issues). Elle est publique : n'y mets jamais ton jeton, ton mot de passe, ni une capture où on les voit.

## Licence et contributions

Les polices **Rajdhani** (Indian Type Foundry) et **Exo 2** (The Exo 2 Project Authors, grands titres) sont fournies dans `fonts/` sous licence SIL Open Font License 1.1 (`fonts/OFL-Rajdhani.txt`, `fonts/OFL-Exo2.txt`) : le panneau ne charge rien depuis internet.

SC Panel est créé par **OverFlow92**, qui en garde la propriété. Il est diffusé sous licence **PolyForm Noncommercial 1.0.0** ([LICENSE.md](LICENSE.md)) :

- **Autorisé** : utiliser, modifier et partager le panneau gratuitement, pour un usage personnel, entre amis, en organisation, ou au sein d'une association.
- **Interdit sans accord** : tout usage commercial (vente, intégration dans un produit ou un service payant…). Pour un usage commercial avec contrepartie, contacte l'auteur : [github.com/OverFlow92](https://github.com/OverFlow92).
- **Obligatoire** : garder la mention de licence et le nom de l'auteur dans toute copie.

Les contributions sont bienvenues : chaque modification est relue par l'auteur avant d'être intégrée, et créditée dans [CONTRIBUTORS.md](CONTRIBUTORS.md). Le fonctionnement est décrit dans [CONTRIBUTING.md](CONTRIBUTING.md).

## Soutenir le projet

SC Panel est gratuit, avec toutes ses fonctions, pour tout le monde. Si tu veux soutenir son développement : [Tipeee](https://fr.tipeee.com/overflow92) · [Twitch](https://www.twitch.tv/overflow92_tv) · [YouTube](https://www.youtube.com/@OverFlow92_TV)

Les dons sont volontaires et vont à **OverFlow92**, l'auteur du projet. Ils ne donnent aucun avantage dans SC Panel. Roberts Space Industries et Cloud Imperium Games ne les collectent pas et ne les approuvent pas.

*SC Panel est un projet de fan, non officiel. Il n'est ni affilié, ni approuvé, ni soutenu par Cloud Imperium Games ou Roberts Space Industries. Star Citizen®, Roberts Space Industries® et Cloud Imperium® sont des marques de Cloud Imperium Rights LLC.*
