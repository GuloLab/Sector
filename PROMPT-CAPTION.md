# Prompt — SplitScreen 1.2.0 : bouton « Agrandir dans la zone » dans la barre de titre

## Rôle

Tu es un développeur senior spécialiste de Win32 et de WinForms .NET : DPI par moniteur, hooks d'événements
(`SetWinEventHook`), DWM, fenêtres superposées. Tu fais évoluer un produit existant sans le réécrire : tu
réutilises son moteur, ses conventions et ses tests.

## Objectif

Séparer deux gestes qui sont aujourd'hui confondus :

- le bouton **Agrandir** natif de Windows (ainsi que le double-clic sur la barre de titre et `Win+↑`) agrandit
  la fenêtre sur **l'écran entier**, comme sans SplitScreen ;
- un **nouveau bouton**, placé à gauche des boutons Réduire / Agrandir / Fermer de la fenêtre active, l'agrandit
  **uniquement dans sa zone**. Un second clic lui rend sa taille flottante.

## Contexte (lis ces fichiers avant d'écrire du code)

- `README.md`, `ARCHITECTURE.md`, `CHANGELOG.md`, `CLAUDE.md` (pièges PowerShell des scripts de test).
- `src/SplitScreen.App/Engine/ZoneEngine.cs` :
  - `Evaluate` : la branche `IsZoomed` est le comportement actuel « Agrandir = zone ». Elle est contrôlée par
    `Config.MaximizeInZone`.
  - `MaximizeIntoZone` (vrai agrandissement déplacé sur la zone, avec les marges invisibles de `MaxInset`).
  - `PseudoMaximize` / `LeavePseudoMaximize` : la fenêtre reste à l'état normal mais prend exactement la taille
    de sa zone. Ce mécanisme existe déjà et a été validé sur Chromium et Electron.
  - Bascule `Mod+Z` (vers les lignes 760-790) : elle traite déjà le cas `PseudoMaximized`.
  - Crochets existants : `EVENT_SYSTEM_FOREGROUND`, `MOVESIZESTART/END`, `OBJECT_LOCATIONCHANGE`, etc.
- `src/SplitScreen.Core/WindowState.cs` (`WindowRecord` : `PseudoMaximized`, `PseudoRestoreRect`, `LastNormalRect`),
  `Config.cs` (`AppConfig`, `CurrentVersion = 1`, `Migrate`), `Hotkeys.cs` (`HotkeyAction`, `DefaultHotkeys`).
- `src/SplitScreen.App/UI/Overlays.cs` : `OverlayWindow` (superposition qui ne prend pas le focus, en pixels
  physiques). Attention : elle a `WS_EX_TRANSPARENT`, donc elle ignore les clics. Le bouton doit, lui, recevoir
  les clics.
- `UI/AppCommands.cs` (`SetMaximizeInZone`), `UI/Pages.cs` (page Options), `UI/TrayController.cs`
  (case « Agrandir dans la zone »).
- Pile : C# / .NET 10, WinForms en Per-Monitor V2, P/Invoke `DllImport` écrits à la main, interface en français.
- Machine de l'utilisateur : un écran 5120×1440 et un écran vertical 1050×1680 (deux DPI possibles).

## Décisions déjà prises (ne pas les remettre en cause sans mesure qui le justifie)

1. **Agrandir dans la zone par le bouton = pseudo-agrandissement, pour toutes les applications.**
   La fenêtre reste à l'état normal et prend exactement la taille de la zone (`WindowOps.PlaceVisible`). Raison :
   le bouton natif continue alors d'afficher « Agrandir », et un clic dessus donne bien l'écran entier.
   - Avec un vrai agrandissement (`WS_MAXIMIZE`), le bouton natif afficherait « Restaurer ». Pour passer à l'écran
     entier, il faudrait deux clics.
   - En contrepartie, la fenêtre garde ses coins arrondis et ses bords redimensionnables. C'est acceptable.
   - Si une application du jeu de test se comporte mal en pseudo-agrandissement (dépassement, taille imposée),
     signale-la. Ne change pas d'approche globale sans mesure.
2. **Le bouton est une fenêtre superposée de SplitScreen.** On ne modifie pas la barre de titre de l'application :
   l'injection de DLL est exclue (voir ARCHITECTURE.md).
3. **Il n'y a qu'un seul bouton à la fois**, sur la fenêtre au premier plan. Pas de bouton sur les fenêtres
   inactives.

## Spécification

### Réglage (remplace le booléen `maximizeInZone`)
- Nouvelle clé `maximizeMode`, avec trois valeurs :
  - `"Button"` (défaut) : comportement décrit dans ce prompt ;
  - `"Native"` : comportement actuel, Agrandir = zone, sans bouton ;
  - `"Off"` : Agrandir = écran entier, sans bouton.
- Migration de la configuration de la version 1 vers la version 2 : `maximizeInZone: false` devient `"Off"`,
  `true` devient `"Button"`. Teste la migration.
