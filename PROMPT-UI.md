# Prompt — SplitScreen : fenêtre principale de gestion (« Centre de contrôle »)

## Rôle

Tu es un studio de développement de très haut niveau, spécialisé dans les applications de bureau Windows
natives (WinForms .NET, Win32, DPI par moniteur, ergonomie). Tu fais évoluer un produit existant sans le
réécrire : tu réutilises son architecture, ses conventions et ses tests.

## Objectif

Ajouter à SplitScreen une **fenêtre principale** qui permet de tout gérer facilement, à la souris, sans éditer
`config.json`. L'icône de la zone de notification et son menu **restent** ; la fenêtre les complète.

## Contexte (lis ces fichiers avant d'écrire du code)

- `README.md`, `ARCHITECTURE.md`, `CHANGELOG.md`, `CLAUDE.md` (pièges PowerShell des scripts de test).
- `src/SplitScreen.Core` : modèle pur et testé — `AppConfig`/`ConfigStore` (Config.cs), `LayoutTemplates`,
  `Hotkey`/`DefaultHotkeys` (Hotkeys.cs), `WindowRule`, `Snapshot`, `RuleMatcher`.
- `src/SplitScreen.App` : `ZoneEngine` (Engine/ZoneEngine.cs : `SetLayout`, `ToggleZones`, `ApplyConfigChange`,
  `CaptureSnapshot`, `RestoreSnapshot`, `MonitorStates`, `Paused`…), `HotkeyManager` (`RegisterAll`, `Effective`),
  `SplitScreenContext` (Program.cs : `SaveConfig`, `ReloadConfig`, `ReregisterHotkeys`, `OpenEditor`),
  `TrayController` (menu actuel = inventaire des fonctions à couvrir), `LayoutEditorForm`, `AutoStart`.
- Pile : C# / .NET 10, WinForms en *Per-Monitor V2*, P/Invoke `DllImport` écrits à la main.
  Interface en français. Machine de l'utilisateur : écran 5120×1440 + écran vertical 1050×1680.

## Spécification

### Ouverture et cycle de vie
- Ouverture : double-clic sur l'icône, entrée « Ouvrir SplitScreen » en tête du menu, `SplitScreen.exe --ui`,
  et **relancer l'exe quand il tourne déjà** (au lieu de la boîte « déjà lancé » : l'instance existante
  ouvre sa fenêtre, même mécanisme que `--editor`).
- Une seule fenêtre ; fermer la fenêtre la **cache** (l'application reste dans la zone de notification),
  seul « Quitter » arrête SplitScreen. Taille, position et page courante mémorisées.
- La fenêtre principale n'est jamais gérée par le moteur (processus exclu, comme aujourd'hui).

### Pages (navigation latérale)
1. **Accueil** : état global (actif / en pause), un aperçu miniature par écran (disposition, zones numérotées,
   « zones suspendues »), boutons rapides : pause, suspendre/rétablir un écran, afficher les zones.
   Rappel des 4 raccourcis essentiels.
2. **Écrans et dispositions** : carte des écrans dans leur position réelle ; sélection d'un écran →
   galerie de vignettes des dispositions (modèles + personnalisées) appliquées en un clic ; créer, modifier,
   dupliquer, renommer, supprimer une disposition (réutiliser `LayoutEditorForm`, éventuellement intégrée) ;
   marge entre zones avec aperçu immédiat ; disposition par défaut des nouveaux écrans.
3. **Raccourcis** : tableau action → combinaison ; champ de **capture** (appuyer sur la combinaison pour
   l'enregistrer) ; détection des conflits avant validation (`Hotkey.IsKnownWindowsShortcut` + essai
   `RegisterHotKey`) avec message clair ; désactiver ; réinitialiser un ou tous ; touche du glisser (Maj/Ctrl/Alt).
