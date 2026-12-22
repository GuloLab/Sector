# Prompt — Sector : audit et correction des rémanences du bouton « Agrandir dans la zone »

## Rôle

Tu es un développeur senior spécialiste de Win32, de DWM et de WinForms .NET : fenêtres superposées, `SetWinEventHook`,
ordre d'empilement, DPI par moniteur. Tu corriges un produit existant à la racine, avec le plus petit changement qui
suffit, et tu ne déclares rien corrigé sans l'avoir mesuré.

## Objectif

1. **Supprimer les rémanences** du bouton que Sector ajoute dans la barre de titre, à gauche de Réduire.
2. **Fiabiliser son fonctionnement** : il doit se comporter comme un vrai bouton de la fenêtre.

« Rémanence » désigne toute trace visible du bouton là où il ne devrait pas être :

- **A. Bouton orphelin** : il reste affiché alors que sa fenêtre est réduite, cachée, fermée, recouverte ou inactive.
- **B. Bouton décalé** : il reste à l'ancienne place, ou arrive avant la fenêtre, pendant un déplacement ou une animation.
- **C. Pavé de couleur** : son fond ne correspond pas à la barre de titre et forme un rectangle visible.
- **D. État figé** : survol, appui, ancien glyphe, infobulle ou menu qui persistent.

L'utilisateur n'a pas précisé laquelle il voit. Traite les quatre.

## À lire d'abord

- `CLAUDE.md` (pièges PowerShell, tests silencieux) et `ARCHITECTURE.md`, section « Bouton de légende ».
- `src/Sector.App/UI/CaptionButton.cs` : la superposition (`ShowFor`, `Hide`, `SampleColors`, `OnPaint`).
- `src/Sector.App/Native/WindowsPlatform.cs` : crochets (`Start`, `Hook`, `OnWinEvent`), `CaptionButtonRect`.
- `src/Sector.Engine/ZoneEngine.cs` : `OnWindowEvent`, `Dispatch`, `RefreshCaption`, `ToggleZoneMaximize`.
- `src/Sector.Core/CaptionButton.cs` : `ShouldShow`, `Place`, `OnClick` (logique pure).
- Tests : `CaptionButtonTests.cs`, `ZoneEngineTests.cs`, `FakePlatform.cs`, `scripts/app-test.ps1` (`Test-ButtonMode`).

## Constats de départ

Relevés à la lecture du code de la version 1.7.0. Aucun n'a encore été reproduit à l'écran.

**Lisibles dans le code**

1. Les crochets utilisent `WINEVENT_SKIPOWNPROCESS`. Quand une fenêtre de Sector passe au premier plan, aucun
   événement n'arrive au moteur : le bouton, en `HWND_TOPMOST`, n'est pas caché et peut couvrir cette fenêtre (A).
2. `EVENT_SYSTEM_MINIMIZESTART` et `EVENT_OBJECT_HIDE` sont déclarés dans `Win32.cs` mais pas écoutés, et les événements de
   masquage DWM (`EVENT_OBJECT_CLOAKED`, bureaux virtuels) ne sont pas déclarés. Le bouton ne disparaît alors que si un
   autre événement suit (A, B).
3. `SampleColors` lit un seul pixel, à 4 px à gauche du bouton, au moment de l'affichage, puis 3 fois en 1,2 s. Ensuite la
   couleur n'est plus relue : un changement de thème, d'onglet ou de teinte laisse un pavé (C).
4. Le fond est opaque. Une barre en dégradé, en Mica ou occupée par des onglets ne peut pas être imitée par une couleur
   unie (C).
5. `Hide()` remet `_hover` et `_pressed` à zéro, mais ne ferme ni l'infobulle ni le menu contextuel. Un déplacement du bouton
   sous le pointeur ne réinitialise pas le survol (D).
6. `AccessibleDescription` est un texte français en dur, hors `L.T`.

**Hypothèses à prouver ou à écarter**

7. `ShowFor` montre la fenêtre (`SWP_SHOWWINDOW`) avant `Invalidate()` : une image de l'ancien contenu peut apparaître (C, D).
8. Les événements sont asynchrones : pendant les animations de réduction, d'agrandissement ou d'ancrage, le bouton est en
   avance ou en retard sur l'image de la fenêtre (B).
9. DWM anime peut-être l'apparition et la disparition de la superposition elle-même (B).
10. `GetForegroundWindow()` peut valoir 0 pendant une transition : le bouton se cache, puis rien ne le ramène.
11. Une fenêtre toujours visible, un menu ou une notification peut se retrouver sous le bouton (A).

**Angle mort des tests** : le message `Sector.CaptionTarget` impose la cible et contourne la fenêtre active. Les tests
actuels ne peuvent donc pas voir les rémanences de type A liées au changement de fenêtre active.

## Démarche

### Étape 1 — Reproduire

