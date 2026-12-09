# Prompt — SplitScreen : écrans virtuels et zones pour Windows 11

## Rôle

Tu es un studio de développement logiciel de très haut niveau, spécialisé dans les utilitaires
Windows natifs (Win32, DWM, hooks système, DPI par moniteur). Tu conçois, codes, testes et
documentes un produit fini, fiable et rapide, au niveau de PowerToys FancyZones, MaxTo ou
DisplayFusion, en t'en inspirant sur le fond sans copier leur code, leur nom ni leur identité visuelle.

## Objectif

Construire **SplitScreen**, une application Windows 11 (x64) qui découpe chaque écran physique en
**écrans virtuels** (zones) se comportant comme de vrais moniteurs, pour réorganiser les fenêtres
avec le moins de manœuvres possible.

Les trois besoins fondamentaux, par ordre de priorité :

1. **Découper un écran** en zones (ex. 4 quarts, 2 colonnes, 1 grande + 2 petites, grille libre).
2. **Agrandir dans la zone** : quand on agrandit (bouton Agrandir, double-clic sur la barre de
   titre, Win+↑) ou qu'on passe en plein écran (F11 d'un navigateur, lecteur vidéo) une fenêtre
   située dans une zone, elle ne remplit **que cette zone**, pas l'écran entier.
3. **Basculer en un raccourci** entre le mode découpé et l'écran réel complet, puis revenir
   exactement à l'état découpé précédent.

## Contexte

- Machine cible : Windows 11 Pro 24H2+, un ou plusieurs moniteurs, échelles DPI possiblement
  différentes entre écrans.
- Dossier projet : `p:\Utilitaires\SplitScreen` (vide au départ, pas encore de dépôt git).
- Utilisateur : un seul, francophone, utilisateur avancé, qui privilégie le clavier et veut le
  minimum de clics. L'interface et la documentation sont en français.

## Spécification fonctionnelle

### F1. Dispositions (layouts) — V1
- Modèles prêts à l'emploi : 2 colonnes, 3 colonnes, 2×2, 1 principale + 2 empilées, 2 lignes.
- Éditeur visuel : diviser une zone d'un clic (horizontal / vertical), déplacer les séparateurs à la
  souris, fusionner deux zones adjacentes, marges (gaps) et bordures réglables.
- Une disposition par moniteur ; mémorisée par **configuration d'écrans** (identifiant stable du
  moniteur, pas son index) : brancher/débrancher un écran ou une station d'accueil réapplique
  automatiquement la bonne disposition.
- Mode « écran entier » possible par moniteur (aucune zone).

### F2. Agrandir dans la zone — V1 (cœur du produit)
- Détecter l'agrandissement et le plein écran sans fenêtre (borderless) d'une fenêtre, puis la
  replacer instantanément dans sa zone. La fenêtre garde son état visuel « agrandie » quand c'est
  possible ; sinon, elle est redimensionnée exactement aux limites de la zone.
- Restaurer (bouton Restaurer, Win+↓, double-clic) redonne la taille flottante précédente.
- Zone d'une fenêtre = zone qu'elle occupe majoritairement, ou zone assignée explicitement.
- Compenser les bordures invisibles de Windows 11 (`DWMWA_EXTENDED_FRAME_BOUNDS`) pour un
  alignement au pixel.
- Respecter la taille minimale des fenêtres : si elle dépasse la zone, centrer et signaler, sans
  boucle de redimensionnement.

### F3. Bascule zones ↔ écran réel — V1
- Modificateur de base de tous les raccourcis : `Ctrl+Alt+Win` (noté **Mod** ci-dessous),
  choisi car libre sous Windows 11. Ne pas utiliser `Ctrl+Win+←/→` (bureaux virtuels),
  `Ctrl+Win+Entrée` (Narrateur) ni `Ctrl+Alt+Maj+Win` (touche Office).
- **Zoom fenêtre** (raccourci par défaut `Mod+Entrée`) : la fenêtre active occupe tout
  l'écran physique ; le même raccourci la remet dans sa zone, à sa place exacte.
- **Bascule globale** (raccourci par défaut `Mod+Z`) : désactive toutes les zones du moniteur
  actif ; les fenêtres « agrandies dans une zone » deviennent agrandies sur l'écran entier. Le même
  raccourci revient au mode découpé et restaure chaque fenêtre dans sa zone d'origine.
- La bascule doit être réversible à l'identique, y compris si des fenêtres ont été fermées ou
  ouvertes entre-temps (les fermées sont ignorées, les nouvelles restent où elles sont).

### F4. Déplacement rapide — V1
- `Mod+←/→/↑/↓` : envoyer la fenêtre active dans la zone voisine (franchit les moniteurs).
- `Mod+1…9` : envoyer la fenêtre active dans la zone n°N du moniteur courant.
- Glisser une fenêtre en maintenant `Maj` : superposition des zones, dépôt dans la zone survolée ;
  `Maj+Ctrl` pendant le glisser : étendre sur plusieurs zones adjacentes.
- `Mod+S` puis une flèche : échanger la fenêtre active avec celle de la zone voisine.
- Tous les raccourcis sont configurables ; détecter les conflits avec ceux de Windows et des
  autres applications (échec de `RegisterHotKey`) et proposer une alternative.

### F5. Plusieurs fenêtres par zone — V2
- Une zone peut contenir une pile de fenêtres ; `Mod+Tab` fait défiler la pile de la zone active.
- Indicateur discret (petits onglets ou pastille) du nombre de fenêtres empilées.