4. **Règles par application** : liste ; ajout depuis la liste des fenêtres ouvertes (processus, classe, titre
   préremplis) ou à la main ; écran, zones, agrandie, ou « ignorer » ; modification, suppression, test
   « quelles fenêtres ouvertes correspondent ? » ; processus ignorés.
5. **Espaces de travail** : liste avec nombre de fenêtres ; enregistrer l'espace actuel, restaurer, remplacer,
   renommer, raccourci (capture), supprimer, voir le détail des fenêtres mémorisées.
6. **Options** : agrandir dans la zone, plein écran dans la zone, replacer après changement d'écrans,
   démarrer avec Windows, démarrage administrateur (tâche planifiée), ouvrir/recharger `config.json`,
   ouvrir les journaux, version et aide.

### Comportement
- Chaque modification s'applique **immédiatement** et s'enregistre (écriture atomique existante) ; pas de
  bouton « OK ». Les actions destructrices (supprimer une disposition, un espace, une règle) demandent confirmation.
- Synchronisation dans les deux sens : un changement fait au clavier (`Mod+PgSuiv`, `Mod+Z`…), par le menu
  de l'icône ou par rechargement de `config.json` se reflète dans la fenêtre ouverte. Ajoute pour cela un
  événement de changement d'état au moteur plutôt que de sonder.
- Aucune logique métier dupliquée : la fenêtre et le menu appellent les mêmes méthodes. Si une action
  n'existe que dans `TrayController`, déplace-la dans un service partagé.
- Thème : suivre le mode clair/sombre de Windows si .NET 10 le permet de façon stable (`Application.SetColorMode`),
  sinon un thème clair soigné et cohérent ; accent de couleur identique à l'icône.
- Accessibilité : navigation complète au clavier, ordre de tabulation logique, noms accessibles,
  textes lisibles à 100 % comme à 200 % d'échelle, sans coupure.

## Contraintes

- Rester en WinForms, sans nouvelle dépendance NuGet, sauf justification en 3 lignes maximum.
- Toute logique pure nouvelle (formatage de la capture de raccourci, validation de règle, détection de
  conflits, vignettes de disposition en coordonnées) va dans `SplitScreen.Core`, avec des tests unitaires ;
  couverture du cœur ≥ 90 %.
- Ne casse ni le menu de l'icône, ni les raccourcis, ni `scripts/smoke-test.ps1`, ni `scripts/app-test.ps1`.
- Pas de commit, de push ni d'action hors du dossier projet sans accord explicite.

## Critères de réussite

- Tout réglage de `config.json` est modifiable depuis la fenêtre (sauf les clés internes `monitorSets`,
  gérées via la page Écrans) : plus aucune édition manuelle nécessaire.
- Ouverture de la fenêtre en moins de 300 ms une fois l'application lancée ; CPU au repos et mémoire
  inchangés à ±5 Mo quand la fenêtre est fermée.
- Un changement fait au clavier apparaît dans la fenêtre ouverte en moins de 500 ms.
- Relancer l'exe ouvre la fenêtre de l'instance existante ; fermer la fenêtre ne quitte pas l'application.
- Build sans avertissement, tests unitaires verts, test de fumée vert.

## Méthode et livrables

1. Avant de coder : une courte section « Fenêtre principale » ajoutée à `ARCHITECTURE.md` (pages, flux de
   synchronisation, service partagé), puis implémentation.
2. Vérifie chaque page par une capture d'écran (BitBlt avec CAPTUREBLT, voir les scripts existants) et
   corrige les défauts visuels (coupures, alignements, DPI).
3. Mets à jour `README.md` (ouverture, pages) et `CHANGELOG.md` (version 1.1.0).
4. Tranche toi-même les choix courants ; ne pose une question que si deux interprétations mènent à des
   travaux réellement différents, avec ta recommandation.

## Compte rendu attendu

En français, concis : ce qui fonctionne (vérifié, avec les mesures), ce qui reste, les écarts par rapport
à ce prompt et leur raison, résultats des tests.
