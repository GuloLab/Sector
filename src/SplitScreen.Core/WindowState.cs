namespace SplitScreen.Core;

/// <summary>Affectation d'une fenêtre : moniteur + zones (plusieurs = étirement).</summary>
public sealed record ZoneAssignment(string MonitorId, IReadOnlyList<int> Zones)
{
    public bool SameAs(ZoneAssignment? o) => o is not null && o.MonitorId == MonitorId && o.Zones.SequenceEqual(Zones);
}

public enum PlacementKind { Normal, Maximized, Fullscreen }

/// <summary>État mémorisé avant un zoom (Mod+Entrée), pour revenir exactement au même endroit.</summary>
public sealed record ZoomRecord(PlacementKind Kind, RectI WindowRect, ZoneAssignment? Assignment);

public sealed class WindowRecord
{
    public ZoneAssignment? Assignment { get; set; }
    /// <summary>Dernier rectangle connu à l'état normal (ni agrandi, ni réduit, ni plein écran).</summary>
    public RectI? LastNormalRect { get; set; }
    /// <summary>Marges que Windows place hors écran quand la fenêtre est agrandie.</summary>
    public Thickness? MaxInset { get; set; }
    /// <summary>DPI du moniteur sur lequel <see cref="MaxInset"/> a été mesurée.</summary>
    public int MaxInsetDpi { get; set; }
    public ZoomRecord? Zoom { get; set; }
    /// <summary>La fenêtre est en plein écran sans bordure, ramené à sa zone.</summary>
    public bool InFullscreen { get; set; }
    /// <summary>
    /// Fenêtre trop grande pour sa zone (taille minimale imposée) : position acceptée pour cette cible,
    /// afin de ne pas boucler.
    /// </summary>
    public RectI? AcceptedRect { get; set; }
    public RectI? AcceptedTarget { get; set; }
    /// <summary>
    /// L'application refuse d'être redimensionnée tant qu'elle est agrandie (navigateurs Chromium, Electron) :
    /// on la « pseudo-agrandit » (état normal, taille de la zone).
    /// </summary>
    public bool RefusesMaximizedMove { get; set; }
    /// <summary>Refus consécutifs observés (un refus isolé peut venir d'une application en cours d'ouverture).</summary>
    public int RefusalCount { get; set; }
    /// <summary>Le refus du plein écran dans la zone a déjà été signalé pour cette fenêtre.</summary>
    public bool FullscreenRefusalReported { get; set; }
    /// <summary>Refus consécutifs du placement plein écran dans la zone.</summary>
    public int FullscreenRefusals { get; set; }
    /// <summary>Fenêtre pseudo-agrandie dans sa zone.</summary>
    public bool PseudoMaximized { get; set; }
    /// <summary>Rectangle flottant à rendre quand on « restaure » une fenêtre pseudo-agrandie.</summary>
    public RectI? PseudoRestoreRect { get; set; }
    /// <summary>Exclue par une règle « Ignore ».</summary>
    public bool Ignored { get; set; }
    public FightLimiter Limiter { get; } = new();
    /// <summary>Numéro d'ordre de la dernière activation (pile de zone : la plus récente en premier).</summary>
    public long LastActivated { get; set; }
    public bool RuleApplied { get; set; }
    public bool AccessDeniedReported { get; set; }
}

/// <summary>État de toutes les fenêtres suivies et des moniteurs suspendus.</summary>
public sealed class WindowStateStore
{
    private readonly Dictionary<nint, WindowRecord> _windows = new();
    private readonly Dictionary<string, Dictionary<nint, ZoneAssignment>> _suspended = new();
    private long _activationCounter;

    public WindowRecord Get(nint hwnd)
    {
        if (!_windows.TryGetValue(hwnd, out var r)) _windows[hwnd] = r = new WindowRecord();
        return r;
    }

    public WindowRecord? TryGet(nint hwnd) => _windows.GetValueOrDefault(hwnd);

    public void Remove(nint hwnd)
    {
        _windows.Remove(hwnd);
        foreach (var s in _suspended.Values) s.Remove(hwnd);
    }

    public IEnumerable<KeyValuePair<nint, WindowRecord>> All => _windows;

    public void MarkActivated(nint hwnd) => Get(hwnd).LastActivated = ++_activationCounter;

    /// <summary>Fenêtres affectées à une zone donnée, la plus récemment activée d'abord.</summary>
    public IReadOnlyList<nint> WindowsInZone(string monitorId, int zone) =>
        _windows.Where(kv => kv.Value.Assignment is { } a && a.MonitorId == monitorId && a.Zones.Contains(zone))
                .OrderByDescending(kv => kv.Value.LastActivated)
                .Select(kv => kv.Key).ToList();

    public bool IsSuspended(string monitorId) => _suspended.ContainsKey(monitorId);

    /// <summary>Suspend un moniteur en mémorisant l'affectation des fenêtres agrandies dans une zone.</summary>
    public void Suspend(string monitorId, IReadOnlyDictionary<nint, ZoneAssignment> zoneMaximized) =>
        _suspended[monitorId] = new Dictionary<nint, ZoneAssignment>(zoneMaximized);

    /// <summary>Reprend un moniteur ; renvoie les fenêtres à remettre dans leurs zones (celles encore suivies).</summary>
    public IReadOnlyDictionary<nint, ZoneAssignment> Resume(string monitorId)
    {
        if (!_suspended.Remove(monitorId, out var saved)) return new Dictionary<nint, ZoneAssignment>();
        return saved.Where(kv => _windows.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    /// <summary>Oublie les fenêtres qui n'existent plus.</summary>
    public int Prune(Func<nint, bool> isAlive)
    {
        var dead = _windows.Keys.Where(h => !isAlive(h)).ToList();
        foreach (var h in dead) Remove(h);
        return dead.Count;
    }
}

/// <summary>
/// Limiteur anti-combat : au-delà de <see cref="MaxCorrections"/> corrections dans la fenêtre glissante,
/// la fenêtre n'est plus corrigée pendant <see cref="Cooldown"/>.
/// </summary>
public sealed class FightLimiter
{
    public const int MaxCorrections = 6;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(5);

    private readonly Queue<DateTime> _hits = new();
    private DateTime _blockedUntil = DateTime.MinValue;

    public bool IsBlocked(DateTime now) => now < _blockedUntil;

    /// <summary>Enregistre une correction ; renvoie false si elle doit être abandonnée.</summary>
    public bool TryRegister(DateTime now)
    {
        if (IsBlocked(now)) return false;
        while (_hits.Count > 0 && now - _hits.Peek() > Window) _hits.Dequeue();
        if (_hits.Count >= MaxCorrections)
        {
            _blockedUntil = now + Cooldown;
            _hits.Clear();
            return false;
        }
        _hits.Enqueue(now);
        return true;
    }
}
