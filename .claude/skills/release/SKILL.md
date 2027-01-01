---
name: release
description: Publier une nouvelle version de Sector sur GitHub (numéro de version, journal, tests, zip, étiquette, release, contrôle de la mise à jour automatique). À utiliser quand l'utilisateur demande de publier, sortir ou préparer une version ou une release.
---

# Publier une version de Sector

La mise à jour automatique lit la dernière release de `GuloLab/Sector`. Étiquette `v<version>`, zip nommé
`Sector-<version>-win-x64-portable.zip` et contenant le seul `Sector.exe` : le moindre écart la casse pour tous
les utilisateurs. L'installeur Windows `Sector-<version>-win-x64-setup.exe` est publié aux côtés des deux zips. Le même
programme est publié aussi dans `SplitScreen-<version>-win-x64-portable.zip` (`SplitScreen.exe`) : les versions 1.5.0 à
1.7.0 ne cherchent que ce nom. Ne jamais créer de dépôt `GuloLab/SplitScreen` : il couperait la redirection dont elles
dépendent. La version Linux n'est pas publiée, elle se construit depuis les sources.

**Accord explicite requis** avant l'étape 4 (push) et avant l'étape 6 (publication). « Prépare la version » s'arrête à l'étape 3.
Ne ferme pas et n'écrase pas `publish\Sector.exe`, peut-être en cours d'utilisation.

## 1. État de départ
- `git fetch`, branche `master` à jour, aucun fichier suivi modifié. Une autre session travaille parfois dans ce dossier :
  en cas de modifications qui ne sont pas les tiennes, demande.
- `gh auth status` : le compte actif doit être `GuloLab`.
- Version : correctif `x.y.Z` si le journal n'a que des corrections, sinon `x.Y.0`. Propose-la si l'utilisateur ne l'a pas donnée.

## 2. Version et journal
- `version = "<version>"` dans `Cargo.toml` (`[workspace.package]`) **et** `#define MyAppVersion "<version>"` dans `installer/sector.iss`.
- `CHANGELOG.md` : `## Non publié` devient `## <version> — <AAAA-MM-JJ>`. Compare avec `git log v<précédente>..` : rien ne doit manquer.

## 3. Tests, puis commit « Version <version> »
Lint et tests unitaires Rust (`cargo clippy --workspace --all-targets -- -D warnings`, `cargo test --workspace`, commandes dans `CLAUDE.md`), `scripts/test-linux.ps1`, et `scripts/test-vm.ps1 -Exe <exe> -Setup <setup>`
avec l'exe et l'installeur construits, à côté du `SplitScreen.exe` publié en 1.7.0 (passage à Sector, dans `update-test.ps1`). « Aucun résultat » de `test-vm.ps1` signale souvent un exe non signé bloqué dans la VM, pas une
régression : dis alors clairement que Windows n'a pas été testé sur un vrai bureau.

## 4. Push et intégration continue (accord requis)
Dans Bash, pour que git utilise le compte GuloLab :
```bash
git -c credential.helper= -c "credential.helper=!gh auth git-credential" push origin master
gh run list -R GuloLab/Sector --commit "$(git rev-parse HEAD)" --json databaseId -q '.[0].databaseId'   # vide : attendre quelques secondes
gh run watch <id> -R GuloLab/Sector --exit-status
```
Un échec arrête la publication.

## 5. Artefacts et notes
- `scripts/build.ps1 -SkipTests -Release <dossier temporaire>` : contrôle version, journal et dépôt, puis produit l'installeur `Sector-<version>-win-x64-setup.exe`, les deux zips portables (`Sector` et `SplitScreen`) et leurs SHA256.
- `notes.md`, en français, pour les utilisateurs : les rubriques du journal sans « Interne », puis
```markdown
### Téléchargement
- **Installeur** : `Sector-<version>-win-x64-setup.exe` (Windows 10/11 x64, sans runtime .NET ni dépendance externe).
  SHA256 : `<empreinte>`
- **Portable** : `Sector-<version>-win-x64-portable.zip` : décompresser et lancer `Sector.exe` (Windows 10/11 x64, aucune installation ni runtime .NET requis).
  SHA256 : `<empreinte>`
- **Compatibilité 1.5.0–1.7.0** : `SplitScreen-<version>-win-x64-portable.zip` (mise à jour automatique des anciennes versions).
  SHA256 : `<empreinte>`
```

## 6. Publication (accord requis, en montrant les notes)
D'abord en brouillon, invisible pour la mise à jour automatique ; publiée seulement si les empreintes correspondent.
```bash
v=<version>; d=<dossier temporaire>; R=GuloLab/Sector
git tag -a "v$v" -m "Sector $v"
git -c credential.helper= -c "credential.helper=!gh auth git-credential" push origin "v$v"
gh release create "v$v" "$d/Sector-$v-win-x64-setup.exe" "$d/Sector-$v-win-x64-portable.zip" "$d/SplitScreen-$v-win-x64-portable.zip" -R $R --draft --verify-tag --title "Sector $v" --notes-file "$d/notes.md"
gh release view "v$v" -R $R --json assets -q '.assets[] | .name + " " + .digest'   # comparer aux SHA256 de l'étape 5
gh release edit "v$v" -R $R --draft=false --latest
```

## 7. Contrôle final
`gh api repos/GuloLab/Sector/releases/latest -q '.tag_name, .draft, .prerelease, (.assets[] | .name + " " + .digest)'` doit
donner `v<version>`, `false`, `false`, les 3 fichiers (`setup.exe` et les deux zips) et les bonnes empreintes. Rends compte : adresse de la release, tests
faits, tests non faits.

## Pièges rencontrés
- `gh … --jq` avec des espaces ou des guillemets échoue sous PowerShell 5.1 : utiliser Bash.
- `--target` refuse un SHA abrégé (HTTP 422) : passer par l'étiquette et `--verify-tag`.
- Ne jamais remplacer le zip d'une version publiée : corriger par une nouvelle version.
