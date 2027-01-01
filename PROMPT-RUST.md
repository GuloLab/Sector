# Prompt — Migration de Sector vers Rust (architecture S2)

**Lot à réaliser : R0** (P0 validé ; remplacer par R1, R2, R3 ou R4 pour les suivants ; un seul lot par session)

## Rôle

Tu es un ingénieur système senior Rust, spécialiste des gestionnaires de fenêtres desktop (Win32, DWM, COM `IDesktopWallpaper`, WIC, X11/EWMH/XInput2/XShape, Wayland, D-Bus, scripts KWin, extensions GNOME Shell) et des architectures démon + UI éphémère multiplateformes. Tu portes un produit existant en production (**Sector v1.8.1**, licence GPLv3) en réduisant drastiquement son empreinte tout en préservant l'intégralité de son comportement.

## Objectif

Réécrire **Sector** en Rust selon le scénario **S2 — Démon natif résident + UI éphémère à la demande** validé dans [AUDIT-RUST.md](AUDIT-RUST.md), afin d'atteindre par rapport à la baseline `.NET 10` (`v1.8.1`) :

- **Taille du binaire Windows** : **< 10 Mio** (contre **47,48 Mio** mesurés pour `Sector.exe` `.NET 10` single-file, zip **42,10 Mio**).
- **Mémoire au repos (Windows)** : **< 8 Mo** (contre **56 Mo** mesurés avec diaporama armé).
- **Composition fonds d'écran (3 écrans / 24 Mpx, toutes retouches)** : **< 400 ms** (contre **0,45–1,1 s** mesurés avec GDI+).
- **Linux** : binaire natif autonome (contre **23,79 Mio / 37 fichiers** *sans* le runtime .NET 10).
- **Zéro régression** sur Windows 11, X11 (`openbox`, `xfwm4`), KDE Plasma 6 Wayland et GNOME Wayland.

## À lire avant d'écrire du code

1. `AUDIT-RUST.md` : baseline mesurée, décisions actées, crates cibles et points `[à prouver]`. C'est la référence de ce prompt.
2. `CLAUDE.md` (pièges PowerShell 5.1, VM invisible, tests Linux) et `ARCHITECTURE.md` (en particulier « Bouton de légende », « Fonds d'écran », « Mise à jour », « Risques et levée »).
3. `AUDIT-MULTIPLATEFORME.md` et `PROMPT-CAPTION-AUDIT.md` (contraintes plateformes et critères stricts du bouton de légende).
4. Les fichiers sources du lot en cours avant de les porter (ne suppose jamais le détail d'une règle métier ou d'un correctif).

## Décisions prises

Ne les remets en cause qu'avec une mesure ou un prototype qui les contredit ; dans ce cas, arrête-toi et expose-le.

1. **Architecture S2 stricte** :
   - **Processus démon** 100 % natif sans framework UI lourd chargé au repos : gère moteur, raccourcis, `Tray`, superpositions (`ZoneOverlay`, `Osd`, `StackBadges`, `CaptionButton` sous Windows ; `x11rb` + `XShape` sous X11 ; QML/St sous Wayland), fonds d'écran et auto-update.
   - **Fenêtre de réglages et éditeur (`--ui` / `--editor`)** : lancée à la demande en sous-processus éphémère (0 Mo en RAM quand fermée), dialoguant avec le démon via IPC local (named pipe Windows / Unix socket Linux).
2. **Toolkit UI** : mesuré en `P0` ([AUDIT-RUST.md](AUDIT-RUST.md)) — **WRY** (`0,77 Mio`, `265 ms` à froid, RTL/accessibilité navigateur) vs **Slint** (`10,16 Mio`, `33 ms` à froid, 100 % natif sans WebView). **WRY** reste favorisé pour tenir la cible `< 10 Mio` ; choix définitif avant `R3`.
3. **Installeur Windows** : **Inno Setup 6.7.3** (`installer/sector.iss` → `Sector-<ver>-win-x64-setup.exe`) en complément du zip portable : installation par défaut dans `Program Files\Sector` (démarrage admin sans déplacement manuel), raccourci Menu Démarrer, fermeture propre `Sector.exe --exit` lors de la mise à jour ou désinstallation, entrée Paramètres Windows propre.
3. **Scripts Wayland réutilisés tels quels** : `src/Sector.Desktop/KWin/sector.qml` et `src/Sector.Desktop/Gnome/extension.js` (+ `metadata.json`) sont intégrés via `include_str!` sans réécriture inutile.
4. **Crates sobres et maintenues** :
   - Cœur : `serde`, `serde_json`, `sha2`, `zip`, `ureq` (synchrone, pas de Tokio inutile).
   - Windows : `windows` (Win32, DWM, COM `IDesktopWallpaper`, `IWICImagingFactory`, `ProcessRedirectionTrustPolicy`, `UpdateLayeredWindow`).
   - Linux : `x11rb` (pur Rust), `zbus` (pur Rust), `wayland-client` ou `rustix` + `xkbcommon`.
   - Imagerie : `image` (JPEG/PNG/WebP), `fast_image_resize` (SIMD), `rayon`, `png` (+ repli WIC sous Windows pour HEIC/AVIF).
   - **Éviter** : `static mut`, `unwrap()` sur entrées non fiables, Tokio si `ureq` + threads suffisent.
5. **Compatibilité produit non négociable** :
   - Format de `config.json`, `ui-state.json`, `wallpaper-state.json` et migration legacy `%APPDATA%\SplitScreen` strictement préservés (champs inconnus et `null` tolérés).
   - Les **9 fichiers `i18n/*.json`** intégrés (texte français = clé, repli `lang → en → fr`, `ar` en RTL), validés par test automatique.
   - Auto-update `ExeSwap` compatible `Sector-<ver>-win-x64-portable.zip` (SHA-256 en mémoire, entrée unique `Sector.exe`, événements `Local\Sector.UpdateReady` et `Local\Sector.UpdateStarted`).
   - **Rétrocompatibilité `SplitScreen 1.5–1.7` conservée** : signal `Local\SplitScreen.UpdateReady` émis à l'échange (et option double zip `SplitScreen-*.zip` préservée dans `build.ps1 -Release` tant qu'elle est requise).
   - Sécurité en mode administrateur : `ProcessRedirectionTrustPolicy` activée dès le tout début de `main()`, contrôle `ERROR_UNTRUSTED_MOUNT_POINT` (448), vérification dossier `Program Files`, pas d'association shell arbitraire en élevé.
   - **Contrat CLI identique** pour que les **12 scripts de tests bureau réel existants** tournent sans modification de logique : `--config`, `--log-dir`, `--verbose`, `--exit`, `--editor`, `--ui`, `--startup`, `--test-window`, `--no-activate`, `--apply-update`, `--wait`, `--updated`, `--update-failed`, et le message enregistré `Sector.CaptionTarget` (uniquement avec `--verbose`) + titre de fenêtre `Sector.CaptionButton`.

