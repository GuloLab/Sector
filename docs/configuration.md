# Sector : guide détaillé et configuration

Cette page complète le [README](../README.md). Vous n'en avez pas besoin pour utiliser Sector au quotidien :
tout se règle depuis la fenêtre Sector. Elle sert à comprendre un comportement précis ou à modifier la
configuration à la main.

## La fenêtre Sector

Elle s'ouvre quand vous lancez `Sector.exe`, même s'il tourne déjà. Sinon, double-cliquez sur l'icône de Sector
dans la zone de notification, ou choisissez *Ouvrir Sector* dans son menu. La fermer ne quitte pas
Sector : seul *Quitter* l'arrête. Sa taille, sa position et la dernière page ouverte sont mémorisées.

- `Ctrl+1` à `Ctrl+7` (ou `Ctrl+Tab`) changent de page.
- `Ctrl+F` cherche un réglage (« marge », « démarrer »…) et vous y conduit.
- Le thème suit le mode clair ou sombre et la couleur d'accentuation de Windows.
- Chaque changement s'applique et s'enregistre aussitôt. Les suppressions demandent confirmation.
- Un changement fait au clavier ou depuis le menu de l'icône apparaît dans la fenêtre ouverte en moins de 300 ms.

| Page | Ce qu'on y fait |
|---|---|
| *Accueil* | Voir si les zones sont actives, l'aperçu de chaque écran, suspendre ou rétablir les zones d'un écran, afficher les zones, les raccourcis essentiels et les espaces de travail. |
| *Écrans et dispositions* | Choisir un écran, puis sa disposition (un clic l'applique). Créer, modifier, dupliquer, renommer ou supprimer une disposition (clic droit sur une vignette). Régler la marge entre les zones et la disposition des nouveaux écrans. |
| *Raccourcis* | Voir et changer chaque raccourci : cliquez dans le champ, puis appuyez sur la combinaison. Les conflits (avec Windows, une autre action ou une autre application) sont refusés. Choisir la touche du glisser. |
| *Règles par application* | Toujours ouvrir une application dans une zone donnée (écran, zones, agrandie ou non), ou ne jamais la gérer. Ajout depuis une fenêtre ouverte ou à la main, test des fenêtres concernées. |
| *Espaces de travail* | Enregistrer la place de toutes les fenêtres ouvertes, la restaurer (double-clic), la remplacer, la renommer, lui donner un raccourci. |
| *Fonds d'écran* | Une image par écran, par zone ou étendue sur plusieurs écrans, fixe ou en diaporama. Voir [Les fonds d'écran](#les-fonds-décran). |
| *Options* | Effet du bouton Agrandir, applications sans le bouton « Agrandir dans la zone », plein écran dans la zone, replacement après un changement d'écrans, démarrage avec Windows (réduit ou non) et en administrateur, mises à jour, configuration, journaux, aide, version. |

## Le menu de l'icône

Clic droit sur l'icône de Sector :

- *Mettre en pause* / *Reprendre*.
- Un sous-menu par écran : choisir la disposition, suspendre les zones, ouvrir l'éditeur, montrer les zones.
- *Afficher les zones*, *Espaces de travail*, *Règles par application*.
- *Bouton Agrandir* et *Options* (plein écran dans la zone, marge, démarrage avec Windows, réduit ou en administrateur,
  configuration, aide).
- *Ouvrir Sector*, *Quitter*.

Un clic simple sur l'icône affiche les zones ; un double-clic ouvre la fenêtre Sector.

## Le bouton « Agrandir dans la zone » en détail

C'est le comportement par défaut (*Options* → *Bouton Agrandir des fenêtres*) :

- Sector ajoute un bouton à gauche de *Réduire* sur la fenêtre active. Un clic agrandit la fenêtre dans sa
  zone ; un second clic lui rend sa taille libre. Raccourci équivalent : `Ctrl+Alt+Win+M`.
- Le bouton *Agrandir* de Windows, le double-clic sur la barre de titre et `Win+↑` agrandissent alors sur l'écran
  entier, comme sans Sector. *Restaurer* ramène dans sa zone une fenêtre qui y était agrandie.
- Déplacer la fenêtre par sa barre de titre ou la redimensionner par un bord lui rend sa taille libre.
- Clic droit sur le bouton : ne plus l'afficher pour cette application (la liste se gère dans *Options*).
- Le bouton n'apparaît que sur la fenêtre active, gérée par Sector, sur un écran découpé, si elle a un bouton
  Agrandir et assez de largeur. Il se cache pendant un déplacement, en plein écran et pendant un zoom. Sa couleur est
  prise sur la barre de titre de la fenêtre.

Deux autres réglages existent :

- **Agrandir = dans la zone** : le bouton Agrandir, le double-clic et `Win+↑` ne remplissent que la zone, sans
  bouton ajouté (comportement des versions 1.0 et 1.1).
- **Agrandir = écran entier** : comportement normal de Windows, sans bouton ajouté.

Le plein écran (`F11`, vidéo) reste dans la zone dans tous les cas ; c'est un réglage à part (*plein écran dans la
zone*).

