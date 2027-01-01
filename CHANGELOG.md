# Journal des modifications

## 2.0.0 — 2027-01-01

### Ajouts
- **Migration complète en Rust (architecture S2)** : démon résident natif + interface éphémère à la demande (Windows : Win32 + WebView2 via `wry` ; Linux : X11/EWMH via `x11rb`, KWin/GNOME Wayland via `zbus`, fenêtre UI enfant X11 éphémère).
- **Installeur Windows (Inno Setup 6)** : `Sector-2.0.0-win-x64-setup.exe` (`3,19 Mio`), multilingue (8 langues), installation dans `{autopf}\Sector`, raccourci Menu Démarrer, arrêt propre `--exit` avant mise à niveau à chaud ou désinstallation, conservation de `%APPDATA%\Sector`.
- **Gains mesurés** :
  - Exécutable Windows autonome (CRT statique, zéro dépendance `VCRUNTIME140*.dll`) : **4,44 Mio** (vs 47,48 Mio en .NET 10, **−91 %**).
  - Exécutable Linux autonome : **2,72 Mio** (vs 23,79 Mio + runtime .NET).
  - Mémoire privée au repos : **2,4 Mo** sous Windows (vs ~56 Mo en .NET 10, **−96 %**), **3 Mo RSS / 0 Mo privés** sous Linux (`0,00 %` CPU).
  - Ouverture UI : **371–469 ms** sous Windows (WebView2 à froid), **6–11 ms** sous Linux.

### Interne
- Workspace Cargo : `crates/sector-core`, `crates/sector-engine`, `crates/sector` (`44/44` tests Windows, `0` warning `clippy -D warnings` Windows et Linux).
- `installer/sector.iss` et `scripts/installer-test.ps1` (intégré à `scripts/test-vm.ps1 -Setup`).
- `scripts/build.ps1` et `.github/workflows/ci.yml` basculés sur Rust + Inno Setup (les deux zips `Sector` et `SplitScreen` restent produits en `-Release` pour la compatibilité 1.5.0–1.7.0).
- Les projets `.NET` historiques (`Sector.slnx`, `src/`, `tests/`) sont conservés intacts jusqu'à validation finale des mainteneurs.
- Alignement de `CLAUDE.md`, `.claude/skills/release/SKILL.md`, `renovate.json` et `.gitattributes` sur Rust ; ajout de `stale.yml` et mesure CPU au repos portée à 20 s dans `caption-test.ps1`.

## 1.8.1 — 2026-12-22

### Corrections
- Bouton « Agrandir dans la zone » : il ne reste plus affiché quand sa fenêtre est réduite, masquée ou remplacée par une
  autre, y compris par celle de Sector ou par le bureau. Il disparaît dès que la fenêtre bouge et revient une fois l'animation
  de Windows terminée.
- Il ne laisse plus de rectangle de couleur dans la barre de titre, même quand le thème change : seul son dessin est affiché.
- Il revient à chaque fois que sa fenêtre redevient active ; il pouvait rester absent.
- Son menu se ferme avec Échap ou d'un clic ailleurs.
- Il passe sous les fenêtres toujours visibles (vidéo flottante, notifications) au lieu de les recouvrir.
- Fenêtres de droite à gauche (arabe, hébreu) : il est à côté des boutons de Windows, à gauche, et non à l'opposé.
- L'afficher ne bloque plus Sector pendant la lecture de l'écran.
- Sa description pour les lecteurs d'écran suit la langue choisie.

### Interne (aucun changement visible)
- `scripts/caption-test.ps1`, lancé par `test-vm.ps1` : le bouton face à de vrais changements de fenêtre active, de position et
  de thème. `test-vm.ps1` rapporte aussi l'erreur d'un script interrompu.

## 1.8.0 — 2026-12-22