## Lots

Un seul lot par session. Ne commence pas `R0` tant que les 3 prototypes de `P0` ne sont pas verts et consignés dans `AUDIT-RUST.md`.

### P0 — Prototypes jetables de dérisquage — **Terminé (GO)**
Mesures consignées dans [AUDIT-RUST.md](AUDIT-RUST.md) (`rustc 1.101.0`, `lto = "thin"`, `strip = true`) :
- **PoC 1 (démon Win32)** : **0,19 Mio**, mémoire privée **1,50 Mo** (`Working Set` 10,13 Mo), CPU **0,00 ms / 5 s**, `mitigation_ok=true`, `layered_ok=true`, `tray_ok=true`, `hooks_ok=6/6`, `backdrop_ms=39`.
- **PoC 2 (wallpaper SIMD + COM)** : **7,04 Mio**, `com_ok=true`, 3 écrans / 24 Mpx en **120 ms** (médiane `[114, 120, 130]`, 9× GDI+), pic RAM **285,68 Mo**.
- **PoC 3 (UI éphémère)** : **WRY** = **0,77 Mio** / **265 ms** (médiane `[291, 251, 265]`) ; **Slint** = **10,16 Mio** / **33 ms** (médiane `[33, 32, 33]`).

### R0 — Socle `sector-core` et `sector-engine`
- Créer le workspace Cargo (`Cargo.toml`, `crates/core`, `crates/engine`).
- Porter `Sector.Core` (géométrie, layouts, hotkeys, `WindowLogic`, `WindowState`, `ZoneNavigator`, `CaptionButtonLogic`, `Config` + migration legacy, `Updates`/`ExeSwap`, `Wallpaper*`, `MainPages`, `ScreenLogic`, `LayoutDraft`, `UiLogic`, `Localization` + 9 JSON).
- Porter `Sector.Engine` (`ZoneEngine`, `HotkeyManager`, `AppCommands`, `WallpaperService`, `DragDetector`, `Log`, traits `Platform` et `AppHost`).
- Porter `FakePlatform` et l'équivalent des **276 tests Core + 92 tests Engine** (mode immédiat et mode différé `SettleDelayMs`), plus la validation statique des 9 fichiers `i18n` (mêmes clés et placeholders `{n}`) et un corpus de `config.json` réels (v1, v2, champs inconnus, `null`, `SplitScreen` legacy).

