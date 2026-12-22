namespace SplitScreen.Core;

/// <summary>Pages et réglages cherchables de la fenêtre principale, communs aux interfaces WinForms et Avalonia.</summary>
public static class MainPages
{
    /// <param name="wallpaper">La plateforme sait gérer les fonds d'écran.</param>
    public static string[] Order(bool wallpaper) => ["home", "screens", "hotkeys", "rules", "workspaces", .. wallpaper ? ["wallpaper"] : Array.Empty<string>(), "options"];

    public static string Title(string key) => key switch
    {
        "home" => L.T("Accueil"), "screens" => L.T("Écrans et dispositions"), "hotkeys" => L.T("Raccourcis"),
        "rules" => L.T("Règles par application"), "workspaces" => L.T("Espaces de travail"),
        "wallpaper" => L.T("Fonds d'écran"), _ => L.T("Options"),
    };

    /// <summary>Choix de langue : « auto », puis chaque langue sous son propre nom (jamais traduit).</summary>
    public static (string Code, string Name)[] Languages() =>
    [
        ("auto", Host.Current == HostOs.Windows ? L.T("Automatique (langue de Windows)") : L.T("Automatique (langue du système)")),
        ("fr", "Français"), ("en", "English"), ("de", "Deutsch"), ("es", "Español"), ("pt", "Português"), ("it", "Italiano"),
        ("ru", "Русский"), ("ar", "العربية"), ("hi", "हिन्दी"), ("zh", "中文"),
    ];

