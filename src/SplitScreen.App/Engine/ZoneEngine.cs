using SplitScreen.App.Native;
using SplitScreen.App.UI;
using SplitScreen.Core;
using FormsTimer = System.Windows.Forms.Timer;

namespace SplitScreen.App.Engine;

/// <summary>Moniteur + disposition active + zones en pixels.</summary>
internal sealed record MonitorState(MonitorInfo Info, LayoutDefinition Layout, IReadOnlyList<RectI> Zones)
{
    public string Id => Info.Id;
    public string Label => Info.IsPrimary
        ? L.F("Écran {0} — {1}×{2} (principal)", Info.Number, Info.Bounds.Width, Info.Bounds.Height)
        : L.F("Écran {0} — {1}×{2}", Info.Number, Info.Bounds.Width, Info.Bounds.Height);
}

/// <summary>
/// Orchestrateur : reçoit les événements fenêtres et les raccourcis, décide (via Core) et applique (via Native).
/// Tout s'exécute sur le thread UI.
/// </summary>
internal sealed class ZoneEngine : IDisposable
{
    private readonly WindowStateStore _store = new();
    private readonly OverlayManager _overlay;
    private readonly Osd _osd;
    private readonly StackBadges _badges;
    /// <summary>Fenêtres rendues jointives (coins droits, sans bordure) : marge 0 et placées dans une zone.</summary>
    private readonly HashSet<nint> _seamless = new();
    private readonly CaptionButtonOverlay _caption = new();
    /// <summary>Fenêtre imposée au bouton de légende par un test silencieux (0 = fenêtre au premier plan).</summary>
    private nint _captionTestTarget;
    private readonly List<nint> _hooks = new();
    private readonly Win32.WinEventProc _proc; // conservé : le délégué ne doit pas être collecté
    private readonly FormsTimer _dragTimer = new() { Interval = 30 };
    private readonly FormsTimer _displayDebounce = new() { Interval = 800 };
    private List<MonitorState> _monitors = new();
    private string _setKey = "";

    // Glisser en cours
    private nint _dragHwnd;
    private RectI _dragStart;
    private bool _dragWasMax;
    private bool? _dragIsMove;
    private MonitorState? _dragMon;
    private int _dragAnchor = -1;
    private IReadOnlyList<int> _dragSel = [];

    public AppConfig Config { get; set; }
    public bool Paused
    {
        get => _paused;
        set { if (_paused == value) return; _paused = value; RaiseStateChanged(); }
    }
    private bool _paused;
    public IReadOnlyList<MonitorState> MonitorStates => _monitors;
    public string SetKey => _setKey;

    /// <summary>Message destiné à l'utilisateur (bulle de notification).</summary>
    public event Action<string>? Notify;
    /// <summary>La configuration a changé et doit être enregistrée.</summary>
    public event Action? ConfigChanged;
    /// <summary>
    /// État visible changé (disposition, suspension, pause, écrans, configuration) : la fenêtre principale
    /// et l'icône se mettent à jour. Jamais déclenché par le simple déplacement d'une fenêtre.
    /// </summary>
    public event Action? StateChanged;

    public void RaiseStateChanged()
    {
        RefreshCaption();
        StateChanged?.Invoke();
    }

    /// <summary>Le mode échange (Mod+S) commence ou finit : activer/désactiver les flèches seules.</summary>
    public event Action<bool>? SwapModeChanged;

    public ZoneEngine(AppConfig config)
    {
        Config = config;
        _overlay = new OverlayManager();
        _osd = new Osd();
        _badges = new StackBadges(this);
        _caption.Clicked += h => Safe(() => ToggleZoneMaximize(h));
        _caption.HideRequested += p => Safe(() => HideCaptionButtonFor(p));
        _proc = OnWinEvent;
        _dragTimer.Tick += (_, _) => Safe(UpdateDrag);
        _displayDebounce.Tick += (_, _) => { _displayDebounce.Stop(); Safe(OnDisplayChangedNow); };
        RefreshMonitors();
    }

