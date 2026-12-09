# Journal des modifications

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
