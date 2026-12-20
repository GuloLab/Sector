# Prompt — SplitScreen sur macOS et Linux

**Lot à réaliser : L0** (remplacer par L1, L2, L3 ou L4 pour les suivants ; un seul lot par session)

## Rôle

Tu es un développeur senior .NET, spécialiste des gestionnaires de fenêtres : Win32, API d'accessibilité macOS, X11/EWMH,
scripts KWin et extensions GNOME Shell. Tu fais évoluer un produit existant et utilisé, sans le réécrire.

## Objectif

Faire fonctionner SplitScreen sur macOS et Linux avec le même moteur de zones, **sans aucune régression sous Windows**.
Une fonction impossible sur une plateforme est masquée dans l'interface et documentée, jamais simulée à moitié.

## À lire avant d'écrire du code

1. `AUDIT-MULTIPLATEFORME.md` : constats, contraintes par plateforme, tableau des fonctions. C'est la référence de ce prompt.
   Ses points marqués **[à prouver]** sont des hypothèses.
2. `CLAUDE.md`, `ARCHITECTURE.md`, `docs/configuration.md`.
3. `src/SplitScreen.App/Engine/ZoneEngine.cs` en entier, puis `Native/`, `Engine/Hotkeys.cs`, `UI/AppCommands.cs`,
   `UI/Overlays.cs`, `Program.cs`.

## Décisions prises

Ne les remets en cause qu'avec une mesure ou un prototype qui les contredit ; dans ce cas, arrête-toi et expose-le.

1. C# / .NET 10. P/Invoke écrits à la main, comme dans le projet actuel.
2. Structure cible :

   | Projet | Contenu | Cible |
   |---|---|---|
   | `SplitScreen.Core` | logique pure (existant) | `net10.0` |
   | `SplitScreen.Engine` (nouveau, L0) | `ZoneEngine`, `AppCommands`, `Log`, contrat de plateforme | `net10.0` |
   | `SplitScreen.App` | Windows : adaptateur Win32 et interface WinForms (existant) | `net10.0-windows` |
   | `SplitScreen.Desktop` (nouveau, L1) | macOS et Linux : interface Avalonia et adaptateurs `X11/`, `KWin/`, `Mac/`, `Gnome/` | `net10.0` |

3. L'interface Windows reste en WinForms. Avalonia est la seule nouvelle dépendance NuGet admise, et seulement dans
   `SplitScreen.Desktop`. Pour D-Bus, utilise `Tmds.DBus.Protocol` si Avalonia l'apporte déjà ; sinon demande.
4. Le format de `config.json` ne change pas. `Ctrl+Alt+Win` reste la forme enregistrée partout ; seuls l'affichage
   (⌃⌥⌘ sur macOS, Super sur Linux) et la traduction vers les touches natives varient.
5. Les identifiants de fenêtre restent des `nint` opaques. Un adaptateur dont les identifiants sont d'une autre nature
   (UUID de KWin, éléments d'accessibilité macOS) tient sa propre table de correspondance.

## Contrat de plateforme (L0)

Une seule interface, déduite des 32 fonctions réellement appelées par `ZoneEngine` et de celles d'`AppCommands`. N'y mets
rien qui ne soit pas utilisé. Elle couvre :

- **événements** : fenêtre activée, affichée, détruite, sortie de réduction, géométrie changée, début et fin de
  déplacement ou redimensionnement ; écrans modifiés ;
- **lecture** : faits d'une fenêtre, rectangle et partie visible, état (agrandie, réduite, figée), ordre d'empilement,
  fenêtre active, écrans, curseur, modificateurs enfoncés ;
- **actions** : placer, agrandir, restaurer, activer, apparence jointive ;
- **superpositions** : zones, message bref, pastilles de pile, bouton de légende ;
- **services** : minuteur sur le thread du moteur, raccourcis globaux, démarrage automatique, instance unique ;
- **capacités** : ce que la plateforme ne sait pas faire (élévation, plein écran dans la zone, bouton de légende,
  coins jointifs, agrandissement natif dans la zone). L'interface masque les réglages correspondants.

### Deux pièges à traiter dans L0

**Déplacements asynchrones.** `Apply` relit le rectangle juste après `SetRect` et conclut à un refus s'il n'a pas changé.
C'est faux sous X11 et Wayland. La plateforme indique un délai de vérification :
- délai nul (Windows) : le comportement actuel, à l'identique ;
- délai non nul : la vérification a lieu au prochain événement de géométrie ou à l'échéance. Entre-temps, les événements de
  cette fenêtre ne déclenchent aucune nouvelle correction et ne consomment pas le limiteur anti-combat.

**Unités.** Le moteur travaille dans l'unité de coordonnées de la plateforme. Quand elle est déjà logique (macOS, KWin,
GNOME), l'adaptateur annonce 96 ppp pour que la marge ne soit pas mise à l'échelle deux fois.

