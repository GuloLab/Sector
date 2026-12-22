namespace Sector.Core;

/// <summary>Famille de barre de titre, qui fixe la géométrie des boutons natifs.</summary>
public enum CaptionStyle
{
    /// <summary>Boutons dessinés par Windows (DWM) : Explorateur, Notepad, Terminal, Calculatrice…</summary>
    Standard,
    /// <summary>Application Chromium/Electron (VS Code, Antigravity, Discord…) : boutons de 34 px de haut.</summary>
    ChromiumApp,
    /// <summary>Navigateur Chromium (barre d'onglets) : boutons de 40 px de haut.</summary>
    ChromiumBrowser,
}

/// <summary>Action d'un clic sur le bouton « Agrandir dans la zone » (et de Mod+M).</summary>
public enum CaptionAction { ZoneMaximize, RestoreFloating }

/// <summary>Faits observés sur la fenêtre au premier plan, pour décider d'afficher le bouton.</summary>
public sealed record CaptionFacts(
    bool Manageable,
    bool HasMaximizeBox,
    bool Minimized,
    bool HotkeyZoomed,
    bool Fullscreen,
    bool HasZones,
    bool Paused,
    bool Dragging,
    bool HiddenForProcess,
    int VisibleWidth,
    int Dpi);

/// <summary>
/// Bouton « Agrandir dans la zone » posé à gauche des boutons de légende de la fenêtre active :
/// décision d'affichage, géométrie et effet du clic (logique pure).
/// </summary>
public static class CaptionButtonLogic
{
    /// <summary>Largeur d'un bouton de légende de Windows 11 à 96 ppp.</summary>
    public const int ButtonWidth96 = 46;

    // Largeur des trois boutons natifs à 96 ppp, mesurée (WM_GETTITLEBARINFOEX, UI Automation) :
    // fenêtres classiques 47 + 46 + 47 ; Chromium/Electron 45 + 46 + 46 (Brave, Antigravity).
    private const int StandardGroup96 = 140, ChromiumGroup96 = 137;
    // Hauteurs mesurées (UI Automation) : Antigravity 33-34, Brave et Edge 39-40 depuis le haut visible.
    private const int StandardHeight96 = 30, ChromiumAppHeight96 = 34, ChromiumBrowserHeight96 = 40;

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "vivaldi.exe", "opera.exe", "chromium.exe", "thorium.exe", "arc.exe",
    };

    public static CaptionStyle StyleOf(string className, string processName) =>
        !className.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) ? CaptionStyle.Standard
        : Browsers.Contains(processName) ? CaptionStyle.ChromiumBrowser : CaptionStyle.ChromiumApp;

    public static int Scale(int px96, int dpi) => (int)Math.Round(px96 * (dpi <= 0 ? 96 : dpi) / 96.0, MidpointRounding.AwayFromZero);

    public static bool ShouldShow(MaximizeMode mode, CaptionFacts f) =>
        mode == MaximizeMode.Button && f.Manageable && f.HasMaximizeBox && !f.Minimized && !f.HotkeyZoomed && !f.Fullscreen
        && f.HasZones && !f.Paused && !f.Dragging && !f.HiddenForProcess
        // Trois boutons natifs + le nôtre + de la place pour le titre.
        && f.VisibleWidth >= 6 * Scale(ButtonWidth96, f.Dpi);

    /// <summary>Rectangle du bouton (coordonnées écran), collé à gauche du bouton Réduire.</summary>
    /// <param name="visible">Partie visible de la fenêtre (DWMWA_EXTENDED_FRAME_BOUNDS).</param>
    /// <param name="dwmButtons">Boutons de légende selon DWM (DWMWA_CAPTION_BUTTON_BOUNDS, en coordonnées écran),
    /// fiable pour les fenêtres classiques ; Chromium/Electron dessinent leurs propres boutons et l'ignorent.</param>
    /// <param name="border">Bordure visible que DWM trace en haut de la fenêtre (1 px ; 0 si agrandie) : le bouton
    /// commence en dessous pour ne pas l'interrompre.</param>
    /// <param name="mirrored">Fenêtre de droite à gauche (arabe, hébreu) : les boutons natifs sont à gauche.</param>
    public static RectI Place(RectI visible, RectI? dwmButtons, CaptionStyle style, int dpi, int border = 0, bool mirrored = false)
    {
        bool chromium = style != CaptionStyle.Standard;
        int w = Scale(ButtonWidth96, dpi);
        int right, top, bottom;
        if (!chromium && dwmButtons is { } d && d.Width >= 2 * w && d.Height > 0 && d.Right > visible.Left && d.Right <= visible.Right + 2)
        {
            right = d.Right - Scale(StandardGroup96, dpi);
            top = Math.Max(d.Top, visible.Top + border); // fenêtre agrandie : le haut des boutons déborde hors de l'écran
            bottom = d.Bottom;
        }
        else
        {
            right = visible.Right - Scale(chromium ? ChromiumGroup96 : StandardGroup96, dpi);
            top = visible.Top + border;
            bottom = visible.Top + Scale(style switch
            {
                CaptionStyle.ChromiumBrowser => ChromiumBrowserHeight96,
                CaptionStyle.ChromiumApp => ChromiumAppHeight96,
                _ => StandardHeight96,
            }, dpi);
        }
        if (mirrored) right = visible.Left + Scale(chromium ? ChromiumGroup96 : StandardGroup96, dpi) + w;
        return new RectI(right - w, top, right, Math.Max(top + 1, bottom));
    }

    /// <summary>
    /// Ce que le bouton va recouvrir : la couleur dominante de la barre de titre, et si autre chose qu'elle s'y trouve (titre,
    /// onglet, bouton de l'application). Un dégradé ou Mica reste un fond nu.
    /// </summary>
    public static ((byte R, byte G, byte B) Color, bool Busy) Backdrop(IReadOnlyList<(byte R, byte G, byte B)> pixels)
    {
        byte Median(Func<(byte R, byte G, byte B), byte> channel) => pixels.Select(channel).Order().ElementAt(pixels.Count / 2);
        var m = (R: Median(p => p.R), G: Median(p => p.G), B: Median(p => p.B));
        int other = pixels.Count(p => Math.Max(Math.Abs(p.R - m.R), Math.Max(Math.Abs(p.G - m.G), Math.Abs(p.B - m.B))) > 40);
        return (m, other * 100 > pixels.Count);
    }

    /// <summary>Effet du clic : une fenêtre agrandie dans sa zone reprend sa taille libre, toute autre y est agrandie.</summary>
    public static CaptionAction OnClick(bool zoneMaximized, bool nativelyMaximized) =>
        zoneMaximized && !nativelyMaximized ? CaptionAction.RestoreFloating : CaptionAction.ZoneMaximize;
}
