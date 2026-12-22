using System.Text.Json;

namespace SplitScreen.Core;

// Logique pure de la fenêtre principale (« Centre de contrôle ») : testée sans interface.

/// <summary>Libellés français des actions, pour le tableau des raccourcis, l'aide et les messages.</summary>
public static class HotkeyLabels
{
    public static string For(HotkeyAction a) => a switch
    {
        HotkeyAction.ZoomWindow => L.T("Fenêtre active : écran entier ↔ sa zone"),
        HotkeyAction.ToggleZones => L.T("Écran entier ↔ zones (écran actif)"),
        HotkeyAction.MoveLeft => L.T("Envoyer dans la zone de gauche"),
        HotkeyAction.MoveUp => L.T("Envoyer dans la zone du haut"),
        HotkeyAction.MoveRight => L.T("Envoyer dans la zone de droite"),
        HotkeyAction.MoveDown => L.T("Envoyer dans la zone du bas"),
        >= HotkeyAction.SendToZone1 and <= HotkeyAction.SendToZone9 => L.F("Envoyer dans la zone {0}", a - HotkeyAction.SendToZone1 + 1),
        HotkeyAction.SwapStart => L.T("Échanger avec une zone voisine (puis flèche)"),
        HotkeyAction.NextLayout => L.T("Disposition suivante"),
        HotkeyAction.PreviousLayout => L.T("Disposition précédente"),
        HotkeyAction.CycleStack => L.T("Fenêtre suivante de la zone"),
        HotkeyAction.ShowZones => L.T("Afficher les zones et leurs numéros"),
        HotkeyAction.MaximizeInZone => L.T("Fenêtre active : agrandir dans sa zone ↔ taille libre"),
        _ => a.ToString(),
    };

    /// <summary>Les quatre raccourcis essentiels rappelés sur la page d'accueil.</summary>
    public static IReadOnlyList<HotkeyAction> Essentials { get; } =
        [HotkeyAction.ShowZones, HotkeyAction.ZoomWindow, HotkeyAction.ToggleZones, HotkeyAction.NextLayout];

    /// <summary>Groupes de la page Raccourcis, dans l'ordre d'affichage.</summary>
    public static IReadOnlyList<string> Groups =>
        [L.T("Fenêtre active"), L.T("Déplacer la fenêtre"), L.T("Zones et dispositions")];

    public static string GroupOf(HotkeyAction a) => a switch
    {
        HotkeyAction.ZoomWindow or HotkeyAction.MaximizeInZone or HotkeyAction.CycleStack => Groups[0],
        HotkeyAction.ToggleZones or HotkeyAction.ShowZones or HotkeyAction.NextLayout or HotkeyAction.PreviousLayout => Groups[2],
        _ => Groups[1],
    };

    /// <summary>Combinaison enregistrée (« Ctrl+Alt+Win+Z ») avec le nom de touche du système (« Ctrl+Alt+Super+Z »).</summary>
    public static string Display(string? combo, HostOs? os = null) =>
        string.Join('+', (combo ?? "").Split('+').Select(p => p == "Win" ? Host.WinKey(os) : p));

    /// <summary>
    /// Touches à dessiner pour une combinaison : « Ctrl+Alt+Win+Left » → [Mod, ←]. Vide = aucune touche.
    /// Le préfixe commun <see cref="DefaultHotkeys.Mod"/> est abrégé en « Mod ».
    /// </summary>
    public static IReadOnlyList<string> KeyCaps(string? combo, HostOs? os = null)
    {
        if (string.IsNullOrWhiteSpace(combo)) return [];
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var result = new List<string>();
        if (parts.Count > 3 && string.Join("+", parts.Take(3)).Equals(DefaultHotkeys.Mod, StringComparison.OrdinalIgnoreCase))
        {
            result.Add("Mod");
            parts.RemoveRange(0, 3);
        }
        result.AddRange(parts.Select(p => p switch
        {
            "Left" => "←", "Right" => "→", "Up" => "↑", "Down" => "↓", "Enter" => L.T("Entrée"), "Space" => L.T("Espace"),
            "PageDown" => "Pg↓", "PageUp" => "Pg↑", "Shift" => L.T("Maj"), "Escape" => L.T("Échap"), "Delete" => L.T("Suppr"),
            "Win" => Host.WinKey(os), _ => p,
        }));
        return result;
    }
}