Une fenêtre agrandie dans sa zone par le bouton est en réalité une fenêtre normale exactement à la taille de la
zone : le bouton Agrandir de Windows reste ainsi disponible pour l'écran entier. Les navigateurs basés sur Chromium
(Brave, Chrome, Edge) et les applications Electron, qui refusent d'être redimensionnés une fois agrandis, sont
traités de cette façon dans tous les modes.

## L'éditeur de disposition

Pour l'ouvrir : *Écrans et dispositions* → *Nouvelle disposition…* ou *Modifier la disposition actuelle…*, menu de
l'icône → *Écran N* → *Créer / modifier une disposition…*, ou `Sector.exe --editor`.

- Clic : couper la zone verticalement. `Maj`+clic : horizontalement.
- Glisser un trait : redimensionner (pas de 1 %, zone minimale de 5 %).
- Clic droit : fusionner avec une zone voisine, ou tout réinitialiser. `Ctrl+Z` : annuler.
- *Enregistrer et appliquer* : la disposition rejoint la liste et s'applique à l'écran.

## Les fonds d'écran

La page *Fonds d'écran* est désactivée au départ. L'activer reprend le fond actuel : rien ne change à l'écran.

- Choisissez un écran sur la carte, puis son image. `Ctrl`+clic en choisit plusieurs ; *Une seule image étendue sur ces
  écrans* y étale une image.
- Formats : JPEG, PNG, BMP, GIF (première image), TIFF, WebP ; HEIC et AVIF si Windows a les extensions pour les ouvrir.
  100 millions de pixels au plus.
- *Une image par zone* : la première zone reçoit la première image, et ainsi de suite, marges comprises. Changer de
  disposition refait le fond ; suspendre les zones, non.
