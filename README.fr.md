<p align="center"><img src="assets/logo.svg" width="96" height="96" alt="Logo Sector"></p>

<h1 align="center">Sector</h1>

<p align="center"><b>Votre grand écran devient plusieurs écrans : chaque fenêtre agrandie reste dans sa case.</b><br>
Pour Windows 11 (Linux, X11, KDE Plasma 6 ou GNOME : <a href="docs/configuration.md#linux">aperçu</a>). Gratuit, portable, rien à installer.<br>
<a href="README.md">English</a> · <b>Français</b></p>

<p align="center"><a href="https://github.com/GuloLab/Sector/releases/latest"><b>Télécharger la dernière version</b></a></p>

![La fenêtre Sector : trois écrans découpés chacun en quatre zones numérotées](assets/screenshot-accueil.png)

## Pourquoi Sector ?

Sur un écran large, agrandir une fenêtre la fait déborder sur tout l'écran. On finit par tout redimensionner à la
main, encore et encore. Sector découpe chaque écran en **zones**, et une fenêtre agrandie ne remplit plus que
la sienne.

- Le navigateur à gauche, l'éditeur à droite : un clic sur Agrandir et chacun reste chez soi.
- Une vidéo en plein écran (`F11`) occupe sa zone, pas tout l'écran.
- Plusieurs écrans ? Chacun a son propre découpage, retenu même quand vous débranchez un écran.
- Besoin de tout l'écran un instant ? Un raccourci, puis le même pour revenir.

## Essayer en une minute