### Ajouts
- **Identité Sector** : SplitScreen devient **Sector**, avec une nouvelle direction artistique (**S-Interlock** sarcelle `#0F766E` / jade `#14B8A6`, nouveau logo SVG et ses déclinaisons monochromes/wordmark, nouvelle icône d'application multi-tailles, icône de zone de notification actif/en pause et bannière GitHub `social-preview`).
- Migration transparente au démarrage : si `%APPDATA%\Sector\config.json` n'existe pas encore, les réglages de `%APPDATA%\SplitScreen` (`config.json`, `ui-state.json`, `wallpaper-state.json`) sont copiés sans supprimer l'ancien dossier.
- Mise à jour depuis SplitScreen 1.5.0 à 1.7.0 par *Options* → *Mises à jour* : réglages, démarrage avec Windows, tâche
  d'administrateur et fond d'écran sont repris. Le fichier garde son nom, `SplitScreen.exe` : vos raccourcis restent valables.
- Lancer `Sector.exe` ouvre sa fenêtre. Auparavant, seule une icône apparaissait près de l'horloge.
- *Options* → *Démarrer réduit dans la zone de notification* : au démarrage de l'ordinateur, Sector n'ouvre pas sa
  fenêtre. Activé au départ, comme auparavant.
- Linux : même comportement, à l'ouverture de session.

### Interne (aucun changement visible)
- Projets, solution, namespaces, exécutable et identifiants D-Bus renommés de `SplitScreen` en `Sector`.
- `scripts/startup-test.ps1`, lancé par `test-vm.ps1` : lancement, démarrage avec Windows et en administrateur.
- `scripts/update-test.ps1` teste aussi le passage de SplitScreen 1.7.0 à Sector ; `build.ps1 -Release` produit les deux zips.
- `scripts/gnome-test.py` : mesure au repos fiable, malgré les sursauts isolés de GNOME Shell.

## 1.7.0 — 2026-12-22

### Ajouts
- Fonds d'écran, images en ligne : l'image astronomique du jour de la NASA, avec son titre et son crédit, ou l'image d'une
  adresse HTTPS. SplitScreen ne se connecte que si vous choisissez l'une d'elles, une fois par jour. Sans connexion, la
  dernière image reçue reste en place.

## 1.6.0 — 2026-12-22

### Ajouts
- Page *Fonds d'écran* (Windows) : une image par écran, par zone, ou une seule étendue sur plusieurs écrans, avec un aperçu
  fidèle. Image, couleur unie ou dégradé ; cinq ajustements ; couleur dominante, dégradé ou image floutée autour d'une
  image trop petite ; compensation des bords et des différences de densité entre écrans. Désactivée au départ.
- Fonds d'écran, retouches : zoom, décalage, rotation, miroir ; gris, sépia, inversé, luminosité, contraste, saturation,
  teinte ; flou et assombrissement.
- Fonds d'écran, diaporama : images ou dossiers, au hasard sans répétition, par nom ou par date, à intervalle régulier ou à
  heure fixe. Il se suspend en jeu plein écran, sur batterie et session verrouillée.
- Fonds d'écran, profils : raccourci par profil, export et import, et déclencheurs selon les écrans, le thème de Windows,
  l'heure ou l'espace de travail restauré. Sous-menu *Fond d'écran* dans le menu de l'icône.
- Le fond d'avant est gardé, et revient quand vous désactivez la fonction. Un fond choisi ensuite dans Windows n'est jamais
  écrasé.
- Linux, GNOME 50 et 51 sous Wayland : mêmes fonctions que sous X11. Au premier lancement, SplitScreen propose d'installer
  son extension GNOME Shell, active à la session suivante, et de la réactiver si elle est désactivée. Les autres sessions
  Wayland (Sway…) ne sont pas prises en charge.

### Corrections
- `config.json` illisible (faute de frappe, fichier abîmé) : SplitScreen reprend la copie de secours au lieu des réglages
  par défaut, et garde le fichier d'origine à côté. *Recharger* conserve alors les réglages en cours.
- Valeur inconnue dans `config.json` (retour à une version antérieure, par exemple) : elle seule est ignorée ; auparavant,
  tous les réglages revenaient aux valeurs par défaut. Un élément `null` n'empêche plus SplitScreen de démarrer.
- *Règles par application*, sous Windows : taper dans une règle ne ramène plus son écran à 1.
- Supprimer une règle depuis l'icône pendant sa modification n'en écrase plus une autre.
- Une application ajoutée aux applications ignorées n'est plus déplacée, même si elle était déjà dans une zone.
- Suspendre les zones ne fait plus réapparaître une fenêtre réduite ou cachée, agrandie dans sa zone.
- Changer de disposition pendant la suspension remet dans leur zone les fenêtres qui y étaient agrandies.
- Démarrage en administrateur : SplitScreen démarre aussi sur batterie, et Windows ne l'arrête plus au débranchement du
  secteur ni après 72 heures. Un démarrage déjà activé est corrigé au prochain lancement en administrateur.
- Une application bloquée ne fige plus SplitScreen : il attend sa réponse 5 secondes au plus, puis laisse sa fenêtre en place.
- Linux (X11) : tourner la molette pendant un glisser n'y met plus fin.
- GNOME : si l'extension est en erreur ou prévue pour une autre version de GNOME, SplitScreen propose de la remplacer par
  la sienne quand les fichiers diffèrent.
- Mise à jour : une coupure pendant la copie de la nouvelle version laisse l'ancienne en place.
- Une fenêtre ne peut plus être prise pour celle d'une application fermée auparavant (règles, applications ignorées).
- La fenêtre principale libère tous les éléments qu'elle remplace ; le bouton *Annuler* des saisies suit la langue choisie.

### Sécurité
- *Démarrer en administrateur* exige que `SplitScreen.exe` soit dans `Program Files`. Ailleurs, n'importe quel programme
  pouvait le remplacer et obtenir les droits d'administrateur à l'ouverture de session. Si ce démarrage est déjà activé
  depuis un autre dossier, il continue de fonctionner, mais SplitScreen demande de déplacer le fichier.
- Lancé en administrateur, SplitScreen ne suit plus les redirections de dossier créées sans droits d'administrateur. Un
  programme ordinaire pouvait s'en servir pour lui faire écraser ou supprimer un fichier protégé.

### Interne (aucun changement visible)
- `WallpaperService` dans le moteur, projet de tests `SplitScreen.App.Tests`, et `scripts/wallpaper-test.ps1`, lancé par
  `test-vm.ps1`.
- `scripts/test-vm.ps1` désactive Smart App Control dans la VM jetable seulement : il y bloquait l'exe non signé.
- Base `ScriptPlatform` commune aux bureaux Wayland ; adaptateur `Gnome/` (extension GNOME Shell en GJS, D-Bus) et
  `scripts/gnome-test.py` : l'application réelle dans un GNOME Shell virtuel invisible, aussi en intégration continue.
- `scripts/update-test.ps1`, lancé par `test-vm.ps1` : la mise à jour réelle dans la VM, sans réseau (échange réussi,
  échange impossible, nouvelle version qui ne démarre pas).
- `scripts/test-linux.ps1` : les tests X11, KDE et GNOME de l'intégration continue, dans WSL. `gnome-test.py` signale enfin
  ses échecs par son code de sortie.
- `scripts/build.ps1 -Release` et skill `release` : préparation et procédure de publication.

## 1.5.0 — 2026-12-20

### Ajouts
- Mise à jour depuis *Options* : SplitScreen cherche une nouvelle version sur GitHub, la télécharge, la contrôle, se
  remplace et se rouvre avec les mêmes réglages. Si la nouvelle version ne démarre pas, l'ancienne revient. Vérification
  au démarrage possible, une fois par jour au plus, désactivée au départ : sans votre demande, aucune connexion.
- Adresse d'assistance, splitscreen@gulolab.fr, dans *Options* → *À propos*.
- Première version pour Linux, sessions X11 (XFCE, Cinnamon, MATE, openbox…), à construire depuis les sources : zones,
  raccourcis, glisser avec Maj, plusieurs écrans, règles, espaces de travail, éditeur, icône de notification et fenêtre
  principale. La configuration a le même format que sous Windows. Sans équivalent sous X11 : le bouton ajouté dans la
  barre de titre, le plein écran limité à la zone et les coins droits à marge 0.
- KDE Plasma 6 sous Wayland : mêmes fonctions, et le plein écran (F11, vidéo) reste dans la zone. SplitScreen charge un
  script dans KWin au démarrage et le retire à l'arrêt, sans rien installer. Les autres sessions Wayland (GNOME, Sway…) ne
  sont pas prises en charge.

### Interne (aucun changement visible)
- Nouveau projet `SplitScreen.Desktop` (Avalonia, adaptateur X11) ; éditeur, pages et recherche partagent leur logique
  avec l'application Windows, dans Core.
- `scripts/x11-test.py` : l'application Linux réelle dans un serveur X invisible, aussi en intégration continue.
- Adaptateur `KWin/` (script QML, D-Bus, protocole Wayland « keystate ») et `scripts/kwin-test.py` : l'application réelle
  dans un KWin virtuel invisible, aussi en intégration continue.
- Moteur et commandes extraits dans `SplitScreen.Engine`, sans dépendance à Windows, derrière l'interface
  `IPlatform` : première étape vers Linux. `WindowsPlatform` en est l'implémentation actuelle.
- Le moteur accepte des déplacements de fenêtres différés (X11, Wayland) ; ils restent immédiats sous Windows.
- `scripts/test-vm.ps1` : tests sur bureau réel dans une VM invisible (Bac à sable Windows ouvert sur un bureau caché),
  avec de vraies frappes et le glisser avec Maj. `build.ps1 -Smoke` l'utilise.
- `scripts/smoke-test.ps1 -Silent` : raccourcis envoyés par message, sans frappe, souris ni changement de fenêtre
  active ; tout est vérifié sauf le glisser avec Maj.
- Suffixe `.exe` des règles et raccourcis réservés : selon le système.
- Tests du moteur sur un bureau simulé (`tests/SplitScreen.Engine.Tests`) et intégration continue GitHub Actions.

## 1.4.1 — 2026-12-14

### Changements
- Licence : GNU GPL v3 au lieu de MIT. Les versions jusqu'à 1.4.0 restent disponibles sous MIT.

## 1.4.0 — 2026-12-14

### Ajouts
- Interface en 10 langues : français, anglais, allemand, espagnol, portugais, italien, russe, arabe, hindi et
  chinois. SplitScreen suit la langue d'affichage de Windows (anglais si elle n'est pas proposée) ; *Options →
  Langue* permet d'en imposer une, appliquée au redémarrage (bouton « Redémarrer SplitScreen »). En arabe, les
  textes et les pages se lisent de droite à gauche.
