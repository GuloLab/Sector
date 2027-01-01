# Architecture — Sector

## Modules Rust (2.0.0 — architecture S2)

| Crate / Dossier | Rôle | Dépendances clés |
|---|---|---|
| `crates/sector-core` | Cœur pur : géométrie, dispositions, calcul des zones, voisinage, état de fenêtre, raccourcis, configuration JSON/JSONC + migration `SplitScreen`, 9 langues `i18n` embarquées, logique fond d'écran & mise à jour. | `serde`, `serde_json`, `sha2`, `ureq` (`native-tls` Win / `rustls` non-Win), `zip` |
| `crates/sector-engine` | Moteur (`ZoneEngine`), `HotkeyManager`, `DragDetector`, `WallpaperService`, `AppCommands`, journal, traits `Platform` et `AppHost`. | `sector-core`, `chrono` |
| `crates/sector` (Windows) | Démon natif Win32 (`windows-rs 0.62`, CRT statique `+crt-static`), `CaptionButton`, `Overlays`, `Tray`, `Wallpaper` SIMD (`fast_image_resize` + `rayon`), `Updater`, `ProcessRedirectionTrustPolicy` et UI éphémère `wry 0.58` (WebView2, données dans `%LOCALAPPDATA%\Sector\WebView2`). | `sector-core`, `sector-engine`, `windows`, `wry`, `fast_image_resize`, `image`, `rayon` |
| `crates/sector` (Linux) | Démon natif X11 (`x11rb`: RandR, EDID, XInput2, XShape, `XGrabKey`), KWin Wayland (`zbus` + `sector.qml`), GNOME Wayland (`zbus` + `extension.js`), instance unique (`flock` + socket Unix), boucle `poll()` zéro réveil au repos et fenêtre UI enfant éphémère (`--ui-window`). | `sector-core`, `sector-engine`, `x11rb`, `zbus`, `libc` |
| `installer/sector.iss` | Installeur Windows Inno Setup 6 (`Sector-<ver>-win-x64-setup.exe`), 8 langues, arrêt propre `--exit` avant mise à niveau/désinstallation. | Inno Setup 6 |

> Les projets `.NET 10` d'origine (`src/`, `tests/`, `Sector.slnx`) sont conservés à titre de référence jusqu'à validation finale.

## Modules .NET (référence historique 1.8.1)

| Projet | Rôle | Dépendances |
|---|---|---|
| `src/Sector.Core` | Cœur pur : géométrie, dispositions, calcul des zones en pixels, voisinage directionnel, affectation fenêtre→zone, état de bascule/zoom, raccourcis (analyse), configuration JSON + migration. | aucune (net10.0) |
| `src/Sector.Engine` | Moteur (`ZoneEngine`), raccourcis (`HotkeyManager`), commandes (`AppCommands`), journal, contrats `IPlatform` et `IAppHost`. | Core (net10.0) |
| `src/Sector.App` | Adaptateur Windows (`Native/WindowsPlatform`, P/Invoke `DllImport` écrits à la main), superpositions, icône de notification, éditeur, fenêtre principale. | Core, Engine, WinForms |
| `src/Sector.Desktop` | Application Linux : adaptateurs X11 (`X11/X11Platform`, P/Invoke écrits à la main), KDE (`KWin/KWinPlatform`) et GNOME (`Gnome/GnomePlatform`), icône, superpositions, éditeur et fenêtre principale en Avalonia. | Core, Engine, Avalonia 12 |
| `tests/Sector.Core.Tests` | Tests unitaires xUnit du cœur. | Core |
| `tests/Sector.Engine.Tests` | Scénarios du moteur et des fonds d'écran sur un bureau simulé (`FakePlatform`), déplacements immédiats et différés. | Engine |
| `tests/Sector.App.Tests` | Composition des fonds d'écran (GDI+, WIC), vers des fichiers temporaires. Windows seulement. | App |

## Plateforme

- **`IPlatform`** est la seule porte du moteur vers le système : événements de fenêtres, écrans, placement,
  superpositions, raccourcis, minuteurs, démarrage automatique. Les identifiants de fenêtres et d'écrans sont des `nint`
  opaques. `IAppHost` couvre ce que les commandes demandent à l'application (fenêtres, configuration, arrêt).
- **`Features`** annonce ce que la plateforme sait faire. Sans `NativeMaximizeInZone`, le mode « Native » se comporte
  comme « Button » ; sans `CaptionButton`, `Seamless` ou `FullscreenInZone`, la fonction est inactive. `MoveMaximized`
  (Windows) dit si une fenêtre agrandie accepte d'être déplacée ; sinon, « dans la zone » passe toujours par la fenêtre
  normale à la taille de la zone (`PseudoMaximized`).
