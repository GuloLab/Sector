namespace SplitScreen.Core;

public enum HostOs { Windows, MacOS, Linux }

/// <summary>Système sur lequel tourne SplitScreen. Les fonctions qui en dépendent l'acceptent en paramètre (tests).</summary>
public static class Host
{
    public static HostOs Current { get; } =
        OperatingSystem.IsWindows() ? HostOs.Windows : OperatingSystem.IsMacOS() ? HostOs.MacOS : HostOs.Linux;

    /// <summary>Nom affiché de la touche enregistrée sous le nom « Win ».</summary>
    public static string WinKey(HostOs? os = null) => (os ?? Current) switch { HostOs.MacOS => "Cmd", HostOs.Linux => "Super", _ => "Win" };
}

/// <summary>
/// Raccourcis réservés par le système, dans la forme enregistrée (« Win » = ⌘ sur macOS, Super sur Linux).
/// </summary>
public static class ReservedShortcuts
{
    // Listes volontairement courtes, à confronter au système réel dans les lots macOS et Linux.
    private static readonly HashSet<Hotkey> MacOS = Parse(
        "Win+Tab", "Shift+Win+Tab", "Win+Space", "Ctrl+Win+Space", "Alt+Win+Escape", "Ctrl+Win+Q", "Ctrl+Win+F",
        "Shift+Win+3", "Shift+Win+4", "Shift+Win+5", "Ctrl+Left", "Ctrl+Right", "Ctrl+Up", "Ctrl+Down");

    private static readonly HashSet<Hotkey> Linux = Parse(
        new[] { "Alt+Tab", "Shift+Alt+Tab", "Win+Tab", "Shift+Win+Tab", "Ctrl+Alt+Tab", "Ctrl+Alt+Delete", "Alt+F4", "Win+L" }
            .Concat(Enumerable.Range(1, 12).Select(n => $"Ctrl+Alt+F{n}")) // consoles virtuelles, prises par le noyau ou le compositeur
            .ToArray());

    public static bool Contains(Hotkey h, HostOs? os = null) => (os ?? Host.Current) switch
    {
        HostOs.MacOS => MacOS.Contains(h),
        HostOs.Linux => Linux.Contains(h),
        _ => Hotkey.IsKnownWindowsShortcut(h),
    };

    private static HashSet<Hotkey> Parse(params string[] combos) => combos.Select(c => Hotkey.Parse(c)!.Value).ToHashSet();
}
