<p align="center"><img src="assets/logo.svg" width="96" height="96" alt="Logo SplitScreen"></p>

# SplitScreen

Découpe chaque écran en **écrans virtuels** (zones) pour Windows 11 (x64). Une fenêtre agrandie ou en
plein écran ne remplit que **sa zone**, et un raccourci bascule entre l'écran découpé et l'écran entier.

## Installation

Version prête à l'emploi : télécharger le zip portable de la [dernière release](https://github.com/GuloLab/SplitScreen/releases/latest),
le décompresser et lancer `SplitScreen.exe`. Sinon, depuis les sources :

1. Construire l'exécutable : double-cliquer sur `build.bat` (ferme SplitScreen, teste, publie puis relance) ou
   `.\scripts\build.ps1` (tests et publication seuls) → `publish\SplitScreen.exe` (autonome, aucun runtime à installer).
2. Lancer `SplitScreen.exe` : une icône apparaît dans la zone de notification.
3. Facultatif : fenêtre SplitScreen → *Options* → **Démarrer SplitScreen avec Windows**.

Par défaut, chaque écran reçoit la disposition **4 quarts (2×2)**. On la change avec `Ctrl+Alt+Win+PgSuiv`,
depuis la fenêtre SplitScreen ou depuis le menu de l'icône.

## Fenêtre SplitScreen

