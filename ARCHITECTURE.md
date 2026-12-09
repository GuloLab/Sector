# Architecture — SplitScreen

## Modules

| Projet | Rôle | Dépendances |
|---|---|---|
| `src/SplitScreen.Core` | Cœur pur : géométrie, dispositions, calcul des zones en pixels, voisinage directionnel, affectation fenêtre→zone, état de bascule/zoom, raccourcis (analyse), configuration JSON + migration. | aucune (net10.0) |
| `src/SplitScreen.App` | Adaptateurs Win32 (P/Invoke `DllImport` écrits à la main), moteur d'orchestration, superpositions, icône de notification, éditeur. | Core, WinForms |
| `tests/SplitScreen.Core.Tests` | Tests unitaires xUnit du cœur. | Core |

## Flux d'événements

```
SetWinEventHook (hors contexte, thread UI)          RegisterHotKey → WM_HOTKEY
  FOREGROUND / MOVESIZESTART|END / MINIMIZE*         │
  OBJECT_SHOW|DESTROY / OBJECT_LOCATIONCHANGE        │
        │                                            ▼
        ▼                                     ZoneEngine.OnHotkey(action)
  WindowFilter (gérable ?) ──non──► ignoré            │
        │ oui                                          │
        ▼                                              ▼
  ZoneEngine.OnLocationChange ──► agrandie ? plein écran sans bordure ?
        │ cible = zone(fenêtre) [+ marges invisibles mesurées]
        ▼
  WindowMover.Apply (idempotent : rien si déjà à la cible ; limiteur anti-combat)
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

## Modèle de données

- `LayoutDefinition` : liste de zones en coordonnées normalisées (0..1) de la zone de travail ; calcul
  pixel avec marges uniformes (`gap` à 96 ppp, mis à l'échelle par moniteur).
- Identité moniteur stable : chemin d'interface du périphérique (`EnumDisplayDevices`,
  `EDD_GET_DEVICE_INTERFACE_NAME`). Clé de configuration d'écrans = identifiants triés.
- `config.json` (`%APPDATA%\SplitScreen`) : `version`, raccourcis, `gap`, `monitorSets[clé][moniteur]`,
  dispositions personnalisées, processus ignorés (V2 : règles, instantanés).

## Décisions

- **WinForms plutôt que WPF** : en *Per-Monitor V2*, WinForms travaille directement en pixels physiques
  (comme Win32) — superpositions exactes sans conversion DIP ; `NotifyIcon` natif ; démarrage plus léger.
- **P/Invoke manuel (`DllImport`) plutôt que CsWin32** : ~55 fonctions, signatures explicites, structures à
  chaînes (`MONITORINFOEX`, `DISPLAY_DEVICE`) marshalées sans code non sûr ni surface générée.
- Écartés : pilote IddCx (noyau, hors périmètre), injection de DLL (risques antitriche/stabilité),
  `SPI_SETWORKAREA` (une seule zone de travail par moniteur, incompatible 2×2).

## Risques et levée

| Risque | Levée |
|---|---|
| Applications qui ré-imposent leur taille (vidéo, jeux) | limiteur anti-combat + liste d'exclusion |
| Marges invisibles variables (Chrome/Edge, UWP) | mesure par fenêtre, repli sur `DWMWA_EXTENDED_FRAME_BOUNDS` |
| DPI différent entre écrans | double `SetWindowPos` (déplacer puis dimensionner) |
| Fenêtres élevées (UIPI) | échec `SetWindowPos` détecté → notification unique + démarrage élevé optionnel |
| F2 (cœur) non prouvé | `scripts/smoke-test.ps1` (fenêtre de test : F2/F3/F4, glisser) et `scripts/app-test.ps1` (Explorateur, Calculatrice UWP, Notepad, Terminal) |
| Raccourci accepté par `RegisterHotKey` mais intercepté par le shell (`Ctrl+Alt+Win+Tab`) | liste de combinaisons réservées dans Core, vérifiée au démarrage |