- *Contenu* : des images, des dossiers (celui des images de Windows si vous n'en choisissez aucun), une couleur, un
  dégradé, l'image d'une adresse web ou l'image du jour de la NASA.
- *Réglages avancés* : cadrage (zoom, décalage, rotation, miroir), couleurs (gris, sépia, inversé, luminosité, contraste,
  saturation, teinte), assombrissement et flou, ce qui entoure une image trop petite, et, pour une image étendue, la
  largeur des bords entre les écrans et la même taille réelle sur des écrans différents.
- Désactiver la fonction remet le fond d'avant, diaporama de Windows compris. Quitter Sector garde le fond en place.
- Si vous changez de fond dans Windows, Sector n'y touche plus. *Reprendre la main* remet le vôtre.

**Diaporama** : dès qu'il y a plusieurs images, ou un dossier. L'image change à intervalle régulier (1 minute à 30 jours) ou
chaque jour à une heure donnée. Au hasard, toutes les images passent avant qu'une seule ne revienne. Il se suspend pendant
un jeu en plein écran exclusif, sur batterie et quand la session est verrouillée ; après une veille, une seule image change.
Une image illisible est passée. *Ne plus jamais l'afficher* écarte une image sans supprimer le fichier. Les images restées
dans le nuage (OneDrive) sont ignorées, pour ne pas les télécharger.

**Images en ligne** : Sector ne se connecte que si le profil actif en utilise une, et une fois par jour.
- *Image du jour de la NASA* : la page affiche son titre et son crédit. Un jour où la NASA publie une vidéo, l'image la plus
  récente reste. L'image change au premier moment possible après 6 h, heure universelle (7 h ou 8 h à Paris).
- *Image d'une adresse web* : l'adresse commence par `https://` et donne directement une image JPEG, PNG ou WebP de 50 Mo au
  plus. Elle est redemandée chaque jour, puisqu'elle peut changer.
- Le site voit votre adresse IP, comme pour toute page visitée ; Sector ne lui envoie ni cookie ni identifiant.
- En cas d'échec, la dernière image reçue reste, et la page dit pourquoi. Nouvel essai le lendemain, ou une demi-heure plus
  tard si le site n'a pas répondu. *Réessayer maintenant* n'attend pas.

**Profils** : chacun regroupe tous les réglages de la page et peut avoir un raccourci. Un profil s'exporte et s'importe en
JSON, sans les images ; à l'import, les chemins réseau sont retirés. Les images en ligne
ne sont ni exportées ni importées : c'est à vous de les choisir.

**Déclencheurs** : ils appliquent un profil quand l'état du PC change : écrans branchés, thème de Windows, plage horaire,
espace de travail restauré. Le premier de la liste qui correspond l'emporte. Un profil choisi à la main reste jusqu'au
changement suivant.

Le menu de l'icône a aussi un sous-menu *Fond d'écran* quand la fonction est active. Mettre Sector en pause ne concerne
que les zones : les fonds d'écran continuent.

Limites : le même fond sur tous les bureaux virtuels ; avec Windows à la une, seule l'image du moment peut être remise.
Un administrateur peut interdire de changer le fond : la page le dit.

## Fichiers

| Fichier | Rôle |
|---|---|
| `%APPDATA%\Sector\config.json` | Configuration (copie de secours : `config.json.bak`). Relue par *Configuration → Recharger*. |
| `%APPDATA%\Sector\config.json.<date>.bak` | Fichier d'origine, gardé quand une partie de `config.json` n'a pas pu être lue. À supprimer quand vous voulez. |
| `%APPDATA%\Sector\ui-state.json` | Taille, position et page de la fenêtre Sector. |
| `%APPDATA%\Sector\wallpaper-state.json` | Fond d'avant l'activation et avancement des diaporamas. Le supprimer empêche de remettre ce fond. |
| `%LOCALAPPDATA%\Sector\wallpaper\` | Images préparées pour chaque écran et copies du fond d'avant. Sous-dossier `en-ligne` : dernière image reçue de chaque source en ligne. |
| `%LOCALAPPDATA%\Sector\logs\sector.log` | Journal (3 fichiers de 1 Mo au plus). `--verbose` ajoute le détail. |

Le démarrage avec Windows utilise la clé `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Le démarrage en
administrateur crée la tâche planifiée « Sector (administrateur) », qui lance `Sector.exe` là où il se trouve.
Tous deux ajoutent l'argument `--startup`, qui laisse la fenêtre fermée tant que `startMinimized` vaut `true`.

## Clés de `config.json`

Tout se règle depuis la fenêtre Sector ; l'édition manuelle reste possible.

| Clé | Rôle | Défaut |
|---|---|---|
| `language` | Langue de l'interface : `auto` (langue de Windows, sinon anglais) ou `fr`, `en`, `de`, `es`, `pt`, `it`, `ru`, `ar`, `hi`, `zh`. Lue au démarrage. | `auto` |
| `gap` | Marge entre zones, en pixels à 100 % (mise à l'échelle par écran). À `0`, les fenêtres d'une zone ont des coins droits et pas de bordure, pour se toucher sans trait. | `8` |
| `defaultLayoutId` | Disposition d'un écran jamais vu : `full`, `cols2`, `cols3`, `grid2x2`, `rows2`, `main-stack`, `center`, `grid3x2` | `grid2x2` |
| `maximizeMode` | Effet du bouton Agrandir : `Button` (écran entier + bouton « Agrandir dans la zone »), `Native` (dans la zone), `Off` (écran entier) | `Button` |
| `captionButtonHiddenFor` | Exécutables sans bouton « Agrandir dans la zone », ex. `["Discord.exe"]` | vide |
| `fullscreenInZone` | Plein écran sans bordure (`F11`, vidéo) limité à la zone | `true` |
| `resnapOnDisplayChange` | Replacer les fenêtres dans leurs zones après le branchement ou le débranchement d'un écran | `true` |
| `startMinimized` | À l'ouverture de session, rester dans la zone de notification sans ouvrir la fenêtre | `true` |
| `checkUpdates` | Chercher une nouvelle version au démarrage, une fois par jour au plus | `false` |
| `updateChecked`, `updateFound` | Jour de la dernière vérification et version trouvée, écrits par Sector | vide |
| `dragModifier` | Touche du glisser : `Shift`, `Ctrl` ou `Alt` | `Shift` |
| `hotkeys` | Action → combinaison (`"Ctrl+Alt+Win+Enter"`) ; chaîne vide = désactivé | voir le README |
| `monitorSets` | Disposition de chaque écran, mémorisée par configuration d'écrans (avec ou sans station d'accueil) | |
| `customLayouts` | Dispositions créées dans l'éditeur (zones en coordonnées de 0 à 1) | |
| `ignoredProcesses` | Exécutables jamais gérés, ex. `["obs64.exe"]` | vide |
| `rules` | Règles par application : `{ "process": "outlook.exe", "monitor": 2, "zones": [1], "maximize": true }` ou `"action": "Ignore"` | vide |
| `snapshots` | Espaces de travail enregistrés | vide |
| `wallpaper` | Fonds d'écran, voir ci-dessous (Windows) | désactivé |

`wallpaper` contient :

| Clé | Rôle | Défaut |
|---|---|---|
| `enabled` | Fonction active | `false` |
| `activeProfile` | Nom du profil appliqué | vide |
| `nextHotkey` | Raccourci « image suivante » | vide |
| `profiles` | Liste de profils : `name`, `hotkey` facultatif et `surfaces` | |
| `triggers` | Liste de `{ "when", "value", "profile" }`. `when` : `Displays` (valeur : clé de `monitorSets`), `Theme` (`Dark` ou `Light`), `Time` (`"20:00-08:00"`) ou `Workspace` (nom de l'espace) | vide |
| `excluded` | Images à ne plus jamais montrer dans un diaporama | vide |

| Clé d'une surface | Rôle | Défaut |
|---|---|---|
| `monitors` | Identifiants d'écrans, comme dans `monitorSets`. Plusieurs : image étendue. Vide : tous les autres écrans. | vide |
| `perZone` | Une image par zone de la disposition | `false` |
| `source` | `Image`, `Folder`, `Color`, `Gradient`, `Web` (image de `address`) ou `Nasa` (image du jour) | `Image` |
| `address` | Adresse `https://` de l'image, pour la source `Web` | vide |
| `files` | Chemins des images ; plusieurs : diaporama, ou une par zone | vide |
| `folders`, `subfolders` | Chemins des dossiers (vide : images de Windows) ; sous-dossiers compris | vide, `true` |
| `slideshow` | `minutes` (1 à 43200) ou `at` (`"08:00"`, chaque jour), `atStart`, `order` (`Random`, `Name`, `Date`), `matchOrientation`, `minWidth`, `pauseFullscreen`, `pauseBattery`, `pauseLocked` | 30 min, au hasard |
| `colors` | `from`, `to` (`#RRGGBB`) et `angle` en degrés ; une couleur unie n'utilise que `from` | |
| `fit` | `Fill` (remplir), `Fit` (image entière), `Stretch`, `Center` ou `Tile` | `Fill` |
| `backdrop` | Autour de l'image : `Dominant`, `Color`, `Gradient` ou `Blur` | `Dominant` |
| `backdropColors` | Comme `colors`, autour de l'image | |
| `framing` | `zoom` (100 à 400 %), `x` et `y` (−100 à 100 %), `rotate` (0 à 359°), `flipX`, `flipY` | neutre |
| `adjust` | `tone` (`Normal`, `Gray`, `Sepia`, `Invert`), `brightness`, `contrast` et `saturation` (−100 à 100), `tint` (`#RRGGBB`), `tintStrength` et `blur` (0 à 100), `darken` (0 à 80) | neutre |
| `bezelMm` | Image étendue : largeur des deux bords réunis, en millimètres | `0` |
| `physicalSize` | Image étendue : même taille réelle sur tous les écrans | `false` |

## Ligne de commande

| Option | Effet |
|---|---|
| `--ui` | Ouvre la fenêtre Sector, y compris dans l'instance déjà lancée. |
| `--editor` | Ouvre l'éditeur de disposition, y compris dans l'instance déjà lancée. |
| `--exit` | Ferme proprement l'instance lancée. |
| `--config <fichier>` | Utilise un autre fichier de configuration. |
| `--log-dir <dossier>` | Écrit les journaux ailleurs. |
| `--verbose` | Journal détaillé. |

## Mises à jour

*Options* → *Mises à jour* cherche la dernière version publiée sur GitHub, puis l'installe si vous le demandez :

1. Le zip est téléchargé et comparé à l'empreinte SHA-256 donnée par GitHub.
2. La nouvelle version est posée à côté, sous le nom `Sector.update.exe`, et lancée pour vérifier qu'elle démarre.
3. Sector se ferme. L'ancienne version devient `Sector.previous.exe`, la nouvelle prend sa place et s'ouvre.
4. Si elle ne s'ouvre pas, l'ancienne revient. Sinon, ces deux fichiers sont effacés. Rien d'autre n'est touché dans
   le dossier ; vos réglages et le démarrage avec Windows restent valables.

Depuis SplitScreen (1.5.0 à 1.7.0), l'exécutable mis à jour garde le nom `SplitScreen.exe` : vos raccourcis restent valables.

Dans un dossier protégé, comme `Program Files`, Sector ne peut pas se remplacer : il ouvre la page GitHub. Lancé en
administrateur, il copie l'adresse de cette page au lieu de l'ouvrir. La version Linux ne cherche pas de mise à jour.

**Limite** : l'empreinte vient de GitHub, comme le fichier. Elle détecte un fichier abîmé ou remplacé en route, pas un
compte GitHub piraté. Seule une signature des programmes y répondrait.

## Linux

Aperçu, à [construire depuis les sources](../README.fr.md#construire-depuis-les-sources). Il fonctionne dans une session
X11 (XFCE, Cinnamon, MATE, openbox…), sous KDE Plasma 6 et sous GNOME 50 ou 51 (Wayland). Dans une autre session
Wayland (Sway…), Sector l'indique et s'arrête.

- **Raccourcis** : `Super` remplace `Windows`, par exemple `Ctrl+Alt+Super+M`. Dans `config.json`, la touche s'écrit
  toujours `Win`.
- **Icône** : un clic ouvre la fenêtre Sector, un clic droit ouvre le menu. Si votre bureau n'affiche pas d'icône,
  relancez Sector : la fenêtre s'ouvre.
- **Absents de la version Linux** : les fonds d'écran et la recherche de mises à jour.
- **Agrandir dans la zone** : `Ctrl+Alt+Super+M`, ou le bouton Agrandir de la fenêtre avec *Options* → *Agrandir = dans la
  zone*.
- **Sans équivalent sous X11** : le bouton ajouté dans la barre de titre, le plein écran (`F11`, vidéo) limité à la zone,
  les coins droits à marge 0. Le plein écran occupe donc tout l'écran.
- **Avec openbox** : appuyez sur `Maj` après avoir commencé le glisser ; openbox ignore un glisser commencé avec `Maj`.
  Firefox y revient de `F11` décalé de la hauteur de sa barre de titre, même sans Sector.
- **KDE Plasma 6 (Wayland)** : le plein écran (`F11`, vidéo) reste dans la zone, comme sous Windows. Seul le bouton ajouté
  dans la barre de titre et les coins droits à marge 0 manquent.
    - Sector charge lui-même un petit script dans KWin et le retire à l'arrêt ; rien à installer.
    - KWin range aussi les fenêtres avec `Maj`+glisser, dans ses propres tuiles. Tant que Sector tourne, ses zones
      l'emportent. Pour garder les deux, choisissez `Ctrl` ou `Alt` avec la clé `dragModifier`.
    - Ses raccourcis apparaissent dans les réglages de KDE tant qu'il tourne. Changez-les dans Sector, pas là.
    - Si KWin redémarre, Sector s'arrête avec lui : relancez-le.
- **GNOME 50 et 51 (Wayland)** : comme sous X11, le plein écran occupe tout l'écran et une fenêtre agrandie « dans la zone »
  devient une fenêtre normale à la taille de la zone : GNOME ne laisse pas changer la taille d'une fenêtre agrandie.
    - Au premier lancement, Sector propose d'installer son extension GNOME Shell (`sector@gulolab.fr`, dans
      `~/.local/share/gnome-shell/extensions`). Elle n'est active qu'après avoir fermé puis rouvert la session. Désactivée,
      Sector propose de la réactiver ; une nouvelle version de Sector peut demander de la mettre à jour.
    - L'extension ne fait rien sans Sector. À son arrêt, même brutal, elle efface les zones et rend les raccourcis.
      Pour la retirer : application *Extensions*, ou supprimer son dossier.
    - GNOME n'affiche l'icône qu'avec une extension d'icônes de notification (installée d'office sur Ubuntu).
- **Terminaux** : certains arrondissent leur taille à un nombre entier de caractères, donc un peu moins que la zone.
- **Démarrage automatique** : *Options* → *Démarrer Sector à l'ouverture de session* crée
  `~/.config/autostart/sector.desktop`. La fenêtre reste alors fermée, sauf si vous désactivez *Démarrer réduit dans
  la zone de notification*. Lancé à la main, Sector ouvre toujours sa fenêtre.

| Fichier | Rôle |
|---|---|
| `~/.config/Sector/` | `config.json`, `config.json.bak` et `ui-state.json` |
| `~/.local/share/Sector/logs/sector.log` | Journal |

## Limites et détails

- **Jeux en plein écran exclusif** (DirectX, Vulkan) : impossibles à contraindre ; Sector les ignore.
- **Fenêtres lancées en administrateur** : Windows interdit à une application normale de les déplacer. Sector
  le signale une fois ; *Démarrer en administrateur* règle le problème (confirmation UAC). `Sector.exe` doit être
  dans `C:\Program Files` (par exemple `C:\Program Files\Sector`) : ailleurs, n'importe quel programme pourrait le
  remplacer et obtenir les droits d'administrateur. Lancé ainsi, Sector
  ouvre `config.json` dans le Bloc-notes et les journaux dans l'Explorateur. Il ne suit pas les redirections de dossier
  (jonctions, `mklink /J`) créées sans droits d'administrateur : si vos réglages ou vos images passent par l'une d'elles,
  recréez-la depuis un terminal administrateur.
- **Taille minimale** : une fenêtre plus grande que sa zone est centrée dans la zone, avec un message.
- **Applications qui imposent leur taille** : après 6 corrections en 2 secondes, Sector les laisse
  tranquilles 5 secondes.
- Les fenêtres déjà agrandies au lancement de Sector ne sont replacées qu'à leur prochain agrandissement.
- `Ctrl+Alt+Win+Tab` est intercepté par Windows : il est refusé comme raccourci. De même, la capture ne reçoit pas
  les combinaisons réservées par Windows (`Ctrl+Win+←`, `Win+L`…).
- Le Bloc-notes de Windows 11 agrandi dans une zone dépasse de 2 px à droite et en bas, comme lorsqu'il est agrandi
  normalement (cadre propre à l'application).
- **Position du bouton « Agrandir dans la zone »** : elle est calculée (boutons de Windows 11 : 140 px à 100 % ;
  Chromium et Electron : 137 px). Les applications qui dessinent leurs propres boutons ou des icônes collées à
  gauche de *Réduire* (Discord, Steam, VS Code…) peuvent voir une icône recouverte : clic droit sur le bouton →
  *Ne plus afficher ce bouton pour cette application*.
- Une fenêtre agrandie dans sa zone par le bouton garde ses coins arrondis et sa bordure, sauf avec une marge de 0.
- La première ouverture de la fenêtre Sector coûte environ 10 Mo de mémoire, conservés après sa fermeture ;
  rien de plus tant qu'elle n'a jamais été ouverte.