- **`SettleDelayMs`** : 0 sous Windows, où `SetWindowPos` est synchrone et où le résultat est vérifié aussitôt. Ailleurs,
  le placement est une demande : `ZoneEngine.Settle` attend que la cible soit atteinte, ou l'échéance, avant de
  conclure à un refus. D'ici là, les positions intermédiaires ne déclenchent aucune correction et ne consomment pas le
  limiteur.
- **Unités** : celles de la plateforme. `Dpi` vaut 96 là où elle travaille déjà en unités logiques, sinon la marge serait
  mise à l'échelle deux fois.
- L'instance unique reste dans chaque application, le moteur n'en a pas besoin : `FindWindow` et `PostMessage` sous
  Windows (`MessageWindow`), fichier verrouillé et canal nommé .NET sous Linux (`SingleInstance`), une instance par écran X.

## Adaptateur X11 (`Sector.Desktop`)

- **Une connexion, aucun sondage** : le descripteur de la connexion X réveille l'application. Les événements viennent de la
  racine (`_NET_CLIENT_LIST_STACKING`, `_NET_ACTIVE_WINDOW`, XRandR, zone de travail) et de chaque fenêtre gérée.
- **Placement** : `_NET_MOVERESIZE_WINDOW`, cadre (`_NET_FRAME_EXTENTS`) et ombre dessinée par l'application
  (`_GTK_FRAME_EXTENTS`) compris. Le gestionnaire de fenêtres applique l'ordre en 1 à 35 ms ; `SettleDelayMs` vaut 150.
- **Fenêtre agrandie** : openbox, xfwm4 et metacity ignorent un déplacement ; d'où `PseudoMaximized`. Une fenêtre en plein
  écran ne peut pas non plus être limitée à une zone : `FullscreenInZone` est absent.
- **Glisser** : X11 ne le signale pas. `DragDetector` (Engine) le déduit du bouton de souris enfoncé (XInput2, événements
  bruts), du pointeur qui bouge et de la fenêtre qui change de place ou de taille.
- **Raccourcis** : `XGrabKey` sur quatre variantes (Verr Num, Verr Maj). `config.json` garde la forme `Ctrl+Alt+Win` ; seul
  l'affichage dit « Super » (`Host.WinKey`).
- **Écran débranché** : le gestionnaire déplace les fenêtres avant que Sector connaisse les nouveaux écrans.
  `ZoneEngine.IsDisplaced` évite de prendre ce déplacement pour un geste de l'utilisateur ; la fenêtre garde sa zone.
- **Superpositions** : fenêtres Avalonia hors gestionnaire (*override-redirect*), transparentes aux clics (XShape), sans focus.
- **Arrêt brutal** : rien à réparer, une fenêtre placée par Sector est une fenêtre normale.

## Adaptateurs Wayland : base commune `ScriptPlatform`

Sous Wayland, seul le compositeur peut lire et placer les fenêtres. Un script logé dans le compositeur (KWin, GNOME Shell)
exécute les ordres, décrit le bureau après chaque changement (même format JSON des deux côtés) et dessine les superpositions,
sans aucune règle de zone. `ScriptPlatform` tient la copie du bureau, la traduit en événements du moteur et produit les ordres ;
chaque bureau n'apporte que le transport, les raccourcis, les modificateurs et ses capacités (`Features`).

## Adaptateur KWin (`Sector.Desktop/KWin`, KDE Plasma 6 sous Wayland)

`KWinPlatform` fait charger à KWin `sector.qml`, un script sans règle de zone.

```
moteur ─ IPlatform ─ KWinPlatform ══ D-Bus de session ══ sector.qml (dans KWin)
                         │   ordres : réponse à « Next », qui attend (vide toutes les 20 s)
                         │   état : appel « State », un lot après chaque changement
                         ├─ GlobalShortcuts ── kglobalaccel (raccourcis)
                         └─ WaylandKeys ────── keystate, disposition du clavier
```

- **Canal** : un script KWin sait appeler D-Bus, pas être appelé. Il appelle donc `Next`, et la réponse n'arrive que lorsqu'un
  ordre existe : 1 à 8 ms jusqu'au placement, aucun réveil à vide hormis une réponse toutes les 20 s (D-Bus abandonne à 25 s).
- **État** : le script envoie les fenêtres changées, l'ordre d'empilement, la fenêtre active, le curseur et les écrans. Le
  moteur lit cette copie. Un raccourci passe par le script avant d'atteindre le moteur : l'état est alors exact.