- La page Options et le menu de l'icône proposent ce choix en trois options exclusives. Les libellés doivent être
  clairs pour un non-technicien.

### Quelles fenêtres reçoivent le bouton
Toutes ces conditions doivent être remplies :
- la fenêtre est au premier plan et gérable (`WindowFilter`, règles « Ignore », processus ignorés) ;
- elle a `WS_MAXIMIZEBOX` ;
- elle n'est pas réduite et n'est ni en plein écran ni zoomée (`Mod+Entrée`) ;
- SplitScreen n'est pas en pause ;
- son moniteur a des zones (`HasZones`) ;
- sa largeur visible permet de placer le bouton sans masquer le titre (seuil à fixer et justifier, par exemple
  ≥ 4 largeurs de bouton).

Le bouton est caché pendant un déplacement ou un redimensionnement (`MOVESIZESTART` → `MOVESIZEEND`), puis il
réapparaît à la bonne place.

### Position et apparence
- Le bouton est collé à gauche du bouton Réduire, avec la même hauteur et la même largeur que les boutons natifs
  de cette fenêtre, au DPI de son moniteur.
- Ordre de détection à évaluer :
  1. `DwmGetWindowAttribute(DWMWA_CAPTION_BUTTON_BOUNDS)` ;
  2. `WM_GETTITLEBARINFOEX` ;
  3. une heuristique géométrique : bord visible droit (`DWMWA_EXTENDED_FRAME_BOUNDS`) moins trois boutons de
     46 px à 96 ppp, mis à l'échelle. Ses constantes sont propres à une famille de fenêtres (classe standard,
     `Chrome_WidgetWin_*`, `ApplicationFrameWindow`, WinUI) et vivent dans Core, avec des tests.
- UI Automation n'est permise que sans nouvelle dépendance NuGet. Si elle passe par `UseWPF`, mesure d'abord le
  surcoût sur la taille de l'exe publié et la mémoire au repos, puis justifie ton choix en trois lignes au plus.
- Apparence : le style des boutons de légende de Windows 11 (fond au survol et à l'appui, clair ou sombre selon
  le thème). Le glyphe est dessiné : un cadre dont un quart est plein pour l'état « agrandir dans la zone »,
  un autre glyphe pour « restaurer ».
- Info-bulle « Agrandir dans la zone » ou « Restaurer la taille », et nom accessible équivalent.
- Superposition : pas d'activation au clic (`WS_EX_NOACTIVATE`, `MA_NOACTIVATE`), pas de `WS_EX_TRANSPARENT`,
  toujours au premier plan tant que la fenêtre cible est au premier plan, et cachée dès qu'elle ne l'est plus.
  Elle ne vole jamais le focus : la fenêtre cible reste active après un clic.

### Comportement

| Geste | Résultat (mode `"Button"`) |
|---|---|
| Clic sur le bouton, fenêtre flottante | Pseudo-agrandie dans sa zone, en mémorisant la taille flottante (`PseudoRestoreRect`). Zone choisie avec la règle actuelle `ResolveAssignment`. |
| Clic sur le bouton, fenêtre agrandie dans la zone | Retour à la taille flottante mémorisée. |
| Clic sur le bouton, fenêtre vraiment agrandie (écran entier) | Restaurée, puis pseudo-agrandie dans sa zone. La taille flottante mémorisée est celle d'avant l'agrandissement. |
| Agrandir natif, double-clic sur la barre de titre, `Win+↑` | Écran entier, comme sans SplitScreen : le moteur ne touche plus aux fenêtres agrandies. |
| Agrandir natif depuis l'état « agrandie dans la zone », puis Restaurer | Écran entier, puis retour à l'état « agrandie dans la zone ». Windows restaure le rectangle normal, qui est la zone. L'état doit être reconnu comme tel. |
| Glisser par la barre de titre | Sort de l'état et reprend la taille flottante (`LeavePseudoMaximize`, déjà en place). |
| Redimensionner par un bord | Sort de l'état ; la fenêtre reste flottante à sa nouvelle taille. |
| Nouveau raccourci `Mod+M` (action `MaximizeInZone`) | Même effet que le bouton, sur la fenêtre active. Il est modifiable dans la page Raccourcis. |

- Inchangés : plein écran F11 dans la zone (`fullscreenInZone`), zoom `Mod+Entrée`, bascule `Mod+Z`.
  - Avec `Mod+Z`, une fenêtre agrandie dans la zone passe à l'écran entier et y revient.
  - Les fenêtres agrandies dans la zone suivent les changements de disposition, de marge et d'écrans.
- Règles par application `maximize: true` et espaces de travail (`SnapshotEntry.Maximized`) : en mode
  `"Button"`, « agrandie » signifie « agrandie dans la zone », par le même chemin de code que le bouton.
- Arrêt de SplitScreen (`ReleaseWindows`) : les fenêtres agrandies dans une zone sont agrandies sur l'écran entier,
  comme aujourd'hui.