    public void Start()
    {
        const uint flags = Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS;
        _hooks.Add(Win32.SetWinEventHook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND, 0, _proc, 0, 0, flags));
        _hooks.Add(Win32.SetWinEventHook(Win32.EVENT_SYSTEM_MOVESIZESTART, Win32.EVENT_SYSTEM_MOVESIZEEND, 0, _proc, 0, 0, flags));
        _hooks.Add(Win32.SetWinEventHook(Win32.EVENT_SYSTEM_MINIMIZEEND, Win32.EVENT_SYSTEM_MINIMIZEEND, 0, _proc, 0, 0, flags));
        _hooks.Add(Win32.SetWinEventHook(Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_SHOW, 0, _proc, 0, 0, flags));
        _hooks.Add(Win32.SetWinEventHook(Win32.EVENT_OBJECT_LOCATIONCHANGE, Win32.EVENT_OBJECT_LOCATIONCHANGE, 0, _proc, 0, 0, flags));
        if (_hooks.Any(h => h == 0)) Log.Error("SetWinEventHook a échoué pour au moins un crochet.");
        Log.Info($"Moteur démarré : {_monitors.Count} écran(s), configuration « {_setKey} ».");
    }

    /// <summary>
    /// Arrêt propre : les fenêtres agrandies (ou en plein écran) dans une zone retrouvent tout l'écran,
    /// sinon elles resteraient « agrandies » à la taille de la zone une fois SplitScreen fermé.
    /// </summary>
    public void ReleaseWindows()
    {
        foreach (var (h, rec) in _store.All.ToList())
        {
            if (!Win32.IsWindow(h) || Win32.IsIconic(h) || rec.Assignment is null || MonitorOf(h) is not { } ms) continue;
            if (Win32.IsZoomed(h)) WindowOps.SetRect(h, ms.Info.WorkArea.Inflate(MaxInset(h, rec, ms)));
            else if (rec.InFullscreen) WindowOps.SetRect(h, ms.Info.Bounds);
        }
        foreach (var h in _seamless) if (Win32.IsWindow(h)) Win32.SetSeamless(h, false);
        _seamless.Clear();
    }

    /// <summary>
    /// Marge 0 : une fenêtre dans une zone perd ses coins arrondis et sa bordure, sinon deux fenêtres voisines
    /// laissent voir un trait et le fond aux coins. Rétabli dès qu'elle quitte sa zone ou que la marge change.
    /// </summary>
    // ponytail: rétablit l'apparence par défaut, pas un réglage propre à l'application (rare, illisible via DWM).
    private void SyncSeamless(nint hwnd)
    {
        bool want = Config.Gap == 0 && _store.TryGet(hwnd)?.Assignment is not null;
        if (want == _seamless.Contains(hwnd)) return;
        Win32.SetSeamless(hwnd, want);
        if (want) _seamless.Add(hwnd); else _seamless.Remove(hwnd);
    }

    public void Dispose()
    {
        foreach (var h in _hooks) if (h != 0) Win32.UnhookWinEvent(h);
        _hooks.Clear();
        _dragTimer.Dispose();
        _displayDebounce.Dispose();
        _overlay.Dispose();
        _osd.Dispose();
        _badges.Dispose();
        _caption.Dispose();
    }

    // ───────────────────────────── Moniteurs ─────────────────────────────

    public void RefreshMonitors()
    {
        var infos = Monitors.Enumerate();
        _setKey = MonitorIds.SetKey(infos.Select(m => m.Id));
        _monitors = infos.Select(i =>
        {
            var layout = Config.FindLayout(Config.LayoutIdFor(_setKey, i.Id)) ?? LayoutTemplates.Full;
            var zones = ZoneCalculator.ToPixels(layout, i.WorkArea, ZoneCalculator.ScaleGap(Config.Gap, i.Dpi));
            return new MonitorState(i, layout, zones);
        }).ToList();
        foreach (var m in _monitors)
            Log.Debug($"{m.Label} id={m.Id} travail={m.Info.WorkArea} ppp={m.Info.Dpi} disposition={m.Layout.Id}");
    }

    public void OnDisplayChanged() { _displayDebounce.Stop(); _displayDebounce.Start(); }

    private void OnDisplayChangedNow()
    {
        RefreshMonitors();
        Log.Info($"Changement d'écrans : {_monitors.Count} écran(s), configuration « {_setKey} ».");
        _store.Prune(Win32.IsWindow);
        if (Config.ResnapOnDisplayChange)
            foreach (var (h, rec) in _store.All.ToList())
                if (rec.Assignment is { } a && Find(a.MonitorId) is { } ms && !Win32.IsIconic(h) && rec.Zoom is null)
                    ReapplyWindow(h, rec, ms);
        RescueOffscreenWindows();
        _badges.Invalidate();
        RaiseStateChanged();
    }

    private MonitorState? Find(string id) => _monitors.FirstOrDefault(m => m.Id == id);

    public MonitorState? Primary => _monitors.FirstOrDefault(m => m.Info.IsPrimary) ?? _monitors.FirstOrDefault();

    private MonitorState? ByHandle(nint hMon)
    {
        var m = _monitors.FirstOrDefault(x => x.Info.Handle == hMon);
        if (m is null && hMon != 0)
        {
            RefreshMonitors();
            m = _monitors.FirstOrDefault(x => x.Info.Handle == hMon);
        }
        return m;
    }

    private MonitorState? MonitorOf(nint hwnd) => ByHandle(Monitors.FromWindow(hwnd));

    private MonitorState? MonitorAtCursor() => ByHandle(Monitors.FromCursor());

    /// <summary>Moniteur visé par une action : celui de la fenêtre active gérable, sinon celui du curseur.</summary>
    private MonitorState? ActiveMonitor()
    {
        var fg = Win32.GetForegroundWindow();
        return fg != 0 && Track(fg) is not null ? MonitorOf(fg) : MonitorAtCursor();
    }

    public bool HasZones(MonitorState m) => !m.Layout.IsFull && !_store.IsSuspended(m.Id);

    public bool IsSuspended(MonitorState m) => _store.IsSuspended(m.Id);

    /// <summary>Zones utilisables : celles de la disposition, ou l'écran entier si aucune / suspendu.</summary>
    public IReadOnlyList<RectI> EffectiveZones(MonitorState m) => HasZones(m) ? m.Zones : [m.Info.WorkArea];

    private List<ZoneRef> AllZoneRefs() =>
        _monitors.SelectMany(m => EffectiveZones(m).Select((r, i) => new ZoneRef(m.Id, i, r))).ToList();

    private RectI ZoneUnion(MonitorState m, ZoneAssignment a)
    {
        var u = ZoneNavigator.UnionOf(EffectiveZones(m), a.Zones);
        return u.IsEmpty ? m.Info.WorkArea : u;
    }

    private bool IsValid(ZoneAssignment a, MonitorState m) =>
        a.MonitorId == m.Id && a.Zones.Count > 0 && a.Zones.All(i => i >= 0 && i < EffectiveZones(m).Count);

    // ───────────────────────────── Événements ─────────────────────────────

    private void OnWinEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Win32.OBJID_WINDOW || idChild != Win32.CHILDID_SELF || hwnd == 0) return;
        SafeEvent(ev, hwnd);
    }

    private void SafeEvent(uint ev, nint hwnd)
    {
        try
        {
            if (ev == Win32.EVENT_OBJECT_DESTROY)
            {
                if (_store.TryGet(hwnd) is not null) { _store.Remove(hwnd); _badges.Invalidate(); }
                _seamless.Remove(hwnd);
                if (hwnd == _dragHwnd) EndDrag(commit: false);
                if (hwnd == _caption.Target || hwnd == _captionTestTarget) { if (hwnd == _captionTestTarget) _captionTestTarget = 0; RefreshCaption(); }
                return;
            }
            if (Paused || !WindowOps.IsTopLevel(hwnd)) return;
            try { Dispatch(ev, hwnd); }
            finally
            {
                SyncSeamless(hwnd);
                // Le bouton de légende suit la fenêtre active (activation, déplacement, glisser, agrandissement).
                if (ev == Win32.EVENT_SYSTEM_FOREGROUND || hwnd == _caption.Target || hwnd == CaptionCandidate()) RefreshCaption();
            }
        }
        catch (Exception ex)
        {
            // Une fenêtre peut disparaître pendant le traitement : ne jamais planter.
            Log.Error($"Événement 0x{ev:X} sur 0x{hwnd:X}", ex);
        }
    }

    private void Dispatch(uint ev, nint hwnd)
    {
        switch (ev)
        {
            case Win32.EVENT_SYSTEM_FOREGROUND:
                if (Track(hwnd) is not null) { _store.MarkActivated(hwnd); _badges.Invalidate(); }
                break;
            case Win32.EVENT_OBJECT_SHOW:
                OnShown(hwnd);
                break;
            case Win32.EVENT_SYSTEM_MOVESIZESTART:
                BeginDrag(hwnd);
                break;
            case Win32.EVENT_SYSTEM_MOVESIZEEND:
                if (hwnd == _dragHwnd) EndDrag(commit: true);
                break;
            case Win32.EVENT_SYSTEM_MINIMIZEEND:
                Evaluate(hwnd);
                break;
            case Win32.EVENT_OBJECT_LOCATIONCHANGE:
                if (hwnd == _dragHwnd) UpdateDrag();
                else Evaluate(hwnd);
                break;
        }
    }

    private static void Safe(Action a)
    {
        try { a(); }
        catch (Exception ex) { Log.Error("Erreur interne", ex); }
    }

    /// <summary>Enregistrement de suivi si la fenêtre est gérable, sinon null.</summary>
    private WindowRecord? Track(nint hwnd) => Track(hwnd, out _);

    private WindowRecord? Track(nint hwnd, out WindowFacts facts)
    {
        facts = WindowOps.Facts(hwnd);
        if (!WindowFilter.IsManageable(facts, Config.IgnoredProcesses)) return null;
        var rec = _store.TryGet(hwnd);
        if (rec is null)
        {
            rec = _store.Get(hwnd);
            var rule = RuleMatcher.Match(Config.Rules, facts.ProcessName, facts.ClassName, facts.Title);
            if (rule?.Action == RuleAction.Ignore)
            {
                rec.Ignored = true;
                Log.Info($"Ignorée par règle : {WindowOps.Describe(hwnd)}");
            }
        }
        return rec.Ignored ? null : rec;
    }

    /// <summary>
    /// Cœur de F2 : une fenêtre agrandie ou en plein écran sans bordure est ramenée à sa zone.
    /// Idempotent : rien n'est fait si la fenêtre est déjà à la cible (c'est aussi la garde anti-boucle).
    /// </summary>
    private void Evaluate(nint hwnd)
    {
        var rec = Track(hwnd, out var facts);
        if (rec is null || Win32.IsIconic(hwnd)) return;
        if (Win32.WindowRect(hwnd) is not { } rect) return;
        var ms = MonitorOf(hwnd);
        if (ms is null) return;

        if (Win32.IsZoomed(hwnd))
        {
            rec.InFullscreen = false;
            if (PlacementMath.MeasureMaxInset(rect, ms.Info.WorkArea) is { } inset)
            {
                rec.MaxInset = inset;
                rec.MaxInsetDpi = ms.Info.Dpi;
            }
            if (rec.Zoom is not null) return;
            if (Config.MaximizeMode != MaximizeMode.Native || !HasZones(ms))
            {
                // Agrandir = écran entier (modes « Button » et « Off »), ou zones retirées ou suspendues :
                // une fenêtre que nous avions agrandie dans sa zone redevient agrandie sur tout l'écran.
                if (rec.Assignment is not null && !PlacementMath.LooksNativelyMaximized(rect, ms.Info.WorkArea) && !_store.IsSuspended(ms.Id))
                {
                    rec.Assignment = null;
                    Apply(hwnd, rec, rect, ms.Info.WorkArea.Inflate(MaxInset(hwnd, rec, ms)));
                }
                return;
            }
            var asg = ResolveAssignment(hwnd, rec, ms);
            rec.Assignment = asg;
            MaximizeIntoZone(hwnd, rec, ms, asg, rect);
            return;
        }

        bool fullscreen = WindowFilter.IsBorderlessFullscreen(rect, ms.Info.Bounds, facts.Style, false);
        if (fullscreen && rec.Zoom is null && Config.FullscreenInZone && HasZones(ms) && !Win32.ExclusiveFullscreenRunning())
        {
            var asg = ResolveAssignment(hwnd, rec, ms);
            rec.Assignment = asg;
            rec.InFullscreen = true;
            var fsResult = ApplyFullscreen(hwnd, rec, rect, ZoneUnion(ms, asg));
            if (fsResult == ApplyResult.Applied) rec.FullscreenRefusals = 0;
            if (fsResult == ApplyResult.Refused)
            {
                rec.InFullscreen = false;
                // Refus passager fréquent pendant la transition vers le plein écran (Chrome, Edge) : réessayer.
                if (++rec.FullscreenRefusals < 3) { Delay(300, () => { if (Win32.IsWindow(hwnd)) Evaluate(hwnd); }); return; }
                if (!rec.FullscreenRefusalReported)
                {
                    // Refus même sans WM_WINDOWPOSCHANGING : l'application se redimensionne elle-même.
                    rec.FullscreenRefusalReported = true;
                    Log.Info($"Plein écran non limitable à la zone (l'application impose l'écran entier) : {WindowOps.Describe(hwnd)}");
                    _osd.Show(ms, L.F("{0} impose l'écran entier en plein écran", facts.ProcessName));
                }
            }
            return;
        }
        if (fullscreen) return; // plein écran réel voulu (zoom, zones suspendues, jeu) : ne pas le prendre pour l'état normal
        if (rec.InFullscreen && rec.Assignment is { } fa && Find(fa.MonitorId) is { } fm && rect.NearlyEquals(ZoneUnion(fm, fa))) return;

        rec.InFullscreen = false;
        rec.Zoom = null; // restaurée par l'utilisateur pendant un zoom : le zoom est terminé
        if (_dragHwnd != hwnd)
        {
            rec.LastNormalRect = rect;
            // Fenêtre flottante sortie de sa zone (restaurée ailleurs, déplacée au clavier ou par l'application) :
            // l'affectation est périmée, le prochain agrandissement suivra sa position réelle.
            if (rec.Assignment is { } a && !rec.PseudoMaximized && HasZones(ms) && Win32.VisibleRect(hwnd) is { } vis
                && (a.MonitorId != ms.Id || !a.Zones.Contains(ZoneNavigator.MajorityZone(ms.Zones, vis))))
            {
                rec.Assignment = null;
                _badges.Invalidate();
            }
        }
    }

    /// <summary>
    /// Place une fenêtre agrandie sur sa zone. Si l'application refuse tout redimensionnement à l'état agrandi
    /// (Chromium, Electron), bascule en pseudo-agrandissement : état normal à la taille exacte de la zone.
    /// </summary>
    private void MaximizeIntoZone(nint hwnd, WindowRecord rec, MonitorState ms, ZoneAssignment asg, RectI current)
    {
        var zone = ZoneUnion(ms, asg);
        if (rec.RefusesMaximizedMove) { PseudoMaximize(hwnd, rec, zone); return; }
        var result = Apply(hwnd, rec, current, zone.Inflate(MaxInset(hwnd, rec, ms)));
        if (result == ApplyResult.Applied) rec.RefusalCount = 0;
        if (result != ApplyResult.Refused) return;
        // Chromium/Electron refusent toujours ; ailleurs, un refus isolé (fenêtre en cours d'ouverture) est revérifié.
        bool knownRefuser = Win32.ClassName(hwnd).StartsWith("Chrome_WidgetWin", StringComparison.Ordinal);
        if (!knownRefuser && ++rec.RefusalCount < 2)
        {
            Delay(250, () => { if (Win32.IsWindow(hwnd)) Evaluate(hwnd); });
            return;
        }
        rec.RefusesMaximizedMove = true;
        Log.Info($"Refuse d'être redimensionnée une fois agrandie, pseudo-agrandissement : {WindowOps.Describe(hwnd)}");
        PseudoMaximize(hwnd, rec, zone);
    }

    private void PseudoMaximize(nint hwnd, WindowRecord rec, RectI zone)
    {
        bool was = rec.PseudoMaximized;
        if (!was)
        {
            rec.PseudoRestoreRect = rec.LastNormalRect; // rectangle flottant d'avant l'agrandissement
            rec.PseudoMaximized = true;
        }
        if (WindowOps.PlaceVisible(hwnd, zone) == WindowOps.MoveResult.AccessDenied)
        {
            // Fenêtre administrateur : rien n'a bougé, ne pas la croire agrandie dans sa zone.
            if (!was) { rec.PseudoMaximized = false; rec.PseudoRestoreRect = null; }
            ReportDenied(hwnd, rec);
        }
        _badges.Invalidate();
    }

    // ───────────────────────────── Agrandir dans la zone (bouton, Mod+M) ─────────────────────────────

    /// <summary>
    /// Bouton de légende ou Mod+M : une fenêtre agrandie dans sa zone reprend sa taille libre ; toute autre
    /// (flottante ou agrandie sur l'écran entier) est agrandie dans sa zone.
    /// </summary>
    public void ToggleZoneMaximize(nint hwnd)
    {
        if (Paused || Win32.IsIconic(hwnd) || Track(hwnd) is not { } rec || MonitorOf(hwnd) is not { } ms) return;
        var (zoneMax, nativeFull) = MaximizeState(hwnd, rec);
        if (CaptionButtonLogic.OnClick(zoneMax, nativeFull) == CaptionAction.RestoreFloating)
            RestoreFloating(hwnd, rec);
        else if (!HasZones(ms)) _osd.Show(ms, L.T("Aucune zone sur cet écran"));
        else ZoneMaximize(hwnd, rec, ms, ResolveAssignment(hwnd, rec, ms));
        _badges.Invalidate();
        RefreshCaption();
    }

    /// <summary>
    /// Agrandit dans la zone par pseudo-agrandissement (état normal à la taille de la zone) : le bouton
    /// Agrandir de Windows reste « Agrandir » et donne toujours l'écran entier.
    /// </summary>
    private void ZoneMaximize(nint hwnd, WindowRecord rec, MonitorState ms, ZoneAssignment asg)
    {
        if (!rec.PseudoMaximized)
        {
            // Taille libre à rendre ensuite : rectangle normal de Windows si la fenêtre est agrandie.
            var normal = Win32.IsZoomed(hwnd) ? WindowOps.NormalRect(hwnd, Primary?.Info) : Win32.WindowRect(hwnd);
            if (normal is { } n && !n.IsEmpty) rec.LastNormalRect = n;
        }
        rec.Assignment = asg;
        rec.Zoom = null;
        rec.AcceptedRect = rec.AcceptedTarget = null;
        PseudoMaximize(hwnd, rec, ZoneUnion(ms, asg));
    }

    /// <summary>
    /// Agrandie dans sa zone (pseudo-agrandie, ou vraiment agrandie sur sa zone en mode Native) ;
    /// agrandie sur l'écran entier.
    /// </summary>
    private (bool ZoneMax, bool NativeFull) MaximizeState(nint hwnd, WindowRecord rec)
    {
        bool zoomed = Win32.IsZoomed(hwnd);
        bool realZoneMax = zoomed && rec.Assignment is { } a && Find(a.MonitorId) is { } am && HasZones(am)
            && Win32.VisibleRect(hwnd) is { } v && v.NearlyEquals(ZoneUnion(am, a), 2);
        return (rec.PseudoMaximized || realZoneMax, zoomed && !realZoneMax);
    }

    private void RestoreFloating(nint hwnd, WindowRecord rec)
    {
        rec.Assignment = null;
        if (Win32.IsZoomed(hwnd)) { Win32.ShowWindow(hwnd, Win32.SW_RESTORE); return; } // agrandie sur sa zone (mode Native)
        rec.PseudoMaximized = false;
        var back = rec.PseudoRestoreRect;
        rec.PseudoRestoreRect = null;
        // Taille libre inconnue (fenêtre ouverte déjà agrandie) : 70 % de la taille actuelle, centrée.
        if ((back is not { } k || k.IsEmpty) && Win32.WindowRect(hwnd) is { } cur)
            back = RectI.FromXYWH(cur.Left + cur.Width * 15 / 100, cur.Top + cur.Height * 15 / 100, cur.Width * 70 / 100, cur.Height * 70 / 100);
        if (back is not { } b || b.IsEmpty) return;
        if (WindowOps.SetRect(hwnd, b) == WindowOps.MoveResult.AccessDenied) { ReportDenied(hwnd, rec); return; }
        rec.LastNormalRect = b;
    }

    private void HideCaptionButtonFor(string process)
    {
        if (!Config.CaptionButtonHiddenFor.Contains(process, StringComparer.OrdinalIgnoreCase)) Config.CaptionButtonHiddenFor.Add(process);
        Log.Info($"Bouton « Agrandir dans la zone » masqué pour {process}.");
        ConfigChanged?.Invoke();
        RaiseStateChanged();
    }

    /// <summary>Test silencieux : impose la fenêtre qui reçoit le bouton (0 = fenêtre au premier plan).</summary>
    public void SetCaptionTestTarget(nint hwnd)
    {
        _captionTestTarget = hwnd != 0 && Win32.IsWindow(hwnd) ? hwnd : 0;
        Log.Info($"Bouton de légende : cible de test {(hwnd == 0 ? "retirée" : WindowOps.Describe(hwnd))}.");
        RefreshCaption();
    }

    private nint CaptionCandidate() => _captionTestTarget != 0 ? _captionTestTarget : Win32.GetForegroundWindow();

    /// <summary>Affiche, déplace ou cache le bouton de légende selon la fenêtre active.</summary>
    private void RefreshCaption()
    {
        try
        {
            var h = CaptionCandidate();
            if (Config.MaximizeMode != MaximizeMode.Button || Paused || h == 0 || h == _dragHwnd || h == _caption.Handle || !Win32.IsWindow(h)) { _caption.Hide(); return; }
            var rec = Track(h, out var facts);
            var ms = rec is null ? null : MonitorOf(h);
            if (rec is null || ms is null || Win32.VisibleRect(h) is not { } vis || Win32.WindowRect(h) is not { } wr) { _caption.Hide(); return; }
            bool zoomed = Win32.IsZoomed(h);
            var f = new CaptionFacts(
                Manageable: true,
                HasMaximizeBox: (facts.Style & WindowStyles.WS_MAXIMIZEBOX) != 0,
                Minimized: Win32.IsIconic(h),
                HotkeyZoomed: rec.Zoom is not null,
                Fullscreen: rec.InFullscreen || WindowFilter.IsBorderlessFullscreen(wr, ms.Info.Bounds, facts.Style, zoomed),
                HasZones: HasZones(ms),
                Paused: Paused,
                Dragging: _dragHwnd == h,
                HiddenForProcess: Config.CaptionButtonHiddenFor.Contains(facts.ProcessName, StringComparer.OrdinalIgnoreCase),
                VisibleWidth: vis.Width,
                Dpi: ms.Info.Dpi);
            if (!CaptionButtonLogic.ShouldShow(Config.MaximizeMode, f)) { _caption.Hide(); return; }
            var style = CaptionButtonLogic.StyleOf(facts.ClassName, facts.ProcessName);
            var dwm = style == CaptionStyle.Standard ? Win32.CaptionButtonBounds(h) : null;
            var rect = CaptionButtonLogic.Place(vis, dwm, style, ms.Info.Dpi, zoomed ? 0 : Win32.FrameBorder(h));
            var (zoneMax, nativeFull) = MaximizeState(h, rec);
            _caption.ShowFor(h, facts.ProcessName, rect, CaptionButtonLogic.OnClick(zoneMax, nativeFull));
        }
        catch (Exception ex)
        {
            Log.Error("Bouton de légende", ex);
            _caption.Hide();
        }
    }

    /// <summary>
    /// Fenêtre pseudo-agrandie glissée hors de sa zone : elle reprend sa taille flottante autour du curseur,
    /// comme une fenêtre agrandie que l'on détache.
    /// </summary>
    private void LeavePseudoMaximize(nint hwnd, WindowRecord rec)
    {
        rec.PseudoMaximized = false;
        var back = rec.PseudoRestoreRect;
        rec.PseudoRestoreRect = null;
        if (back is not { } b || Win32.WindowRect(hwnd) is not { } cur || cur.Width <= 0) return;
        var c = Monitors.Cursor();
        double ratio = Math.Clamp((c.X - cur.Left) / (double)cur.Width, 0, 1);
        int left = (int)Math.Round(c.X - ratio * b.Width);
        WindowOps.SetRect(hwnd, RectI.FromXYWH(left, cur.Top, b.Width, b.Height));
    }

    private Thickness MaxInset(nint hwnd, WindowRecord rec, MonitorState ms) =>
        rec.MaxInset is { } t && rec.MaxInsetDpi == ms.Info.Dpi ? t : WindowOps.DefaultMaxInset(hwnd, ms.Info.Dpi);

    /// <summary>Zone(s) d'une fenêtre : affectation explicite, sinon rectangle normal, sinon curseur.</summary>
    private ZoneAssignment ResolveAssignment(nint hwnd, WindowRecord rec, MonitorState ms)
    {
        if (rec.Assignment is { } a && IsValid(a, ms)) return a;
        var zones = EffectiveZones(ms);
        RectI? reference = null;
        if (rec.LastNormalRect is { } ln && ln.Intersects(ms.Info.WorkArea)) reference = ln;
        else if (WindowOps.NormalRect(hwnd, Primary?.Info) is { } nr && nr.Intersects(ms.Info.WorkArea)) reference = nr;
        int idx;
        if (reference is { } r) idx = ZoneNavigator.MajorityZone(zones, r);
        else
        {
            var c = Monitors.Cursor();
            idx = ms.Info.Bounds.Contains(c.X, c.Y) ? ZoneNavigator.ZoneAt(zones, c.X, c.Y) : 0;
        }
        return new ZoneAssignment(ms.Id, [Math.Max(0, idx)]);
    }

    private enum ApplyResult { NoOp, Applied, Refused, Skipped }

    /// <summary>Applique un rectangle fenêtre exact si nécessaire (limiteur anti-combat, refus, taille minimale, UIPI).</summary>
    private ApplyResult Apply(nint hwnd, WindowRecord rec, RectI current, RectI target, bool force = false)
    {
        if (current.NearlyEquals(target)) return ApplyResult.NoOp;
        if (rec.AcceptedTarget == target && rec.AcceptedRect is { } acc && current.NearlyEquals(acc)) return ApplyResult.NoOp;
        if (Win32.IsHungAppWindow(hwnd)) return ApplyResult.Skipped;
        var now = DateTime.UtcNow;
        if (!rec.Limiter.TryRegister(now))
        {
            if (rec.Limiter.IsBlocked(now)) Log.Warn($"L'application résiste au placement, pause de 5 s : {WindowOps.Describe(hwnd)}");
            return ApplyResult.Skipped;
        }
        var res = WindowOps.SetRect(hwnd, target, force);
        if (res == WindowOps.MoveResult.AccessDenied) { ReportDenied(hwnd, rec); return ApplyResult.Skipped; }
        Log.Debug($"Placée {target} : {WindowOps.Describe(hwnd)}");
        var after = Win32.WindowRect(hwnd);
        // Rectangle strictement inchangé : l'application a annulé le déplacement (ce n'est pas une taille minimale).
        if (after is { } same && same.NearlyEquals(current, 0)) return ApplyResult.Refused;
        if (after is { } big && (big.Width > target.Width + 2 || big.Height > target.Height + 2))
        {
            var after2 = big;
            // Taille minimale supérieure à la zone : centrer, accepter, signaler une fois.
            var centered = RectI.FromXYWH((int)(target.CenterX - after2.Width / 2.0), (int)(target.CenterY - after2.Height / 2.0), after2.Width, after2.Height);
            WindowOps.SetRect(hwnd, centered);
            rec.AcceptedTarget = target;
            rec.AcceptedRect = Win32.WindowRect(hwnd);
            Log.Info($"Fenêtre plus grande que sa zone (taille minimale) : {WindowOps.Describe(hwnd)}");
            if (MonitorOf(hwnd) is { } m) _osd.Show(m, L.T("Fenêtre trop grande pour la zone : centrée"));
        }
        return ApplyResult.Applied;
    }

    /// <summary>
    /// Plein écran sans bordure dans la zone. Chromium/Electron annulent le redimensionnement dans
    /// WM_WINDOWPOSCHANGING : en cas de refus, on réessaie sans envoyer ce message.
    /// </summary>
    private ApplyResult ApplyFullscreen(nint hwnd, WindowRecord rec, RectI current, RectI zone)
    {
        var r = Apply(hwnd, rec, current, zone);
        return r == ApplyResult.Refused ? Apply(hwnd, rec, current, zone, force: true) : r;
    }

    private void ReportDenied(nint hwnd, WindowRecord rec)
    {
        if (rec.AccessDeniedReported) return;
        rec.AccessDeniedReported = true;
        string who = WindowOps.ProcessName(hwnd);
        Log.Warn($"Accès refusé (fenêtre administrateur ?) : {WindowOps.Describe(hwnd)}");
        Notify?.Invoke(L.F("« {0} » s'exécute en administrateur : SplitScreen ne peut pas la déplacer. Utilisez « Démarrer en administrateur » dans le menu pour la gérer.", who));
    }

    // ───────────────────────────── Placement ─────────────────────────────

    /// <summary>Place une fenêtre dans des zones. <paramref name="maximize"/> null = conserver l'état agrandi actuel.</summary>
    private void Snap(nint hwnd, WindowRecord rec, MonitorState ms, IReadOnlyList<int> zones, bool? maximize = null)
    {
        if (Win32.IsHungAppWindow(hwnd)) return;
        var asg = new ZoneAssignment(ms.Id, zones.ToArray());
        var visible = ZoneUnion(ms, asg);
        rec.Assignment = HasZones(ms) ? asg : null;
        rec.AcceptedRect = rec.AcceptedTarget = null;
        rec.Zoom = null;
        bool isMax = Win32.IsZoomed(hwnd);
        bool wantMax = maximize ?? isMax;
        if (wantMax && Config.MaximizeMode == MaximizeMode.Button && HasZones(ms))
        {
            // « Agrandie » = agrandie dans la zone, par le même chemin que le bouton de légende.
            ZoneMaximize(hwnd, rec, ms, asg);
        }
        else if (wantMax)
        {
            if (isMax && MonitorOf(hwnd) == ms)
            {
                if (Win32.WindowRect(hwnd) is { } cur)
                {
                    if (HasZones(ms)) MaximizeIntoZone(hwnd, rec, ms, asg, cur);
                    else Apply(hwnd, rec, cur, ms.Info.WorkArea.Inflate(MaxInset(hwnd, rec, ms)));
                }
            }
            else
            {
                // Changement d'écran : placer à l'état normal sur la zone puis agrandir ; Evaluate fera le reste.
                if (WindowOps.PlaceVisible(hwnd, visible) == WindowOps.MoveResult.AccessDenied) { ReportDenied(hwnd, rec); return; }
                Win32.ShowWindow(hwnd, Win32.SW_MAXIMIZE);
            }
        }
        else
        {
            var res = WindowOps.PlaceVisible(hwnd, visible);
            if (res == WindowOps.MoveResult.AccessDenied) { ReportDenied(hwnd, rec); return; }
            rec.LastNormalRect = Win32.WindowRect(hwnd);
        }
        _badges.Invalidate();
    }

    /// <summary>Replace une fenêtre affectée après un changement de disposition ou d'écrans.</summary>
    private void ReapplyWindow(nint hwnd, WindowRecord rec, MonitorState ms)
    {
        if (rec.Assignment is not { } a) return;
        if (!HasZones(ms))
        {
            if (Win32.IsZoomed(hwnd)) Evaluate(hwnd); // redevient agrandie plein écran
            else rec.Assignment = null;
            return;
        }
        if (!IsValid(a, ms))
        {
            var vis = Win32.VisibleRect(hwnd) ?? ms.Info.WorkArea;
            a = new ZoneAssignment(ms.Id, [Math.Max(0, ZoneNavigator.MajorityZone(ms.Zones, vis))]);
        }
        if (Win32.IsZoomed(hwnd) || rec.InFullscreen)
        {
            rec.Assignment = a;
            if (rec.InFullscreen && Win32.WindowRect(hwnd) is { } cur) ApplyFullscreen(hwnd, rec, cur, ZoneUnion(ms, a));
            else Evaluate(hwnd);
        }
        else Snap(hwnd, rec, ms, a.Zones, maximize: false);
    }

    private void RescueOffscreenWindows()
    {
        var works = _monitors.Select(m => m.Info.WorkArea).ToList();
        foreach (var h in WindowOps.TopLevelWindowsZOrder())
        {
            if (Track(h) is null || Win32.IsIconic(h) || Win32.IsZoomed(h)) continue;
            if (Win32.VisibleRect(h) is { } vis && PlacementMath.RescueOffscreen(vis, works) is { } target)
            {
                Log.Info($"Fenêtre hors écran ramenée : {WindowOps.Describe(h)}");
                WindowOps.PlaceVisible(h, target);
            }
        }
    }

    // ───────────────────────────── Glisser (Maj) ─────────────────────────────

    private int DragVk => Config.DragModifier.ToLowerInvariant() switch
    {
        "ctrl" or "control" => Win32.VK_CONTROL,
        "alt" => Win32.VK_MENU,
        _ => Win32.VK_SHIFT,
    };

    private void BeginDrag(nint hwnd)
    {
        if (Track(hwnd) is null) return;
        _dragHwnd = hwnd;
        _dragStart = Win32.WindowRect(hwnd) ?? default;
        _dragWasMax = Win32.IsZoomed(hwnd);
        _dragIsMove = null;
        _dragMon = null;
        _dragAnchor = -1;
        _dragSel = [];
        _dragTimer.Start();
    }

    private void UpdateDrag()
    {
        if (_dragHwnd == 0) return;
        if (Win32.WindowRect(_dragHwnd) is not { } r) return;
        if (_dragIsMove is null)
        {
            if (_dragWasMax) _dragIsMove = true; // une fenêtre agrandie est restaurée au début du glisser
            else if (r.Width != _dragStart.Width || r.Height != _dragStart.Height) _dragIsMove = false;
            else if (r != _dragStart) _dragIsMove = true;
        }
        if (_dragIsMove != true || !Win32.IsKeyDown(DragVk))
        {
            if (_dragSel.Count > 0 || _overlay.Visible) { _dragSel = []; _overlay.Hide(); }
            return;
        }
        var c = Monitors.Cursor();
        var ms = MonitorAtCursor();
        var shown = _monitors.Where(HasZones).ToList();
        if (ms is null || !HasZones(ms))
        {
            _dragSel = [];
            _dragMon = ms;
            _overlay.Show(shown, null, [], null);
            return;
        }
        int z = ZoneNavigator.ZoneAt(ms.Zones, c.X, c.Y);
        if (Win32.IsKeyDown(Win32.VK_CONTROL) && DragVk != Win32.VK_CONTROL)
        {
            if (_dragAnchor < 0 || _dragMon != ms) _dragAnchor = z;
            _dragSel = ZoneNavigator.SpanZones(ms.Zones, _dragAnchor, z);
        }
        else
        {
            _dragAnchor = -1;
            _dragSel = [z];
        }
        _dragMon = ms;
        _overlay.Show(shown, ms.Id, _dragSel, null);
    }

    private void EndDrag(bool commit)
    {
        _dragTimer.Stop();
        var hwnd = _dragHwnd;
        _dragHwnd = 0;
        bool snap = commit && _dragIsMove == true && _dragSel.Count > 0 && _dragMon is not null && Win32.IsKeyDown(DragVk);
        _overlay.Hide();
        if (hwnd == 0 || !commit || _store.TryGet(hwnd) is not { } rec) return;
        if (snap)
        {
            // Déposée dans une zone : fenêtre normale à la taille de la zone, plus « agrandie dans la zone ».
            rec.PseudoMaximized = false;
            rec.PseudoRestoreRect = null;
            Snap(hwnd, rec, _dragMon!, _dragSel, maximize: false);
        }
        else if (_dragIsMove is not null)
        {
            // Déplacée ou redimensionnée librement : la fenêtre devient flottante.
            rec.Assignment = null;
            if (rec.PseudoMaximized && _dragIsMove == true) LeavePseudoMaximize(hwnd, rec);
            rec.PseudoMaximized = false;
            rec.PseudoRestoreRect = null;
            if (!Win32.IsZoomed(hwnd)) rec.LastNormalRect = Win32.WindowRect(hwnd);
            _badges.Invalidate();
        }
    }

    // ───────────────────────────── Raccourcis ─────────────────────────────

    private DateTime _swapUntil;
    private readonly FormsTimer _swapTimer = new() { Interval = 2500 };
    private bool _swapTimerHooked;

    public void OnHotkey(HotkeyAction action)
    {
        if (Paused) return;
        Safe(() =>
        {
            Log.Debug($"Raccourci {action}");
            switch (action)
            {
                case HotkeyAction.ZoomWindow: Zoom(); break;
                case HotkeyAction.ToggleZones: ToggleZones(); break;
                case HotkeyAction.MoveLeft: Directional(Direction.Left); break;
                case HotkeyAction.MoveUp: Directional(Direction.Up); break;
                case HotkeyAction.MoveRight: Directional(Direction.Right); break;
                case HotkeyAction.MoveDown: Directional(Direction.Down); break;
                case >= HotkeyAction.SendToZone1 and <= HotkeyAction.SendToZone9: SendToZone(action - HotkeyAction.SendToZone1); break;
                case HotkeyAction.SwapStart: BeginSwap(); break;
                case HotkeyAction.NextLayout: CycleLayout(+1); break;
                case HotkeyAction.PreviousLayout: CycleLayout(-1); break;
                case HotkeyAction.CycleStack: CycleStack(); break;
                case HotkeyAction.ShowZones: ShowZones(); break;
                case HotkeyAction.MaximizeInZone: if (Foreground() is var (fh, _, _)) ToggleZoneMaximize(fh); break;
            }
        });
    }

    /// <summary>Flèche seule pendant le mode échange (enregistrée temporairement).</summary>
    public void OnSwapArrow(Direction? dir)
    {
        Safe(() =>
        {
            bool active = DateTime.UtcNow < _swapUntil;
            EndSwap();
            if (active && dir is { } d) Swap(d);
        });
    }

    private (nint Hwnd, WindowRecord Rec, MonitorState Mon)? Foreground()
    {
        var h = Win32.GetForegroundWindow();
        if (h == 0 || Track(h) is not { } rec || MonitorOf(h) is not { } ms) return null;
        return (h, rec, ms);
    }

    /// <summary>Rectangle de référence d'une fenêtre : ses zones, sinon sa zone majoritaire, sinon sa partie visible.</summary>
    private (MonitorState Mon, IReadOnlyList<int> Zones, RectI Rect) CurrentZone(nint hwnd, WindowRecord rec, MonitorState ms)
    {
        if (rec.Assignment is { } a && Find(a.MonitorId) is { } am && IsValid(a, am) && HasZones(am))
            return (am, a.Zones, ZoneUnion(am, a));
        var vis = Win32.VisibleRect(hwnd) ?? ms.Info.WorkArea;
        var zones = EffectiveZones(ms);
        int i = Math.Max(0, ZoneNavigator.MajorityZone(zones, vis));
        if (HasZones(ms)) return (ms, [i], zones[i]);
        var clipped = vis.Intersect(ms.Info.WorkArea);
        return (ms, [i], clipped.IsEmpty ? ms.Info.WorkArea : clipped);
    }

    private void Directional(Direction dir)
    {
        if (DateTime.UtcNow < _swapUntil) { OnSwapArrow(dir); return; }
        if (Foreground() is not var (h, rec, ms)) return;
        var cur = CurrentZone(h, rec, ms);
        if (ZoneNavigator.Neighbor(AllZoneRefs(), cur.Rect, dir) is not { } n || Find(n.MonitorId) is not { } target) return;
        Snap(h, rec, target, [n.Index]);
    }

    private void SendToZone(int index)
    {
        if (Foreground() is not var (h, rec, ms)) return;
        var zones = EffectiveZones(ms);
        if (index >= zones.Count) { _osd.Show(ms, L.F("Pas de zone {0} sur cet écran", index + 1)); return; }
        Snap(h, rec, ms, [index]);
    }

    private void Zoom()
    {
        if (Foreground() is not var (h, rec, ms)) return;
        if (rec.Zoom is { } z)
        {
            rec.Zoom = null;
            switch (z.Kind)
            {
                case PlacementKind.Maximized:
                    rec.Assignment = z.Assignment ?? rec.Assignment;
                    if (Win32.IsZoomed(h)) Evaluate(h);
                    break;
                case PlacementKind.Fullscreen:
                    rec.Assignment = z.Assignment ?? rec.Assignment;
                    Evaluate(h);
                    break;
                default:
                    if (Win32.IsZoomed(h)) Win32.ShowWindow(h, Win32.SW_RESTORE);
                    WindowOps.SetRect(h, z.WindowRect);
                    rec.Assignment = z.Assignment;
                    rec.LastNormalRect = z.WindowRect;
                    break;
            }
            _osd.Show(ms, L.T("Retour dans la zone"));
            return;
        }
        if (Win32.WindowRect(h) is not { } wr) return;
        var kind = Win32.IsZoomed(h) ? PlacementKind.Maximized : rec.InFullscreen ? PlacementKind.Fullscreen : PlacementKind.Normal;
        rec.Zoom = new ZoomRecord(kind, wr, rec.Assignment);
        switch (kind)
        {
            case PlacementKind.Maximized:
                WindowOps.SetRect(h, ms.Info.WorkArea.Inflate(MaxInset(h, rec, ms)));
                break;
            case PlacementKind.Fullscreen:
                rec.InFullscreen = false;
                WindowOps.SetRect(h, ms.Info.Bounds);
                break;
            default:
                Win32.ShowWindow(h, Win32.SW_MAXIMIZE);
                break;
        }
        _osd.Show(ms, L.T("Écran entier — même raccourci pour revenir"));
    }

    public void ToggleZones() => ToggleZones(ActiveMonitor());

    public void ToggleZones(MonitorState? ms)
    {
        if (ms is null) return;
        if (ms.Layout.IsFull) { _osd.Show(ms, L.T("Aucune zone sur cet écran")); return; }
        if (!_store.IsSuspended(ms.Id))
        {
            var saved = new Dictionary<nint, ZoneAssignment>();
            foreach (var (h, rec) in _store.All.ToList())
            {
                if (!Win32.IsWindow(h) || rec.Zoom is not null || rec.Assignment is not { } a || a.MonitorId != ms.Id) continue;
                if (MonitorOf(h) != ms) continue;
                if (Win32.IsZoomed(h) || rec.InFullscreen || rec.PseudoMaximized) saved[h] = a;
            }
            _store.Suspend(ms.Id, saved);
            foreach (var h in saved.Keys)
            {
                var rec = _store.Get(h);
                if (rec.PseudoMaximized && !Win32.IsZoomed(h)) Win32.ShowWindow(h, Win32.SW_MAXIMIZE); // vrai agrandissement plein écran
                else if (Win32.IsZoomed(h)) WindowOps.SetRect(h, ms.Info.WorkArea.Inflate(MaxInset(h, rec, ms)));
                else { rec.InFullscreen = false; WindowOps.SetRect(h, ms.Info.Bounds); }
            }
            Log.Info($"Zones suspendues sur {ms.Label} ({saved.Count} fenêtre(s) agrandie(s)).");
            _osd.Show(ms, L.T("Écran entier — zones suspendues"));
        }
        else
        {
            var back = _store.Resume(ms.Id);
            foreach (var (h, a) in back)
            {
                if (!Win32.IsWindow(h)) continue;
                var r = _store.Get(h);
                r.Assignment = a;
                if (r.PseudoMaximized && Win32.IsZoomed(h) && Find(a.MonitorId) is { } pm) PseudoMaximize(h, r, ZoneUnion(pm, a));
                else Evaluate(h);
            }
            Log.Info($"Zones rétablies sur {ms.Label} ({back.Count} fenêtre(s)).");
            _osd.Show(ms, L.F("Zones rétablies — {0}", ms.Layout.Name));
        }
        _badges.Invalidate();
        RaiseStateChanged();
    }

    private void BeginSwap()
    {
        if (Foreground() is not var (_, _, ms)) return;
        _swapUntil = DateTime.UtcNow.AddMilliseconds(_swapTimer.Interval);
        if (!_swapTimerHooked) { _swapTimer.Tick += (_, _) => EndSwap(); _swapTimerHooked = true; }
        _swapTimer.Stop();
        _swapTimer.Start();
        SwapModeChanged?.Invoke(true);
        _osd.Show(ms, L.T("Échanger avec… (flèche)"));
    }

    private void EndSwap()
    {
        _swapTimer.Stop();
        if (_swapUntil == default) return;
        _swapUntil = default;
        SwapModeChanged?.Invoke(false);
    }

    private void Swap(Direction dir)
    {
        if (Foreground() is not var (h, rec, ms)) return;
        var cur = CurrentZone(h, rec, ms);
        if (ZoneNavigator.Neighbor(AllZoneRefs(), cur.Rect, dir) is not { } n || Find(n.MonitorId) is not { } target) return;
        nint other = 0;
        foreach (var w in WindowOps.TopLevelWindowsZOrder())
        {
            if (w == h || Track(w) is not { } r || Win32.IsIconic(w) || MonitorOf(w) != target) continue;
            if (r.Assignment is { } a ? a.MonitorId == target.Id && a.Zones.Contains(n.Index)
                : HasZones(target) && Win32.VisibleRect(w) is { } v && ZoneNavigator.MajorityZone(target.Zones, v) == n.Index)
            { other = w; break; }
        }
        Snap(h, rec, target, [n.Index]);
        if (other != 0) Snap(other, _store.Get(other), cur.Mon, cur.Zones);
        _osd.Show(target, other != 0 ? L.T("Fenêtres échangées") : L.T("Déplacée (zone vide)"));
    }

    private void CycleStack()
    {
        if (Foreground() is not var (h, rec, ms)) return;
        if (rec.Assignment is not { } a) { _osd.Show(ms, L.T("Fenêtre hors zone")); return; }
        var list = _store.WindowsInZone(a.MonitorId, a.Zones[0])
            .Where(w => Win32.IsWindow(w) && Win32.IsWindowVisible(w) && !Win32.IsIconic(w) && !Win32.IsCloaked(w))
            .ToList();
        if (list.Count < 2) { _osd.Show(ms, L.T("Une seule fenêtre dans cette zone")); return; }
        var next = list[^1]; // la moins récemment activée : rotation complète de la pile
        Win32.Activate(next);
        _osd.Show(ms, L.F("Pile : {0} fenêtres", list.Count));
    }

    private void ShowZones()
    {
        var shown = _monitors.Where(HasZones).ToList();
        if (shown.Count == 0) { if (ActiveMonitor() is { } m) _osd.Show(m, L.T("Aucune zone active")); return; }
        _overlay.Flash(shown, 1500);
    }

    // ───────────────────────────── Dispositions ─────────────────────────────

    private void CycleLayout(int delta)
    {
        if (ActiveMonitor() is not { } ms) return;
        var all = Config.AllLayouts();
        int i = all.ToList().FindIndex(l => l.Id == ms.Layout.Id);
        var next = all[((i < 0 ? 0 : i) + delta + all.Count) % all.Count];
        SetLayout(ms, next.Id);
    }

    /// <summary>Change la disposition d'un moniteur, enregistre et replace les fenêtres affectées.</summary>
    public void SetLayout(MonitorState ms, string layoutId)
    {
        Config.SetLayout(_setKey, ms.Id, layoutId);
        ConfigChanged?.Invoke();
        _store.Resume(ms.Id); // un changement de disposition met fin à la suspension
        ApplyConfigChange();
        var fresh = Find(ms.Id);
        if (fresh is null) return;
        if (HasZones(fresh)) _overlay.Flash([fresh], 900, fresh.Layout.Name);
        else _osd.Show(fresh, fresh.Layout.Name);
        Log.Info($"Disposition « {fresh.Layout.Name} » sur {fresh.Label}.");
    }

    /// <summary>Après un changement de configuration (marges, dispositions) : recalcule et replace.</summary>
    public void ApplyConfigChange()
    {
        RefreshMonitors();
        foreach (var (h, rec) in _store.All.ToList())
            if (rec.Assignment is { } a && Find(a.MonitorId) is { } m && Win32.IsWindow(h) && !Win32.IsIconic(h) && rec.Zoom is null)
                ReapplyWindow(h, rec, m);
        _badges.Invalidate();
        RaiseStateChanged();
    }

    public void FlashMonitor(MonitorState ms)
    {
        if (HasZones(ms)) _overlay.Flash([ms], 1200, ms.Layout.Name);
        else _osd.Show(ms, ms.Layout.Name);
    }

    // ───────────────────────────── Règles (V2) ─────────────────────────────

    private void OnShown(nint hwnd)
    {
        if (Track(hwnd) is not { } rec) return;
        Evaluate(hwnd);
        if (rec.RuleApplied || Config.Rules.Count == 0) return;
        rec.RuleApplied = true;
        Delay(300, () =>
        {
            if (!Win32.IsWindow(hwnd) || Track(hwnd, out var f) is not { } r) return;
            var rule = RuleMatcher.Match(Config.Rules, f.ProcessName, f.ClassName, f.Title);
            if (rule is null || rule.Action != RuleAction.Zone) return;
            var ms = _monitors.FirstOrDefault(m => m.Info.Number == rule.Monitor) ?? Primary;
            if (ms is null) return;
            var count = EffectiveZones(ms).Count;
            var zones = rule.Zones.Select(z => z - 1).Where(z => z >= 0 && z < count).ToList();
            if (zones.Count == 0) zones.Add(0);
            Log.Info($"Règle appliquée ({rule.Process} → écran {ms.Info.Number}, zones {string.Join(",", zones.Select(z => z + 1))}) : {WindowOps.Describe(hwnd)}");
            Snap(hwnd, r, ms, zones, maximize: rule.Maximize ? true : null);
        });
    }

    private static void Delay(int ms, Action action)
    {
        var t = new FormsTimer { Interval = ms };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); Safe(action); };
        t.Start();
    }

    // ───────────────────────────── Instantanés (V2) ─────────────────────────────

    private IEnumerable<nint> ManagedWindows(bool includeMinimized) =>
        WindowOps.TopLevelWindowsZOrder().Where(h => Track(h) is not null && (includeMinimized || !Win32.IsIconic(h)));

    public Snapshot CaptureSnapshot(string name)
    {
        var snap = new Snapshot { Name = name };
        foreach (var h in ManagedWindows(includeMinimized: false).Reverse())
        {
            var f = WindowOps.Facts(h);
            var rec = _store.Get(h);
            var ms = MonitorOf(h);
            if (ms is null) continue;
            bool max = Win32.IsZoomed(h) || rec.PseudoMaximized;
            // Agrandie sur l'écran entier (modes Button et Off) : mémorisée sans zone.
            bool full = Win32.IsZoomed(h) && !rec.PseudoMaximized && Config.MaximizeMode != MaximizeMode.Native;
            var zones = !full && rec.Assignment is { } a && a.MonitorId == ms.Id && HasZones(ms) && IsValid(a, ms) ? a.Zones.ToList() : new List<int>();
            snap.Entries.Add(new SnapshotEntry
            {
                Process = f.ProcessName, ClassName = f.ClassName, Title = f.Title, MonitorId = ms.Id,
                Zones = zones, Maximized = max,
                Rect = zones.Count == 0 && !max ? Win32.VisibleRect(h) : null,
            });
        }
        return snap;
    }

    public int RestoreSnapshot(Snapshot snap)
    {
        var live = ManagedWindows(includeMinimized: true)
            .Select(h => { var f = WindowOps.Facts(h); return new LiveWindow(h, f.ProcessName, f.ClassName, f.Title); })
            .ToList();
        int n = 0;
        foreach (var (e, w) in SnapshotMatcher.Match(snap.Entries, live))
        {
            var ms = Find(e.MonitorId) ?? Primary;
            if (ms is null) continue;
            var rec = _store.Get(w.Handle);
            if (Win32.IsIconic(w.Handle)) Win32.ShowWindow(w.Handle, Win32.SW_SHOWNOACTIVATE);
            if (e.Zones.Count > 0 && HasZones(ms) && e.Zones.All(z => z >= 0 && z < ms.Zones.Count))
                Snap(w.Handle, rec, ms, e.Zones, maximize: e.Maximized);
            else if (e.Maximized && Config.MaximizeMode != MaximizeMode.Native)
            {
                // Agrandie sans zone : écran entier sur son écran.
                rec.Assignment = null;
                rec.PseudoMaximized = false;
                rec.PseudoRestoreRect = null;
                if (!Win32.IsZoomed(w.Handle) || MonitorOf(w.Handle) != ms)
                {
                    WindowOps.PlaceVisible(w.Handle, ms.Info.WorkArea);
                    Win32.ShowWindow(w.Handle, Win32.SW_MAXIMIZE);
                }
            }
            else if (e.Maximized)
                Snap(w.Handle, rec, ms, [Math.Max(0, ZoneNavigator.MajorityZone(EffectiveZones(ms), Win32.VisibleRect(w.Handle) ?? ms.Info.WorkArea))], maximize: true);
            else if (e.Rect is { } r)
            {
                rec.Assignment = null;
                WindowOps.PlaceVisible(w.Handle, r);
            }
            n++;
        }
        if (ActiveMonitor() is { } am) _osd.Show(am, L.F("Espace « {0} » : {1} fenêtre(s) replacée(s)", snap.Name, n));
        Log.Info($"Instantané « {snap.Name} » restauré : {n}/{snap.Entries.Count}.");
        return n;
    }

    // ───────────────────────────── Piles (V2) ─────────────────────────────

    /// <summary>Nombre de fenêtres visibles par zone (pour les pastilles).</summary>
    internal IEnumerable<(MonitorState Mon, int Zone, int Count)> StackCounts()
    {
        foreach (var ms in _monitors.Where(HasZones))
            for (int z = 0; z < ms.Zones.Count; z++)
            {
                var list = _store.WindowsInZone(ms.Id, z)
                    .Where(w => Win32.IsWindow(w) && Win32.IsWindowVisible(w) && !Win32.IsIconic(w) && !Win32.IsCloaked(w))
                    .ToList();
                if (list.Any(w => _store.TryGet(w)?.InFullscreen == true)) continue;
                yield return (ms, z, list.Count);
            }
    }

    public void ShowMessage(string text)
    {
        if (ActiveMonitor() is { } m) _osd.Show(m, text);
    }
}
