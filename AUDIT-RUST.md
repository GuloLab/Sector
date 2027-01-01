# Audit — Migration de Sector vers Rust (`v1.8.1`)

État du code analysé : version `1.8.1` (commit `7dd16a3`), licence **GPLv3** ([LICENSE](LICENSE)) **[code]**.  
Cahier des charges associé : [PROMPT-RUST.md](PROMPT-RUST.md).

Fiabilité des affirmations : **[code]** lu dans le dépôt, **[mesure]** mesuré localement ou repris des mesures d'[ARCHITECTURE.md](ARCHITECTURE.md), **[doc]** documentation officielle d'une crate ou API, **[à prouver]** hypothèse à lever par un prototype jetable.

## Décisions actées par le mainteneur

1. **Scénario S2 retenu** — *Démon Rust natif + UI éphémère à la demande*, pour réduire la taille du binaire, la mémoire au repos et améliorer les performances (notamment la composition multi-écrans des fonds d'écran).
2. **Choix UI tranché sur les mesures `PoC 3`** — arbitrage objectif entre **WRY** (0,77 Mio, 265 ms à froid, RTL/accessibilité navigateur natifs, dépendance WebKitGTK sous Linux) et **Slint** (10,16 Mio, 33 ms à froid, 100 % natif sans navigateur, GPLv3).
3. **Rétrocompatibilité `SplitScreen 1.5–1.7` conservée** — maintien du signal `Local\SplitScreen.UpdateReady` (et conservation de l'option du double zip si le parc 1.7 le nécessite encore au moment de la bascule v2.0).
4. **Installeur Windows ajouté (`installer/sector.iss`)** — package **Inno Setup 6.7.3** (`Sector-<ver>-win-x64-setup.exe`) en complément du zip portable : installation par défaut dans `Program Files\Sector` (permet le démarrage en administrateur sans déplacement manuel), raccourci Menu Démarrer, arrêt propre `Sector.exe --exit` lors d'une mise à jour ou désinstallation, désinstalleur propre dans Paramètres Windows, et test silencieux `/VERYSILENT` intégré à `scripts/test-vm.ps1`.

## 1. Verdict exécutif

**Go sur S2 (démon Rust natif + UI éphémère à la demande) : les 3 prototypes de dérisquage (`P0`) sont validés.** No-Go sur la réécriture monolithique (S3) et sur l'hybride FFI (S1).

- **S3 (monolithe Rust)** écarté : l'interface représente **39 % du code C#** (~6 070 lignes sur ~15 450) **[code]** avec des exigences strictes (Per-Monitor V2, Fluent Windows 11, 9 langues + RTL arabe, contraste élevé, lecteurs d'écran, rendu logiciel Linux sans GPU). Coupler l'UI au démon alourdit la RAM au repos sans gain produit face à S2.
- **S1 (hybride Rust via FFI)** écarté : `Sector.Core` + `Sector.Engine` (~5 421 lignes) tournent déjà à **0 ms CPU au repos** **[mesure]**. Une frontière C ABI/FFI cumulerait deux toolchains sans retirer le runtime .NET, les 47,48 Mio du binaire Windows ni les 56 Mo de RAM au repos.
- **Pourquoi S2 (confirmé par `P0`)** : un démon Win32 Rust complet avec `ProcessRedirectionTrustPolicy`, `SetWinEventHook`, `Tray` et `UpdateLayeredWindow` pèse **0,19 Mio**, consomme **1,50 Mo de mémoire privée** (`working set` 10,13 Mo) et **0,00 ms CPU / 5 s** au repos **[mesure]**. Le pipeline wallpaper parallèle SIMD traite 3 écrans / 24 Mpx avec toutes retouches en **120 ms** (vs **1,1 s** GDI+, **9× plus rapide**) **[mesure]**.
- **Arbitrage UI restant à figer avant `R3`** : **WRY** tient facilement l'objectif `< 10 Mio` (**+0,77 Mio** vs **+10,16 Mio** pour Slint), avec RTL arabe et accessibilité navigateur natifs, mais ouvre à **265 ms** (contre **33 ms** pour Slint, 15 ms au-dessus du seuil de 250 ms avec double `requestAnimationFrame`).

## 2. Baseline factuelle (`v1.8.1`) et résultats `P0`

### Modules et dépendances **[code]**

| Projet | Fichiers | Lignes | Dépendances externes | Rôle |
|---|---:|---:|---|---|
| `src/Sector.Core` | 19 `.cs` + 9 `.json` | 2 710 C# (+ 6 030 i18n) | **0 NuGet** (`net10.0`) | Géométrie, layouts, hotkeys, config, i18n, `Updates`, `WallpaperOnline` |
| `src/Sector.Engine` | 8 `.cs` | 2 711 C# | **0 NuGet** (`net10.0`) | `ZoneEngine` (1 273 l.), `WallpaperService` (636 l.), `AppCommands`, `IPlatform` |
| `src/Sector.App` | 21 `.cs` | 6 217 C# (dont **4 337** en `UI/`) | **0 NuGet** (`net10.0-windows`, WinForms) | Win32/DWM/COM/GDI+/WIC, `CaptionButton`, `Updater`, UI Fluent manuelle |
| `src/Sector.Desktop` | 16 `.cs` + 3 scripts | 3 812 C# (dont **1 733** en `UI/`) + 564 QML/JS | **Avalonia 12.2.2** (+ `Tmds.DBus.Protocol` transitif) | X11 (668 l.), KWin + `sector.qml`, GNOME + `extension.js`, UI Avalonia logiciel |
| `tests/*` | 20 `.cs` | 3 378 C# | xUnit | Tests unitaires Core/Engine/App (`FakePlatform`) |
| `scripts/*` | 13 scripts | — | PowerShell 5.1 / Python 3 | **12 scripts boîte noire** (VM Windows, Xvfb openbox/xfwm4, KWin, GNOME) |

### Mesures réelles de référence (`.NET 10 v1.8.1`) **[mesure]**

Mesurées sur cette machine (SDK `.NET 10.0.405`, commit `7dd16a3`) et reprises d'[ARCHITECTURE.md](ARCHITECTURE.md) :

| Indicateur | Valeur mesurée | Source |
|---|---|---|
| Build `Sector.slnx` Release | **5,98 s**, 0 avertissement, 0 erreur | Mesuré localement (`dotnet build`) |
| Tests unitaires xUnit | **384 réussis** (`Core`: 276 en 577 ms, `Engine`: 92 en 924 ms, `App`: 16 en 2 s) | Mesuré localement (`dotnet test`) |
| Publish Windows single-file (`win-x64`, options de `scripts/build.ps1`) | **10,86 s** — `Sector.exe` = **49 783 112 o (47,48 Mio)** | Mesuré localement (`dotnet publish`) |
| Zip portable Windows (`Sector-1.8.1-win-x64-portable.zip` équivalent) | **44 145 463 o (42,10 Mio)** | Mesuré localement (`Compress-Archive`) |
| Publish Linux non autonome (`linux-x64`, options de `ci.yml`) | **2,48 s** — **37 fichiers**, **24 941 108 o (23,79 Mio)** *sans runtime .NET* | Mesuré localement (`dotnet publish`) |
| Mémoire au repos (Windows, diaporama armé) | **56 Mo** (`MainForm` libérée + `GC.Collect()`) | [ARCHITECTURE.md](ARCHITECTURE.md) |
| CPU au repos (Windows) | **0 ms / 5 s** (diaporama armé), **≤ 16 ms / 5 s** (bouton de légende affiché) | [ARCHITECTURE.md](ARCHITECTURE.md) |
| Ouverture d'une page de la fenêtre principale | **≤ 20 ms** à la première visite | [ARCHITECTURE.md](ARCHITECTURE.md) |
| Composition fonds d'écran (3 écrans / 24 Mpx) | **0,45 à 1,1 s** (GDI+ sérialise les appels) | [ARCHITECTURE.md](ARCHITECTURE.md) |

### Résultats réels de la Phase 0 (`P0`, `rustc 1.101.0`, `lto = "thin"`, `strip = true`) **[mesure]**

| Prototype | Résultats mesurés | Seuil Go/No-Go | Statut |
|---|---|---|---|
| **PoC 1 — Démon Win32 + `CaptionButton`** (`windows 0.101`) | Exe : **203 776 o (0,19 Mio)** · Mémoire privée : **1,50 Mo** (`Working Set` : **10,13 Mo** incl. DLL Windows) · CPU repos : **0,00 ms / 4 996 ms** · `mitigation_ok=true`, `layered_ok=true`, `tray_ok=true`, `hooks_ok=6/6`, `backdrop_ok=true` (`39 ms`) | RAM privée `< 8 Mo`, exe `< 3 Mio`, CPU `0 ms` | **GO** |
| **PoC 2 — Wallpaper parallèle SIMD + COM** (`windows 0.101`, `image 0.25`, `fast_image_resize 6.2`, `rayon 1.12`, `png 0.18`) | Exe : **7 381 504 o (7,04 Mio)** · `com_ok=true` (`monitors=1`, `position=4`) · 3 écrans / 24 Mpx (décodage JPEG + flou 1-2-1 + resize SIMD + matrice couleur + darken + PNG Fast) : **[114, 120, 130] ms**, **médiane 120 ms** · Pic RAM : **285,68 Mo** · PNG cumulés : `17,37 Mo` | `< 400 ms`, pic RAM `< 450 Mo` | **GO** (9× plus rapide que GDI+ 1,1 s) |
| **PoC 3a — UI WRY** (`wry 0.58`, `tao 0.38`, WebView2 `159.0.4402.78`) | Exe : **804 352 o (0,77 Mio)** · Ouverture à froid (double `rAF`) : **291, 251, 265 ms** (**médiane 265 ms**) | `< 250 ms` | **Limite (+15 ms)** — meilleur poids, RTL/accessibilité navigateur |
| **PoC 3b — UI Slint** (`slint 1.19`, `renderer-software`, `compat-1-18`) | Exe : **10 653 184 o (10,16 Mio)** · Ouverture à froid : **33, 32, 33 ms** (**médiane 33 ms**) | `< 250 ms` | **GO vitesse (8× WRY)** — mais **+10,16 Mio** d'exe |

> **Enseignement clé de `PoC 2`** : le binaire wallpaper seul pèse **7,04 Mio** (avec `image` + `moxcms` + `pxfm` + `zune-jpeg` + `fast_image_resize` + `rayon`). Pour rester sous `< 10 Mio` sur le binaire complet en **WRY**, activer `opt-level = "s"` / `lto = "fat"` et limiter strictement les features d'`image`. En **Slint**, le binaire total dépassera ~14–16 Mio non compressé (zip ~6–8 Mio).

### Prérequis locaux constatés **[mesure]**

| Outil | État | Détail |
|---|---|---|
| SDK `.NET 10` | Présent | `10.0.405` (runtime `10.0.16`) |
| Rust (Windows) | **Installé** | `rustc 1.101.0` / `cargo 1.101.0` (`stable-x86_64-pc-windows-msvc`) |
| Rust (WSL `Debian`) | **Installé** | `rustc 1.101.0` (`x86_64-unknown-linux-gnu`) |
| Inno Setup 6 | **Installé** | `6.7.3` (`C:\Users\ICC-MAZ\AppData\Local\Programs\Inno Setup 6\ISCC.exe`) |
| MSVC Build Tools | Présent | `C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools` (`VC.Tools.x86.x64`) |
| WebView2 Runtime | Présent | `159.0.4402.78` (`EdgeWebView\Application`) |
| Bac à sable Windows | Présent | `WindowsSandbox.exe` (pour `scripts/test-vm.ps1`) |
| WSL2 | Présent | `Debian` (actif ; paquets `libwebkit2gtk-4.1-dev 2.54.3`, `libgtk-3-dev 3.24.49`, `libxkbcommon-dev 1.7.0`, `build-essential 12.12`, `pkg-config 1.8.1` disponibles dans apt), `AxoLot-*` (arrêtés) |

### Dette et contraintes notables **[code]**

- **Single-file `.NET` verrouillé après lancement** : impose une double copie dans `Updater.cs` / `Updates.cs` (`ExeSwap.Apply`).
- **Goulot GDI+** : `WallpaperComposer.cs` documente explicitement que décoder en parallèle ne gagne rien car GDI+ sérialise.
- **Linux Avalonia en rendu logiciel** : `X11RenderingMode.Software` forcé dans `Sector.Desktop/Program.cs` pour éviter des dizaines de Mo de pilotes OpenGL.
- **Dette `unsafe` Linux** : `Xlib.cs` code en dur les offsets 64 bits de l'union `XEvent` (192 octets) ; `WaylandKeys.cs` décode `recvmsg`/`cmsghdr`/`SCM_RIGHTS` à la main en pointeurs bruts.

## 3. Audit technique brique par brique

| Brique | Volume | Difficulté Rust | Crates / APIs cibles | Risque principal |
|---|---:|---|---|---|
| `Sector.Core` + `i18n` | 2 710 l. + 9 JSON | **Faible** | `serde`, `serde_json`, `sha2`, `zip`, `ureq` (TLS natif ou `rustls`) | Désérialisation tolérante de `config.json` (champs inconnus, `null`, migration `SplitScreen`) |
| `Sector.Engine` | 2 711 l. | **Faible–Moyenne** | `std` + trait `Platform` + `std::sync::mpsc` | Mapping propre des événements et minuteurs mono-thread (`IPlatform`) |
| Windows Natif (`Win32`, `WindowOps`, `Monitors`, `AutoStart`) | ~850 l. | **Moyenne** | `windows` | État du callback `SetWinEventHook` via `thread_local! { RefCell<...> }` (**prouvé en `PoC 1`**) |
| `CaptionButton` + `Overlays` + `Tray` (Windows) | ~840 l. | **Moyenne–Élevée** | `windows` (`UpdateLayeredWindow`, Direct2D/DirectWrite ou GDI), `Shell_NotifyIconW` | Fidélité pixel des 15 correctifs v1.8.1 (alpha 1/255, `ShowJustAbove`, `Segoe Fluent Icons` grid-fit, RTL, UIA) |
| `DesktopWallpaper` + `WallpaperComposer` + `WicImage` | ~510 l. | **Moyenne** | `windows` (`IDesktopWallpaper`, `IWICImagingFactory`), `image`, `fast_image_resize`, `rayon`, `png` | Threading COM (`COINIT_APARTMENTTHREADED` **prouvé en `PoC 2`**), repli WIC pour HEIC/AVIF |
| `Updater` (`ExeSwap`) | ~310 l. | **Faible** | `windows` (`CreateEventW`, `OpenEventW`, `WaitForSingleObject`), `zip`, `sha2` | Respect strict de `Local\Sector.UpdateReady`, `Local\SplitScreen.UpdateReady`, `Local\Sector.UpdateStarted` |
| **Installeur Windows** | nouveau (`installer/sector.iss`) | **Faible** | **Inno Setup 6.7.3** (`ISCC.exe`) | Arrêt propre `--exit` avant remplacement, installation `Program Files\Sector`, désinstallation propre |
| Linux X11 (`X11Platform`, `Xlib`) | ~770 l. | **Faible–Moyenne** | **`x11rb`** (pur Rust : EWMH, RandR, XInput2, XShape) | **Plus sûr et plus propre qu'en C#** (fin des offsets `XEvent` codés en dur) |
| Linux Wayland (KWin + GNOME + `ScriptPlatform`) | ~950 l. + 564 QML/JS | **Faible–Moyenne** | **`zbus`** (pur Rust), `wayland-client` ou `rustix` + `xkbcommon-sys`, `include_str!` | `sector.qml` et `extension.js` **100 % inchangés** ; valider le long-polling D-Bus `Next` (20 s) |
| **UI Réglages & Éditeur (Win + Linux)** | **~5 100 l.** | **Critique** | **WRY** (0,77 Mio, 265 ms) ou **Slint** (10,16 Mio, 33 ms) — décision avant `R3` | 7 pages, éditeur interactif, aperçu wallpaper, 9 langues + RTL arabe, accessibilité, sans GPU Linux |
| Tests & CI | 3 378 l. + 12 scripts | **Faible–Moyenne** | `cargo test` + **12 scripts existants réutilisés** | Tests bureau réel agnostiques au langage ; validation immédiate à chaque lot |

### Points restant `[à prouver]`

- Comportement de `zbus` en serveur D-Bus avec réponse différée de 20 s (`KWinPlatform.Next`) sous KWin 6.6+ (à valider en `R1`).
- Fidélité pixel du glyphe `CaptionButton` et écart couleur ≤ 3/255 sous `caption-test.ps1` dans la VM invisible (à valider en `R2`).
- Validation de `ProcessRedirectionTrustPolicy` + `ERROR_UNTRUSTED_MOUNT_POINT` (448) sous `junction-test.ps1` (appel API prouvé `true` en `PoC 1`, comportement réel à prouver en `R2`).
- Support réel du **RTL arabe**, des **lecteurs d'écran** (Narrator/NVDA, AT-SPI), du **contraste élevé Windows** et du fonctionnement sous Linux Xvfb sans GPU pour le toolkit UI retenu en `R3` (WRY vs Slint).

## 4. Comparatif des scénarios et choix UI

| Critère | **S0 — .NET 10 optimisé** | **S1 — Hybride Rust (FFI)** | **S2 — Rust Démon + UI éphémère (retenu)** | **S3 — Rust monolithe** |
|---|---|---|---|---|
| **Effort estimé** | 1–2 sem-h | 5–8 sem-h | 10–16 sem-h | 14–22 sem-h |
| **Risque de régression** | **Faible** | Élevé (FFI, double debug) | Moyen–Élevé (mitigé par les 12 scripts bureau réel) | **Très élevé** |
| **RAM au repos (Win)** | ~45–56 Mo **[mesure]** | ~50–60 Mo | **1,50 Mo privée / 10,13 Mo WS** *(PoC 1)* **[mesure]** | ~15–35 Mo **[à prouver]** |
| **Taille binaire Win** | 47,48 Mio **[mesure]** | ~50–55 Mio | **~5–8 Mio** *(WRY + wallpaper)* / **~14–16 Mio** *(Slint)* **[mesure PoC]** | ~14–25 Mio |
| **Binaire Linux** | 23,79 Mio *+ runtime .NET* **[mesure]** | Idem + `.so` | **Autonome** *(+ libwebkit2gtk si WRY)* | Autonome, plus lourd |
| **Perf wallpaper (3 écrans)** | ~0,2–0,4 s (hors GDI+) | ~0,12 s | **120 ms** *(PoC 2, 9× vs GDI+)* **[mesure]** | 120 ms |
| **Ouverture UI (`--ui`)** | ≤ 20 ms/page **[mesure]** | ≤ 20 ms/page | **265 ms** (WRY) / **33 ms** (Slint) **[mesure PoC 3]** | Instantanée |
| **Contre-argument majeur** | Garde 56 Mo RAM, 47 Mio exe, 2 UIs et runtime Linux | Pire des deux mondes | Effort initial élevé ; arbitrage taille (WRY) vs latence/indépendance Linux (Slint) | Perd le gain maximal de RAM au repos |

### Arbitrage final UI (`WRY` vs `Slint`) — synthèse `PoC 3`

- **WRY (favori actuel selon objectif taille)** : **+0,77 Mio** (garde l'application sous les **~8 Mio** tout compris), RTL arabe et accessibilité navigateur natifs (WebView2 déjà installé sur Windows 11 `159.0.4402.78`), **0 Mo RAM** quand fermée. Inconvénients : **265 ms** à froid (contre 33 ms) et dépendance paquet `libwebkit2gtk-4.1` sous Linux.
- **Slint (alternatif 100 % natif)** : **33 ms** à froid (**8× plus rapide**), 0 navigateur, rendu logiciel pur exemplaire sous Linux, licence **GPLv3** compatible. Inconvénients : **+10,16 Mio** à lui seul (binaire total ~14–16 Mio non compressé), RTL arabe à valider visuellement.

## 5. Feuille de route (S2 + installeur Windows)

- **P0 — Prototypes jetables (`PoC 1, 2, 3`)** : **Terminé — GO.**
- **R0 — `sector-core` + `sector-engine`** : workspace Cargo (`crates/core`, `crates/engine`), 9 JSON `i18n`, validation `config.json`, équivalent des **368 tests** Core + Engine (`FakePlatform`).
- **R1 — Démon Linux** : `x11rb`, `zbus` (`sector.qml` et `extension.js` inchangés), `wayland-client`/`xkbcommon`, validé par `x11-test.py`, `kwin-test.py`, `gnome-test.py`.
- **R2 — Démon Windows** : `windows-rs`, `CaptionButton`, `Overlays`, `Tray`, `Wallpaper` (SIMD + repli WIC), `Updater` (`Sector` + `SplitScreen`), `ProcessRedirectionTrustPolicy`, validé par `scripts/test-vm.ps1`.
- **R3 — UI éphémère unifiée** : processus `--ui` / `--editor` (WRY ou Slint), IPC local (named pipe Windows / Unix socket Linux), 7 pages + éditeur + aperçu wallpaper.
- **R4 — Installeur Windows, bascule & release** : `installer/sector.iss` (Inno Setup → `Sector-<ver>-win-x64-setup.exe`, test `/VERYSILENT` dans `test-vm.ps1`), `build.ps1`, `.github/workflows/ci.yml`, test de mise à jour `1.8.1 (.NET)` → `2.0.0 (Rust)` dans `update-test.ps1`, mise à jour documentation et archivage .NET.

## 6. Résultats mesurés — Migration Rust 2.0.0 (livrée)

| Critère | **.NET 10 v1.8.1** | **Rust 2.0.0 (S2)** | Gain / Verdict |
|---|---|---|---|
| **Exécutable Windows (`Sector.exe`)** | `47,48 Mio` | **`4,44 Mio`** (`4 657 664 o`) | **−91 %**, autonome (CRT statique `+crt-static`, zéro DLL `VCRUNTIME140*.dll`) |
| **Installeur Windows (Inno Setup 6)** | absent | **`3,19 Mio`** (`3 344 521 o`, `Sector-2.0.0-win-x64-setup.exe`) | 8 langues, arrêt propre `--exit`, SHA256 vérifié |
| **Exécutable Linux (`Sector`)** | `23,79 Mio (+ runtime .NET)` | **`2,72 Mio`** (`2 848 272 o`) | **Autonome**, zéro GTK/WebKit/Avalonia dans le démon |
| **RAM privée au repos (Windows)** | `~56 Mo` | **`2,4 Mo`** (`smoke-test`) | **−96 %** |
| **RAM au repos (Linux X11)** | `~55 Mo` | **`3 Mo RSS / 0 Mo privés`** | `0,00 %` CPU (`openbox` et `xfwm4`) |
| **CPU au repos** | `< 0,5 %` | **`0,000 %`** (Win) / **`0,00 %`** (Linux) | `0 ms` CPU pendant 300 déplacements du bouton de légende |
| **Démarrage / placement (Linux X11)** | — | **`4 ms`** démarrage / **`0–33 ms`** placement | UI enfant éphémère ouverte en **`6–11 ms`** |
| **Qualité & compilation** | — | **`0` warning** `clippy -D warnings` | Windows **44/44** tests unitaires OK, Linux 100 % vert |
| **Tests bureau réel Windows Sandbox** | 7/7 | **8/8 suites (`code 0`)** | `smoke` (15/15), `app` (4/4), `caption` (45/45), `update` (15/15), `wallpaper` (25/25), `junction` (15/15), `startup` (11/11), `installer` (14/14) |
| **Tests bureau réel Linux X11** | — | **2/2 (`code 0`)** | `openbox` **32/32 OK**, `xfwm4` **32/32 OK** |

*Note : `Sector.exe` dans `publish\` et les projets `.NET 10` (`Sector.slnx`, `src/`, `tests/`) sont conservés intacts jusqu'à validation finale.*

## Sources

- Dépôt : [ARCHITECTURE.md](ARCHITECTURE.md), [AUDIT-MULTIPLATEFORME.md](AUDIT-MULTIPLATEFORME.md), [PROMPT-CAPTION-AUDIT.md](PROMPT-CAPTION-AUDIT.md), [CHANGELOG.md](CHANGELOG.md), [scripts/build.ps1](scripts/build.ps1), [.github/workflows/ci.yml](.github/workflows/ci.yml).
- Écosystème Rust : [`windows`](https://github.com/microsoft/windows-rs), [`x11rb`](https://github.com/psychon/x11rb), [`zbus`](https://github.com/dbus2/zbus), [`ureq`](https://github.com/algesten/ureq), [`fast_image_resize`](https://github.com/Cykooz/fast_image_resize), [`wry`](https://github.com/tauri-apps/wry), [`slint`](https://github.com/slint-ui/slint), [Inno Setup 6](https://jrsoftware.org/isinfo.php).