- README en anglais ; la version française devient `README.fr.md`.

## 1.3.5 — 2026-12-14

### Ajouts
- Icône de l'application dans l'exécutable (`app.ico`, 16 à 256 px) : Explorateur, raccourcis, barre des tâches
  épinglée. Même dessin que l'icône de la zone de notification.
- Dépôt : licence MIT, logo dans le README, image d'aperçu (`assets/social-preview.png`).

## 1.3.4 — 2026-12-14

### Corrections
- Marge 0 : plus de trait ni de vide entre deux fenêtres voisines. Le calcul des zones était exact, mais
  Windows 11 trace une bordure de 1 px et arrondit les coins de chaque fenêtre. Une fenêtre placée dans une
  zone a désormais des coins droits et pas de bordure (comme une fenêtre ancrée par Snap) ; l'apparence par
  défaut revient quand elle quitte sa zone, quand la marge dépasse 0 ou quand SplitScreen se ferme.

## 1.3.3 — 2026-12-14

### Corrections
- Fenêtre principale : plus d'espace vide sous le contenu de certaines cartes (Configuration, choix de la
  disposition, Règles, Règle sélectionnée). Les rangées qui passent à la ligne (boutons, vignettes, zones)
  gardaient la hauteur d'une première mise en page étroite ; elles suivent maintenant leur largeur réelle.
  Le message vide de « Tester » ne réserve plus de ligne sous les boutons des règles.
