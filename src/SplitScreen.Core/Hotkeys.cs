namespace SplitScreen.Core;

[Flags]
public enum KeyModifiers
{
    None = 0,
    Alt = 0x1,      // MOD_ALT
    Control = 0x2,  // MOD_CONTROL
    Shift = 0x4,    // MOD_SHIFT
    Win = 0x8,      // MOD_WIN
}

public enum HotkeyAction
{
    ZoomWindow,
    ToggleZones,
    MoveLeft, MoveUp, MoveRight, MoveDown,
    SendToZone1, SendToZone2, SendToZone3, SendToZone4, SendToZone5, SendToZone6, SendToZone7, SendToZone8, SendToZone9,
    SwapStart,
    NextLayout, PreviousLayout,
    CycleStack,
    ShowZones,
    MaximizeInZone,
}

/// <summary>Combinaison de touches : modificateurs + code de touche virtuelle Windows.</summary>
public readonly record struct Hotkey(KeyModifiers Modifiers, int VirtualKey)
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Enter"] = 0x0D, ["Entrée"] = 0x0D, ["Return"] = 0x0D,
        ["Tab"] = 0x09, ["Space"] = 0x20, ["Espace"] = 0x20, ["Escape"] = 0x1B, ["Esc"] = 0x1B, ["Échap"] = 0x1B,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["PageUp"] = 0x21, ["PgUp"] = 0x21, ["PageDown"] = 0x22, ["PgDn"] = 0x22,
        ["Home"] = 0x24, ["End"] = 0x23, ["Insert"] = 0x2D, ["Delete"] = 0x2E,
        ["Backspace"] = 0x08,
    };

    /// <summary>Analyse « Ctrl+Alt+Win+Enter », « Ctrl+Alt+Win+1 », « Ctrl+Alt+Win+F5 »… Renvoie null si invalide.</summary>
    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var mods = KeyModifiers.None;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= KeyModifiers.Control; break;
                case "alt": mods |= KeyModifiers.Alt; break;
                case "shift": case "maj": mods |= KeyModifiers.Shift; break;
                case "win": case "windows": mods |= KeyModifiers.Win; break;
                default: return null;
            }
        }
        int? vk = KeyFromName(parts[^1]);
        return vk is null ? null : new Hotkey(mods, vk.Value);
    }

    private static int? KeyFromName(string k)
    {
        if (Named.TryGetValue(k, out var vk)) return vk;
        if (k.Length == 1)
        {
            char c = char.ToUpperInvariant(k[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }
        if (k.Length is 2 or 3 && (k[0] == 'F' || k[0] == 'f') && int.TryParse(k.AsSpan(1), out int f) && f is >= 1 and <= 24)
            return 0x70 + f - 1;
        return null;
    }

    /// <summary>Touche représentable dans la configuration (lettre, chiffre, F1–F24, touches nommées).</summary>
    public static bool IsSupportedKey(int vk) =>
        vk is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or (>= 0x70 and <= 0x87) || Named.ContainsValue(vk);

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(KeyModifiers.Win)) parts.Add("Win");
        parts.Add(KeyName(VirtualKey));
        return string.Join('+', parts);
    }

    /// <summary>Forme affichée : « Win » prend le nom de la touche sur ce système. La forme enregistrée reste <see cref="ToString"/>.</summary>
    public string Label(HostOs? os = null) => HotkeyLabels.Display(ToString(), os);

    private static string KeyName(int vk) => vk switch
    {
        0x0D => "Enter", 0x09 => "Tab", 0x20 => "Space", 0x1B => "Escape",
        0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down",
        0x21 => "PageUp", 0x22 => "PageDown", 0x24 => "Home", 0x23 => "End",
        0x2D => "Insert", 0x2E => "Delete", 0x08 => "Backspace",
        >= 0x70 and <= 0x87 => "F" + (vk - 0x70 + 1),
        _ => ((char)vk).ToString(),
    };

    /// <summary>
    /// Raccourcis réservés par Windows 11 (liste non exhaustive des combinaisons proches de celles de SplitScreen).
    /// </summary>
    public static bool IsKnownWindowsShortcut(Hotkey h)
    {
        var m = h.Modifiers;
        if (m == (KeyModifiers.Control | KeyModifiers.Win) && h.VirtualKey is 0x25 or 0x27 or 0x0D or 0x44 or 0x46 or 0x4F)
            return true; // bureaux virtuels, Narrateur, nouveau bureau, recherche, clavier visuel
        if (m == (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Win))
            return true; // touche Office
        if (h.VirtualKey == 0x09 && (m.HasFlag(KeyModifiers.Win) || m.HasFlag(KeyModifiers.Alt)))
            return true; // Tab avec Win ou Alt : intercepté par le sélecteur de fenêtres, même si RegisterHotKey réussit
        if (m == KeyModifiers.Win && h.VirtualKey is 0x25 or 0x26 or 0x27 or 0x28)
            return true; // Ancrage
        if (m == (KeyModifiers.Win | KeyModifiers.Shift) && h.VirtualKey is 0x25 or 0x27 or 0x26 or 0x28)
            return true; // déplacer vers un autre écran / étirer verticalement
        return false;
    }

    /// <summary>Raccourci de repli : même touche avec Alt+Shift+Win.</summary>
    public Hotkey Fallback() => this with { Modifiers = KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Win };
}

public static class DefaultHotkeys
{
    public const string Mod = "Ctrl+Alt+Win";

    public static Dictionary<HotkeyAction, string> Create()
    {
        var d = new Dictionary<HotkeyAction, string>
        {
            [HotkeyAction.ZoomWindow] = $"{Mod}+Enter",
            [HotkeyAction.ToggleZones] = $"{Mod}+Z",
            [HotkeyAction.MoveLeft] = $"{Mod}+Left",
            [HotkeyAction.MoveUp] = $"{Mod}+Up",
            [HotkeyAction.MoveRight] = $"{Mod}+Right",
            [HotkeyAction.MoveDown] = $"{Mod}+Down",
            [HotkeyAction.SwapStart] = $"{Mod}+S",
            [HotkeyAction.NextLayout] = $"{Mod}+PageDown",
            [HotkeyAction.PreviousLayout] = $"{Mod}+PageUp",
            [HotkeyAction.CycleStack] = $"{Mod}+N",
            [HotkeyAction.ShowZones] = $"{Mod}+Space",
            [HotkeyAction.MaximizeInZone] = $"{Mod}+M",
        };
        for (int i = 1; i <= 9; i++)
            d[HotkeyAction.SendToZone1 + (i - 1)] = $"{Mod}+{i}";
        return d;
    }
}
