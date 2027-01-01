use crate::host::{Host, HostOs};
use crate::i18n;
use crate::ui_logic::SearchEntry;

pub struct MainPages;

impl MainPages {
    pub fn order(wallpaper: bool) -> Vec<&'static str> {
        let mut pages = vec!["home", "screens", "hotkeys", "rules", "workspaces"];
        if wallpaper {
            pages.push("wallpaper");
        }
        pages.push("options");
        pages
    }

    pub fn title(key: &str) -> String {
        match key {
            "home" => i18n::t("Accueil"),
            "screens" => i18n::t("Écrans et dispositions"),
            "hotkeys" => i18n::t("Raccourcis"),
            "rules" => i18n::t("Règles par application"),
            "workspaces" => i18n::t("Espaces de travail"),
            "wallpaper" => i18n::t("Fonds d'écran"),
            _ => i18n::t("Options"),
        }
    }

    pub fn languages() -> Vec<(&'static str, String)> {
        let auto = if Host::current() == HostOs::Windows {
            i18n::t("Automatique (langue de Windows)")
        } else {
            i18n::t("Automatique (langue du système)")
        };
        vec![
            ("auto", auto),
            ("fr", "Français".to_string()),
            ("en", "English".to_string()),
            ("de", "Deutsch".to_string()),
            ("es", "Español".to_string()),
            ("pt", "Português".to_string()),
            ("it", "Italiano".to_string()),
            ("ru", "Русский".to_string()),
            ("ar", "العربية".to_string()),
            ("hi", "हिन्दी".to_string()),
            ("zh", "中文".to_string()),
        ]
    }

    pub fn search_entries(os: Option<HostOs>) -> Vec<SearchEntry> {
        let windows = os.unwrap_or_else(Host::current) == HostOs::Windows;
        let mut list = vec![
            SearchEntry::with_target(i18n::t("Mettre en pause ou reprendre"), "home", i18n::t("Mettre en pause")),
            SearchEntry::new(i18n::t("Afficher les zones"), "home"),
            SearchEntry::with_target(i18n::t("Suspendre les zones d'un écran"), "home", i18n::t("Suspendre les zones")),
            SearchEntry::with_target(i18n::t("Choisir la disposition d'un écran"), "screens", i18n::t("Carte des écrans")),
            SearchEntry::new(i18n::t("Nouvelle disposition"), "screens"),
            SearchEntry::new(i18n::t("Modifier la disposition actuelle"), "screens"),
            SearchEntry::with_target(i18n::t("Dupliquer une disposition"), "screens", i18n::t("Dupliquer")),
            SearchEntry::with_target(i18n::t("Renommer une disposition"), "screens", i18n::t("Renommer")),
            SearchEntry::with_target(i18n::t("Supprimer une disposition"), "screens", i18n::t("Supprimer")),
            SearchEntry::new(i18n::t("Marge entre zones"), "screens"),
            SearchEntry::with_target(i18n::t("Disposition des nouveaux écrans"), "screens", i18n::t("Disposition des écrans jamais vus")),
            SearchEntry::with_target(i18n::t("Modifier un raccourci"), "hotkeys", i18n::t("Nouvelle combinaison")),
            SearchEntry::with_target(i18n::t("Désactiver un raccourci"), "hotkeys", i18n::t("Désactiver")),
            SearchEntry::with_target(i18n::t("Réinitialiser les raccourcis"), "hotkeys", i18n::t("Tout réinitialiser")),
            SearchEntry::with_target(i18n::t("Touche du glisser (Maj, Ctrl, Alt)"), "hotkeys", i18n::t("Touche du glisser")),
            SearchEntry::with_target(i18n::t("Ajouter une règle depuis une fenêtre"), "rules", i18n::t("Ajouter depuis une fenêtre ouverte")),
            SearchEntry::with_target(i18n::t("Ajouter une règle à la main"), "rules", i18n::t("Ajouter à la main")),
            SearchEntry::with_target(i18n::t("Ne jamais gérer une application"), "rules", i18n::t("Ne jamais gérer")),
            SearchEntry::with_target(i18n::t("Tester une règle"), "rules", i18n::t("Tester")),
            SearchEntry::new(i18n::t("Applications ignorées"), "rules"),
            SearchEntry::new(i18n::t("Enregistrer l'espace actuel"), "workspaces"),
            SearchEntry::with_target(i18n::t("Restaurer un espace de travail"), "workspaces", i18n::t("Restaurer")),
            SearchEntry::with_target(i18n::t("Raccourci d'un espace de travail"), "workspaces", i18n::t("Raccourci de l'espace")),
            SearchEntry::new(i18n::t("Fenêtres mémorisées"), "workspaces"),
            SearchEntry::new(i18n::t("Bouton Agrandir des fenêtres"), "options"),
            SearchEntry::new(i18n::t("Replacer les fenêtres après un changement d'écrans"), "options"),
            SearchEntry::new(i18n::t("Démarrer réduit dans la zone de notification"), "options"),
            SearchEntry::new(i18n::t("Ouvrir config.json"), "options"),
            SearchEntry::new(i18n::t("Recharger la configuration"), "options"),
            SearchEntry::new(i18n::t("Ouvrir les journaux"), "options"),
            SearchEntry::with_target(i18n::t("Aide — raccourcis"), "options", i18n::t("Aide des raccourcis")),
            SearchEntry::new(i18n::t("Quitter Sector"), "options"),
        ];
        if windows {
            list.extend([
                SearchEntry::with_target(i18n::t("Réafficher le bouton Agrandir dans la zone"), "options", i18n::t("Réafficher le bouton")),
                SearchEntry::new(i18n::t("Plein écran (F11, vidéo) limité à la zone"), "options"),
                SearchEntry::with_target(i18n::t("Démarrer avec Windows"), "options", i18n::t("Démarrer Sector avec Windows")),
                SearchEntry::new(i18n::t("Chercher une nouvelle version"), "options"),
                SearchEntry::new(i18n::t("Gérer les fonds d'écran"), "wallpaper"),
                SearchEntry::with_target(i18n::t("Image de fond d'un écran"), "wallpaper", i18n::t("Contenu")),
                SearchEntry::with_target(i18n::t("Image de fond prise sur le web"), "wallpaper", i18n::t("Contenu")),
                SearchEntry::with_target(i18n::t("Image du jour de la NASA"), "wallpaper", i18n::t("Contenu")),
                SearchEntry::with_target(i18n::t("Une image de fond par zone"), "wallpaper", i18n::t("Une image par zone")),
                SearchEntry::with_target(i18n::t("Diaporama du fond d'écran"), "wallpaper", i18n::t("Changer d'image toutes les")),
                SearchEntry::with_target(i18n::t("Ordre des images du diaporama"), "wallpaper", i18n::t("Ordre des images")),
                SearchEntry::with_target(i18n::t("Changer d'image de fond au démarrage"), "wallpaper", i18n::t("Changer aussi au démarrage")),
                SearchEntry::with_target(i18n::t("Sous-dossiers des images de fond"), "wallpaper", i18n::t("Inclure les sous-dossiers")),
                SearchEntry::with_target(i18n::t("Orientation des images de fond"), "wallpaper", i18n::t("Images orientées comme l'écran")),
                SearchEntry::with_target(i18n::t("Taille minimale des images de fond"), "wallpaper", i18n::t("Largeur minimale des images")),
                SearchEntry::with_target(i18n::t("Suspendre le diaporama en plein écran"), "wallpaper", i18n::t("Suspendre pendant un jeu en plein écran")),
                SearchEntry::with_target(i18n::t("Suspendre le diaporama sur batterie"), "wallpaper", i18n::t("Suspendre sur batterie")),
                SearchEntry::with_target(i18n::t("Suspendre le diaporama, session verrouillée"), "wallpaper", i18n::t("Suspendre quand la session est verrouillée")),
                SearchEntry::with_target(i18n::t("Zoom de l'image de fond"), "wallpaper", i18n::t("Zoom")),
                SearchEntry::with_target(i18n::t("Décaler l'image de fond"), "wallpaper", i18n::t("Décalage horizontal")),
                SearchEntry::with_target(i18n::t("Tourner l'image de fond"), "wallpaper", i18n::t("Rotation")),
                SearchEntry::with_target(i18n::t("Image de fond en miroir"), "wallpaper", i18n::t("Miroir horizontal")),
                SearchEntry::with_target(i18n::t("Fond d'écran en gris, sépia ou inversé"), "wallpaper", i18n::t("Rendu")),
                SearchEntry::with_target(i18n::t("Luminosité du fond d'écran"), "wallpaper", i18n::t("Luminosité")),
                SearchEntry::with_target(i18n::t("Contraste du fond d'écran"), "wallpaper", i18n::t("Contraste")),
                SearchEntry::with_target(i18n::t("Saturation du fond d'écran"), "wallpaper", i18n::t("Saturation")),
                SearchEntry::with_target(i18n::t("Teinte du fond d'écran"), "wallpaper", i18n::t("Force de la teinte")),
                SearchEntry::with_target(i18n::t("Assombrir le fond d'écran"), "wallpaper", i18n::t("Assombrir")),
                SearchEntry::with_target(i18n::t("Flouter le fond d'écran"), "wallpaper", i18n::t("Flou")),
                SearchEntry::new(i18n::t("Même taille réelle sur tous les écrans"), "wallpaper"),
                SearchEntry::with_target(i18n::t("Profils de fond d'écran"), "wallpaper", i18n::t("Raccourci de ce profil")),
                SearchEntry::new(i18n::t("Raccourci « image suivante »"), "wallpaper"),
                SearchEntry::with_target(i18n::t("Changer de fond selon l'heure, le thème ou les écrans"), "wallpaper", i18n::t("Nouveau déclencheur")),
                SearchEntry::with_target(i18n::t("Image étendue sur plusieurs écrans"), "wallpaper", i18n::t("Une seule image étendue sur ces écrans")),
                SearchEntry::with_target(i18n::t("Ajustement de l'image de fond"), "wallpaper", i18n::t("Ajustement")),
                SearchEntry::with_target(i18n::t("Couleur autour de l'image de fond"), "wallpaper", i18n::t("Autour de l'image")),
                SearchEntry::with_target(i18n::t("Compensation des bords d'écran"), "wallpaper", i18n::t("Bords entre les écrans")),
                SearchEntry::with_target(i18n::t("Démarrer en administrateur"), "options", i18n::t("Fenêtres lancées en administrateur")),
            ]);
        } else {
            list.push(SearchEntry::new(i18n::t("Démarrer Sector à l'ouverture de session"), "options"));
        }
        list
    }
}