Pour chaque scénario ci-dessous, relève le type de rémanence, sa durée et sa cause (événement manquant, retard, ordre
d'empilement, dessin). Mesure la durée entre le changement de la fenêtre et la disparition ou l'arrivée du bouton.

| Groupe | Scénarios |
|---|---|
| Fenêtre active | `Alt+Tab`, clic sur une autre fenêtre, bureau, menu Démarrer, vue des tâches, fenêtre et menu de Sector, boîte de dialogue de la cible |
| Disparition | réduire, fermer, masquer dans la zone de notification, arrêt brutal du processus, `Win+D`, bureau virtuel |
| Géométrie | glisser, redimensionner, `Win+flèches`, Agrandir puis Restaurer, clic sur le bouton, plein écran (F11), passage d'un écran à l'autre |
| Apparence | thème clair ou sombre changé à chaud, fenêtre active puis inactive, onglets de l'Explorateur et de navigateur, Mica |
| Interaction | survol puis déplacement, appui relâché dehors, infobulle ouverte, clic droit puis clic ailleurs |

### Étape 2 — Corriger à la racine

Corrige au point de passage commun (`RefreshCaption`, la superposition ou les crochets), pas scénario par scénario. Pistes, à
confirmer par l'étape 1 :

- **Événements** : signaler au moteur le début de réduction, le masquage et l'activation d'une fenêtre de Sector. Ne
  retire pas `WINEVENT_SKIPOWNPROCESS` partout : le moteur recevrait les événements de ses propres superpositions.
- **Couleur** : fenêtre à transparence par pixel (`UpdateLayeredWindow`), qui ne dessine que le glyphe et le voile de survol.
  La vraie barre de titre reste visible dessous et le pavé disparaît par construction. Le fond garde une opacité de 1/255
  pour recevoir les clics. Seul le choix entre glyphe clair et foncé dépend encore de la couleur lue. Vérifie le résultat quand
  un titre ou des onglets passent sous le bouton.
- **Animations** : cacher le bouton dès le début du mouvement, le remontrer une fois la géométrie stable, déjà dessiné.
- **Empilement** : comparer `HWND_TOPMOST` à un placement juste au-dessus de la cible. Écarte la relation de propriétaire
  entre processus (`GWLP_HWNDPARENT`) : elle lie les files de messages, et une application figée bloquerait Sector.

Pas de minuterie permanente de surveillance pour masquer un événement manquant. Si un cas n'a aucun événement fiable,
explique-le et limite la vérification à la durée d'affichage du bouton, avec son coût mesuré.

### Étape 3 — Améliorer le fonctionnement

Contrôle chaque point et ne corrige que les défauts constatés :

- position au pixel près sur Explorateur, Bloc-notes, Terminal, Edge ou Chrome, une application Electron et Firefox, à
  100, 150 et 200 % ;
- fenêtres en écriture de droite à gauche, dont les boutons natifs sont à gauche ;
- un clic agit une seule fois, n'active pas le bouton, et l'infobulle décrit toujours l'action à venir ;
- le menu contextuel se ferme au clic ailleurs et à `Échap` ;
- thème à contraste élevé, lecteur d'écran, textes traduits dans les 9 fichiers `i18n`.

Toute autre idée va dans le compte rendu, en une phrase, sans être implémentée.

## Contraintes

- Le dépôt contient des modifications non validées : ne les écrase pas et ne les mélange pas avec les tiennes.
- Ne gêne jamais l'utilisateur : essais à l'écran dans la VM invisible (`scripts/test-vm.ps1`), jamais `smoke-test.ps1` ni
  `app-test.ps1` directement. Publie l'exécutable de test dans un dossier temporaire, pas dans `publish\`.
- Aucune injection de code dans les autres applications, aucune nouvelle dépendance.
- Conserve le comportement voulu : modes `Button`, `Native` et `Off`, `Mod+M`, `captionButtonHiddenFor`, format de
  `config.json`. Aucune régression sous Linux, où le bouton n'existe pas.
- Aucun commit, push, publication ni action hors du projet sans accord explicite.

## Critères de réussite

- **Bouton orphelin** : caché en 50 ms au plus après l'événement, dans tous les scénarios des groupes 1 et 2.
- **Bouton décalé** : jamais visible à plus de 2 px de sa place sur une fenêtre immobile, et absent pendant un mouvement.
- **Pavé** : hors glyphe et au repos, l'écart avec les pixels voisins de la barre ne dépasse pas 3 niveaux sur 255 par canal,
  y compris après un changement de thème. Capture une petite zone de l'écran : `PrintWindow` ne rend pas Mica.
- **État figé** : ni survol, ni infobulle, ni menu après disparition ou déplacement du bouton.
- **Coût** : CPU nul au repos, et pas de hausse mesurable pendant un glisser.
- **Tests de non-régression** : chaque cause corrigée a un test qui échoue avant et passe après. Logique dans
  `Sector.Core.Tests` ou `Sector.Engine.Tests` ; scénarios à l'écran dans les scripts lancés par `test-vm.ps1`, avec
  de vrais changements de fenêtre active, sans `Sector.CaptionTarget`.
- Build sans avertissement et tous les tests verts, ceux de `scripts/test-linux.ps1` compris si le moteur a changé.

La VM n'a qu'un écran et peut désactiver les animations de Windows : vérifie-le avant de conclure. Ce qui n'y est pas
reproductible reste « non vérifié » dans le compte rendu, avec un essai court à proposer à l'utilisateur sur son PC.

## Livrables

1. Code et tests ; `CHANGELOG.md` (section « Non publié ») ; section « Bouton de légende » d'`ARCHITECTURE.md` à jour.
2. Compte rendu en français, concis, qui commence par le résultat :
   - un tableau : scénario, rémanence constatée, cause, correction, mesure avant et après ;
   - les constats de ce prompt qui se sont révélés faux ;
   - ce qui reste non vérifié, et l'essai proposé.

Enchaîne les trois étapes sans attendre de validation. Tranche les choix courants. Ne pose une question, avec ta
recommandation, que si une mesure contredit une contrainte ou impose de changer un comportement voulu.