/// <summary>Ouverture de la fenêtre principale au lancement.</summary>
public static class Startup
{
    /// <summary>Argument des lancements automatiques, à l'ouverture de session.</summary>
    public const string Argument = "--startup";

    /// <summary>
    /// Lancé par l'utilisateur, SplitScreen montre sa fenêtre : l'icône de notification seule passe inaperçue. À l'ouverture de
    /// session, c'est selon le réglage. Une configuration de test (--config) reste silencieuse.
    /// </summary>
    public static bool OpensWindow(bool asked, bool atLogon, bool customConfig, bool editor, bool startMinimized) =>
        asked || (!editor && (atLogon ? !startMinimized : !customConfig));
}

/// <summary>Recherche d'un réglage dans la navigation : insensible à la casse et aux accents.</summary>
public static class SettingsSearch
{
    /// <summary>Réglage cherchable : texte affiché, page, et texte du contrôle à atteindre (par défaut le même).</summary>
    public sealed record Entry(string Text, string Page, string? Target = null);

    /// <summary>Entrées classées : début du texte, puis début d'un mot, puis contenu ailleurs. Vide si la requête l'est.</summary>
    public static IReadOnlyList<Entry> Find(string? query, IEnumerable<Entry> entries)
    {
        var q = Fold(query);
        if (q.Length == 0) return [];
        return entries
            .Select(e => (e, f: Fold(e.Text)))
            .Select(x => (x.e, rank: x.f.StartsWith(q) ? 0 : x.f.Contains(" " + q) || x.f.Contains("'" + q) ? 1 : x.f.Contains(q) ? 2 : 3))
            .Where(x => x.rank < 3)
            .OrderBy(x => x.rank).ThenBy(x => x.e.Text.Length)
            .Select(x => x.e).ToList();
    }

    public static string Fold(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var d = s.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Replace('’', '\'');
    }
}

/// <summary>Contraste WCAG entre deux couleurs (1 à 21).</summary>
public static class ColorContrast
{
    public static double Ratio(int r1, int g1, int b1, int r2, int g2, int b2)
    {
        double l1 = Luminance(r1, g1, b1), l2 = Luminance(r2, g2, b2);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static double Luminance(int r, int g, int b) => 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);

