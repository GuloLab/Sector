using SplitScreen.Core;

namespace SplitScreen.Engine;

/// <summary>Enregistrement des raccourcis globaux avec repli en cas de conflit.</summary>
internal sealed class HotkeyManager : IDisposable
{
    private const int SnapshotBase = 1000;
    private const int WallpaperBase = 1500;
    private const int SwapBase = 900;
    private readonly IPlatform _platform;
    private readonly Dictionary<int, HotkeyAction> _actions = new();
    private readonly Dictionary<int, Snapshot> _snapshots = new();
    private readonly Dictionary<int, (Hotkey Keys, string Profile)> _wallpapers = new(); // profil vide : image suivante
    private readonly List<int> _registered = new();
    private readonly List<int> _swapIds = new();

    public HotkeyManager(IPlatform platform) => _platform = platform;

    /// <summary>Raccourcis effectivement actifs (action → texte), pour l'aide et le menu.</summary>
    public Dictionary<HotkeyAction, string> Effective { get; } = new();

    /// <summary>Problème d'enregistrement par action (repli, déjà pris, réservé par Windows).</summary>
    public Dictionary<HotkeyAction, string> Problems { get; } = new();

    /// <summary>Raccourcis d'espaces de travail refusés (nom de l'espace → message).</summary>
    public Dictionary<string, string> SnapshotProblems { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raccourcis de fonds d'écran refusés (nom du profil, vide pour « image suivante » → message).</summary>
    public Dictionary<string, string> WallpaperProblems { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raccourcis libérés le temps d'une capture dans la fenêtre principale.</summary>
    public bool Suspended { get; private set; }

    /// <summary>Libère tous les raccourcis (capture d'une combinaison : sinon elle déclencherait l'action).</summary>
    public void Suspend()
    {
        UnregisterAll(keepStatus: true);
        Suspended = true;
    }

    /// <summary>
    /// La combinaison est-elle libre auprès du système ? Essai réel, aussitôt annulé.
    /// Une combinaison déjà tenue par SplitScreen est considérée libre (les doublons internes sont vérifiés par Core).
    /// </summary>
    public bool IsAvailable(Hotkey hk)
    {
        var text = hk.ToString();
        if (!Suspended && (Effective.ContainsValue(text) || _snapshots.Values.Any(s => Hotkey.Parse(s.Hotkey) == hk) || _wallpapers.Values.Any(w => w.Keys == hk))) return true;
        const int probe = 1999;
        bool ok = _platform.RegisterHotkey(probe, hk);
        if (ok) _platform.UnregisterHotkey(probe);
        return ok;
    }

    /// <summary>Enregistre tous les raccourcis ; renvoie la liste des problèmes à signaler.</summary>
    public List<string> RegisterAll(AppConfig cfg)
    {
        UnregisterAll(keepStatus: false);
        Suspended = false;
        var problems = new List<string>();
        int id = 1;
        foreach (var (action, text) in cfg.Hotkeys.OrderBy(k => k.Key))
        {
            if (string.IsNullOrEmpty(text) || Hotkey.Parse(text) is not { } hk) continue;
            if (ReservedShortcuts.Contains(hk))
            {
                bool windows = Host.Current == HostOs.Windows;
                problems.Add(windows ? L.F("{0} : « {1} » est un raccourci de Windows.", HotkeyLabels.For(action), hk.Label())
                    : L.F("{0} : « {1} » est un raccourci du système.", HotkeyLabels.For(action), hk.Label()));
                Problems[action] = windows ? L.T("réservé par Windows") : L.T("réservé par le système");
            }
            if (TryRegister(id, hk))
            {
                _actions[id] = action;
                Effective[action] = hk.ToString();
            }
            else
            {
                var fb = hk.Fallback();
                if (fb != hk && TryRegister(id, fb))
                {
                    _actions[id] = action;
                    Effective[action] = fb.ToString();
                    problems.Add(L.F("{0} : « {1} » déjà pris, remplacé par « {2} ».", HotkeyLabels.For(action), hk.Label(), fb.Label()));
                    Problems[action] = L.F("déjà pris : remplacé par {0}", fb.Label());
                }
                else
                {
                    problems.Add(L.F("{0} : « {1} » déjà pris par une autre application (désactivé).", HotkeyLabels.For(action), hk.Label()));
                    Problems[action] = L.T("déjà pris par une autre application");
                }
            }
            id++;
        }
        int sid = SnapshotBase;
        foreach (var s in cfg.Snapshots)
        {
            if (string.IsNullOrEmpty(s.Hotkey) || Hotkey.Parse(s.Hotkey) is not { } hk) continue;
            if (TryRegister(sid, hk)) _snapshots[sid] = s;
            else
            {
                problems.Add(L.F("Instantané « {0} » : « {1} » déjà pris.", s.Name, hk.Label()));
                SnapshotProblems[s.Name] = L.T("déjà pris par une autre application");
            }
            sid++;
        }
        if (cfg.Wallpaper.Enabled && _platform.Features.HasFlag(PlatformFeatures.Wallpaper))
        {
            int wid = WallpaperBase;
            foreach (var (name, text) in cfg.Wallpaper.Profiles.Select(p => (p.Name, p.Hotkey)).Prepend(("", cfg.Wallpaper.NextHotkey)))
            {
                if (Hotkey.Parse(text) is not { } hk) continue;
                if (TryRegister(wid, hk)) _wallpapers[wid] = (hk, name);
                else
                {
                    problems.Add(L.F("Fond d'écran : « {0} » déjà pris.", hk.Label()));
                    WallpaperProblems[name] = L.T("déjà pris par une autre application");
                }
                wid++;
            }
        }
        foreach (var p in problems) Log.Warn("Raccourci : " + p);
        Log.Debug("Identifiants des raccourcis : " + string.Join(" ", _actions.Select(a => $"{a.Value}={a.Key}")) + $" SwapLeft={SwapBase}"); // lus par smoke-test.ps1 -Silent
        return problems;
    }

    private bool TryRegister(int id, Hotkey hk)
    {
        bool ok = _platform.RegisterHotkey(id, hk);
        if (ok) _registered.Add(id);
        return ok;
    }

    /// <summary>Résout un identifiant de raccourci reçu.</summary>
    public (HotkeyAction? Action, Snapshot? Snapshot, Direction? SwapDir, bool SwapCancel) Resolve(int id)
    {
        if (_actions.TryGetValue(id, out var a)) return (a, null, null, false);
        if (_snapshots.TryGetValue(id, out var s)) return (null, s, null, false);
        if (id >= SwapBase && id < SwapBase + 5)
            return id == SwapBase + 4 ? (null, null, null, true) : (null, null, (Direction)(id - SwapBase), false);
        return (null, null, null, false);
    }

    /// <summary>Raccourci de fond d'écran : le profil à appliquer, ou vide pour l'image suivante ; null si ce n'en est pas un.</summary>
    public string? ResolveWallpaper(int id) => _wallpapers.TryGetValue(id, out var w) ? w.Profile : null;

    /// <summary>Flèches seules (et Échap) pendant le mode échange ; toujours libérées ensuite.</summary>
    public void SetSwapKeys(bool on)
    {
        foreach (var id in _swapIds) _platform.UnregisterHotkey(id);
        _swapIds.Clear();
        if (!on) return;
        int[] vks = [0x25, 0x26, 0x27, 0x28, 0x1B]; // ordre = Direction.Left, Up, Right, Down, puis Échap
        for (int i = 0; i < vks.Length; i++)
            if (_platform.RegisterHotkey(SwapBase + i, new Hotkey(KeyModifiers.None, vks[i]))) _swapIds.Add(SwapBase + i);
    }

    private void UnregisterAll(bool keepStatus)
    {
        foreach (var id in _registered) _platform.UnregisterHotkey(id);
        _registered.Clear();
        _actions.Clear();
        if (keepStatus) return; // Suspend : l'état affiché reste celui d'avant la capture
        _snapshots.Clear();
        _wallpapers.Clear();
        WallpaperProblems.Clear();
        Effective.Clear();
        Problems.Clear();
        SnapshotProblems.Clear();
    }

    public void Dispose()
    {
        SetSwapKeys(false);
        UnregisterAll(keepStatus: false);
    }
}