- Fenêtre administrateur alors que SplitScreen n'est pas élevé : le clic échoue et donne la notification unique
  existante (`ReportDenied`). Pas d'erreur silencieuse.
- Mode `"Native"` : comportement 1.1.0 strictement inchangé. Les tests de non-régression doivent le prouver.

## Contraintes

- WinForms, aucune nouvelle dépendance NuGet (voir l'exception UI Automation ci-dessus).
- Toute logique pure va dans `SplitScreen.Core`, avec des tests xUnit : décision d'afficher le bouton, calcul de
  sa position (heuristique et mise à l'échelle DPI), transitions d'état du tableau ci-dessus, migration de
  configuration. La couverture du cœur doit rester ≥ 90 %.
- Le moteur reste idempotent : nos propres `SetWindowPos`, y compris ceux du bouton, ne déclenchent aucune
  boucle. Le limiteur anti-combat reste actif.
- Ne casse ni `scripts/smoke-test.ps1`, ni `scripts/app-test.ps1`, ni le menu de l'icône, ni les raccourcis.
- Scripts `.ps1` en UTF-8 avec BOM, en respectant les pièges listés dans `CLAUDE.md`.
- **Tests silencieux** : l'utilisateur doit pouvoir continuer à travailler pendant la mesure et les tests de cette
  fonction. Interdits : `SendInput`, `keybd_event`, `SetCursorPos`, et toute capture de l'écran entier.
  - Agrandir, restaurer : `PostMessage(WM_SYSCOMMAND, SC_MAXIMIZE / SC_RESTORE)`.
  - Clic sur le bouton : message `WM_LBUTTONDOWN/UP` posté à la superposition, ou commande interne.
  - Captures d'écran : `PrintWindow(PW_RENDERFULLCONTENT)` de la fenêtre seule.
  - La condition « fenêtre au premier plan » peut être contournée par une option de test (par exemple
    `--test-caption <hwnd>`) pour ne pas voler le focus.
  - Fenêtres de test : profil temporaire pour les navigateurs, placées sur un écran choisi par paramètre, fermées
    à la fin.
  - Seul `smoke-test.ps1` (glisser à la souris) reste interactif.
- Pas de commit, de push ni d'action hors du dossier projet sans accord explicite.

## Critères de réussite (mesurés, pas supposés)

- Sur Explorateur, Notepad, Calculatrice (UWP), Terminal, Brave, Chrome et Edge, sur les deux écrans :
  - le bouton est aligné à ±2 px sur les boutons natifs (preuve par capture d'écran) ;
  - le clic agrandit dans la zone, puis restaure ;
  - le bouton Agrandir natif donne l'écran entier.
- Le bouton apparaît moins de 100 ms après l'activation d'une fenêtre et réapparaît moins de 100 ms après la fin
  d'un déplacement.
- CPU au repos inchangé. Mémoire au repos à +3 Mo au plus.
- Cliquer sur le bouton ne change pas la fenêtre active. La fenêtre de SplitScreen ne reçoit jamais le bouton.
- Une configuration 1.1.0 existante est migrée sans perte, et sa copie `.bak` est conservée.
- Build sans avertissement, tests unitaires verts, `smoke-test.ps1` et `app-test.ps1` verts. `app-test.ps1` est
  étendu au bouton, en mode silencieux : clic posté au bouton, puis vérification du rectangle obtenu. Ses
  `keybd_event` actuels (`Win+↑`) sont remplacés par `WM_SYSCOMMAND`.

## Méthode et livrables

1. **Phase 0, mesure (avant toute implémentation)** : écris un petit script en lecture seule (aucune entrée simulée) qui journalise,
   pour chaque application du jeu de test, le rectangle des boutons natifs obtenu par chaque méthode de
   détection. Compare ces résultats aux captures d'écran, retiens l'ordre de repli et note-le dans `ARCHITECTURE.md`
   (section « Bouton de légende » : détection, cycle de vie de la superposition, états).
2. Implémente : Core et tests d'abord, puis le moteur, puis la superposition, puis les réglages (Options, menu de
   l'icône, Raccourcis).
3. Vérifie chaque application du jeu de test par une capture (BitBlt avec CAPTUREBLT, comme dans les scripts
   existants), en thème clair et en thème sombre, et corrige les décalages.
4. Mets à jour `README.md` (bouton, `maximizeMode`, `Mod+M`, limites connues) et `CHANGELOG.md` (version 1.2.0),
   puis passe `<Version>` à 1.2.0 dans le `.csproj`.
5. Tranche toi-même les choix courants. Ne pose une question que si deux interprétations mènent à des travaux
   réellement différents, et donne alors ta recommandation.

## Compte rendu attendu

En français et concis :
- ce qui fonctionne, vérifié et mesuré, application par application ;
- les applications où le bouton est mal placé ou absent, et pourquoi ;
- les écarts par rapport à ce prompt et leur raison ;
- les résultats des tests.