- Fenêtre étroite : l'aide des lignes de réglage passe à la ligne au lieu d'être coupée sous le contrôle de
  droite ; dans l'en-tête des Raccourcis, le champ de recherche rétrécit au lieu de couper le titre.

### Ajouts
- `build.bat` : ferme SplitScreen, teste et publie (`scripts\build.ps1`), puis relance l'exécutable publié.

## 1.3.2 — 2026-12-14

### Performances
- Fenêtre principale : chaque page fait une seule mise en page par carte ou tableau quand elle s'affiche ou se
  recharge, au lieu de relancer celle de toute la page à chaque carte. Ouverture sur l'Accueil : 1,1 s → 0,4 s ;
  Règles 0,5 → 0,26 s ; Options 0,36 → 0,17 s.

### Corrections
- Bouton « Agrandir dans la zone » : il commence sous la bordure de 1 px que Windows trace en haut de la fenêtre,
  qui n'est plus interrompue au-dessus du bouton (épaisseur lue avec `DWMWA_VISIBLE_FRAME_BORDER_THICKNESS` ;
  aucune bordure quand la fenêtre est agrandie).

## 1.3.1 — 2026-12-14

### Corrections
- Instance lancée en administrateur : relancer `SplitScreen.exe` sans élévation ouvre de nouveau sa fenêtre
  (seul le message « ouvrir » est autorisé à franchir l'isolement UIPI ; quitter et l'éditeur restent bloqués).
  Si une instance plus ancienne refuse le message, un avertissement explicite remplace « déjà lancé ».