- **Cycle de vie** : le fichier QML, écrit dans `XDG_RUNTIME_DIR`, est supprimé dès sa lecture. À l'arrêt, les derniers ordres sont
  exécutés puis le script confirme et se retire. Si l'application disparaît, l'appel `Next` échoue : le script rend l'écran entier
  aux fenêtres agrandies ou en plein écran dans une zone, puis se retire.
- **Sécurité** : le script ne connaît que le nom D-Bus unique de l'application, et l'application n'accepte que les appels du
  processus qui possède `org.kde.KWin`. Aucun nom public à usurper.
- **Raccourcis** : demandés à kglobalaccel par l'application et non par le script, car KDE mémorise la touche d'un script et
  ignorerait ensuite celle choisie dans Sector. KDE raisonne en caractères : sur un clavier AZERTY, `Mod+1` est donc
  enregistré deux fois, avec `1` et `&`. La disposition du clavier vient de libxkbcommon.
- **Glisser** : KWin annonce le début et la fin. Les touches viennent du protocole `org_kde_kwin_keystate` ; une touche compte encore
  100 ms après son relâchement, car l'ordre d'arrivée entre Wayland et D-Bus n'est pas garanti.
- **Tuiles de KWin** : elles utilisent aussi Maj+glisser, et s'appliquent parfois après l'ordre de Sector. `put` sort la
  fenêtre de la tuile et répète l'ordre ; l'aperçu de KWin est masqué pendant le glisser.
- **Agrandi et plein écran** : KWin garde ces états quand la taille change, d'où `MoveMaximized` et `FullscreenInZone`.
- **Unités** : KWin compte en unités logiques ; `Dpi` vaut 96.
- **Superpositions** : fenêtres QML dessinées par le script, transparentes aux clics. Une fenêtre Avalonia passerait par
  Xwayland, sans position fiable entre des écrans d'échelles différentes.
- **Redémarrage de KWin** : Xwayland s'arrête avec lui, donc l'interface Avalonia et Sector aussi.

## Adaptateur GNOME (`Sector.Desktop/Gnome`, GNOME 50 et 51 sous Wayland)

GNOME Shell ne charge pas de script à la volée : il faut une extension, `sector@gulolab.fr` (`extension.js`, format ESM,
sans règle de zone), livrée dans l'exécutable.

```
moteur ─ IPlatform ─ GnomePlatform ══ D-Bus de session ══ extension.js (dans GNOME Shell)
                         │   ordres : appel « Run » de /fr/gulolab/Sector
                         │   état : appel « State » en retour, vers le seul détenteur du nom fr.gulolab.Sector
                         └─ raccourcis : « Grab » / « Ungrab » (grab_accelerator de Mutter)
```

- **Installation** : au démarrage, `Hello` donne la version de l'extension en marche. Absente ou ancienne, Sector propose de
  la copier dans `~/.local/share/gnome-shell/extensions` et l'inscrit dans `enabled-extensions` : GNOME ne lit une nouvelle
  extension qu'à l'ouverture de session. Désactivée, Sector propose de la réactiver (`EnableExtension`), sans nouvelle session.
- **Lien** : l'extension suit le nom D-Bus `fr.gulolab.Sector`, pris par l'application. Dès qu'il apparaît, elle décrit tout le
  bureau ; dès qu'il disparaît (arrêt propre ou brutal), elle efface les superpositions et lâche les raccourcis. Elle n'accepte
  d'ordre que de ce détenteur, et l'application n'accepte d'état que du processus qui possède `org.gnome.Shell`.
- **Verrouillage de l'écran** : GNOME désactive les extensions, puis les réactive. L'extension retrouve le nom et renvoie la liste
  complète des fenêtres (`all`) ; l'application oublie celles qui ont disparu et redemande ses raccourcis.
- **Raccourcis** : `grab_accelerator` raisonne en touches physiques : `Mod+1` marche aussi en AZERTY, sans double enregistrement.
- **Glisser** : Mutter annonce le début et la fin (`grab-op-begin`, `grab-op-end`) mais pas les touches. Le temps du geste
  seulement, l'extension lit pointeur et modificateurs toutes les 30 ms et n'envoie l'état que s'ils changent ; rien au repos.
- **Agrandi et plein écran** : Mutter refuse de changer la taille d'une fenêtre agrandie ou en plein écran. Comme sous X11,
  `NativeMaximizeInZone` seul : « agrandir dans la zone » donne une fenêtre normale à la taille de la zone.
- **Superpositions** : widgets St ajoutés à `Main.layoutManager.uiGroup`, non réactifs ; refaits à chaque changement.
- **Arrêt de GNOME Shell** : Xwayland s'arrête avec lui, donc Sector aussi.

Une autre session Wayland (Sway…) affiche un message et s'arrête.

## Flux d'événements