1. [Téléchargez l'installeur Windows](https://github.com/GuloLab/Sector/releases/latest) (`Sector-*-win-x64-setup.exe`, ~3,2 Mio) ou le zip portable, puis lancez `Sector.exe` (binaire natif autonome, ~4,4 Mio, sans runtime .NET).
2. La fenêtre Sector s'ouvre, et une icône apparaît près de l'horloge (dans la flèche ^ si elle est masquée).
   Chaque écran est maintenant découpé en **4 zones**. Fermer la fenêtre n'arrête pas Sector.
3. Faites glisser une fenêtre en maintenant `Maj` : les zones s'affichent. Relâchez sur une zone : la fenêtre s'y
   place.
4. La fenêtre Sector permet de choisir un autre découpage et de tout régler ; double-cliquez sur l'icône pour la
   rouvrir.

Pour le lancer à chaque démarrage : fenêtre Sector → *Options* → *Démarrer Sector avec Windows*. Il reste alors
près de l'horloge ; pour qu'il ouvre aussi sa fenêtre, désactivez *Démarrer réduit dans la zone de notification*.

## Au quotidien

Les raccourcis utilisent tous **`Ctrl` + `Alt` + `Windows`** enfoncés ensemble, suivis d'une touche.

- **Placer une fenêtre à la souris** : glissez-la en maintenant `Maj`, relâchez sur une zone. Ajoutez `Ctrl`
  pendant le glisser pour l'étirer sur plusieurs zones.
- **Agrandir dans la zone** : Sector ajoute un bouton à gauche de *Réduire*. Un clic remplit la zone, un
  second rend sa taille à la fenêtre. Le bouton *Agrandir* de Windows, lui, prend tout l'écran.
- **Envoyer une fenêtre au clavier** : `Ctrl+Alt+Win` + une flèche (zone voisine, même sur l'écran d'à côté) ou
  un chiffre (zone n°).
- **Tout l'écran, un instant** : `Ctrl+Alt+Win+Entrée` agrandit la fenêtre sur tout l'écran ; le même raccourci
  la remet dans sa zone.
- **Changer de découpage** : `Ctrl+Alt+Win+PgSuiv`, ou cliquez sur une vignette dans *Écrans et dispositions*.

![La page Écrans et dispositions : un écran choisi et huit découpages prêts à l'emploi](assets/screenshot-dispositions.png)

## Tous les raccourcis

Ils se changent dans la fenêtre Sector, page *Raccourcis*.

| Raccourci | Ce qu'il fait |
|---|---|
| `Ctrl+Alt+Win+Espace` | Afficher les zones et leurs numéros (ou un clic sur l'icône) |
| `Ctrl+Alt+Win+M` | Agrandir la fenêtre dans sa zone, ou lui rendre sa taille |
| `Ctrl+Alt+Win+Entrée` | Passer la fenêtre en écran entier, puis la remettre dans sa zone |
| `Ctrl+Alt+Win+Z` | Désactiver les zones de l'écran, puis les réactiver |
| `Ctrl+Alt+Win+←` `→` `↑` `↓` | Envoyer la fenêtre dans la zone voisine |
| `Ctrl+Alt+Win+1` … `9` | Envoyer la fenêtre dans la zone de ce numéro |
| `Ctrl+Alt+Win+S`, puis une flèche | Échanger la fenêtre avec celle de la zone voisine |
| `Ctrl+Alt+Win+N` | Passer à la fenêtre suivante de la même zone |
| `Ctrl+Alt+Win+PgSuiv` / `PgPréc` | Découpage suivant / précédent |

## Et aussi

- **Vos propres découpages** : un éditeur permet de couper, redimensionner et fusionner les zones à la souris.
- **Règles par application** : ouvrez toujours votre messagerie dans la zone 2, ou laissez une application
  tranquille.
- **Espaces de travail** : enregistrez la place de toutes vos fenêtres et retrouvez-la d'un clic ou d'un raccourci.
- **Fonds d'écran** (Windows) : une image par écran, par zone, ou une seule étendue sur plusieurs écrans, avec cadrage,
  couleurs et diaporama, ou l'image du jour de la NASA. Des profils peuvent suivre l'heure, le thème de Windows ou vos
  écrans. Le fond d'avant revient quand vous désactivez la fonction.
- **Marge entre les zones** : réglable ; à 0, les fenêtres se touchent sans aucun trait.

## Bon à savoir

- **Jeux en plein écran** : Sector ne peut pas les contenir et les laisse tranquilles.
- **Applications lancées en administrateur** : Windows interdit de les déplacer. Activez *Options* → *Démarrer en
  administrateur* si vous en utilisez souvent ; `Sector.exe` doit alors être dans `C:\Program Files\Sector`.
- **Fenêtre trop grande pour sa zone** (taille minimale imposée par l'application) : elle est centrée dans la zone.
- **Le bouton « Agrandir dans la zone » cache une icône** dans certaines applications (Discord, Steam, VS Code…) :
  clic droit sur le bouton → *Ne plus afficher ce bouton pour cette application*.
- **Mises à jour** : *Options* → *Chercher une nouvelle version*. Rien n'est téléchargé ni installé sans votre clic ;
  Sector contrôle le fichier, se remplace, puis se rouvre avec vos réglages. Il peut aussi vérifier une fois par
  jour, au démarrage : c'est désactivé tant que vous ne l'activez pas. Les versions 1.4.1 et antérieures n'ont pas ce
  bouton : téléchargez la suivante à la main.
- **Confidentialité** : ni compte, ni statistiques. Sector ne se connecte qu'à GitHub, pour ces mises à
  jour, et au site de l'image si vous choisissez un fond d'écran en ligne.
- **Vos réglages** sont dans `%APPDATA%\Sector`. Pour désinstaller : désactivez le démarrage avec Windows (et
  en administrateur), quittez Sector, puis supprimez le dossier du zip, `%APPDATA%\Sector` et
  `%LOCALAPPDATA%\Sector`.

## Pour aller plus loin

- [Guide détaillé et configuration](docs/configuration.md) : chaque page de la fenêtre, le bouton Agrandir en
  détail, l'éditeur, le fichier `config.json`, la ligne de commande, toutes les limites.
- [Architecture](ARCHITECTURE.md) : comment le code est organisé.
- [Journal des modifications](CHANGELOG.md).

## Construire depuis les sources

Prérequis : Windows 11 x64, Rust stable (`cargo`), et en option Inno Setup 6 pour l'installeur. Lancez `.\scripts\build.ps1 -Installer` : il exécute `clippy`, les tests unitaires, compile `publish\Sector.exe` (exécutable natif autonome avec CRT statique) et génère `target\installer\Sector-2.0.0-win-x64-setup.exe`.

```
crates/sector-core       logique pure (zones, dispositions, configuration, i18n, mises à jour, fond d'écran)
crates/sector-engine     moteur, raccourcis, détection de glisser, service fond d'écran, traits plateforme
crates/sector            démon Windows (windows-rs + UI éphémère WRY/WebView2) et démon Linux (x11rb/zbus + UI éphémère X11)
installer/sector.iss     installeur Windows (Inno Setup 6)
src/, tests/             implémentation .NET 10 historique (conservée jusqu'à validation)
scripts/                 build.ps1, test-vm.ps1, test-linux.ps1, smoke-test.ps1, app-test.ps1, update-test.ps1, wallpaper-test.ps1, junction-test.ps1, startup-test.ps1, caption-test.ps1, installer-test.ps1, x11-test.py, kwin-test.py, gnome-test.py
```

Sous Linux, avec Rust stable :

```
cargo build --release -p sector
./target/release/Sector
```

`python3 scripts/x11-test.py target/release openbox` teste cette version dans un serveur X invisible (paquets `xvfb`, `dbus`,
`openbox`, `python3-xlib` et `x11-xserver-utils`). `python3 scripts/kwin-test.py publish/linux` fait de même dans une session
KDE Plasma 6 invisible, et `python3 scripts/gnome-test.py publish/linux` dans un GNOME Shell invisible (paquets indiqués
au début de chaque script).

`scripts\test-vm.ps1` lance les tests sur bureau réel dans une machine virtuelle invisible (Bac à sable Windows, à
activer dans les fonctionnalités de Windows) : vous pouvez continuer à travailler. Lancé directement,
`scripts\smoke-test.ps1` prend le clavier et la souris pendant environ 25 secondes, sauf avec `-Silent` ;
`scripts\app-test.ps1` n'envoie que des messages, mais ouvre des applications à l'écran.

## Assistance

Une question, un problème ? Écrivez à [sector@gulolab.fr](mailto:sector@gulolab.fr).

## Licence

[GNU GPL v3](LICENSE) © 2026 GuloLab ([gulolab@gulolab.fr](mailto:gulolab@gulolab.fr)).
