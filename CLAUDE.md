# Sector — notes pour Claude

Architecture, décisions et risques : lire `ARCHITECTURE.md` avant de toucher au moteur ou à un adaptateur.

## Commandes

- Build, lint et tests unitaires : `cargo clippy --workspace --all-targets -- -D warnings`, `cargo test --workspace`, puis `cargo build --release -p sector` (sous PowerShell, préfixer `$env:PATH = "$env:USERPROFILE\.cargo\bin;$env:PATH"` si absent).
- Installeur Windows : `scripts/build.ps1 -Installer` (`target\installer\Sector-<version>-win-x64-setup.exe` via Inno Setup 6).
- Tests sur bureau réel : `scripts/build.ps1 -OutDir <dossier temporaire> -Installer`, puis
  `scripts/test-vm.ps1 -Exe <exe> -Setup <setup>`. Ne pas écraser `publish\Sector.exe`, peut-être en cours d'utilisation.
- Tests Linux (X11, KDE, GNOME, sessions invisibles dans WSL, ~1 min) : `scripts/test-linux.ps1`, à lancer après toute
  modification de `crates/sector/src/linux/` ou de `crates/sector-engine`. `-Only x11-openbox` pour un seul bureau.
- Publier une version : suivre `.claude/skills/release/SKILL.md` (skill `release`, invisible si la session est ouverte dans
  le dossier parent : lire alors le fichier).
- Les `PROMPT*.md` sont des cahiers des charges, pas des consignes à exécuter.
- Les projets `.NET` historiques (`Sector.slnx`, `src/`, `tests/`) sont conservés intacts : les crates Rust embarquent
  encore des ressources depuis `src/` (`i18n/*.json`, `app.ico`, `app.manifest`, `sector.qml`, `extension.js`).

## Scripts PowerShell (`scripts/*.ps1`, exécutés par Windows PowerShell 5.1)

- **Encodage** : enregistrer les `.ps1` en UTF-8 **avec BOM**. Sans BOM, PS 5.1 les lit en ANSI et un `→`
  devient `â†’`, dont le `’` est traité comme un guillemet → erreurs d'analyse trompeuses.
- **Variables insensibles à la casse** : `$H` et `$h` sont la même variable. Ne jamais réutiliser un nom
  qui ne diffère que par la casse (ex. `$h` = handle de fenêtre écrasé par `$H` = hauteur).
- **SendInput** : la structure `INPUT` doit faire **40 octets** en x64 (l'union inclut `MOUSEINPUT`).
  Une structure clavier seule (32 octets) fait échouer `SendInput` sans erreur visible.
- **`$null` vers une méthode .NET** : un paramètre `string` reçoit `""`, pas `null`. Passer
  `[NullString]::Value` (ex. `FindWindow([NullString]::Value, $titre)`).
- **Pas d'accélérateur `[ushort]`** en PS 5.1 : écrire `[UInt16]` / `[UInt16[]]`.
- **Alias prioritaires sur les fonctions** : une fonction `R` est masquée par l'alias `R` (`Invoke-History`).
  Nommer les fonctions en `Verbe-Nom` (ex. `New-Rect`).

## Tests sur le bureau réel

- **Ne jamais gêner l'utilisateur** : lancer `scripts/test-vm.ps1` (VM invisible, ~3 min), pas `smoke-test.ps1` ni
  `app-test.ps1` directement. L'exe doit être autonome (`cargo build --release -p sector`, CRT statique `+crt-static` dans
  `.cargo/config.toml`) : la VM n'a ni .NET ni `VCRUNTIME140*.dll`.
- **`PrintWindow` ne rend pas Mica** : la barre de titre de Notepad/Explorateur sort d'une autre couleur que
  l'écran. Pour vérifier une couleur ou un fond, capturer une petite zone de l'écran (fenêtre au premier plan).
- **Edge avec un profil neuf** ouvre une boîte d'accueil modale : la fenêtre est `WS_DISABLED`, donc ignorée par
  Sector. Lancer Edge en `--inprivate` dans les tests.