## Lots

Commence chaque lot à partir de L1 par un prototype jetable qui lève ses points **[à prouver]**. S'il échoue, arrête-toi et
rends compte au lieu de contourner.

### L0 — Découplage (Windows seul, aucun changement visible)
- Crée `SplitScreen.Engine` et déplaces-y le moteur et `AppCommands`, derrière le contrat. Les boîtes de dialogue et
  l'ouverture de fenêtres restent dans l'application.
- Retire les hypothèses Windows de Core :
  - `NormalizeProcess` n'ajoute `.exe` que sous Windows ;
  - les raccourcis réservés deviennent une liste par système ;
  - `WindowFacts` porte des faits neutres (fenêtre normale, barre de titre, agrandissable…) ; la conversion depuis
    `WS_*` reste testée.
- Remplace `FindWindow`/`PostMessage` **uniquement** si cela simplifie ; sinon garde-les dans l'adaptateur Windows.
- Ajoute une plateforme factice en mémoire et teste avec elle le moteur : agrandir dans la zone, retour, zoom, bascule,
  glisser, échange, refus réel, et les mêmes cas avec des déplacements différés.
- Ajoute `SplitScreen.App` à `SplitScreen.slnx`. Prépare `.github/workflows/ci.yml` : compilation complète et tests sous
  Windows ; Core et Engine sous Ubuntu et macOS.

### L1 — Linux X11 et interface Avalonia
- Adaptateur X11 par EWMH : `_NET_CLIENT_LIST_STACKING`, `_NET_ACTIVE_WINDOW`, `_NET_WM_STATE`, `_NET_FRAME_EXTENTS`,
  `_NET_MOVERESIZE_WINDOW`, XRandR, `XGrabKey` (penser à Verr Num et Verr Maj).
- X11 ne signale pas le début d'un glisser : déduis-le du bouton de souris enfoncé et des changements de position.
- Interface Avalonia, dans cet ordre : icône de notification, superpositions, Écrans et dispositions, éditeur, Raccourcis,
  Options, Règles, Espaces de travail, Accueil. Tout passe par `AppCommands`. Reprends l'organisation et les textes
  existants, pas le code de dessin Fluent.
- Si l'environnement n'affiche pas d'icône de notification, relancer SplitScreen ouvre la fenêtre principale.
- Test automatique sous Xvfb avec un gestionnaire de fenêtres léger, ajouté à la CI.

### L2 — KDE Plasma 6 (Wayland)
- Script KWin minimal : il transmet les événements par `callDBus`, applique les ordres, enregistre les raccourcis et dessine
  les superpositions. **Aucune règle de zone dans le script** : toutes les décisions restent dans le moteur.
- À prouver en premier : le canal moteur → script. Un script KWin sait appeler D-Bus, mais pas recevoir d'appel. Essaie
  l'attente longue : le script appelle le moteur, qui répond quand il a un ordre, ou à vide avant l'expiration de D-Bus.
  Solution de repli : charger un petit script par ordre, comme kdotool.
- À prouver ensuite : superposition dessinée en QML par le script, et plein écran limité à la zone.
- SplitScreen installe, met à jour et retire lui-même son script. Arrêter SplitScreen rend les fenêtres à l'écran entier.

### L3 — macOS 15 et plus (Apple Silicon)
> **Abandonné le 2026-12-20** : ce lot ne sera pas réalisé (voir `AUDIT-MULTIPLATEFORME.md`).

- API d'accessibilité (`AXUIElement`, un `AXObserver` par application), `NSWorkspace` pour les activations,
  `RegisterEventHotKey` pour les raccourcis. Fixe un délai d'attente court sur les appels d'accessibilité : une application
  figée ne doit pas bloquer le moteur.
- Écran de première utilisation : il explique l'autorisation, ouvre le bon réglage et détecte l'accord sans redémarrage.
  Ne compte pas sur la fenêtre de demande du système (signalée absente sur macOS 27.3). Gère aussi le retrait de
  l'autorisation en cours d'usage.