```
SetWinEventHook (hors contexte, thread UI)          RegisterHotKey → WM_HOTKEY
  FOREGROUND / MOVESIZESTART|END / MINIMIZE*         │
  OBJECT_SHOW|DESTROY / OBJECT_LOCATIONCHANGE        │
        ▼                                            │
  WindowsPlatform ──► WindowChanged                  ▼
        │                                     ZoneEngine.OnHotkey(action)
  WindowFilter (gérable ?) ──non──► ignoré            │
        │ oui                                          │
        ▼                                              ▼
  ZoneEngine.Evaluate ──► agrandie ? plein écran sans bordure ?
        │ cible = zone(fenêtre) [+ marges invisibles mesurées]
        ▼
  ZoneEngine.Apply (idempotent : rien si déjà à la cible ; limiteur anti-combat)
```

- **Agrandir dans la zone** : la fenêtre reste *réellement* agrandie (`WS_MAXIMIZE`) et est déplacée par
  `SetWindowPos` sur la zone, gonflée des marges que Windows place hors écran (mesurées lors de
  l'agrandissement natif : `rect_fenêtre − zone_de_travail`). « Restaurer » reste géré par Windows.
- **Plein écran sans bordure** (F11, lecteurs) : fenêtre non agrandie, sans `WS_CAPTION`, couvrant
  exactement le moniteur → ramenée à la zone. Plein écran exclusif D3D (`SHQueryUserNotificationState`) ignoré.
- **Idempotence = garde anti-boucle** : nos propres `SetWindowPos` génèrent des événements ; si le rectangle
  est déjà la cible, rien n'est fait. Une application qui « combat » (> 6 corrections / 2 s) est laissée
  tranquille 5 s et journalisée.
- **Arrêt** : les fenêtres agrandies dans une zone sont remises en écran entier (`ReleaseWindows`).
- **Zoom / bascule globale** : enregistrements par fenêtre (Core `WindowStateStore`) ; une fenêtre zoomée
  est exclue de l'application des zones ; un moniteur suspendu se comporte comme une zone unique.

## Fenêtre principale

```
Menu de l'icône ─┐                       ┌─► ZoneEngine (SetLayout, ToggleZones, ApplyConfigChange, Paused…)
                 ├─► AppCommands ────────┼─► HotkeyManager (RegisterAll, Suspend, IsAvailable)
MainForm/pages ──┘  (seul service        └─► IAppHost.SaveConfig (écriture atomique) puis StateChanged
                     d'actions)
ZoneEngine.StateChanged ──► TrayController (icône pause) + MainForm ─(minuteur 100 ms)─► page.Reload()
```

- **Pages** (`UI/Pages.cs`, `UI/Pages2.cs`) : Accueil, Écrans et dispositions, Raccourcis, Règles, Espaces de
  travail, Fonds d'écran (`UI/WallpaperPage.cs`, si la plateforme a `Wallpaper`), Options. Construites à la première visite (mise en page suspendue : ≤ 20 ms), rechargées à chaque
  `StateChanged` ; un drapeau `Loading` empêche les contrôles de réécrire la configuration pendant le rechargement.
- **Cycle de vie** : une seule `MainForm`, libérée à la fermeture (rien ne tourne quand elle est fermée) ;
  taille, position et page dans `ui-state.json`. Relancer l'exe poste `Sector.Open` à l'instance existante
  (`AllowSetForegroundWindow` pour qu'elle puisse passer au premier plan).
- **Ouverture au lancement** (`Startup.OpensWindow`, Core) : la fenêtre s'ouvre, sauf si l'argument `--startup` est présent et
  `startMinimized` vrai, ou avec `--editor` ou `--config` seuls. Clé `Run`, tâche planifiée et fichier `autostart` de Linux
  passent cet argument ; ceux d'une version antérieure sont complétés au lancement.
- **Capture de raccourci** (`HotkeyBox`) : les touches sont prises avant la navigation (`PreProcessMessage`),
  les raccourcis de Sector sont désenregistrés pendant la capture puis réenregistrés.
- **Logique pure dans Core** (`UiLogic.cs`, `MainPages.cs`, `ScreenLogic.cs`, `LayoutDraft.cs`) : libellés, capture,
  conflits, validation des règles, opérations sur les dispositions et espaces, mise à l'échelle des aperçus, état de la
  fenêtre, pages et entrées de recherche, opérations de l'éditeur. Partagée par les deux interfaces.
- **Version Avalonia** (`Sector.Desktop/UI`) : mêmes pages, mêmes textes, mêmes `AppCommands`. Rendu logiciel, car
  l'interface est statique et les pilotes OpenGL coûteraient des dizaines de Mo.
- **Thème** (`UI/Widgets.cs`) : `Application.SetColorMode(System)` (`SECTOR_THEME=light|dark` l'impose pour
  les tests). `Theme` est le système de design : jetons de couleur clair/sombre, accent Windows (`AccentPalette`,
  repli bleu si contraste < 4,5:1), polices Segoe UI Variable / Segoe Fluent Icons, rayons. Contrôles dessinés
  (`FluentButton`, `ToggleSwitch`, `CardPanel`, `SettingRow`, `FieldFrame`, `InfoBar`…) dérivés de `Control`, car
  les boutons natifs ignorent le dessin en mode sombre ; menus via `FluentMenu` (`UI/TrayController.cs`).
- **Recherche** : `SettingsSearch` (Core) classe les entrées sans tenir compte de la casse ni des accents ;
  `Page.Reveal` fait défiler jusqu'au réglage et lui donne le focus.

## Bouton de légende (« Agrandir dans la zone », 1.2)

```
WinEvent (FOREGROUND, LOCATIONCHANGE, MOVESIZE*, MINIMIZE*, HIDE…) ────┐
StateChanged (pause, disposition, configuration), thème ───────────────┼─► ZoneEngine.RefreshCaption : caché aussitôt
                                                                       │     300 ms sans changement ─► SettleCaption
                                                                       │     CaptionButtonLogic.ShouldShow / Place (Core)
                                                                       ▼
                                          CaptionButtonOverlay (UI/CaptionButton.cs) ─clic─► ToggleZoneMaximize
```

- **Détection de la position** (mesurée sur les fenêtres ouvertes avant implémentation) :
  `DWMWA_CAPTION_BUTTON_BOUNDS` est exact pour les fenêtres classiques (Explorateur, Notepad, Terminal, Calculatrice) ;
  bord droit de ces boutons − 140 px à 96 ppp (47 + 46 + 47). Chromium/Electron dessinent leurs boutons : DWM y
  renvoie une largeur nulle ou un rectangle faux ; bord droit visible − 137 px (45 + 46 + 46, mesuré par UI
  Automation sur Brave et Antigravity). `WM_GETTITLEBARINFOEX` n'apporte rien de plus (et passe par un
  `SendMessage` vers l'application) ; UI Automation, exact pour Chromium, est écarté de l'application : il
  active l'arbre d'accessibilité de Chromium (coût CPU/mémoire dans le navigateur). Il sert de référence dans
  `app-test.ps1`.
- **États** : agrandie dans la zone = `PseudoMaximized` (fenêtre normale à la taille de la zone,
  `PseudoRestoreRect` = taille libre). Agrandir natif depuis cet état : écran entier, l'état est conservé, et
  Restaurer rend le rectangle normal… qui est la zone. Glisser ou redimensionner y met fin (`EndDrag`).
- **Affichage** : tout changement de la fenêtre active cache le bouton, et il ne revient que sur une fenêtre immobile depuis
  300 ms. Les animations de Windows (283 à 297 ms mesurées) n'envoient aucun événement : le bouton arrivait avant l'image de la
  fenêtre. Ce second examen rattrape aussi les activations annoncées trop tôt, quand `GetForegroundWindow` rend encore 0 ou
  l'ancienne fenêtre.
- **Activations non annoncées** : Windows omet parfois `EVENT_SYSTEM_FOREGROUND` (premier clic sur le bureau), sans événement de
  focus non plus ; un témoin indépendant de Sector ne les reçoit pas davantage. La fenêtre active est donc relue toutes les 100 ms,
  tant que le bouton est affiché (processeur : 16 ms au plus en 5 s).
- **Superposition** : fenêtre à transparence par pixel (`UpdateLayeredWindow`), où seuls le glyphe et le voile de survol sont
  dessinés. Le fond garde une opacité de 1/255 pour recevoir les clics. L'écran est lu une fois, bouton caché, pour choisir un
  glyphe clair ou foncé ; un fond opaque n'est mis que si un titre, un onglet ou un bouton de l'application passe dessous. Cette
  lecture se fait hors du thread de l'interface : elle a pris jusqu'à 516 ms dans la VM.
- **Empilement** : `WS_EX_NOACTIVATE` + `MA_NOACTIVATE` (la cible reste active), juste au-dessus de la cible et sous les autres
  fenêtres toujours visibles. Pas de propriétaire dans l'autre processus : les files de messages seraient liées, et une
  application figée figerait Sector. Pas de `Form.TopMost` : WinForms donnerait le focus au bouton à chaque affichage.
- **Limite** : une application qui change seule de couleur, sans changer le thème de Windows, garde l'ancien glyphe jusqu'au
  prochain changement de sa fenêtre.
- **Tests silencieux** : le message enregistré `Sector.CaptionTarget` (wParam = fenêtre, 0 = premier plan)
  impose la cible du bouton et des raccourcis sans voler le focus (accepté seulement si Sector est lancé avec `--verbose`, comme
  par `app-test.ps1` et `smoke-test.ps1 -Silent`) ; le bouton porte le titre `Sector.CaptionButton`.

## Fonds d'écran

```
AppCommands.EditWallpaper ─► StateChanged ─┐            ┌─► ComposeBackground (WallpaperComposer) ─► PNG par écran
écrans, configuration rechargée ───────────┤            │
échéance du diaporama, plage horaire ──────┼─► WallpaperService ─► SetBackground / RestoreBackground (DesktopWallpaper)
ConditionsChanged (thème, veille, batterie)┘            └─► wallpaper-state.json (fond d'origine, images posées, diaporamas)
Registre HKCU\Control Panel\Desktop ─► BackgroundChanged ─► changé hors de Sector ? il n'y touche plus
```

- **Calcul dans Core** (`Wallpaper.cs`) : une *surface* est une image sur un écran, étendue sur plusieurs, ou sur tous ceux
  qui n'en ont pas d'autre. `WallpaperLogic.Plan` donne, pour chaque écran, où dessiner l'image. L'aperçu de la page et
  l'image finale passent par ce même calcul et le même dessin.
- **Emplacements** : un écran, un groupe étendu ou une zone. Un emplacement reçoit une image fixe, ou celle d'un diaporama.
- **Diaporama et déclencheurs dans Core** (`WallpaperShow.cs`) : fonctions pures, l'heure et le hasard sont des paramètres.
  L'ordre au hasard trie sur une empreinte du nom : une image ajoutée ou retirée ne dérange pas le tour en cours, et seule
  la dernière clé est enregistrée.
- **Service dans Engine** (`WallpaperService.cs`) : décide sur le thread du moteur, travaille en arrière-plan. Un nouveau
  réglage annule la composition en cours. Une image inchangée n'est pas refaite. Un écran dont l'image est illisible garde
  son fond, et la page dit pourquoi.
- **Images en ligne** : `WallpaperOnline.cs` (Core) télécharge et contrôle, `WallpaperService` décide quand et garde la
  dernière image dans `wallpaper\en-ligne`. Le téléchargement est à part de la composition : un site lent ne retient pas les
  autres écrans, et l'image est appliquée une fois sur le disque.
- **Windows dans App** : `DesktopWallpaper` (COM `IDesktopWallpaper`), `WallpaperComposer` (GDI+), `WicImage` (WIC, pour les
  formats que GDI+ ne lit pas).
- **Fond d'origine** : lu et écrit sur disque, images copiées, avant toute modification. Désactiver le rétablit, sauf si
  l'utilisateur en a choisi un autre dans Windows entre-temps. Quitter Sector laisse le fond en place.
- **Un seul fond pour tous les bureaux virtuels** : l'API publique ne permet pas mieux.

Décisions :

- **PNG, un par écran, à sa taille exacte** : seul format affiché sans perte. Un nom neuf à chaque fois.
- **Pas d'interdiction contournée** : l'API ignore la stratégie « Empêcher de modifier l'arrière-plan » ; Sector la lit
  et s'abstient.
- **Pas de lutte** : un changement extérieur n'est jamais écrasé. *Reprendre la main* est un geste de l'utilisateur.
- **Un seul minuteur**, armé sur la prochaine échéance ; aucun quand rien n'est à faire. Le plein écran exclusif n'émet pas
  d'événement : il est regardé de nouveau chaque minute, seulement une fois l'heure passée.
- **Déclencheurs évalués quand l'état change**, jamais quand la liste change : un choix fait à la main reste.
- **Le Registre signale les changements extérieurs** : `IDesktopWallpaper` n'envoie aucun `WM_SETTINGCHANGE`. La lecture
  attend 500 ms, Windows pouvant répondre l'ancienne image juste après.
- **Profil importé = donnée non fiable** : valeurs bornées, chemins réseau retirés (les ouvrir enverrait l'identité Windows
  de l'utilisateur au serveur désigné).
- **Aucune connexion sans choix explicite** : seul `Arm` lance un téléchargement, donc jamais fonction désactivée, fond repris
  dans Windows ou source absente du profil actif et des écrans présents. L'import et l'export retirent les sources en ligne.
- **Une réponse par jour et par source**, bonne ou mauvaise ; nouvel essai après 30 minutes seulement si le serveur n'a pas
  répondu. Le jour commence à 6 h UTC, la NASA publiant en principe vers minuit, heure de
  Washington. L'image de la NASA demande deux
  requêtes : la liste, puis l'image.
- **NASA** : `science.nasa.gov/wp-json/wp/v2/apod-basic`, sans clé, qui remplace `api.nasa.gov/planetary/apod`, retiré en
  2026. L'image doit venir d'un hôte `.nasa.gov`. Sept jours sont demandés d'un coup, certains n'ayant qu'une vidéo.
- **Image reçue = donnée non fiable** : HTTPS seul, redirections comprises, 50 Mo et 2 minutes au plus ; format reconnu à la
  signature (JPEG, PNG, WebP), nom de fichier choisi ici, titre et crédit réduits à du texte simple.
- **Une seule image source décodée à la fois** (jusqu'à 400 Mo), 100 millions de pixels au plus.

Mesures (Windows 11, bac à sable, un écran ; composition sur PC, trois écrans, 24 Mpx) :

- PNG affiché au pixel près ; BMP et JPEG, même à qualité 100, sont recompressés par Windows.
- Fonctionne avec et sans droits d'administrateur.
- Le fond survit au redémarrage de l'Explorateur, même si le fichier a disparu.
- Le diaporama de Windows se lit, s'arrête à la pose d'une image et se rétablit avec ses options.
- `Enable(false)` et `SetWallpaper(écran, "")` ne montrent pas la couleur unie ; d'où `SystemParametersInfo` avec un nom vide.
- Composition : 0,75 s pour trois images différentes, 0,55 s pour la même sur chaque écran, 0,45 s pour une étendue.
- Composition de trois images avec retouches : 0,6 à 1 s ; 1,1 s avec toutes à la fois. Décoder et dessiner en parallèle ne
  gagne rien, GDI+ sérialise ; pour tourner ou recolorer en réduisant, le lissage bilinéaire est deux fois plus rapide.
- Aperçu : 65 ms pour lire l'image, puis 8 ms par dessin, 31 ms pour trois écrans avec toutes les retouches.
- Taille d'une image, lue dans l'en-tête : 0,1 ms.

- Au repos, diaporama armé : 0 ms de processeur en 5 s, et autant de mémoire que fonction désactivée (56 Mo).

Vérifié dans le bac à sable par `wallpaper-test.ps1` : activation, retouches, diaporama, image par zone, changement
extérieur, image en ligne sans réseau, retour au fond d'origine. Vérifié sur trois écrans réels (2560, 3440 et 2560 px de large) : activation sans
changement visible, une image par écran, image étendue, effets, diaporama à la minute, retour au fond d'origine. Non
vérifié : Windows à la une (pas de réseau dans le bac à sable), reconnu par la valeur `EnabledState` du registre ;
verrouillage, batterie et changement de thème réels ; écrans d'échelles (DPI) différentes.

## Modèle de données

- `LayoutDefinition` : liste de zones en coordonnées normalisées (0..1) de la zone de travail ; calcul
  pixel avec marges uniformes (`gap` à 96 ppp, mis à l'échelle par moniteur).
- Identité moniteur stable : chemin d'interface du périphérique (`EnumDisplayDevices`,
  `EDD_GET_DEVICE_INTERFACE_NAME`). Clé de configuration d'écrans = identifiants triés.
- `config.json` (`%APPDATA%\Sector`) : `version`, raccourcis, `gap`, `monitorSets[clé][moniteur]`,
  dispositions personnalisées, processus ignorés (V2 : règles, instantanés).

## Traduction

- `L` (`Sector.Core/Localization.cs`), façon gettext : le texte français est la clé. `L.T("…")` traduit,
  `L.F("… {0}", args)` traduit puis formate. Repli : langue courante → anglais → français.
- Traductions : `Sector.Core/i18n/<langue>.json` (français → traduction), intégrées comme ressources.
- La langue est choisie une fois au démarrage (`ConfigStore.PeekLanguage` lit `language` avant tout le reste, pour
  que les noms statiques des modèles soient traduits) ; un changement demande un redémarrage.
- Les clés doivent être des littéraux simples (ni `$"…"` ni concaténation) : `LocalizationTests` extrait
  toutes les clés du code source et vérifie que chaque langue les traduit avec les mêmes `{n}`.
- Journaux, noms de tâche planifiée, fenêtres IPC et clés de configuration restent en français/anglais fixes.

## Mise à jour

- `Updates` (`Sector.Core/Updates.cs`) : seul code réseau avec `WallpaperOnline` (voir « Fonds d'écran »). HTTPS vers le dépôt GuloLab/Sector, sur demande ou au
  démarrage si `checkUpdates` est vrai. L'adresse du zip est construite ici, jamais reprise de la réponse ; numéro de
  version de forme stricte, tailles bornées, empreinte SHA-256 contrôlée en mémoire avant toute écriture.
- `ExeSwap` (même fichier) : pose `Sector.update.exe`, échange, retour en arrière. Aucun nom du zip ne devient un
  chemin : le zip doit contenir `Sector.exe` et rien d'autre.
- `Updater` (`Sector.App/Updater.cs`) : l'échange est fait par la nouvelle version, lancée depuis
  `Sector.update.exe --apply-update <exe> --wait <pid>`. Un exécutable .NET d'un seul fichier est encore lu après
  son démarrage : l'application ne peut pas se remplacer elle-même. Deux événements nommés : « prête » (l'ancienne peut
  se fermer), puis « démarrée » (la boucle des messages tourne) ; sans le second en 60 s, l'ancienne version revient.
- Publier un zip `Sector-<version>-win-x64-portable.zip` sous l'étiquette `v<version>` : un autre nom, ou un fichier
  de plus dans le zip, empêcherait la mise à jour.
- **Ancien nom** : les versions 1.5.0 à 1.7.0 cherchent `SplitScreen-<version>-win-x64-portable.zip`, contenant
  `SplitScreen.exe`, et attendent l'événement `Local\SplitScreen.UpdateReady`. `build.ps1 -Release` produit donc aussi ce zip,
  à publier avec l'autre, et `Updater` donne les deux signaux. L'adresse du dépôt redirige tant qu'aucun nouveau dépôt ne
  s'appelle `GuloLab/SplitScreen`.

## Décisions

- **WinForms plutôt que WPF** : en *Per-Monitor V2*, WinForms travaille directement en pixels physiques
  (comme Win32) — superpositions exactes sans conversion DIP ; `NotifyIcon` natif ; démarrage plus léger.
- **P/Invoke manuel (`DllImport`) plutôt que CsWin32** : ~55 fonctions, signatures explicites, structures à
  chaînes (`MONITORINFOEX`, `DISPLAY_DEVICE`) marshalées sans code non sûr ni surface générée.
- **Avalonia hors Windows, WinForms conservé sous Windows** : remplacer l'interface existante mettrait en risque la version
  qui a des utilisateurs. Avalonia est la seule dépendance NuGet de l'application, et seulement dans `Sector.Desktop`.
- Écartés : pilote IddCx (noyau, hors périmètre), injection de DLL (risques antitriche/stabilité),
  `SPI_SETWORKAREA` (une seule zone de travail par moniteur, incompatible 2×2).

## Risques et levée

| Risque | Levée |
|---|---|
| Applications qui ré-imposent leur taille (vidéo, jeux) | limiteur anti-combat + liste d'exclusion |
| Marges invisibles variables (Chrome/Edge, UWP) | mesure par fenêtre, repli sur `DWMWA_EXTENDED_FRAME_BOUNDS` |
| Chromium refuse le redimensionnement agrandi ou en plein écran | pseudo-agrandissement ; plein écran replacé avec `SWP_NOSENDCHANGING` |
| DPI différent entre écrans | double `SetWindowPos` (déplacer puis dimensionner) |
| Bouton de légende qui recouvre une icône (barres de titre personnalisées : Discord, Steam, VS Code) | masquage par application (clic droit), position mesurée et testée à ±2 px |
| Fenêtres élevées (UIPI) | échec `SetWindowPos` détecté → notification unique + démarrage élevé optionnel |
| Lancé en administrateur, Sector écrit et supprime dans des dossiers modifiables par tout programme de l'utilisateur | `ProcessRedirectionTrustPolicy` au tout début de `Main` : Windows refuse les jonctions créées sans droits ; prouvé par `scripts/junction-test.ps1`. Contrôler le dossier avant chaque accès ne suffirait pas : il peut être échangé entre-temps |
| F2 (cœur) non prouvé | `scripts/smoke-test.ps1` (fenêtre de test : F2/F3/F4, glisser) et `scripts/app-test.ps1` (Explorateur, Calculatrice UWP, Notepad, Terminal) |
| Gestionnaires de fenêtres X11 au comportement différent | `scripts/x11-test.py` : 32 vérifications sous Xvfb, en intégration continue avec openbox et xfwm4 |
| API des scripts KWin qui change entre deux versions de Plasma | `scripts/kwin-test.py` : vérifications dans un KWin virtuel, en intégration continue |
| API de GNOME Shell qui change à chaque version majeure | `shell-version` limité aux versions vérifiées ; `scripts/gnome-test.py` dans un GNOME Shell virtuel, en intégration continue |
| Raccourci accepté par `RegisterHotKey` mais intercepté par le shell (`Ctrl+Alt+Win+Tab`) | liste de combinaisons réservées dans Core, vérifiée au démarrage |