    private static double Lin(int c)
    {
        double s = c / 255.0;
        return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}

public enum CaptureState { Empty, Partial, Complete, Invalid }

/// <summary>Résultat d'une frappe dans le champ de capture.</summary>
public sealed record CaptureResult(CaptureState State, Hotkey? Hotkey, string Display, string? Error = null);

/// <summary>Transforme une frappe (modificateurs + touche virtuelle) en combinaison enregistrable.</summary>
public static class HotkeyCapture
{
    /// <summary>Maj, Ctrl, Alt, Win (gauche/droite comprises).</summary>
    public static bool IsModifierKey(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    public static string ModifiersText(KeyModifiers m)
    {
        var parts = new List<string>();
        if (m.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (m.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (m.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (m.HasFlag(KeyModifiers.Win)) parts.Add("Win");
        return string.Join('+', parts);
    }

    public static CaptureResult FromKeys(KeyModifiers mods, int vk)
    {
        string prefix = ModifiersText(mods);
        if (IsModifierKey(vk))
            return mods == KeyModifiers.None ? new(CaptureState.Empty, null, "") : new(CaptureState.Partial, null, prefix + "+…");
        if (!Hotkey.IsSupportedKey(vk))
            return new(CaptureState.Invalid, null, prefix, L.T("Touche non prise en charge : utilisez une lettre, un chiffre, F1–F24, une flèche, Entrée, Espace, Tab, PgPréc/PgSuiv…"));
        if ((mods & ~KeyModifiers.Shift) == KeyModifiers.None)
            return new(CaptureState.Invalid, null, prefix.Length > 0 ? prefix + "+…" : "",
                L.F("Ajoutez Ctrl, Alt ou {0} : une touche seule (ou avec Maj) empêcherait de taper du texte.", Host.WinKey()));
        var hk = new Hotkey(mods, vk);
        return new(CaptureState.Complete, hk, hk.ToString());
    }
}

/// <summary>Conflits d'un raccourci avec le système et avec les autres raccourcis de SplitScreen.</summary>
public static class HotkeyConflicts
{
    /// <param name="forAction">Action modifiée (exclue de la recherche de doublons), sinon null.</param>
    /// <param name="forSnapshot">Espace de travail modifié (exclu), sinon null.</param>
    /// <param name="forWallpaper">Profil de fond d'écran modifié (exclu), vide pour « image suivante », sinon null.</param>
    public static IReadOnlyList<string> Find(AppConfig cfg, Hotkey hk, HotkeyAction? forAction, Snapshot? forSnapshot, HostOs? os = null, string? forWallpaper = null)
    {
        var list = new List<string>();
        if (ReservedShortcuts.Contains(hk, os))
            list.Add((os ?? Host.Current) == HostOs.Windows
                ? L.F("« {0} » est un raccourci réservé par Windows.", hk.Label(os))
                : L.F("« {0} » est un raccourci réservé par le système.", hk.Label(os)));
        foreach (var (action, text) in cfg.Hotkeys.OrderBy(k => k.Key))
            if (action != forAction && Hotkey.Parse(text) == hk)
                list.Add(L.F("« {0} » est déjà utilisé par « {1} ».", hk.Label(os), HotkeyLabels.For(action)));
        foreach (var s in cfg.Snapshots)
            if (!ReferenceEquals(s, forSnapshot) && Hotkey.Parse(s.Hotkey) == hk)
                list.Add(L.F("« {0} » est déjà utilisé par l'espace de travail « {1} ».", hk.Label(os), s.Name));
        if (forWallpaper != "" && Hotkey.Parse(cfg.Wallpaper.NextHotkey) == hk)
            list.Add(L.F("« {0} » est déjà utilisé par « {1} ».", hk.Label(os), L.T("Image de fond suivante")));
        foreach (var p in cfg.Wallpaper.Profiles)
            if (p.Name != forWallpaper && Hotkey.Parse(p.Hotkey) == hk)
                list.Add(L.F("« {0} » est déjà utilisé par le fond d'écran « {1} ».", hk.Label(os), p.Name));
        return list;
    }
}

/// <summary>Validation et description des règles par application.</summary>
public static class RuleLogic
{
    public static IReadOnlyList<string> Validate(WindowRule r)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(r.Process)) errors.Add(L.F("Indiquez le nom de l'exécutable (ex. {0}).", ExampleProcess()));
        else if (r.Process.IndexOfAny(['\\', '/', ':']) >= 0) errors.Add(L.T("Indiquez le nom de l'exécutable seul, sans chemin."));
        if (r.Action == RuleAction.Zone)
        {
            if (r.Monitor < 1) errors.Add(L.T("Numéro d'écran invalide."));
            if (r.Zones is null || r.Zones.Count == 0) errors.Add(L.T("Choisissez au moins une zone."));
            else if (r.Zones.Any(z => z < 1)) errors.Add(L.T("Numéro de zone invalide."));
        }
        return errors;
    }

    /// <summary>Nom d'exécutable donné en exemple.</summary>
    public static string ExampleProcess(HostOs? os = null) => (os ?? Host.Current) == HostOs.Windows ? "outlook.exe" : "firefox";

    public static string Describe(WindowRule r)
    {
        string who = r.Process
                     + (string.IsNullOrEmpty(r.ClassName) ? "" : $" [{r.ClassName}]")
                     + (string.IsNullOrEmpty(r.TitleContains) ? "" : $" « {r.TitleContains} »");
        return r.Action == RuleAction.Ignore
            ? L.F("{0} : ignorée", who)
            : r.Maximize
                ? L.F("{0} → écran {1}, zone {2} (agrandie)", who, r.Monitor, string.Join("+", r.Zones))
                : L.F("{0} → écran {1}, zone {2}", who, r.Monitor, string.Join("+", r.Zones));
    }

    public static string ActionText(WindowRule r) => r.Action == RuleAction.Ignore
        ? L.T("Ne jamais gérer")
        : r.Maximize
            ? L.F("Écran {0}, zone {1}, agrandie", r.Monitor, string.Join("+", r.Zones))
            : L.F("Écran {0}, zone {1}", r.Monitor, string.Join("+", r.Zones));

    public static WindowRule Clone(WindowRule r) => new()
    {
        Process = r.Process, ClassName = r.ClassName, TitleContains = r.TitleContains, Action = r.Action,
        Monitor = r.Monitor, Zones = r.Zones.ToList(), Maximize = r.Maximize,
    };

    /// <summary>Enregistre une copie de <paramref name="draft"/> à la place de <paramref name="edited"/> (null = nouvelle règle).</summary>
    /// <returns>La règle enregistrée, ou null si celle qu'on modifiait n'existe plus.</returns>
    public static WindowRule? Store(AppConfig cfg, WindowRule? edited, WindowRule draft)
    {
        var copy = Clone(draft);
        if (edited is null) { cfg.Rules.Add(copy); return copy; }
        int i = cfg.Rules.IndexOf(edited);
        return i < 0 ? null : cfg.Rules[i] = copy;
    }

    /// <summary>Nom d'exécutable normalisé, espaces retirés ; sous Windows, « Outlook » → « Outlook.exe ».</summary>
    public static string NormalizeProcess(string text, HostOs? os = null)
    {
        var t = text.Trim();
        if (t.Length == 0 || (os ?? Host.Current) != HostOs.Windows) return t;
        return t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : t + ".exe";
    }
}

/// <summary>Opérations sur les dispositions personnalisées.</summary>
public static class LayoutOps
{
    public static bool IsCustom(AppConfig cfg, string id) => cfg.CustomLayouts.Any(l => l.Id == id);

    public static string NewId(AppConfig cfg)
    {
        string id;
        do id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        while (cfg.FindLayout(id) is not null);
        return id;
    }

    /// <summary>« Nom », sinon « Nom (2) », « Nom (3) »… parmi les noms existants (casse ignorée).</summary>
    public static string UniqueName(string wanted, IEnumerable<string> existing)
    {
        var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var name = string.IsNullOrWhiteSpace(wanted) ? L.T("Ma disposition") : wanted.Trim();
        if (!set.Contains(name)) return name;
        for (int i = 2; ; i++)
            if (!set.Contains($"{name} ({i})")) return $"{name} ({i})";
    }

    public static LayoutDefinition Duplicate(AppConfig cfg, string id)
    {
        var src = cfg.FindLayout(id) ?? throw new ArgumentException($"Disposition inconnue : {id}", nameof(id));
        var copy = new LayoutDefinition(NewId(cfg), UniqueName(L.F("Copie de {0}", src.Name), cfg.AllLayouts().Select(l => l.Name)), src.Zones.ToList());
        cfg.CustomLayouts.Add(copy);
        return copy;
    }

    public static bool Rename(AppConfig cfg, string id, string name)
    {
        int i = cfg.CustomLayouts.FindIndex(l => l.Id == id);
        if (i < 0 || string.IsNullOrWhiteSpace(name)) return false;
        cfg.CustomLayouts[i] = cfg.CustomLayouts[i] with { Name = name.Trim() };
        return true;
    }

    /// <summary>
    /// Supprime une disposition personnalisée. Les écrans qui l'utilisaient reprennent la disposition par
    /// défaut ; si c'était la disposition par défaut, celle-ci redevient « 4 quarts ». Renvoie le nombre d'écrans touchés.
    /// </summary>
    public static int Remove(AppConfig cfg, string id)
    {
        if (cfg.CustomLayouts.RemoveAll(l => l.Id == id) == 0) return 0;
        if (cfg.DefaultLayoutId == id) cfg.DefaultLayoutId = new AppConfig().DefaultLayoutId;
        int touched = 0;
        foreach (var set in cfg.MonitorSets.Values)
            foreach (var key in set.Where(kv => kv.Value == id).Select(kv => kv.Key).ToList())
            {
                set.Remove(key);
                touched++;
            }
        return touched;
    }
}

/// <summary>Opérations sur les espaces de travail (instantanés).</summary>
public static class SnapshotOps
{
    public static bool NameTaken(AppConfig cfg, string name, Snapshot? except = null) =>
        cfg.Snapshots.Any(s => !ReferenceEquals(s, except) && s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Ajoute ou remplace (même nom, casse ignorée) un espace capturé.</summary>
    public static void AddOrReplace(AppConfig cfg, Snapshot snap)
    {
        int i = cfg.Snapshots.FindIndex(s => s.Name.Equals(snap.Name, StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            snap.Hotkey ??= cfg.Snapshots[i].Hotkey;
            cfg.Snapshots[i] = snap;
        }
        else cfg.Snapshots.Add(snap);
    }

    /// <summary>Emplacement lisible d'une fenêtre mémorisée.</summary>
    public static string Placement(SnapshotEntry e) =>
        e.Zones.Count > 0 ? $"zone {string.Join("+", e.Zones.Select(z => z + 1))}{(e.Maximized ? ", agrandie" : "")}"
        : e.Maximized ? "agrandie"
        : e.Rect is { } r ? $"libre {r.Width}×{r.Height} en {r.Left},{r.Top}"
        : "libre";
}

/// <summary>Mise à l'échelle d'un ensemble de rectangles (écrans, zones) dans une vignette.</summary>
public readonly record struct PreviewTransform(double Scale, double OffsetX, double OffsetY)
{
    public RectI Apply(RectI r)
    {
        int l = (int)Math.Round(OffsetX + r.Left * Scale), t = (int)Math.Round(OffsetY + r.Top * Scale);
        int rr = (int)Math.Round(OffsetX + r.Right * Scale), b = (int)Math.Round(OffsetY + r.Bottom * Scale);
        return new RectI(l, t, rr, b);
    }

    /// <summary>Point de la vignette → coordonnées d'origine.</summary>
    public (double X, double Y) Unapply(double x, double y) => ((x - OffsetX) / Scale, (y - OffsetY) / Scale);

    /// <summary>Rectangles contenus dans <paramref name="width"/>×<paramref name="height"/> (marge comprise), centrés, proportions conservées.</summary>
    public static PreviewTransform Fit(IEnumerable<RectI> rects, int width, int height, int padding = 0)
    {
        var list = rects.ToList();
        if (list.Count == 0) return new(1, padding, padding);
        int minX = list.Min(r => r.Left), minY = list.Min(r => r.Top);
        int maxX = list.Max(r => r.Right), maxY = list.Max(r => r.Bottom);
        double cw = Math.Max(1, maxX - minX), ch = Math.Max(1, maxY - minY);
        double aw = Math.Max(1, width - 2 * padding), ah = Math.Max(1, height - 2 * padding);
        double s = Math.Min(aw / cw, ah / ch);
        double ox = padding + (aw - cw * s) / 2 - minX * s;
        double oy = padding + (ah - ch * s) / 2 - minY * s;
        return new(s, ox, oy);
    }
}

/// <summary>État de la fenêtre principale (taille, position, page) dans <c>ui-state.json</c>, à côté de la configuration.</summary>
public sealed class UiState
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
    public string Page { get; set; } = "home";

    public static UiState Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<UiState>(json, ConfigStore.Json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public string Serialize() => JsonSerializer.Serialize(this, ConfigStore.Json);

    /// <summary>Rectangle mémorisé s'il reste visible (au moins 120×80 px) sur l'un des écrans, sinon null.</summary>
    public RectI? RestorableBounds(IEnumerable<RectI> workAreas, int minWidth, int minHeight)
    {
        if (Width < minWidth || Height < minHeight) return null;
        var r = RectI.FromXYWH(X, Y, Width, Height);
        foreach (var wa in workAreas)
        {
            int iw = Math.Min(r.Right, wa.Right) - Math.Max(r.Left, wa.Left);
            int ih = Math.Min(r.Bottom, wa.Bottom) - Math.Max(r.Top, wa.Top);
            if (iw >= 120 && ih >= 80) return r;
        }
        return null;
    }
}
