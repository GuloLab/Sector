namespace SplitScreen.Core;

/// <summary>Faits observés sur une fenêtre, dans des termes communs à toutes les plateformes (testables).</summary>
/// <param name="IsAppWindow">Fenêtre d'application ordinaire : ni outil, menu, superposition, élément du bureau ou boîte
/// de dialogue, et utilisable (pas bloquée par une boîte modale).</param>
/// <param name="HasCaption">Porte une barre de titre (une fenêtre en plein écran n'en a plus).</param>
/// <param name="CanMaximize">Propose l'agrandissement.</param>
/// <param name="IsVisible">Réellement affichée (pas masquée, ni sur un autre bureau virtuel).</param>
public sealed record WindowFacts(
    string ClassName,
    string Title,
    string ProcessName,
    bool IsAppWindow,
    bool HasCaption,
    bool CanMaximize,
    bool IsVisible,
    bool IsOwnProcess);

/// <summary>Styles Win32 et leur traduction en <see cref="WindowFacts"/>.</summary>
public static class WindowStyles
{
    public const uint WS_CAPTION = 0x00C00000;
    public const uint WS_THICKFRAME = 0x00040000;
    public const uint WS_MAXIMIZEBOX = 0x00010000;
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_CHILD = 0x40000000;
    public const uint WS_DISABLED = 0x08000000;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_APPWINDOW = 0x00040000;
    public const uint WS_EX_NOACTIVATE = 0x08000000;
    public const uint WS_EX_TOPMOST = 0x00000008;
    public const uint WS_EX_TRANSPARENT = 0x00000020;

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow",
        "ForegroundStaging", "MultitaskingViewFrame", "TaskListThumbnailWnd", "#32768", "#32770_Tooltip",
        "tooltips_class32", "SysShadow", "Shell_InputSwitchTopLevelWindow", "TaskManagerWindow_Overlay",
    };

    public static WindowFacts ToFacts(string className, string title, string processName, uint style, uint exStyle,
        bool hasOwner, bool visible, bool cloaked, bool ownProcess) => new(
        className, title, processName,
        IsAppWindow: IsAppWindow(className, style, exStyle, hasOwner),
        HasCaption: (style & WS_CAPTION) == WS_CAPTION,
        CanMaximize: (style & WS_MAXIMIZEBOX) != 0,
        IsVisible: visible && !cloaked,
        IsOwnProcess: ownProcess);

    private static bool IsAppWindow(string className, uint style, uint exStyle, bool hasOwner)
    {
        if ((style & WS_CHILD) != 0) return false;
        if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0) return false;
        if ((exStyle & WS_EX_NOACTIVATE) != 0) return false;
        if (hasOwner && (exStyle & WS_EX_APPWINDOW) == 0) return false; // boîtes de dialogue
        if (ShellClasses.Contains(className)) return false;
        // Superpositions transparentes aux clics (Discord, pilotes graphiques…) : jamais.
        if ((exStyle & WS_EX_TRANSPARENT) != 0) return false;
        // Fenêtre désactivée (boîte modale en cours dans l'application) : ne pas la bouger.
        return (style & WS_DISABLED) == 0;
    }
}

public static class WindowFilter
{
    /// <summary>Fenêtre d'application de premier niveau que SplitScreen peut placer.</summary>
    public static bool IsManageable(WindowFacts f, IReadOnlyCollection<string> ignoredProcesses) =>
        !f.IsOwnProcess && f.IsVisible && f.IsAppWindow && !IsIgnored(f, ignoredProcesses);

    public static bool IsIgnored(WindowFacts f, IReadOnlyCollection<string> ignoredProcesses) =>
        ignoredProcesses.Contains(f.ProcessName, StringComparer.OrdinalIgnoreCase);

    /// <summary>Plein écran sans bordure : non agrandie, sans barre de titre, couvrant exactement le moniteur.</summary>
    /// <remarks>Tolérance de 2 px : Chrome se place parfois 1 px plus court que l'écran en plein écran.</remarks>
    public static bool IsBorderlessFullscreen(RectI windowRect, RectI monitorRect, bool hasCaption, bool maximized) =>
        !maximized && !hasCaption && windowRect.NearlyEquals(monitorRect, 2);
}

public static class PlacementMath
{
    /// <summary>Marge plausible maximale (en pixels) placée hors écran par Windows.</summary>
    public const int MaxPlausibleInset = 48;