- `Mod+M` et le glisser placent dans la zone. Le plein écran natif (bouton vert) est ignoré.
- Attention à l'origine des coordonnées : en haut à gauche pour l'accessibilité, en bas à gauche pour `NSScreen`.
- Vérifie les conflits avec les raccourcis système, notamment ⌃⌥⌘8 (inversion des couleurs), et avec l'ancrage intégré.
- Paquet `.app` sans icône dans le Dock. Script de signature et de notarisation paramétré par variables d'environnement.
  N'écris aucun identifiant ni secret dans le dépôt et ne lance pas la notarisation sans accord.

### L4 — GNOME (Wayland)
- Extension GNOME Shell minimale en GJS, qui expose un service D-Bus et des signaux. Même principe que L2 : aucune règle de
  zone dans l'extension, superpositions dessinées par elle.
- Vise les deux dernières versions stables de GNOME au moment du lot. Suis les règles de publication d'extensions.gnome.org,
  mais ne publie rien.
- Si l'extension est absente ou désactivée, SplitScreen l'explique et propose de l'installer.

## Hors périmètre

App Store, Flatpak, Snap, Sway, Hyprland, niri, injection de code dans les applications, remplacement de WinForms sous
Windows, bouton de légende hors Windows. N'ajoute aucun accès réseau ni télémétrie.

## Contraintes

- Les 141 tests actuels restent verts. Une modification d'un test existant est justifiée par un changement de signature,
  jamais par un changement de comportement.
- Tout texte affiché passe par `L.T` ou `L.F` et est traduit dans les 9 langues (`LocalizationTests` le vérifie). Les textes
  qui citent Windows reçoivent une variante neutre ou propre au système.
- Aucune scrutation au repos : le moteur reste piloté par les événements.
- N'emprunte pas de code à KZones, kdotool, window-calls ou Rectangle. Tu peux t'en inspirer.
- `smoke-test.ps1` prend le contrôle du clavier et de la souris pendant environ 25 s : préviens l'utilisateur et attends son
  accord avant de le lancer.
- Pas de commit, de push, de publication ni d'action hors du dossier du projet sans accord explicite.

## Critères de réussite

| Lot | Preuve attendue |
|---|---|
| Tous | Compilation sans avertissement ; tests verts ; Windows inchangé (`app-test.ps1` vert, mesures de mémoire et d'ouverture de la fenêtre comparées avant et après). |
| L0 | Aucune référence à `Win32`, `WindowOps`, `Monitors` ou `System.Windows.Forms` dans `SplitScreen.Engine`. Scénarios du moteur verts en mode immédiat et en mode différé. `smoke-test.ps1` vert. |
| L1 à L4 | Sur le bureau réel, avec un navigateur Chromium, Firefox, un terminal et le gestionnaire de fichiers : placement à ±2 unités de la zone, en moins de 100 ms après l'ordre ; retour exact à la taille libre ; bascule aller-retour fidèle ; deux écrans d'échelles différentes ; écran débranché puis rebranché. |
| L1 à L4 | Au repos : moins de 0,5 % de processeur. Mémoire mesurée et annoncée. Aucune fenêtre perdue après l'arrêt ou un arrêt brutal de SplitScreen. |

Si tu n'as pas accès à la plateforme du lot, dis-le dès le début. Livre ce qui compile et se teste sans elle, avec une liste
de vérifications manuelles à exécuter. Ne présente jamais comme vérifié ce qui n'a pas tourné sur le système visé.

## Méthode

1. Vérifie l'état de départ : `git status`, compilation, tests.
2. Annonce en dix lignes au plus le plan du lot et les points à prouver, puis enchaîne.
3. Avance par étapes qui compilent. Core et Engine d'abord, avec leurs tests, puis l'adaptateur, puis l'interface.
4. Mets à jour `ARCHITECTURE.md`, `CHANGELOG.md` et, si l'usage change, `README.md`, `README.fr.md` et
   `docs/configuration.md`. Corrige dans l'audit les hypothèses levées.
5. Arrête-toi à la fin du lot. Tranche toi-même les choix courants ; ne pose une question que si deux réponses mènent à des
   travaux réellement différents, avec ta recommandation.

## Compte rendu attendu

En français, une page au plus :
- ce qui fonctionne, avec la preuve (test, mesure, système et version) ;
- ce qui n'a pas pu être vérifié, et comment le vérifier ;
- les hypothèses confirmées ou démenties ;
- les écarts par rapport à ce prompt et leur raison ;
- ce qu'il faut fournir pour le lot suivant.