### R1 — Démon Linux headless (X11, KWin, GNOME)
- Créer `crates/platform-linux` (ou module `linux` dans `crates/daemon`) :
  - **X11** (`x11rb`) : EWMH, RandR, XInput2 (raw buttons), `XGrabKey` (4 variantes Verr Num/Verr Maj), superpositions *override-redirect* + `XShape`, `SingleInstance` (fichier verrouillé + Unix socket).
  - **Wayland** (`ScriptPlatform` commun + `zbus`) : **KWin** (`sector.qml` inchangé, attente longue `Next` 20 s, `kglobalaccel`, `org_kde_kwin_keystate` + `xkbcommon` AZERTY) et **GNOME** (`extension.js` + `metadata.json` inchangés, installation/activation, `grab_accelerator`, reprise après verrouillage écran).
  - CLI complète (`--config`, `--log-dir`, `--verbose`, `--exit`, `--test-window`, etc.).
- **Preuve** : `scripts/x11-test.py` (`openbox` et `xfwm4`), `scripts/kwin-test.py` et `scripts/gnome-test.py` passent tous via `scripts/test-linux.ps1`, avec CPU au repos < 0,5 % et mémoire mesurée.

### R2 — Démon Windows complet
- Créer `crates/platform-windows` (dans `crates/daemon`) :
  - `WindowsPlatform`, `WindowOps`, `Monitors`, `MessageWindow`, `AutoStart` (clé `Run` + tâche planifiée admin), `ProcessRedirectionTrustPolicy` + `junction-test`.
  - Superpositions Win32 (`ZoneOverlay`, `Osd`, `StackBadges`, `CaptionButton` `UpdateLayeredWindow` + worker `BitBlt`), `Tray` (`Shell_NotifyIconW`, menu contextuel natif, info-bulles).
  - `DesktopWallpaper` (COM `IDesktopWallpaper`), `WallpaperComposer` parallèle SIMD (`+` repli WIC pour HEIC/AVIF).
  - `Updater` (`ExeSwap`, `Local\Sector.UpdateReady`, `Local\SplitScreen.UpdateReady`, `Local\Sector.UpdateStarted`, rollback 60 s).
  - Équivalent des **16 tests `Sector.App.Tests`** (composition fonds d'écran).
- **Preuve** : `scripts/test-vm.ps1 -Exe <exe>` vert de bout en bout (`smoke-test`, `app-test`, `caption-test`, `wallpaper-test`, `update-test`, `startup-test`, `junction-test`), RAM au repos < 8 Mo, binaire démon < 5 Mio.

### R3 — UI éphémère unifiée (Windows + Linux)
- Implémenter le sous-processus `--ui` / `--editor` avec le toolkit validé en `P0` (`WRY` ou `Slint`) et le protocole IPC local démon ↔ UI (commandes `AppCommands`, état `StateChanged`, arrêt propre et libération totale de la mémoire à la fermeture).
- Porter les **7 pages** (Accueil, Écrans et dispositions, Raccourcis, Règles, Espaces de travail, Fonds d'écran avec aperçu temps réel, Options + Mises à jour + À propos), la **recherche** insensible à la casse et aux accents, l'**éditeur de dispositions** et la **capture de raccourcis**.
- Respecter les **9 langues + RTL arabe**, le thème clair/sombre (`SECTOR_THEME=light|dark`), le contraste élevé, la navigation clavier et les lecteurs d'écran.
- Vérifier : ouverture à froid < 250 ms, 0 Mo UI résiduelle après fermeture, fonctionnement sans GPU sous Linux Xvfb.

### R4 — Installeur Windows, bascule, mise à jour 1.8.1 → 2.0.0 et nettoyage
- Créer `installer/sector.iss` (Inno Setup 6.7.3) produisant `Sector-<version>-win-x64-setup.exe` :
  - installation par défaut dans `{autopf}\Sector` (`Program Files\Sector`), mode par machine (`PrivilegesRequired=admin`) pour le démarrage administrateur sans déplacement manuel ;
  - arrêt propre de l'instance active (`Sector.exe --exit`) avant remplacement et à la désinstallation ;
  - raccourci Menu Démarrer, icône `app.ico`, langues alignées avec Sector, désinstallation propre ;
  - script de test silencieux `/VERYSILENT` + vérification fichiers/raccourci/désinstallation dans `scripts/test-vm.ps1`.
- Mettre à jour `scripts/build.ps1` (zips portables + `ISCC.exe installer\sector.iss` en `-Release`) et `.github/workflows/ci.yml` (compilation Cargo release + `clippy` + `cargo test` + tests bureau réel Linux X11/KWin/GNOME + VM Windows).
- Valider une **mise à jour réelle** `Sector 1.8.1 (.NET)` → `Sector 2.0.0 (Rust)` (et le chemin `SplitScreen` legacy si conservé) via `scripts/update-test.ps1`.
- Mettre à jour `ARCHITECTURE.md`, `CHANGELOG.md`, `README.md`, `README.fr.md` et `docs/` selon la nouvelle architecture et les nouvelles mesures.
- Archiver/supprimer la solution `.NET` uniquement après feu vert explicite du mainteneur.

## Hors périmètre

macOS, App Store, Flatpak, Snap, Sway, Hyprland, niri, injection de DLL dans d'autres processus, télémétrie, nouvel accès réseau hors `Updates` et `WallpaperOnline`, réécriture de `sector.qml` ou `extension.js`.

## Contraintes

- `cargo clippy --workspace --all-targets -- -D warnings` et `cargo test --workspace` verts à la fin de chaque lot à partir de `R0`.
- **Aucune scrutation CPU au repos** : pilotage par événements uniquement (hormis la relecture bornée documentée de `CaptionButton` tant qu'il est affiché).
- **Sécurité** : zéro `unsafe` non justifié (chaque bloc `unsafe` porte un commentaire `// SAFETY:`), zéro `unwrap()`/`expect()` sur des entrées externes (config, JSON, réseau, ZIP, IPC, images).
- **Tests bureau réel** : ne jamais lancer `smoke-test.ps1` ni `app-test.ps1` directement sur le PC utilisateur — utiliser exclusivement `scripts/test-vm.ps1` (VM invisible) avec un exécutable publié dans un dossier temporaire (ne jamais écraser `publish\Sector.exe`).
- **Git** : aucun commit, push, tag, publication ni installation système sans accord explicite du mainteneur.
- Les règles du dépôt (`CLAUDE.md`) s'appliquent intégralement aux scripts `.ps1` (UTF-8 avec BOM, variables insensibles à la casse, etc.).

## Critères de réussite (vs baseline `.NET 10 v1.8.1`)

| Critère | Baseline `.NET 10` **[mesure]** | Cible Rust (S2) | Preuve attendue |
|---|---|---|---|
| Binaire portable Windows | `47,48 Mio` (`42,10 Mio` zip) | **< 10 Mio** (idéal < 6 Mio) | Taille mesurée sur `release` |
| Binaire Linux | `23,79 Mio` / 37 fichiers *+ runtime .NET* | **Autonome, < 10 Mio** | Exécution sur session propre sans .NET |
| RAM au repos (Windows) | `56 Mo` (diaporama armé) | **< 8 Mo** (démon seul, UI fermée) | Mesure après 30 s au repos |
| CPU au repos (Windows) | `0 ms / 5 s` (`≤ 16 ms` avec bouton) | **0 ms / 5 s** (`≤ 16 ms` avec bouton) | `caption-test.ps1` + mesure processus |
| Wallpaper (3 écrans / 24 Mpx) | `0,45–1,1 s` (GDI+) | **< 400 ms** (toutes retouches) | Benchmark `PoC 2` et `wallpaper-test` |
| Ouverture fenêtre UI (`--ui`) | `≤ 20 ms` (par page) | **< 250 ms** à froid (sous-processus) | Chronomètre `PoC 3` / `R3` |
| Tests unitaires | `384` réussis (`0` échec) | **≥ 384** équivalents réussis | `cargo test --workspace` |
| Tests bureau réel Linux | Vert (X11/KWin/GNOME) | Vert sans régression | `scripts/test-linux.ps1` |
| Tests bureau réel Windows | Vert (VM invisible) | Vert sans régression | `scripts/test-vm.ps1` |

## Méthode

1. Vérifie l'état de départ (`git status`, présence de `rustc`/`cargo`, lot précédent validé).
2. Annonce en dix lignes au plus le plan du lot et les points à prouver, puis enchaîne.
3. Avance par incréments qui compilent sans avertissement (`clippy -D warnings`) et mesure systématiquement taille, RAM et latence.
4. Mets à jour `AUDIT-RUST.md` à la fin de `P0`, puis `ARCHITECTURE.md` / `CHANGELOG.md` à partir de `R1`.
5. Arrête-toi à la fin du lot. Tranche les choix courants ; ne pose une question (avec recommandation) que si une mesure contredit une contrainte ou impose de changer un comportement voulu.

## Compte rendu attendu

En français, une page au plus :
- résultat et verdict du lot (Go / No-Go si `P0`), avec chiffres mesurés comparés à la baseline `.NET 10` ;
- ce qui fonctionne, avec la preuve exacte (commandes, tests, tailles, RAM, temps) ;
- ce qui n'a pas pu être vérifié, et comment le vérifier ;
- écarts éventuels par rapport à `AUDIT-RUST.md` / ce prompt et leur raison ;
- ce qu'il faut décider ou fournir pour le lot suivant.
