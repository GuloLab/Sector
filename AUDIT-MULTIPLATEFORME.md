# Audit — SplitScreen sur macOS et Linux

État du code : version 1.4.1 (`ee7d811`), audité le 20 décembre 2026. Prompt d'exécution associé :
[PROMPT-MULTIPLATEFORME.md](PROMPT-MULTIPLATEFORME.md).

Fiabilité des affirmations : **[code]** lu ou mesuré dans le dépôt, **[doc]** lu dans une source citée en fin de page,
**[à prouver]** connu mais non vérifié ici, à lever par un prototype.

## Verdict

Faisable, mais ce n'est pas une recompilation. Le cœur est portable, le moteur le devient après un découplage, et tout le
reste (accès aux fenêtres, interface) est à réécrire pour les nouvelles plateformes.

- **macOS** : un seul système à viser. Déplacer les fenêtres est possible. « Agrandir dans la zone » devient un raccourci
  ou un glisser, car macOS n'a pas d'état « agrandi » comme Windows.
- **Linux** : ce n'est pas une plateforme mais trois. Wayland interdit à une application ordinaire de déplacer les
  fenêtres des autres : il faut un module *dans* chaque bureau (KDE, GNOME), plus un module X11 pour les autres.
- **Tests** : la machine de développement n'a ni WSL ni Docker **[code]**. Linux se teste dans une machine virtuelle ;
  macOS exige un Mac.

## Ce qui est réutilisable

| Partie | Lignes | Sort |
|---|---|---|
| `SplitScreen.Core` | 1 476 | Conservé. `net10.0` sans dépendance ; 141 tests verts sous Windows. Cinq hypothèses Windows à retirer (ci-dessous). |
| `Engine/` (moteur, raccourcis) | 1 428 | Règles conservées, accès système à abstraire. |
| `Native/` (P/Invoke) | 490 | Reste propre à Windows ; un équivalent par plateforme. |
| `UI/` (WinForms) | 4 330 | WinForms n'existe que sous Windows. Seul `AppCommands.cs` (360 lignes) est partageable. |
| Traductions | 413 textes × 9 langues | Conservées ; 28 textes parlent de Windows, d'un `.exe` ou du mode administrateur. |

Tous ces chiffres : **[code]**, avant le lot L0.

> **Mise à jour après le lot L0 (2026-12-20).** Les blocages 1, 2 et 3 ci-dessous sont levés, sauf les codes et libellés
> de touches (lot L1). Le blocage 5 l'est en partie : `ci.yml` est écrit mais n'a encore jamais tourné sur GitHub. Le
> blocage 4 reste entier, sauf le démarrage automatique, désormais derrière `IPlatform`. Les numéros de ligne cités se
> rapportent au code d'avant L0.

> **Mise à jour après le lot L1 (2026-12-20).** Les blocages 1, 3 et 5 sont levés ; le 4 l'est pour Linux, et le canal
> nommé resservira sur macOS. L'intégration continue tourne sur Windows, Linux et macOS. Vérifié sous X11 (Xvfb, Ubuntu
> 24.04 ; openbox, xfwm4, metacity) : une fenêtre agrandie ou en plein écran refuse d'être limitée à une zone. La première
> se remplace par une fenêtre normale à la taille de la zone, la seconde non.

> **Mise à jour après le lot L2 (2026-12-20).** Vérifié avec KWin 6.6.4 virtuel (Ubuntu 26.04), pas encore sur un bureau Plasma
> physique. L'attente longue fonctionne : le script reçoit un ordre et l'applique en 1 à 8 ms, sans solution de repli. Une
> fenêtre agrandie ou en plein écran peut être limitée à une zone et garde son état. La superposition QML fonctionne.
> Trois hypothèses démenties : un raccourci enregistré par le script garde une ancienne touche (l'application les enregistre
> elle-même), un script ne connaît pas les touches enfoncées (protocole « keystate »), et KWin utilise déjà Maj+glisser pour ses tuiles.

> **Mise à jour après le lot L4 (2026-12-20).** Vérifié avec GNOME Shell 50.1 (Ubuntu 26.04) et 51.0 (Ubuntu 26.10), virtuels,
> pas encore sur un bureau GNOME physique. L'extension exporte un objet D-Bus et dessine les superpositions (widgets St) :
> confirmé. Une extension se lit à l'ouverture de session : la première installation en demande une nouvelle, la réactivation
> non. Démenti : le plein écran limité à la zone, car Mutter refuse de changer la taille d'une fenêtre agrandie ou en plein
> écran (comme les gestionnaires X11). Les ruptures de GNOME 49 et 51 sont confirmées (`get_maximized`,
> `Clutter.get_default_backend`, `vertical` retirés) ; l'extension ne s'en sert pas. Constat : le verrouillage de l'écran
> désactive les extensions ; l'application reprend seule quand l'extension revient.

