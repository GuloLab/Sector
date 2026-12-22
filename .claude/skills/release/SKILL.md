---
name: release
description: Publier une nouvelle version de SplitScreen sur GitHub (numéro de version, journal, tests, zip, étiquette, release, contrôle de la mise à jour automatique). À utiliser quand l'utilisateur demande de publier, sortir ou préparer une version ou une release.
---

# Publier une version de SplitScreen

La mise à jour automatique lit la dernière release de `GuloLab/SplitScreen`. Étiquette `v<version>`, zip nommé
`SplitScreen-<version>-win-x64-portable.zip` et contenant le seul `SplitScreen.exe` : le moindre écart la casse pour tous
les utilisateurs. La version Linux n'est pas publiée, elle se construit depuis les sources.

**Accord explicite requis** avant l'étape 4 (push) et avant l'étape 6 (publication). « Prépare la version » s'arrête à l'étape 3.
Ne ferme pas et n'écrase pas `publish\SplitScreen.exe`, peut-être en cours d'utilisation.

## 1. État de départ
- `git fetch`, branche `master` à jour, aucun fichier suivi modifié. Une autre session travaille parfois dans ce dossier :
  en cas de modifications qui ne sont pas les tiennes, demande.
- `gh auth status` : le compte actif doit être `GuloLab`.
- Version : correctif `x.y.Z` si le journal n'a que des corrections, sinon `x.Y.0`. Propose-la si l'utilisateur ne l'a pas donnée.

## 2. Version et journal
- `<Version>` dans `src/SplitScreen.App/SplitScreen.App.csproj` **et** `src/SplitScreen.Desktop/SplitScreen.Desktop.csproj`.
- `CHANGELOG.md` : `## Non publié` devient `## <version> — <AAAA-MM-JJ>`. Compare avec `git log v<précédente>..` : rien ne doit manquer.

## 3. Tests, puis commit « Version <version> »
Build sans avertissement et tests unitaires (commandes dans `CLAUDE.md`), `scripts/test-linux.ps1`, et `scripts/test-vm.ps1`
avec l'exe construit. « Aucun résultat » de `test-vm.ps1` signale souvent un exe non signé bloqué dans la VM, pas une
régression : dis alors clairement que Windows n'a pas été testé sur un vrai bureau.

## 4. Push et intégration continue (accord requis)
Dans Bash, pour que git utilise le compte GuloLab :
```bash
git -c credential.helper= -c "credential.helper=!gh auth git-credential" push origin master
gh run list -R GuloLab/SplitScreen --commit "$(git rev-parse HEAD)" --json databaseId -q '.[0].databaseId'   # vide : attendre quelques secondes
gh run watch <id> -R GuloLab/SplitScreen --exit-status
```
Un échec arrête la publication.

## 5. Zip et notes
- `scripts/build.ps1 -SkipTests -Release <dossier temporaire>` : contrôle version, journal et dépôt, puis donne le zip et son SHA256.
- `notes.md`, en français, pour les utilisateurs : les rubriques du journal sans « Interne », puis
```markdown
### Téléchargement
SplitScreen-<version>-win-x64-portable.zip : décompresser et lancer SplitScreen.exe (Windows 11 x64, aucune installation ni runtime .NET requis).
SHA256 : <empreinte>
```

## 6. Publication (accord requis, en montrant les notes)
D'abord en brouillon, invisible pour la mise à jour automatique ; publiée seulement si l'empreinte correspond.
```bash
v=<version>; d=<dossier temporaire>; R=GuloLab/SplitScreen
git tag -a "v$v" -m "SplitScreen $v"
git -c credential.helper= -c "credential.helper=!gh auth git-credential" push origin "v$v"
gh release create "v$v" "$d/SplitScreen-$v-win-x64-portable.zip" -R $R --draft --verify-tag --title "SplitScreen $v" --notes-file "$d/notes.md"
gh release view "v$v" -R $R --json assets -q '.assets[] | .name + " " + .digest'   # comparer au SHA256 de l'étape 5
gh release edit "v$v" -R $R --draft=false --latest
```

## 7. Contrôle final
`gh api repos/GuloLab/SplitScreen/releases/latest -q '.tag_name, .draft, .prerelease, (.assets[] | .name + " " + .digest)'` doit
donner `v<version>`, `false`, `false`, le bon nom de zip et la bonne empreinte. Rends compte : adresse de la release, tests
faits, tests non faits.

## Pièges rencontrés
- `gh … --jq` avec des espaces ou des guillemets échoue sous PowerShell 5.1 : utiliser Bash.
- `--target` refuse un SHA abrégé (HTTP 422) : passer par l'étiquette et `--verify-tag`.
- Ne jamais remplacer le zip d'une version publiée : corriger par une nouvelle version.