    /// <summary>Réglages proposés par la recherche (texte affiché, page, texte du contrôle à atteindre).</summary>
    public static IReadOnlyList<SettingsSearch.Entry> SearchEntries(HostOs? os = null)
    {
        bool windows = (os ?? Host.Current) == HostOs.Windows;
        List<SettingsSearch.Entry> list =
        [
            new(L.T("Mettre en pause ou reprendre"), "home", L.T("Mettre en pause")),
            new(L.T("Afficher les zones"), "home"),
            new(L.T("Suspendre les zones d'un écran"), "home", L.T("Suspendre les zones")),
            new(L.T("Choisir la disposition d'un écran"), "screens", L.T("Carte des écrans")),
            new(L.T("Nouvelle disposition"), "screens"),
            new(L.T("Modifier la disposition actuelle"), "screens"),
            new(L.T("Dupliquer une disposition"), "screens", L.T("Dupliquer")),
            new(L.T("Renommer une disposition"), "screens", L.T("Renommer")),
            new(L.T("Supprimer une disposition"), "screens", L.T("Supprimer")),
            new(L.T("Marge entre zones"), "screens"),
            new(L.T("Disposition des nouveaux écrans"), "screens", L.T("Disposition des écrans jamais vus")),
            new(L.T("Modifier un raccourci"), "hotkeys", L.T("Nouvelle combinaison")),
            new(L.T("Désactiver un raccourci"), "hotkeys", L.T("Désactiver")),
            new(L.T("Réinitialiser les raccourcis"), "hotkeys", L.T("Tout réinitialiser")),
            new(L.T("Touche du glisser (Maj, Ctrl, Alt)"), "hotkeys", L.T("Touche du glisser")),
            new(L.T("Ajouter une règle depuis une fenêtre"), "rules", L.T("Ajouter depuis une fenêtre ouverte")),
            new(L.T("Ajouter une règle à la main"), "rules", L.T("Ajouter à la main")),
            new(L.T("Ne jamais gérer une application"), "rules", L.T("Ne jamais gérer")),
            new(L.T("Tester une règle"), "rules", L.T("Tester")),
            new(L.T("Applications ignorées"), "rules"),
            new(L.T("Enregistrer l'espace actuel"), "workspaces"),
            new(L.T("Restaurer un espace de travail"), "workspaces", L.T("Restaurer")),
            new(L.T("Raccourci d'un espace de travail"), "workspaces", L.T("Raccourci de l'espace")),
            new(L.T("Fenêtres mémorisées"), "workspaces"),
            new(L.T("Bouton Agrandir des fenêtres"), "options"),
            new(L.T("Replacer les fenêtres après un changement d'écrans"), "options"),
            new(L.T("Démarrer réduit dans la zone de notification"), "options"),
            new(L.T("Ouvrir config.json"), "options"),
            new(L.T("Recharger la configuration"), "options"),
            new(L.T("Ouvrir les journaux"), "options"),
            new(L.T("Aide — raccourcis"), "options", L.T("Aide des raccourcis")),
            new(L.T("Quitter SplitScreen"), "options"),
        ];
        if (windows)
            list.AddRange([
                new(L.T("Réafficher le bouton Agrandir dans la zone"), "options", L.T("Réafficher le bouton")),
                new(L.T("Plein écran (F11, vidéo) limité à la zone"), "options"),
                new(L.T("Démarrer avec Windows"), "options", L.T("Démarrer SplitScreen avec Windows")),
                new(L.T("Chercher une nouvelle version"), "options"),
                new(L.T("Gérer les fonds d'écran"), "wallpaper"),
                new(L.T("Image de fond d'un écran"), "wallpaper", L.T("Contenu")),
                new(L.T("Image de fond prise sur le web"), "wallpaper", L.T("Contenu")),
                new(L.T("Image du jour de la NASA"), "wallpaper", L.T("Contenu")),
                new(L.T("Une image de fond par zone"), "wallpaper", L.T("Une image par zone")),
                new(L.T("Diaporama du fond d'écran"), "wallpaper", L.T("Changer d'image toutes les")),
                new(L.T("Ordre des images du diaporama"), "wallpaper", L.T("Ordre des images")),
                new(L.T("Changer d'image de fond au démarrage"), "wallpaper", L.T("Changer aussi au démarrage")),
                new(L.T("Sous-dossiers des images de fond"), "wallpaper", L.T("Inclure les sous-dossiers")),
                new(L.T("Orientation des images de fond"), "wallpaper", L.T("Images orientées comme l'écran")),
                new(L.T("Taille minimale des images de fond"), "wallpaper", L.T("Largeur minimale des images")),
                new(L.T("Suspendre le diaporama en plein écran"), "wallpaper", L.T("Suspendre pendant un jeu en plein écran")),
                new(L.T("Suspendre le diaporama sur batterie"), "wallpaper", L.T("Suspendre sur batterie")),
                new(L.T("Suspendre le diaporama, session verrouillée"), "wallpaper", L.T("Suspendre quand la session est verrouillée")),
                new(L.T("Zoom de l'image de fond"), "wallpaper", L.T("Zoom")),
                new(L.T("Décaler l'image de fond"), "wallpaper", L.T("Décalage horizontal")),
                new(L.T("Tourner l'image de fond"), "wallpaper", L.T("Rotation")),
                new(L.T("Image de fond en miroir"), "wallpaper", L.T("Miroir horizontal")),
                new(L.T("Fond d'écran en gris, sépia ou inversé"), "wallpaper", L.T("Rendu")),
                new(L.T("Luminosité du fond d'écran"), "wallpaper", L.T("Luminosité")),
                new(L.T("Contraste du fond d'écran"), "wallpaper", L.T("Contraste")),
                new(L.T("Saturation du fond d'écran"), "wallpaper", L.T("Saturation")),
                new(L.T("Teinte du fond d'écran"), "wallpaper", L.T("Force de la teinte")),
                new(L.T("Assombrir le fond d'écran"), "wallpaper", L.T("Assombrir")),
                new(L.T("Flouter le fond d'écran"), "wallpaper", L.T("Flou")),
                new(L.T("Même taille réelle sur tous les écrans"), "wallpaper"),
                new(L.T("Profils de fond d'écran"), "wallpaper", L.T("Raccourci de ce profil")),
                new(L.T("Raccourci « image suivante »"), "wallpaper"),
                new(L.T("Changer de fond selon l'heure, le thème ou les écrans"), "wallpaper", L.T("Nouveau déclencheur")),
                new(L.T("Image étendue sur plusieurs écrans"), "wallpaper", L.T("Une seule image étendue sur ces écrans")),
                new(L.T("Ajustement de l'image de fond"), "wallpaper", L.T("Ajustement")),
                new(L.T("Couleur autour de l'image de fond"), "wallpaper", L.T("Autour de l'image")),
                new(L.T("Compensation des bords d'écran"), "wallpaper", L.T("Bords entre les écrans")),
                new(L.T("Démarrer en administrateur"), "options", L.T("Fenêtres lancées en administrateur")),
            ]);
        else list.Add(new(L.T("Démarrer SplitScreen à l'ouverture de session"), "options"));
        return list;
    }
}