> **Décision (2026-12-20) : macOS abandonné.** Le lot L3 n'est pas réalisé : trop compliqué pour le gain (Mac, compte
> Apple Developer, autorisation d'accessibilité accordée à la main). Les sections macOS ci-dessous restent pour mémoire ;
> l'intégration continue ne tourne plus sur macOS.

## Blocages dans le code

### 1. Le moteur suppose que les déplacements sont immédiats (le piège principal)

`ZoneEngine.Apply` déplace la fenêtre puis relit aussitôt son rectangle (`ZoneEngine.cs:599-604`). S'il n'a pas changé,
la fenêtre est déclarée « Refused » ; après deux refus, elle est marquée `RefusesMaximizedMove`
(`ZoneEngine.cs:403-408`). **[code]**

Sous X11 et Wayland, le déplacement est une *demande*, appliquée plus tard. Porté tel quel, le moteur croirait donc que
toutes les fenêtres refusent. Les positions intermédiaires risquent aussi d'épuiser le limiteur anti-combat
(6 corrections en 2 s). La vérification doit devenir différée, sans changer le comportement sous Windows.

### 2. Le moteur appelle Win32 directement

`ZoneEngine` contient 186 références à `Win32`, `WindowOps` et `Monitors`, soit 32 fonctions distinctes. Il crée
lui-même ses superpositions WinForms et ses quatre minuteurs WinForms. **[code]**

### 3. Hypothèses Windows dans Core

| Endroit | Problème hors Windows |
|---|---|
| `RuleLogic.NormalizeProcess` (`UiLogic.cs:212`) | Ajoute `.exe` : aucune règle saisie à la main ne correspondrait jamais. |
| `Hotkey.IsKnownWindowsShortcut` (`Hotkeys.cs:102`) | Refuse des combinaisons libres et ignore celles de macOS, KDE et GNOME. |
| `WindowFacts.Style/ExStyle`, `WindowFilter` (`WindowLogic.cs`) | Le filtrage lit des bits `WS_*`. |
| `RectI` « pixels physiques », marge multipliée par le DPI | macOS (points) et KWin (unités logiques) sont déjà mis à l'échelle : la marge serait doublée à 200 %. |
| Codes de touches Windows, libellés « Win », « Alt » | Table de correspondance et libellés (⌃⌥⌘, Super) à prévoir. |

### 4. Services système

| Service | Aujourd'hui | macOS | Linux |
|---|---|---|---|
| Instance unique, `--exit`, `--ui`, `--editor` | `FindWindow` + `PostMessage` | Canal nommé .NET | Canal nommé .NET |
| Démarrage automatique | Registre | LaunchAgent | `~/.config/autostart/*.desktop` |
| Mode administrateur | Tâche planifiée, UAC | Sans objet, à masquer | Sans objet, à masquer |
| Couleur d'accent, polices Segoe | Registre, polices Windows | Thème de l'interface | Thème de l'interface |

### 5. Outillage

- Aucune intégration continue (`.github` absent). **[code]**
- `SplitScreen.slnx` ne contient pas `SplitScreen.App` : compiler la solution ne vérifie pas l'application. **[code]**
- Les tests sur bureau réel (`smoke-test.ps1`, `app-test.ps1`) ne tournent que sous Windows.

## Contraintes des plateformes

### macOS

- L'API d'accessibilité exige une autorisation accordée à la main. Sur macOS 27.3 (bêta et RC), des développeurs
  signalent que la demande d'autorisation ne s'affiche plus **[doc]** : l'application doit guider elle-même l'utilisateur.
- L'App Store est à écarter : son bac à sable est donné comme incompatible avec l'API d'accessibilité, d'après des
  développeurs sur le forum Apple ; je n'ai pas trouvé de confirmation formelle d'Apple **[à prouver]**. Distribution
  directe, signée « Developer ID » et notarisée, avec le droit `allow-jit` **[doc]**. Cela suppose un compte Apple
  Developer payant.
- Le bouton vert ouvre un plein écran dans un bureau séparé : il ne peut pas être limité à une zone. **[à prouver]**
- Les positions exactes des boutons de fenêtre sont lisibles par accessibilité, ce qui rendrait notre bouton plus simple à
  placer que sous Windows. **[à prouver]**
- .NET 10 est pris en charge sur macOS 15, 26 et 27 **[doc]** : viser macOS 15 au minimum.

### Linux