- Sécurité : lancé en administrateur, « Ouvrir config.json » et « Ouvrir les journaux » utilisent le Bloc-notes
  et l'Explorateur par leur chemin système au lieu de l'application associée (une association modifiable sans
  droits administrateur aurait hérité de l'élévation).

## 1.3.0 — 2026-12-13

### Refonte de l'interface (Fluent / Windows 11)
- Système de design centralisé dans `Theme` : couleurs claires/sombres, accent de Windows (repli bleu si le
  contraste est < 4,5:1), Segoe UI Variable, icônes Segoe Fluent Icons, coins arrondis ; barre de titre de la
  couleur de la fenêtre.
- Navigation façon NavigationView (pastille et barre d'accent, icônes, Options séparée) avec une recherche de
  réglages (`Ctrl+F`, insensible aux accents) qui ouvre la page et donne le focus au réglage.
- Toutes les pages en cartes. Accueil : état et compteurs, écrans avec Suspendre/Montrer, raccourcis essentiels en
  touches, espaces de travail. Écrans : parcours « 1. écran → 2. disposition », réglages en lignes. Raccourcis :
  groupes (Fenêtre active / Déplacer / Zones), filtre, combinaisons « Mod + M ». Règles et Espaces réorganisés.
  Options : interrupteurs Activé/Désactivé.
- Nouveaux contrôles dessinés et accessibles au clavier (Entrée/Espace, anneau de focus, noms UI Automation) :
  boutons principal/secondaire/danger, interrupteurs, champs encadrés, barres de message (succès/erreur/conflit).
- Listes : en-têtes de groupe dessinés (les groupes natifs restaient bleu foncé illisible en mode sombre).
- Menu de l'icône réordonné (état, pause, écrans, zones, espaces, règles, bouton Agrandir, Options, Ouvrir,
  Quitter) et dessiné en Fluent ; zone cible du glisser à la couleur d'accent avec « Relâcher pour placer ici ».

### Tests
- `DesignLogicTests` (Core) : touches abrégées, groupes de raccourcis, recherche de réglages, contraste WCAG.

## 1.2.0 — 2026-12-13

### Bouton « Agrandir dans la zone »
- Nouveau bouton à gauche de Réduire / Agrandir / Fermer sur la fenêtre active : agrandir dans la zone ↔ taille
  libre. Le bouton Agrandir de Windows, le double-clic sur la barre de titre et `Win+↑` agrandissent désormais sur
  l'écran entier ; Restaurer ramène dans la zone une fenêtre agrandie depuis sa zone.
- Agrandir dans la zone = pseudo-agrandissement (fenêtre normale à la taille de la zone) pour toutes les
  applications, afin que le bouton Agrandir natif reste « Agrandir ».
- Apparence des boutons de Windows 11 : glyphe de la police système (Segoe Fluent Icons) — carré d'Agrandir
  partagé en quatre zones, Restaurer quand la fenêtre est agrandie dans sa zone —, 10 px à 96 ppp, couleurs de
  survol et d'appui de Windows, même hauteur que les boutons natifs (navigateurs Chromium 40 px, applications
  Electron 34 px, fenêtres classiques selon DWM).