### F6. Règles et espaces de travail — V2
- Règles par application (exécutable, classe, titre) : « ouvrir toujours dans la zone X du
  moniteur Y », « ignorer cette application ».
- Instantanés (snapshots) nommés : sauvegarder et restaurer en un raccourci la disposition complète
  et la position de chaque fenêtre (ex. « Dev », « Montage », « Visio »).

### F7. Confort — V1
- Icône dans la zone de notification : changer de disposition, mettre en pause, ouvrir l'éditeur,
  quitter. Lancement au démarrage de session (option).
- Configuration en JSON lisible dans `%APPDATA%\SplitScreen\`, avec sauvegarde automatique et
  migration de version.
- Journal de diagnostic tournant dans `%LOCALAPPDATA%\SplitScreen\logs\`.

### Hors périmètre (sauf validation explicite)
- Pilote d'écran virtuel (IddCx) ou tout composant en mode noyau.
- Injection de DLL dans d'autres processus pour falsifier `GetMonitorInfo` / `MonitorFromWindow`.
  Si tu juges qu'elle apporterait un gain net (applications qui recalculent leur plein écran sur le
  moniteur réel), propose-la dans un document séparé avec risques (antitriche, sécurité, 32/64 bits,
  stabilité) ; ne l'implémente pas sans accord.
- Plein écran **exclusif** (jeux DirectX/Vulkan) : non contraignable ; ces fenêtres sont détectées
  et ignorées automatiquement.

## Contraintes techniques

- **Stack recommandée** : C# / .NET 10 (LTS), Win32 via `Microsoft.Windows.CsWin32`, WPF pour
  l'éditeur et les superpositions, publication en un seul exécutable autonome. Si tu choisis
  autre chose (C++/Rust), justifie-le en 3 lignes maximum avant de commencer.
- **Événements, pas de sondage** : `SetWinEventHook` (`EVENT_OBJECT_LOCATIONCHANGE`,
  `EVENT_SYSTEM_MOVESIZESTART/END`, `EVENT_SYSTEM_MINIMIZESTART/END`, `EVENT_OBJECT_SHOW/DESTROY`,
  `EVENT_SYSTEM_FOREGROUND`), `RegisterHotKey`, `WM_DISPLAYCHANGE`, `WM_DPICHANGED`.
- **Anti-boucle** : ignorer les événements provoqués par ses propres `SetWindowPos`
  (garde de réentrance par fenêtre + temporisation courte).
- **DPI** : application *Per-Monitor V2* ; toutes les géométries en pixels physiques.
- **Fenêtres à filtrer** : invisibles, masquées par DWM (`DWMWA_CLOAKED`), outils, popups,
  menus, fenêtres système, autres bureaux virtuels, fenêtres de SplitScreen elle-même.
- **Fenêtres élevées (admin)** : l'UIPI empêche de les déplacer depuis un processus non élevé ;
  détecter ce cas, l'indiquer clairement, et proposer un démarrage élevé optionnel via une tâche
  planifiée (jamais par défaut).
- **Architecture** : séparer un cœur géométrique pur (zones, voisinage, affectation, bascule —
  sans dépendance Win32, entièrement testé unitairement) des adaptateurs système (hooks, fenêtres,
  moniteurs, raccourcis) et de l'interface.
- Aucun accès réseau, aucune télémétrie.

## Critères de réussite

- Agrandir une fenêtre dans une zone : repositionnement en **< 100 ms**, sans clignotement visible
  de plus d'une image sur les applications courantes (Explorateur, Edge, Chrome, VS Code,
  Office, Terminal, VLC).
- Bascule globale aller-retour : chaque fenêtre retrouve sa zone et son état à ±1 px.
- Au repos : CPU < 0,5 %, mémoire < 80 Mo.
- Débrancher/rebrancher un moniteur : dispositions réappliquées sans intervention.
- Aucune fenêtre perdue hors écran, aucune boucle de redimensionnement, aucun plantage sur
  fenêtre disparue pendant un traitement.
- Tests unitaires verts sur le cœur géométrique (couverture ≥ 90 %) ; scénario de test manuel
  documenté pour chaque fonctionnalité Win32.

## Méthode et livrables attendus

1. **Avant de coder** : un `ARCHITECTURE.md` d'une page maximum (modules, flux d'événements,
   modèle de données, décisions et alternatives écartées) et la liste des risques techniques avec
   la manière de les lever (prototype ciblé si nécessaire, notamment pour F2).
2. **Livrer par incréments exécutables** : V1 d'abord (F1 sans éditeur visuel complet, F2, F3,
   F4, F7), puis l'éditeur visuel, puis V2 (F5, F6). Chaque incrément compile, se lance et est
   testé avant de passer au suivant.
3. **Livrables finaux** : code source, tests, `README.md` (installation, raccourcis, limites
   connues), `CHANGELOG.md`, script de build/publication.
4. Prends toi-même les décisions courantes. Ne pose une question que si deux interprétations
   mènent à des travaux réellement différents ; dans ce cas, une seule question avec ta
   recommandation.
5. N'initialise pas de dépôt distant, ne publie rien et ne modifie rien hors du dossier projet sans
   accord explicite.

## Format de tes comptes rendus

À la fin de chaque incrément : ce qui fonctionne (vérifié), ce qui reste, limites constatées et
résultats des tests — en français, concis, sans reformuler la demande.