    /// <summary>
    /// Mesure les marges hors écran d'une fenêtre que Windows vient d'agrandir nativement
    /// (rectangle fenêtre ⊇ zone de travail). Null si le rectangle ne ressemble pas à un agrandissement natif.
    /// </summary>
    public static Thickness? MeasureMaxInset(RectI windowRect, RectI workArea)
    {
        var t = Thickness.Between(windowRect, workArea);
        if (t.Left < 0 || t.Top < 0 || t.Right < 0 || t.Bottom < 0) return null;
        return t.IsWithin(MaxPlausibleInset) ? t : null;
    }

    /// <summary>Rectangle fenêtre à appliquer pour que la partie visible couvre exactement la zone.</summary>
    public static RectI WindowRectForVisible(RectI visibleTarget, Thickness invisibleMargins) => visibleTarget.Inflate(invisibleMargins);

    /// <summary>Le rectangle ressemble-t-il à un agrandissement natif sur cette zone de travail ?</summary>
    public static bool LooksNativelyMaximized(RectI windowRect, RectI workArea) => MeasureMaxInset(windowRect, workArea) is not null;

    /// <summary>
    /// Ramène un rectangle dans les limites d'une zone de travail si la fenêtre est hors écran ;
    /// renvoie null si elle est déjà au moins partiellement visible (≥ 64 px dans une dimension).
    /// </summary>
    public static RectI? RescueOffscreen(RectI window, IReadOnlyList<RectI> workAreas)
    {
        foreach (var wa in workAreas)
        {
            var i = window.Intersect(wa);
            if (i.Width >= 64 && i.Height >= 32) return null;
        }
        if (workAreas.Count == 0) return null;
        var target = workAreas[0];
        int w = Math.Min(window.Width, target.Width), h = Math.Min(window.Height, target.Height);
        int x = target.Left + (target.Width - w) / 2, y = target.Top + (target.Height - h) / 2;
        return RectI.FromXYWH(x, y, w, h);
    }
}

public static class MonitorIds
{
    /// <summary>
    /// Raccourcit un chemin d'interface « \\?\DISPLAY#DEL41A8#5&amp;2a0e1d4&amp;0&amp;UID4353#{e6f07b5f-…} »
    /// en « DEL41A8#5&amp;2a0e1d4&amp;0&amp;UID4353 ».
    /// </summary>
    public static string Normalize(string devicePath)
    {
        var s = devicePath.Trim();
        const string prefix = @"\\?\DISPLAY#";
        if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s[prefix.Length..];
        int brace = s.IndexOf("#{", StringComparison.Ordinal);
        if (brace >= 0) s = s[..brace];
        return s;
    }

    public static string SetKey(IEnumerable<string> monitorIds) => string.Join("|", monitorIds.Order(StringComparer.Ordinal));
}

public static class RuleMatcher
{
    public static WindowRule? Match(IEnumerable<WindowRule> rules, string processName, string className, string title) =>
        rules.FirstOrDefault(r =>
            string.Equals(r.Process, processName, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrEmpty(r.ClassName) || string.Equals(r.ClassName, className, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(r.TitleContains) || title.Contains(r.TitleContains, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>Fenêtre vivante proposée à la restauration d'un instantané.</summary>
public sealed record LiveWindow(nint Handle, string Process, string ClassName, string Title);

public static class SnapshotMatcher
{
    /// <summary>
    /// Associe chaque entrée d'instantané à au plus une fenêtre vivante : d'abord titre identique,
    /// puis même processus et même classe (la première disponible).
    /// </summary>
    public static IReadOnlyList<(SnapshotEntry Entry, LiveWindow Window)> Match(IReadOnlyList<SnapshotEntry> entries, IReadOnlyList<LiveWindow> live)
    {
        var used = new HashSet<nint>();
        var result = new List<(SnapshotEntry, LiveWindow)>();
        var pending = new List<SnapshotEntry>();
        foreach (var e in entries)
        {
            var w = live.FirstOrDefault(l => !used.Contains(l.Handle) && SameApp(e, l) && l.Title == e.Title);
            if (w is null) { pending.Add(e); continue; }
            used.Add(w.Handle); result.Add((e, w));
        }
        foreach (var e in pending)
        {
            var w = live.FirstOrDefault(l => !used.Contains(l.Handle) && SameApp(e, l));
            if (w is null) continue;
            used.Add(w.Handle); result.Add((e, w));
        }
        return result;
    }

    private static bool SameApp(SnapshotEntry e, LiveWindow l) =>
        string.Equals(e.Process, l.Process, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(e.ClassName, l.ClassName, StringComparison.Ordinal);
}