- Fenêtre superposée de SplitScreen (aucune injection) : jamais activée, couleur prise sur la barre de titre
  (reprélevée après les animations d'ouverture), cachée pendant un glisser, un plein écran ou un zoom.
  Position mesurée : boutons DWM des fenêtres classiques ; Chromium/Electron 45 + 46 + 46 px à 96 ppp.
- Clic droit sur le bouton : le masquer pour une application (`captionButtonHiddenFor`, réaffichage dans *Options*).
- Nouveau raccourci `Mod+M` (même effet que le bouton).
- Réglage `maximizeMode` (`Button` par défaut, `Native` = comportement 1.1, `Off` = écran entier sans bouton), dans
  *Options* et le menu de l'icône. Migration de la configuration v1 → v2 : `maximizeInZone: false` devient `Off`,
  sinon `Button`.
- Règles « agrandie » et espaces de travail : en mode `Button`, « agrandie » = agrandie dans la zone ; une fenêtre
  pseudo-agrandie est mémorisée comme agrandie.

### Tests
- `scripts/app-test.ps1` silencieux : Agrandir/Restaurer par `WM_SYSCOMMAND`, F11 et clic sur le bouton par messages
  postés, bouton imposé à la fenêtre de test (message `SplitScreen.CaptionTarget`) ; modes Native et Button ;
  alignement vérifié à ±2 px contre `WM_GETTITLEBARINFOEX` / UI Automation ; Edge lancé en InPrivate (sa boîte
  d'accueil modale désactive la fenêtre). 12/12 (Explorateur, Calculatrice, Notepad, Terminal, Brave, Edge × 2 modes).
- `scripts/smoke-test.ps1` teste le mode `Native`.
- 118 tests unitaires (logique du bouton, migration).

## 1.1.0 — 2026-12-09

### Fenêtre principale (« Centre de contrôle »)
- Nouvelle fenêtre de gestion en 6 pages : Accueil, Écrans et dispositions, Raccourcis, Règles par application,
  Espaces de travail, Options. Tout `config.json` y est modifiable (sauf `monitorSets`, géré via la page Écrans).
- Ouverture : double-clic sur l'icône, « Ouvrir SplitScreen » en tête du menu, `--ui`, ou relance de l'exe
  (l'instance existante ouvre sa fenêtre au lieu d'afficher « déjà lancé »). Fermer la fenêtre ne quitte pas.
- Capture des raccourcis au clavier avec détection des conflits avant validation (raccourcis réservés par Windows,
  doublons internes, essai réel `RegisterHotKey`) ; les raccourcis sont libérés pendant la capture.
- Synchronisation dans les deux sens : nouvel événement `ZoneEngine.StateChanged` (pause, disposition,
  suspension, écrans, configuration) ; mesuré à 170–260 ms entre `Mod+PgSuiv` et la mise à jour de la fenêtre.
- Thème clair/sombre de Windows (`Application.SetColorMode`, stable en .NET 10), accent de l'icône ;
  navigation complète au clavier, noms accessibles.
- Service partagé `AppCommands` : le menu de l'icône et la fenêtre appellent les mêmes actions.
- Logique pure ajoutée au cœur et testée (capture, conflits, validation de règle, dispositions, aperçus, état
  de la fenêtre) : 100 tests, couverture du cœur 97 % des lignes.

### Corrections
- Navigateurs Chromium : agrandir à nouveau une fenêtre pseudo-agrandie la laisse dans sa zone (auparavant elle
  reprenait sa taille flottante) ; la glisser par la barre de titre lui rend sa taille flottante.
- Plein écran Chromium (F11, vidéo) limité à la zone : le redimensionnement refusé est réappliqué sans
  `WM_WINDOWPOSCHANGING` (`SWP_NOSENDCHANGING`) ; refus passagers de la transition réessayés ; Chrome se plaçant
  1 px plus court que l'écran est reconnu comme plein écran (tolérance de 2 px).
- `scripts/app-test.ps1` vérifie aussi F11 sur Brave, Chrome et Edge, et ne retient que les fenêtres du processus lancé.

## 1.0.1 — 2026-12-09

### Corrections
- Navigateurs Chromium (Brave, Chrome, Edge) et applications Electron : ils refusent tout redimensionnement
  une fois agrandis et restaient en plein écran (pris à tort pour une « taille minimale »). Ils sont désormais
  pseudo-agrandis dans leur zone ; un second Agrandir rend la taille d'origine. Bascule `Mod+Z` prise en charge.
- Une fenêtre flottante sortie de sa zone perd son affectation : le prochain agrandissement suit sa position
  réelle (auparavant, elle pouvait retourner dans une ancienne zone).
- `scripts/app-test.ps1` couvre Brave, Chrome et Edge avec un profil temporaire.

## 1.0.0 — 2026-12-09

### V1
- Dispositions par écran : écran entier, 2 et 3 colonnes, 2×2, 2 lignes, 1 principale + 2 empilées,
  centrale large, 3×2 ; marges uniformes mises à l'échelle du DPI ; mémorisation par configuration d'écrans.
- **Agrandir dans la zone** (bouton, double-clic, `Win+↑`) et **plein écran sans bordure dans la zone** (F11, vidéo),
  avec compensation des bordures invisibles de Windows 11, limiteur anti-combat et gestion des tailles minimales.
- **Zoom** `Mod+Entrée` et **bascule globale** `Mod+Z`, réversibles à l'identique.
- Déplacements clavier : zone voisine (multi-écrans), zone n°, échange ; glisser avec `Maj` (+`Ctrl` pour étirer).
- Changement de disposition au clavier (`Mod+PgSuiv/PgPréc`), affichage des zones (`Mod+Espace`).
- Icône de notification, démarrage avec Windows, démarrage administrateur optionnel (tâche planifiée),
  configuration JSON avec sauvegarde atomique et migration, journal tournant.
- Remise en écran entier des fenêtres agrandies dans une zone à la fermeture.

### Éditeur
- Éditeur visuel : couper, redimensionner, fusionner, annuler ; enregistrer et appliquer.

### V2
- Piles : plusieurs fenêtres par zone, `Mod+N` pour faire défiler, pastille « ⧉ n ».
- Règles par application (zone imposée ou application ignorée).
- Espaces de travail nommés avec raccourci facultatif.

### Écarts par rapport au cahier des charges
- WinForms au lieu de WPF et `DllImport` au lieu de CsWin32 (voir ARCHITECTURE.md).
- Raccourci de pile `Mod+N` au lieu de `Mod+Tab` (intercepté par Windows).