| Bureau | Situation | Voie |
|---|---|---|
| **KDE Plasma 6** | Plasma 6.8 supprime la session X11 **[doc]**. | Script KWin : il lit et écrit `frameGeometry`, appelle `setMaximize`, reçoit le début et la fin des glissers et enregistre des raccourcis **[doc]**. KZones et kdotool prouvent que la voie fonctionne **[doc]**. |
| **GNOME** (bureau par défaut d'Ubuntu et Fedora) | GNOME 50 a supprimé la session X11 **[doc]**. | Extension GNOME Shell obligatoire, à revalider à chaque version majeure (ruptures en 49 et 51) **[doc]**. `window-calls` prouve le pilotage par D-Bus **[doc]**. |
| **X11** (Cinnamon, XFCE, MATE, Plasma ≤ 6.7) | Public en recul. | Tout dans un seul processus, sans module. Testable en intégration continue avec Xvfb. |
| Sway, Hyprland, niri | Déjà en mosaïque. | Hors périmètre. |

Conséquences sous Wayland : une application ne choisit pas la position de ses propres fenêtres **[à prouver pour
Avalonia]**, donc les superpositions doivent être dessinées par le script KWin ou l'extension GNOME. Le portail de
raccourcis laisse l'utilisateur choisir la combinaison, l'application ne fait que la proposer **[doc]** ; passer par le
script ou l'extension évite cette limite.

## Fonctions par plateforme

| Fonction | Windows | macOS | KDE | X11 | GNOME |
|---|---|---|---|---|---|
| Dispositions, éditeur, réglages | oui | oui | oui | oui | oui |
| Raccourcis globaux | oui | oui | oui | oui | oui |
| Glisser avec Maj | oui | oui, glisser à déduire | oui | oui, glisser à déduire | oui |
| Agrandir dans la zone (`Mod+M`) | oui | oui | oui | oui | oui |
| Bouton Agrandir natif limité à la zone | oui | non | oui | oui | oui (fenêtre normale) |
| Plein écran limité à la zone | oui | non | oui (vérifié) | non (vérifié) | non (vérifié) |
| Bouton ajouté dans la barre de titre | oui | plus tard | non | non | non |
| Coins droits à marge 0 | oui | non | non | non | non |
| Règles, espaces de travail, piles | oui | oui | oui | oui | oui |

Hors Windows, ce tableau est la cible proposée, pas un résultat, sauf les colonnes X11 (lot L1, sous Xvfb) et
KDE (lot L2, dans un KWin virtuel) et GNOME (lot L4, dans un GNOME Shell virtuel).

## Décisions recommandées

1. **Garder C# / .NET 10.** Réécrire en Rust ou C++ jetterait le cœur et ses tests.
2. **Ajouter un projet `SplitScreen.Engine`** (moteur + `AppCommands`) derrière une interface de plateforme unique.
3. **Interface : Avalonia pour macOS et Linux, WinForms conservé sous Windows.** Avalonia 12.2 est compatible `net10.0` et
   gère l'icône de notification sur macOS et Linux **[doc]**. Remplacer WinForms tout de suite mettrait en risque la
   version qui a des utilisateurs. Coût assumé : deux interfaces à entretenir, à réévaluer une fois Avalonia complet.
4. **Ordre des lots** : découplage → X11 → KDE → macOS → GNOME. X11 vient tôt car il valide l'abstraction et le mode
   asynchrone à moindre coût, avec des tests automatiques. Sans le lot GNOME, SplitScreen ne marche pas sur
   l'installation par défaut d'Ubuntu ni de Fedora.

## À fournir avant de commencer

| Lot | Nécessaire |
|---|---|
| Découplage | Rien. |
| X11, KDE, GNOME | Machines virtuelles Linux (Hyper-V est disponible sous Windows 11 Pro). |
| macOS | Un Mac sous macOS 15 ou plus ; un compte Apple Developer pour distribuer. |

## Défauts mineurs relevés au passage

Textes jamais traduits, car hors `L.T` : bouton « Annuler » de `TextPrompt` (`Widgets.cs:976`), description accessible du
bouton de légende (`UI/CaptionButton.cs:103`), libellés de `SnapshotOps.Placement` (`UiLogic.cs:297`). Le test de
traduction ne voit que les appels à `L.T` et `L.F`.

## Sources

- KDE : [API des scripts KWin](https://develop.kde.org/docs/plasma/kwin/api/),
  [fin de la session X11](https://blogs.kde.org/2025/11/26/going-all-in-on-a-wayland-future/),
  [KZones](https://github.com/gerritdevriese/kzones), [kdotool](https://github.com/jinliu/kdotool)
- GNOME : [GNOME 50 sans X11](https://www.ghacks.net/2026/03/20/gnome-50-releases-with-x11-session-support-removed-and-wayland/),
  [migration 49](https://gjs.guide/extensions/upgrading/gnome-shell-49.html),
  [migration 51](https://gjs.guide/extensions/upgrading/gnome-shell-51.html),
  [règles de publication](https://gjs.guide/extensions/review-guidelines/review-guidelines.html),
  [window-calls](https://github.com/ickyicky/window-calls)
- Portail : [GlobalShortcuts](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.GlobalShortcuts.html)
- macOS : [autorisation sous 27.3](https://developer.apple.com/forums/thread/860570),
  [bac à sable](https://developer.apple.com/forums/thread/854881),
  [signature des applications .NET](https://learn.microsoft.com/en-us/dotnet/core/deploying/macos)
- Outils : [systèmes pris en charge par .NET 10](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md),
  [Avalonia sous Linux](https://docs.avaloniaui.net/docs/platform-specific-guides/linux),
  [icône de notification Avalonia](https://docs.avaloniaui.net/docs/reference/controls/tray-icon)