Tout se règle à la souris, sans éditer `config.json`. Ouverture : **double-clic sur l'icône**, menu de l'icône →
**Ouvrir SplitScreen**, `SplitScreen.exe --ui`, ou simplement **relancer `SplitScreen.exe`** quand il tourne déjà.
Fermer la fenêtre ne quitte pas SplitScreen (seul *Quitter* l'arrête) ; taille, position et page sont mémorisées.
Le thème suit le mode clair/sombre et la couleur d'accentuation de Windows. `Ctrl+1` à `Ctrl+6` (ou `Ctrl+Tab`)
changent de page ; `Ctrl+F` cherche un réglage (« marge », « démarrer »…) et y conduit directement.

| Page | Contenu |
|---|---|
| **Accueil** | État (actif / en pause), aperçu de chaque écran avec ses zones numérotées, suspendre/rétablir les zones, afficher les zones, rappel des raccourcis essentiels |
| **Écrans et dispositions** | Carte des écrans ; vignettes des dispositions appliquées en un clic ; créer, modifier (éditeur), dupliquer, renommer, supprimer (clic droit sur une vignette) ; marge entre zones avec aperçu immédiat ; disposition des nouveaux écrans |
| **Raccourcis** | Tableau action → combinaison → état ; capture (cliquer dans le champ puis appuyer sur la combinaison), refus des conflits (Windows, autre action, autre application) ; désactiver, réinitialiser ; touche du glisser |
| **Règles par application** | Liste ; ajout depuis une fenêtre ouverte ou à la main ; écran, zones, agrandie ou « ne jamais gérer » ; test des fenêtres correspondantes ; applications ignorées |
| **Espaces de travail** | Enregistrer, restaurer (double-clic), remplacer, renommer, raccourci (capture), supprimer ; détail des fenêtres mémorisées |
| **Options** | Effet du bouton Agrandir (bouton « Agrandir dans la zone », agrandir dans la zone, écran entier), applications sans ce bouton, plein écran dans la zone, replacer après changement d'écrans, démarrage avec Windows et en administrateur, `config.json`, journaux, aide, version |

Chaque changement s'applique et s'enregistre aussitôt ; les suppressions demandent confirmation. Un changement fait
au clavier ou depuis le menu de l'icône apparaît dans la fenêtre ouverte (en moins de 300 ms).

## Raccourcis

`Mod` = `Ctrl+Alt+Win`. Tous les raccourcis se modifient dans la fenêtre SplitScreen (page *Raccourcis*).

| Raccourci | Action |
|---|---|
| `Mod+Entrée` | **Zoom** : la fenêtre active passe en écran entier ; même raccourci = retour exact dans sa zone |
| `Mod+Z` | **Bascule globale** : zones de l'écran actif suspendues (les fenêtres agrandies prennent tout l'écran) ↔ zones rétablies |
| `Mod+←/→/↑/↓` | Envoyer la fenêtre active dans la zone voisine (y compris sur l'écran d'à côté) |
| `Mod+1` … `Mod+9` | Envoyer la fenêtre active dans la zone n° |
| `Mod+S` puis une flèche | Échanger la fenêtre active avec celle de la zone voisine |
| `Mod+PgSuiv` / `Mod+PgPréc` | Disposition suivante / précédente sur l'écran actif |
| `Mod+M` | **Agrandir dans la zone** la fenêtre active ↔ lui rendre sa taille libre (comme le bouton de légende) |
| `Mod+N` | Fenêtre suivante de la même zone (pile) |
| `Mod+Espace` | Afficher les zones et leurs numéros (aussi : clic sur l'icône ; double-clic = fenêtre SplitScreen) |

**Souris** : glisser une fenêtre en maintenant `Maj` affiche les zones ; la relâcher la dépose dans la zone
survolée. Ajouter `Ctrl` pendant le glisser étire la fenêtre sur toutes les zones entre la première et celle survolée.

**Bouton « Agrandir dans la zone »** (par défaut) : SplitScreen ajoute un bouton à gauche des boutons
Réduire / Agrandir / Fermer de la fenêtre active. Un clic l'agrandit **dans sa zone** ; un second clic lui rend sa
taille libre. Le bouton **Agrandir** de Windows (ainsi que le double-clic sur la barre de titre et `Win+↑`) agrandit
alors sur l'**écran entier**, comme sans SplitScreen ; « Restaurer » ramène une fenêtre agrandie depuis sa zone
dans cette zone. Glisser la fenêtre par sa barre de titre ou la redimensionner par un bord lui rend sa taille libre.
Clic droit sur le bouton : ne plus l'afficher pour cette application (liste dans *Options*).

Le bouton n'apparaît que sur la fenêtre active, gérée par SplitScreen, sur un écran découpé, si elle a un bouton
Agrandir et assez de largeur ; il se cache pendant un déplacement, en plein écran et pendant un zoom (`Mod+Entrée`).
Sa couleur est prise sur la barre de titre de la fenêtre.

Autres réglages (*Options* → *Bouton Agrandir des fenêtres*) : **Agrandir = dans la zone** (comportement des
versions 1.0 et 1.1 : bouton Agrandir, double-clic, `Win+↑` ne remplissent que la zone, sans bouton ajouté) ou
**Agrandir = écran entier** sans bouton. Le **plein écran** F11 reste dans la zone dans tous les cas (réglage à part).

Une fenêtre « agrandie dans la zone » par le bouton est une fenêtre normale exactement à la taille de la zone
(*pseudo-agrandissement*) : le bouton Agrandir de Windows reste disponible pour l'écran entier. Les navigateurs
Chromium (Brave, Chrome, Edge) et les applications Electron, qui refusent d'être redimensionnés une fois agrandis,
sont traités ainsi dans tous les modes. Leur **plein écran** (F11, vidéo) reste lui aussi dans la zone.

## Menu de l'icône

- **Ouvrir SplitScreen** : la fenêtre de gestion (voir ci-dessus).
- **Écran N** : choisir la disposition, suspendre les zones, ouvrir l'**éditeur**, montrer les zones.
- **Espaces de travail** : enregistrer la position de toutes les fenêtres sous un nom (avec raccourci facultatif,
  ex. `Mod+F1`) et la restaurer d'un coup.
- **Règles par application** : « toujours ouvrir l'application active dans sa zone actuelle » ou « ne jamais la gérer ».
- Bouton Agrandir (bouton « Agrandir dans la zone », agrandir dans la zone, écran entier), plein écran dans la zone,
  marge entre zones.
- Démarrer avec Windows, démarrer en administrateur, configuration, journaux, pause, aide.

## Éditeur de disposition

Fenêtre SplitScreen → *Écrans et dispositions* → *Nouvelle disposition…* / *Modifier…*, menu → *Écran N* →
*Créer / modifier une disposition…*, ou `SplitScreen.exe --editor`.

- clic : couper la zone verticalement · `Maj`+clic : horizontalement
- glisser un trait : redimensionner (pas de 1 %, zone minimale 5 %)
- clic droit : fusionner avec une zone voisine, ou tout réinitialiser · `Ctrl+Z` : annuler
- **Enregistrer et appliquer** : la disposition est ajoutée à la liste et appliquée à l'écran.

## Configuration

`%APPDATA%\SplitScreen\config.json` (copie de secours `config.json.bak`), relue par *Configuration → Recharger*.
Tout s'y règle depuis la fenêtre SplitScreen ; l'édition manuelle reste possible. La fenêtre mémorise son état
dans `ui-state.json`, à côté.

| Clé | Rôle |
|---|---|
| `gap` | Marge entre zones en pixels à 100 % (mise à l'échelle par écran) |
| `defaultLayoutId` | Disposition d'un écran jamais vu (`full`, `cols2`, `cols3`, `grid2x2`, `rows2`, `main-stack`, `center`, `grid3x2`) |
| `maximizeMode` | Effet du bouton Agrandir : `Button` (écran entier + bouton « Agrandir dans la zone »), `Native` (dans la zone), `Off` (écran entier) |
| `captionButtonHiddenFor` | Exécutables sans bouton « Agrandir dans la zone », ex. `["Discord.exe"]` |
| `fullscreenInZone` | Plein écran sans bordure (F11, vidéo) limité à la zone |
| `resnapOnDisplayChange` | Replacer les fenêtres dans leurs zones après branchement/débranchement d'un écran |
| `dragModifier` | Touche du glisser (`Shift`, `Ctrl` ou `Alt`) |
| `hotkeys` | Action → combinaison (`"Ctrl+Alt+Win+Enter"`) ; chaîne vide = désactivé |
| `monitorSets` | Disposition par écran, mémorisée **par configuration d'écrans** (dock/hors dock) |
| `customLayouts` | Dispositions de l'éditeur (zones en coordonnées 0..1) |
| `ignoredProcesses` | Exécutables jamais gérés, ex. `["obs64.exe"]` |
| `rules` | `{ "process": "outlook.exe", "monitor": 2, "zones": [1], "maximize": true }` ou `"action": "Ignore"` |
| `snapshots` | Espaces de travail enregistrés |

Journaux : `%LOCALAPPDATA%\SplitScreen\logs\splitscreen.log` (1 Mo × 3). `--verbose` ajoute le détail.

Ligne de commande : `--config <fichier>`, `--log-dir <dossier>`, `--verbose`, `--ui` (ouvre la fenêtre SplitScreen,
y compris dans l'instance déjà lancée), `--editor` (ouvre l'éditeur, idem), `--exit` (ferme proprement l'instance lancée).

## Limites connues

- **Plein écran exclusif** (jeux DirectX/Vulkan) : non contraignable ; ignoré automatiquement.
- **Fenêtres administrateur** : Windows interdit de les déplacer depuis une application normale. SplitScreen le
  signale une fois ; menu → *Démarrer en administrateur* crée une tâche planifiée (confirmation UAC).
  Lancé ainsi, SplitScreen ouvre `config.json` dans le Bloc-notes et les journaux dans l'Explorateur.
- **Taille minimale** : une fenêtre plus grande que sa zone est centrée dans la zone (message à l'écran), sans boucle.
- **Applications qui imposent leur taille** : après 6 corrections en 2 s, SplitScreen les laisse tranquilles 5 s.
- Les fenêtres déjà agrandies au lancement de SplitScreen ne sont replacées qu'à leur prochain agrandissement.
- Le raccourci `Ctrl+Alt+Win+Tab` est intercepté par Windows malgré un enregistrement réussi : il est refusé.
- Notepad (Windows 11) agrandi dans une zone dépasse de 2 px à droite et en bas, comme lorsqu'il est agrandi
  normalement (cadre propre à l'application).
- La capture de raccourci ne reçoit pas les combinaisons que Windows intercepte (`Ctrl+Win+←`, `Win+L`…) : elles
  ne peuvent de toute façon pas servir de raccourci.
- **Bouton « Agrandir dans la zone »** : sa position est calculée (boutons de Windows 11 : 140 px à 96 ppp ;
  Chromium/Electron : 137 px). Les applications qui dessinent leurs propres boutons ou des icônes collées à
  gauche de Réduire (Discord, Steam, Antigravity/VS Code) peuvent voir une icône recouverte : clic droit sur le
  bouton → *Ne plus afficher ce bouton pour cette application*. Une fenêtre agrandie dans sa zone garde ses coins
  arrondis et ses bords (fenêtre normale à la taille de la zone).
- La première ouverture de la fenêtre coûte environ 10 Mo de mémoire, conservés après fermeture (code chargé) ;
  rien de plus tant qu'elle n'a jamais été ouverte.

## Développement

```
SplitScreen.slnx
src/SplitScreen.Core     cœur pur (géométrie, dispositions, voisinage, état, config) — testé
src/SplitScreen.App      Win32, moteur, superpositions, icône, éditeur, fenêtre principale (WinForms)
tests/SplitScreen.Core.Tests
build.bat                ferme SplitScreen, lance scripts/build.ps1 (options transmises), relance l'exe publié
scripts/build.ps1        tests + publication autonome (-Smoke : + test de fumée)
scripts/smoke-test.ps1   test sur le bureau réel : F2/F3/F4, glisser, CPU/mémoire
scripts/app-test.ps1     agrandir-dans-la-zone (modes Native et Button : bouton aligné, clic, Agrandir,
                         Restaurer) sur Explorateur, Calculatrice, Notepad, Terminal, Brave/Chrome/Edge
                         (profil temporaire) — silencieux : aucune frappe ni souris simulées
```

Voir [ARCHITECTURE.md](ARCHITECTURE.md). `smoke-test.ps1` simule clavier et souris pendant ~25 s : ne pas
utiliser le PC pendant son exécution. `app-test.ps1` n'envoie que des messages aux fenêtres de test (le PC reste
utilisable ; les applications lancées peuvent prendre le premier plan à leur ouverture).

## Licence

[MIT](LICENSE) © 2026 GuloLab.
