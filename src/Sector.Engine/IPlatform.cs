using Sector.Core;

namespace Sector.Engine;

/// <remarks>Concealed : la fenêtre commence à disparaître (réduction, masquage, autre bureau virtuel).</remarks>
internal enum WindowEvent { Activated, Shown, Concealed, Destroyed, Unminimized, GeometryChanged, MoveResizeStarted, MoveResizeEnded }

internal enum MoveResult { Ok, Failed, AccessDenied }

/// <summary>Ce que la plateforme sait faire ; l'interface masque les réglages des fonctions absentes.</summary>
[Flags]
internal enum PlatformFeatures
{
    None = 0,
    /// <summary>Démarrage en administrateur, pour gérer les fenêtres élevées.</summary>
    Elevation = 1,
    /// <summary>Plein écran sans bordure limité à la zone.</summary>
    FullscreenInZone = 2,
    /// <summary>Bouton « Agrandir dans la zone » ajouté à la barre de titre.</summary>
    CaptionButton = 4,
    /// <summary>Coins droits et sans bordure à marge 0.</summary>
    Seamless = 8,
    /// <summary>Une fenêtre réellement agrandie peut être ramenée à sa zone.</summary>
    NativeMaximizeInZone = 16,
    /// <summary>
    /// Une fenêtre agrandie peut changer de taille en le restant. Sinon (X11) elle est ramenée à sa zone à l'état normal.
    /// </summary>
    MoveMaximized = 32,
    /// <summary>Fonds d'écran : une image par écran.</summary>
    Wallpaper = 64,
    All = Elevation | FullscreenInZone | CaptionButton | Seamless | NativeMaximizeInZone | MoveMaximized | Wallpaper,
}

/// <summary>Moniteur physique observé.</summary>
internal sealed record MonitorInfo(nint Handle, string Id, string DeviceName, RectI Bounds, RectI WorkArea, int Dpi, bool IsPrimary)
{
    /// <summary>Numéro affiché (1 = principal, puis de gauche à droite).</summary>
    public int Number { get; init; }
    /// <summary>Taille de la dalle selon l'EDID, écran couché ; 0 si inconnue.</summary>
    public int MmWidth { get; init; }
    public int MmHeight { get; init; }
}

internal readonly record struct SystemConditions(bool DarkTheme, bool OnBattery, bool Locked);

/// <summary>Image à l'origine d'un échec de composition, et raison à montrer à l'utilisateur.</summary>
internal sealed record ComposeFailure(string File, string Reason);

/// <summary>Minuteur répétitif sur le thread du moteur ; <see cref="Start"/> sur un minuteur lancé est sans effet.</summary>
internal interface IEngineTimer : IDisposable
{
    void Start();
    void Stop();
}

/// <summary>
/// Tout ce que le moteur demande au système. Une implémentation par plateforme ; événements et appels sur un seul
/// thread, celui du moteur.
/// <para>Identifiants de fenêtre et d'écran : <c>nint</c> opaques, 0 = aucun.</para>
/// <para>Coordonnées : unité native de la plateforme, origine en haut à gauche. Si elle est déjà logique (points macOS,
/// KWin, GNOME), annoncer <see cref="MonitorInfo.Dpi"/> = 96, sinon la marge serait mise à l'échelle deux fois.</para>
/// </summary>
internal interface IPlatform : IDisposable
{
    PlatformFeatures Features { get; }

    /// <summary>
    /// Délai maximal (ms) entre un ordre de placement et son effet. 0 : l'effet est visible dès le retour de l'appel
    /// (Windows). Sinon le moteur attend avant de conclure à un refus, et ignore les positions intermédiaires.
    /// </summary>
    int SettleDelayMs { get; }

    // ── Événements ──

    /// <summary>Fenêtres de premier niveau des autres applications seulement.</summary>
    event Action<WindowEvent, nint>? WindowChanged;
    event Action? DisplayChanged;
    /// <summary>Identifiant donné à <see cref="RegisterHotkey"/>.</summary>
    event Action<int>? HotkeyPressed;
    event Action<nint>? CaptionClicked;
    /// <summary>« Ne plus afficher ce bouton pour cette application » (exécutable).</summary>
    event Action<string>? CaptionHideRequested;

    /// <summary>Commence à émettre <see cref="WindowChanged"/>.</summary>
    void Start();

    // ── Écrans et entrées ──

    /// <summary>Écrans numérotés, identifiants stables et uniques.</summary>
    IReadOnlyList<MonitorInfo> Monitors();
    nint MonitorFromWindow(nint hwnd);
    nint MonitorFromCursor();
    (int X, int Y) Cursor();
    bool IsModifierDown(KeyModifiers modifier);
    bool ExclusiveFullscreenRunning();

    // ── Fenêtres : lecture ──

    nint Foreground();
    /// <summary>Fenêtres de premier niveau, de la plus haute à la plus basse.</summary>
    IReadOnlyList<nint> WindowsZOrder();
    WindowFacts Facts(nint hwnd);
    bool Exists(nint hwnd);
    bool IsVisible(nint hwnd);
    bool IsMinimized(nint hwnd);
    bool IsMaximized(nint hwnd);
    bool IsHung(nint hwnd);
    RectI? WindowRect(nint hwnd);
    /// <summary>Rectangle sans les marges invisibles.</summary>
    RectI? VisibleRect(nint hwnd);
    /// <summary>Rectangle que la fenêtre reprendrait une fois restaurée.</summary>
    RectI? NormalRect(nint hwnd, MonitorInfo? primary);
    /// <summary>Marges hors écran supposées d'une fenêtre agrandie, quand elles n'ont pas été mesurées.</summary>
    Thickness DefaultMaxInset(nint hwnd, int dpi);

    // ── Fenêtres : actions (sans activer ni changer l'ordre, sauf Activate) ──

    /// <param name="force">Empêcher l'application d'annuler le déplacement, si la plateforme le permet.</param>
    MoveResult SetRect(nint hwnd, RectI rect, bool force = false);
    /// <summary>Restaure la fenêtre si elle est agrandie ou réduite, puis cale sa partie visible sur le rectangle.</summary>
    MoveResult PlaceVisible(nint hwnd, RectI visible);
    void Maximize(nint hwnd);
    void Restore(nint hwnd);
    /// <summary>Sort de l'état réduit sans activer.</summary>
    void Unminimize(nint hwnd);
    void Activate(nint hwnd);
    void SetSeamless(nint hwnd, bool on);

    // ── Superpositions ──

    bool ZonesVisible { get; }
    void ShowZones(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight);
    void FlashZones(IReadOnlyList<MonitorState> monitors, int durationMs, string? caption = null);
    void HideZones();
    /// <summary>Message bref sur un écran.</summary>
    void ShowMessage(MonitorState monitor, string text);
    /// <summary>Pastilles des zones qui empilent plusieurs fenêtres (remplace les précédentes).</summary>
    void ShowStacks(IReadOnlyList<(MonitorState Monitor, int Zone, int Count)> stacks);
    /// <summary>Fenêtre qui porte le bouton de légende (0 s'il est caché).</summary>
    nint CaptionTarget { get; }
    RectI CaptionButtonRect(nint hwnd, WindowFacts facts, RectI visible, int dpi);
    void ShowCaptionButton(nint hwnd, string process, RectI rect, CaptionAction action);
    void HideCaptionButton();

    // ── Services ──

    IEngineTimer CreateTimer(int intervalMs, Action tick);
    /// <summary>Raccourci global ; false s'il est déjà pris.</summary>
    bool RegisterHotkey(int id, Hotkey hotkey);
    void UnregisterHotkey(int id);
    bool AutoStart { get; set; }

    // ── Fond d'écran (capacité Wallpaper ; appelés hors du thread du moteur, un à la fois) ──

    /// <summary>Le fond a changé, par Sector ou non. Émis sur le thread du moteur.</summary>
    event Action? BackgroundChanged { add { } remove { } }
    /// <summary>Thème, alimentation, verrouillage, réveil ou réglage de l'horloge. Émis sur le thread du moteur.</summary>
    event Action? ConditionsChanged { add { } remove { } }
    SystemConditions Conditions => default;
    /// <summary>L'administrateur du PC interdit de changer le fond.</summary>
    bool BackgroundLocked => true;
    DesktopBackground ReadBackground() => throw new NotSupportedException();
    /// <summary>Taille d'une image telle qu'elle s'affiche, lue dans son en-tête ; null si elle est absente, illisible ou trop grande.</summary>
    (int Width, int Height)? ImageSize(string file) => null;
    /// <summary>Écrit chaque image composée. Renvoie les écrans en échec.</summary>
    IReadOnlyDictionary<string, ComposeFailure> ComposeBackground(IReadOnlyList<(WallpaperPlan Plan, string File)> work, CancellationToken stop) => throw new NotSupportedException();
    void SetBackground(IReadOnlyDictionary<string, string> files) => throw new NotSupportedException();
    void RestoreBackground(DesktopBackground original) => throw new NotSupportedException();
}
