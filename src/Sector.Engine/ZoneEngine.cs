using Sector.Core;

namespace Sector.Engine;

/// <summary>Moniteur + disposition active + zones en pixels.</summary>
internal sealed record MonitorState(MonitorInfo Info, LayoutDefinition Layout, IReadOnlyList<RectI> Zones)
{
    public string Id => Info.Id;
    public string Label => Info.IsPrimary
        ? L.F("Écran {0} — {1}×{2} (principal)", Info.Number, Info.Bounds.Width, Info.Bounds.Height)
        : L.F("Écran {0} — {1}×{2}", Info.Number, Info.Bounds.Width, Info.Bounds.Height);
}

/// <summary>
/// Orchestrateur : reçoit les événements fenêtres et les raccourcis, décide (via Core) et applique (via
/// <see cref="IPlatform"/>). Tout s'exécute sur un seul thread.
/// </summary>
internal sealed class ZoneEngine : IDisposable
{
    private readonly IPlatform _platform;
    private readonly WindowStateStore _store = new();
    /// <summary>Fenêtres rendues jointives (coins droits, sans bordure) : marge 0 et placées dans une zone.</summary>
    private readonly HashSet<nint> _seamless = new();
    /// <summary>Fenêtre imposée au bouton de légende et aux raccourcis par un test silencieux (0 = fenêtre au premier plan).</summary>
    private nint _captionTestTarget;
    private readonly IEngineTimer _dragTimer, _displayDebounce, _stackDebounce, _swapTimer;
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
    /// <summary>Un espace de travail vient d'être restauré (son nom).</summary>
    public event Action<string>? SnapshotRestored;

    public void RaiseStateChanged()
    {
        RefreshCaption();
        StateChanged?.Invoke();
    }

    /// <summary>Le mode échange (Mod+S) commence ou finit : activer/désactiver les flèches seules.</summary>
    public event Action<bool>? SwapModeChanged;

    public ZoneEngine(AppConfig config, IPlatform platform)
    {
        Config = config;
        _platform = platform;
        _dragTimer = platform.CreateTimer(30, () => Safe(UpdateDrag));
        _displayDebounce = platform.CreateTimer(800, () => { _displayDebounce!.Stop(); Safe(OnDisplayChangedNow); });
        _stackDebounce = platform.CreateTimer(250, () => { _stackDebounce!.Stop(); Safe(RefreshStacks); });
        _swapTimer = platform.CreateTimer(SwapWindowMs, EndSwap);
        _captionTimer = platform.CreateTimer(CaptionSettleMs, () => Safe(SettleCaption));
        _captionWatch = platform.CreateTimer(100, () => Safe(() => { if (TargetWindow() != _platform.CaptionTarget) RefreshCaption(); }));
        platform.WindowChanged += OnWindowEvent;
        platform.DisplayChanged += OnDisplayChanged;
        platform.CaptionClicked += OnCaptionClicked;
        platform.CaptionHideRequested += OnCaptionHideRequested;
        platform.ConditionsChanged += OnConditionsChanged;
        RefreshMonitors();
    }

    private void OnCaptionClicked(nint hwnd) => Safe(() => ToggleZoneMaximize(hwnd));
    private void OnCaptionHideRequested(string process) => Safe(() => HideCaptionButtonFor(process));
    private void OnConditionsChanged() => Safe(() =>
    {
        if (_platform.CaptionTarget != 0 || _captionPending) RefreshCaption(stale: true); // thème : relire la barre de titre
    });

    private bool Has(PlatformFeatures feature) => _platform.Features.HasFlag(feature);

    /// <summary>Effet du bouton Agrandir ; « Native » devient « Button » là où une fenêtre agrandie ne peut pas être ramenée à sa zone.</summary>
    private MaximizeMode Mode =>
        Config.MaximizeMode == MaximizeMode.Native && !Has(PlatformFeatures.NativeMaximizeInZone) ? MaximizeMode.Button : Config.MaximizeMode;

    public void Start()
    {
        _platform.Start();
        Log.Info($"Moteur démarré : {_monitors.Count} écran(s), configuration « {_setKey} ».");
    }

    /// <summary>
    /// Arrêt propre : les fenêtres agrandies (ou en plein écran) dans une zone retrouvent tout l'écran,
    /// sinon elles resteraient « agrandies » à la taille de la zone une fois Sector fermé.
    /// </summary>
    public void ReleaseWindows()
    {
        foreach (var (h, rec) in _store.All.ToList())
        {
            if (!_platform.Exists(h) || _platform.IsMinimized(h) || rec.Assignment is null || MonitorOf(h) is not { } ms) continue;
            if (_platform.IsMaximized(h)) _platform.SetRect(h, ms.Info.WorkArea.Inflate(MaxInset(h, rec, ms)));
            else if (rec.InFullscreen) _platform.SetRect(h, ms.Info.Bounds);
        }
        foreach (var h in _seamless) if (_platform.Exists(h)) _platform.SetSeamless(h, false);
        _seamless.Clear();
    }

    /// <summary>
    /// Marge 0 : une fenêtre dans une zone perd ses coins arrondis et sa bordure, sinon deux fenêtres voisines
    /// laissent voir un trait et le fond aux coins. Rétabli dès qu'elle quitte sa zone ou que la marge change.
    /// </summary>
    // ponytail: rétablit l'apparence par défaut, pas un réglage propre à l'application (rare, illisible via DWM).
    private void SyncSeamless(nint hwnd)
    {
        bool want = Has(PlatformFeatures.Seamless) && Config.Gap == 0 && _store.TryGet(hwnd)?.Assignment is not null;
        if (want == _seamless.Contains(hwnd)) return;
        _platform.SetSeamless(hwnd, want);
        if (want) _seamless.Add(hwnd); else _seamless.Remove(hwnd);
    }

    public void Dispose()
    {
        _platform.WindowChanged -= OnWindowEvent;
        _platform.DisplayChanged -= OnDisplayChanged;
        _platform.CaptionClicked -= OnCaptionClicked;
        _platform.CaptionHideRequested -= OnCaptionHideRequested;
        _platform.ConditionsChanged -= OnConditionsChanged;
        _dragTimer.Dispose();
        _displayDebounce.Dispose();
        _stackDebounce.Dispose();
        _swapTimer.Dispose();
        _captionTimer.Dispose();
        _captionWatch.Dispose();
    }

    // ───────────────────────────── Moniteurs ─────────────────────────────

    public void RefreshMonitors()
    {
        var infos = _platform.Monitors();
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

    public void OnDisplayChanged() { _displayChanging = true; _displayDebounce.Stop(); _displayDebounce.Start(); }

    /// <summary>Écrans en cours de changement : le système déplace des fenêtres de lui-même.</summary>
    private bool _displayChanging;

    /// <summary>
    /// Fenêtre chassée de sa zone par un changement d'écrans, et non par l'utilisateur : son affectation resservira au
    /// rebranchement. Sous Windows, le système remet lui-même les fenêtres en place.
    /// </summary>
    private bool IsDisplaced(ZoneAssignment a) => _platform.SettleDelayMs > 0 && (_displayChanging || Find(a.MonitorId) is null);

    private void OnDisplayChangedNow()
    {
        _displayChanging = false;
        RefreshMonitors();
        Log.Info($"Changement d'écrans : {_monitors.Count} écran(s), configuration « {_setKey} ».");
        _store.Prune(_platform.Exists);
        if (Config.ResnapOnDisplayChange)
            foreach (var (h, rec) in _store.All.ToList())
                if (rec.Assignment is { } a && Find(a.MonitorId) is { } ms && !_platform.IsMinimized(h) && rec.Zoom is null)
                    ReapplyWindow(h, rec, ms);
        RescueOffscreenWindows();
        InvalidateStacks();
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

    private MonitorState? MonitorOf(nint hwnd) => ByHandle(_platform.MonitorFromWindow(hwnd));

    private MonitorState? MonitorAtCursor() => ByHandle(_platform.MonitorFromCursor());

    /// <summary>Moniteur visé par une action : celui de la fenêtre active gérable, sinon celui du curseur.</summary>
    private MonitorState? ActiveMonitor()
    {
        var fg = TargetWindow();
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

    private void OnWindowEvent(WindowEvent ev, nint hwnd)
    {
        try
        {
            if (ev == WindowEvent.Destroyed)
            {
                if (_store.TryGet(hwnd) is not null) { _store.Remove(hwnd); InvalidateStacks(); }
                _seamless.Remove(hwnd);
                _settling.Remove(hwnd);
                if (hwnd == _dragHwnd) EndDrag(commit: false);
                if (hwnd == _platform.CaptionTarget || hwnd == _captionTestTarget) { if (hwnd == _captionTestTarget) _captionTestTarget = 0; RefreshCaption(); }
                return;
            }
            if (Paused) return;
            try { Dispatch(ev, hwnd); }
            finally
            {
                SyncSeamless(hwnd);
                // Le bouton de légende suit la fenêtre active (activation, déplacement, glisser, agrandissement). Windows peut
                // annoncer une activation avant de l'avoir faite : l'ancienne fenêtre paraît alors encore active.
                if (ev == WindowEvent.Activated || hwnd == _platform.CaptionTarget || hwnd == TargetWindow())
                    RefreshCaption(stale: ev == WindowEvent.Concealed || (ev == WindowEvent.Activated && hwnd != _platform.Foreground()));
            }
        }
        catch (Exception ex)
        {
            // Une fenêtre peut disparaître pendant le traitement : ne jamais planter.
            Log.Error($"Événement {ev} sur 0x{hwnd:X}", ex);
        }
    }

    private void Dispatch(WindowEvent ev, nint hwnd)
    {
        switch (ev)
        {
            case WindowEvent.Activated:
                if (Track(hwnd) is not null) { _store.MarkActivated(hwnd); InvalidateStacks(); }
                break;
            case WindowEvent.Shown:
                OnShown(hwnd);
                break;
            case WindowEvent.MoveResizeStarted:
                BeginDrag(hwnd);
                break;
            case WindowEvent.MoveResizeEnded:
                if (hwnd == _dragHwnd) EndDrag(commit: true);
                break;
            case WindowEvent.Unminimized:
                Evaluate(hwnd);
                break;
            case WindowEvent.GeometryChanged:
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
        facts = _platform.Facts(hwnd);
        if (!WindowFilter.IsManageable(facts, Config.IgnoredProcesses)) return null;
        var rec = _store.TryGet(hwnd);
        if (rec is null)
        {
            rec = _store.Get(hwnd);
            var rule = RuleMatcher.Match(Config.Rules, facts.ProcessName, facts.ClassName, facts.Title);
            if (rule?.Action == RuleAction.Ignore)
            {
                rec.Ignored = true;
                Log.Info($"Ignorée par règle : {Describe(hwnd)}");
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
        if (IsSettling(hwnd)) return;
        var rec = Track(hwnd, out var facts);
        if (rec is null || _platform.IsMinimized(hwnd)) return;
        if (_platform.WindowRect(hwnd) is not { } rect) return;
        var ms = MonitorOf(hwnd);
        if (ms is null) return;

        if (_platform.IsMaximized(hwnd))
        {
            rec.InFullscreen = false;
            if (PlacementMath.MeasureMaxInset(rect, ms.Info.WorkArea) is { } inset)
            {
                rec.MaxInset = inset;
                rec.MaxInsetDpi = ms.Info.Dpi;
            }
            if (rec.Zoom is not null) return;
            if (Mode != MaximizeMode.Native || !HasZones(ms))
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

        bool fullscreen = WindowFilter.IsBorderlessFullscreen(rect, ms.Info.Bounds, facts.HasCaption, false);
        if (fullscreen && rec.Zoom is null && Config.FullscreenInZone && Has(PlatformFeatures.FullscreenInZone) && HasZones(ms) && !_platform.ExclusiveFullscreenRunning())
        {
            var asg = ResolveAssignment(hwnd, rec, ms);
            rec.Assignment = asg;
            rec.InFullscreen = true;
            ApplyFullscreen(hwnd, rec, rect, ZoneUnion(ms, asg), result => OnFullscreenApplied(hwnd, rec, ms, facts.ProcessName, result));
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
            if (rec.Assignment is { } a && !rec.PseudoMaximized && HasZones(ms) && !IsDisplaced(a) && _platform.VisibleRect(hwnd) is { } vis
                && (a.MonitorId != ms.Id || !a.Zones.Contains(ZoneNavigator.MajorityZone(ms.Zones, vis))))
            {
                rec.Assignment = null;
                InvalidateStacks();
            }
        }
    }

    private void OnFullscreenApplied(nint hwnd, WindowRecord rec, MonitorState ms, string process, ApplyResult result)
    {
        if (result == ApplyResult.Applied) rec.FullscreenRefusals = 0;
        if (result != ApplyResult.Refused) return;
        rec.InFullscreen = false;
        // Refus passager fréquent pendant la transition vers le plein écran (Chrome, Edge) : réessayer.
        if (++rec.FullscreenRefusals < 3) { Delay(300, () => { if (_platform.Exists(hwnd)) Evaluate(hwnd); }); return; }
        if (rec.FullscreenRefusalReported) return;
        // Refus même sans WM_WINDOWPOSCHANGING : l'application se redimensionne elle-même.
        rec.FullscreenRefusalReported = true;
        Log.Info($"Plein écran non limitable à la zone (l'application impose l'écran entier) : {Describe(hwnd)}");
        _platform.ShowMessage(ms, L.F("{0} impose l'écran entier en plein écran", process));
    }

    /// <summary>
    /// Place une fenêtre agrandie sur sa zone. Si l'application refuse tout redimensionnement à l'état agrandi
    /// (Chromium, Electron), bascule en pseudo-agrandissement : état normal à la taille exacte de la zone.
    /// </summary>
    private void MaximizeIntoZone(nint hwnd, WindowRecord rec, MonitorState ms, ZoneAssignment asg, RectI current)
    {
        var zone = ZoneUnion(ms, asg);
        if (!Has(PlatformFeatures.MoveMaximized))
        {
            // Limiteur : un gestionnaire de fenêtres qui refuserait de restaurer la fenêtre ferait boucler les réévaluations.
            if (rec.Limiter.TryRegister(DateTime.UtcNow)) PseudoMaximize(hwnd, rec, zone);
            return;
        }
        if (rec.RefusesMaximizedMove) { PseudoMaximize(hwnd, rec, zone); return; }
        Apply(hwnd, rec, current, zone.Inflate(MaxInset(hwnd, rec, ms)), result =>
        {
            if (result == ApplyResult.Applied) rec.RefusalCount = 0;
            if (result != ApplyResult.Refused) return;
            // Chromium/Electron refusent toujours ; ailleurs, un refus isolé (fenêtre en cours d'ouverture) est revérifié.
            bool knownRefuser = _platform.Facts(hwnd).ClassName.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal);
            if (!knownRefuser && ++rec.RefusalCount < 2)
            {
                Delay(250, () => { if (_platform.Exists(hwnd)) Evaluate(hwnd); });
                return;
            }
            rec.RefusesMaximizedMove = true;
            Log.Info($"Refuse d'être redimensionnée une fois agrandie, pseudo-agrandissement : {Describe(hwnd)}");
            PseudoMaximize(hwnd, rec, zone);
        });
    }

    private void PseudoMaximize(nint hwnd, WindowRecord rec, RectI zone)
    {
        bool was = rec.PseudoMaximized;
        if (!was)
        {
            rec.PseudoRestoreRect = rec.LastNormalRect; // rectangle flottant d'avant l'agrandissement
            rec.PseudoMaximized = true;
        }
        if (Place(hwnd, zone) == MoveResult.AccessDenied)
        {
            // Fenêtre administrateur : rien n'a bougé, ne pas la croire agrandie dans sa zone.
            if (!was) { rec.PseudoMaximized = false; rec.PseudoRestoreRect = null; }
            ReportDenied(hwnd, rec);
        }
        InvalidateStacks();
    }

    // ───────────────────────────── Agrandir dans la zone (bouton, Mod+M) ─────────────────────────────

    /// <summary>
    /// Bouton de légende ou Mod+M : une fenêtre agrandie dans sa zone reprend sa taille libre ; toute autre
    /// (flottante ou agrandie sur l'écran entier) est agrandie dans sa zone.
    /// </summary>
    public void ToggleZoneMaximize(nint hwnd)
    {
        if (Paused || _platform.IsMinimized(hwnd) || Track(hwnd) is not { } rec || MonitorOf(hwnd) is not { } ms) return;
        var (zoneMax, nativeFull) = MaximizeState(hwnd, rec);
        if (CaptionButtonLogic.OnClick(zoneMax, nativeFull) == CaptionAction.RestoreFloating)
            RestoreFloating(hwnd, rec);
        else if (!HasZones(ms)) _platform.ShowMessage(ms, L.T("Aucune zone sur cet écran"));
        else ZoneMaximize(hwnd, rec, ms, ResolveAssignment(hwnd, rec, ms));
        InvalidateStacks();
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
            var normal = _platform.IsMaximized(hwnd) ? _platform.NormalRect(hwnd, Primary?.Info) : _platform.WindowRect(hwnd);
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
        bool zoomed = _platform.IsMaximized(hwnd);
        bool realZoneMax = zoomed && rec.Assignment is { } a && Find(a.MonitorId) is { } am && HasZones(am)
            && _platform.VisibleRect(hwnd) is { } v && v.NearlyEquals(ZoneUnion(am, a), 2);
        return (rec.PseudoMaximized || realZoneMax, zoomed && !realZoneMax);
    }

    private void RestoreFloating(nint hwnd, WindowRecord rec)
    {
        rec.Assignment = null;
        if (_platform.IsMaximized(hwnd)) { Restore(hwnd); return; } // agrandie sur sa zone (mode Native)
        rec.PseudoMaximized = false;
        var back = rec.PseudoRestoreRect;
        rec.PseudoRestoreRect = null;
        // Taille libre inconnue (fenêtre ouverte déjà agrandie) : 70 % de la taille actuelle, centrée.
        if ((back is not { } k || k.IsEmpty) && _platform.WindowRect(hwnd) is { } cur)
            back = RectI.FromXYWH(cur.Left + cur.Width * 15 / 100, cur.Top + cur.Height * 15 / 100, cur.Width * 70 / 100, cur.Height * 70 / 100);
        if (back is not { } b || b.IsEmpty) return;
        if (MoveTo(hwnd, b) == MoveResult.AccessDenied) { ReportDenied(hwnd, rec); return; }
        rec.LastNormalRect = b;
    }

    private void HideCaptionButtonFor(string process)
    {
        if (!Config.CaptionButtonHiddenFor.Contains(process, StringComparer.OrdinalIgnoreCase)) Config.CaptionButtonHiddenFor.Add(process);
        Log.Info($"Bouton « Agrandir dans la zone » masqué pour {process}.");
        ConfigChanged?.Invoke();
        RaiseStateChanged();
    }

    /// <summary>Test silencieux : impose la fenêtre qui reçoit le bouton et les raccourcis (0 = fenêtre au premier plan).</summary>
    public void SetCaptionTestTarget(nint hwnd)
    {
        _captionTestTarget = hwnd != 0 && _platform.Exists(hwnd) ? hwnd : 0;
        Log.Info($"Bouton de légende : cible de test {(hwnd == 0 ? "retirée" : Describe(hwnd))}.");
        RefreshCaption();
    }

    /// <summary>Fenêtre visée par les raccourcis et le bouton : la fenêtre active, sauf test silencieux.</summary>
    private nint TargetWindow() => _captionTestTarget != 0 ? _captionTestTarget : _platform.Foreground();

    // Couvre les animations de Windows (agrandir, restaurer, ouvrir) : 283 ms mesurées, sans événement.
    private const int CaptionSettleMs = 300;
    private readonly IEngineTimer _captionTimer;
    /// <summary>
    /// Windows n'annonce pas toujours le changement de fenêtre active (mesuré : premier clic sur le bureau, ni premier plan ni
    /// focus). Vérifié donc aussi toutes les 100 ms, tant que le bouton est affiché.
    /// </summary>
    private readonly IEngineTimer _captionWatch;
    /// <summary>Place du bouton affiché, ou de celui qui attend que la fenêtre s'immobilise.</summary>
    private (nint Window, RectI Rect)? _captionAt;
    private bool _captionPending;

    /// <summary>
    /// Le bouton de légende est-il toujours juste ? Sinon il est caché aussitôt, et ne revient qu'une fois la fenêtre active
    /// immobile. Ce second examen rattrape aussi les transitions où Windows n'annonce encore aucune fenêtre active.
    /// </summary>
    /// <param name="stale">Cacher même si rien ne semble avoir changé : la fenêtre va disparaître, ou le thème a changé.</param>
    private void RefreshCaption(bool stale = false)
    {
        var wanted = stale ? null : WantedCaption();
        (nint, RectI)? at = wanted is { } n ? (n.Window, n.Rect) : null;
        bool shown = _platform.CaptionTarget != 0;
        // Un événement qui ne change rien ne fait pas clignoter le bouton, et ne retarde pas celui qui attend.
        if (!stale && at == _captionAt && (shown || _captionPending)) { if (shown && wanted is { } w) ShowCaption(w); return; }
        _platform.HideCaptionButton();
        _captionWatch.Stop();
        _captionAt = at;
        _captionTimer.Stop();
        if (_captionPending = CaptionEnabled && _dragHwnd == 0) _captionTimer.Start();
    }

    private void SettleCaption()
    {
        _captionTimer.Stop();
        _captionPending = false;
        if (WantedCaption() is { } w) ShowCaption(w);
    }

    private void ShowCaption((nint Window, string Process, RectI Rect, CaptionAction Action) w)
    {
        _captionAt = (w.Window, w.Rect);
        if (_platform.CaptionTarget == 0) Log.Debug($"Bouton de légende sur 0x{w.Window:X} : {w.Rect}");
        _platform.ShowCaptionButton(w.Window, w.Process, w.Rect, w.Action);
        _captionWatch.Start();
    }

    private bool CaptionEnabled => Has(PlatformFeatures.CaptionButton) && Mode == MaximizeMode.Button && !Paused;

    /// <summary>Bouton que la fenêtre active devrait porter, null si aucun.</summary>
    private (nint Window, string Process, RectI Rect, CaptionAction Action)? WantedCaption()
    {
        try
        {
            var h = TargetWindow();
            if (!CaptionEnabled || h == 0 || h == _dragHwnd || !_platform.Exists(h)) return null;
            var rec = Track(h, out var facts);
            var ms = rec is null ? null : MonitorOf(h);
            if (rec is null || ms is null || _platform.VisibleRect(h) is not { } vis || _platform.WindowRect(h) is not { } wr) return null;
            bool zoomed = _platform.IsMaximized(h);
            var f = new CaptionFacts(
                Manageable: true,
                HasMaximizeBox: facts.CanMaximize,
                Minimized: _platform.IsMinimized(h),
                HotkeyZoomed: rec.Zoom is not null,
                Fullscreen: rec.InFullscreen || WindowFilter.IsBorderlessFullscreen(wr, ms.Info.Bounds, facts.HasCaption, zoomed),
                HasZones: HasZones(ms),
                Paused: Paused,
                Dragging: _dragHwnd == h,
                HiddenForProcess: Config.CaptionButtonHiddenFor.Contains(facts.ProcessName, StringComparer.OrdinalIgnoreCase),
                VisibleWidth: vis.Width,
                Dpi: ms.Info.Dpi);
            if (!CaptionButtonLogic.ShouldShow(Mode, f)) return null;
            var (zoneMax, nativeFull) = MaximizeState(h, rec);
            return (h, facts.ProcessName, _platform.CaptionButtonRect(h, facts, vis, ms.Info.Dpi), CaptionButtonLogic.OnClick(zoneMax, nativeFull));
        }
        catch (Exception ex)
        {
            Log.Error("Bouton de légende", ex);
            return null;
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
        if (back is not { } b || _platform.WindowRect(hwnd) is not { } cur || cur.Width <= 0) return;
        var c = _platform.Cursor();
        double ratio = Math.Clamp((c.X - cur.Left) / (double)cur.Width, 0, 1);
        int left = (int)Math.Round(c.X - ratio * b.Width);
        MoveTo(hwnd, RectI.FromXYWH(left, cur.Top, b.Width, b.Height));
    }

    private Thickness MaxInset(nint hwnd, WindowRecord rec, MonitorState ms) =>
        rec.MaxInset is { } t && rec.MaxInsetDpi == ms.Info.Dpi ? t : _platform.DefaultMaxInset(hwnd, ms.Info.Dpi);

    /// <summary>Zone(s) d'une fenêtre : affectation explicite, sinon rectangle normal, sinon curseur.</summary>
    private ZoneAssignment ResolveAssignment(nint hwnd, WindowRecord rec, MonitorState ms)
    {
        if (rec.Assignment is { } a && IsValid(a, ms)) return a;
        var zones = EffectiveZones(ms);
        RectI? reference = null;
        if (rec.LastNormalRect is { } ln && ln.Intersects(ms.Info.WorkArea)) reference = ln;
        else if (_platform.NormalRect(hwnd, Primary?.Info) is { } nr && nr.Intersects(ms.Info.WorkArea)) reference = nr;
        int idx;
        if (reference is { } r) idx = ZoneNavigator.MajorityZone(zones, r);
        else
        {
            var c = _platform.Cursor();
            idx = ms.Info.Bounds.Contains(c.X, c.Y) ? ZoneNavigator.ZoneAt(zones, c.X, c.Y) : 0;
        }
        return new ZoneAssignment(ms.Id, [Math.Max(0, idx)]);
    }

    private enum ApplyResult { NoOp, Applied, Refused, Skipped }

    /// <summary>
    /// Applique un rectangle fenêtre exact si nécessaire (limiteur anti-combat, refus, taille minimale, UIPI).
    /// <paramref name="then"/> reçoit le résultat : aussitôt si la plateforme est immédiate, sinon une fois l'effet constaté.
    /// </summary>
    private void Apply(nint hwnd, WindowRecord rec, RectI current, RectI target, Action<ApplyResult>? then = null, bool force = false)
    {
        if (current.NearlyEquals(target)) { then?.Invoke(ApplyResult.NoOp); return; }
        if (rec.AcceptedTarget == target && rec.AcceptedRect is { } acc && current.NearlyEquals(acc)) { then?.Invoke(ApplyResult.NoOp); return; }
        if (_platform.IsHung(hwnd)) { then?.Invoke(ApplyResult.Skipped); return; }
        var now = DateTime.UtcNow;
        if (!rec.Limiter.TryRegister(now))
        {
            if (rec.Limiter.IsBlocked(now)) Log.Warn($"L'application résiste au placement, pause de 5 s : {Describe(hwnd)}");
            then?.Invoke(ApplyResult.Skipped);
            return;
        }
        if (_platform.SetRect(hwnd, target, force) == MoveResult.AccessDenied)
        {
            ReportDenied(hwnd, rec);
            then?.Invoke(ApplyResult.Skipped);
            return;
        }
        Log.Debug($"Placée {target} : {Describe(hwnd)}");
        Settle(hwnd, () => _platform.WindowRect(hwnd) is { } r && r.NearlyEquals(target), () =>
        {
            var result = Verify(hwnd, rec, current, target);
            then?.Invoke(result);
            return result != ApplyResult.Refused;
        });
    }

    /// <summary>Compare la fenêtre à la cible une fois le déplacement terminé.</summary>
    private ApplyResult Verify(nint hwnd, WindowRecord rec, RectI before, RectI target)
    {
        if (_platform.WindowRect(hwnd) is not { } after) return ApplyResult.Applied;
        // Rectangle strictement inchangé : l'application a annulé le déplacement (ce n'est pas une taille minimale).
        if (after.NearlyEquals(before, 0)) return ApplyResult.Refused;
        if (after.Width > target.Width + 2 || after.Height > target.Height + 2)
        {
            // Taille minimale supérieure à la zone : centrer, accepter, signaler une fois.
            var centered = RectI.FromXYWH((int)(target.CenterX - after.Width / 2.0), (int)(target.CenterY - after.Height / 2.0), after.Width, after.Height);
            rec.AcceptedTarget = target;
            rec.AcceptedRect = centered;
            MoveTo(hwnd, centered, () => rec.AcceptedRect = _platform.WindowRect(hwnd));
            Log.Info($"Fenêtre plus grande que sa zone (taille minimale) : {Describe(hwnd)}");
            if (MonitorOf(hwnd) is { } m) _platform.ShowMessage(m, L.T("Fenêtre trop grande pour la zone : centrée"));
        }
        else if (_platform.SettleDelayMs > 0 && !after.NearlyEquals(target))
        {
            // Placement différé : l'application a fini de bouger, à une taille proche qu'elle a choisie (terminaux).
            rec.AcceptedTarget = target;
            rec.AcceptedRect = after;
        }
        return ApplyResult.Applied;
    }

    /// <summary>
    /// Plein écran sans bordure dans la zone. Chromium/Electron annulent le redimensionnement dans
    /// WM_WINDOWPOSCHANGING : en cas de refus, on réessaie sans envoyer ce message.
    /// </summary>
    private void ApplyFullscreen(nint hwnd, WindowRecord rec, RectI current, RectI zone, Action<ApplyResult>? then = null) =>
        Apply(hwnd, rec, current, zone, r =>
        {
            if (r == ApplyResult.Refused) Apply(hwnd, rec, current, zone, then, force: true);
            else then?.Invoke(r);
        });

    // ───────────────────────────── Déplacements différés ─────────────────────────────

    /// <summary>Ordre de placement dont l'effet n'est pas encore constaté.</summary>
    private sealed class PendingMove(Func<bool> reached, Func<bool>? done)
    {
        public Func<bool> Reached => reached;
        /// <summary>Suite à donner ; false = ne pas réévaluer la fenêtre ensuite.</summary>
        public Func<bool>? Done => done;
        /// <summary>Un événement a été ignoré entre-temps.</summary>
        public bool Missed;
    }

    private readonly Dictionary<nint, PendingMove> _settling = new();

    /// <summary>
    /// Attend l'effet d'un ordre. Plateforme immédiate : <paramref name="done"/> est appelé tout de suite. Sinon, quand
    /// <paramref name="reached"/> devient vrai ou à l'échéance ; d'ici là, <see cref="Evaluate"/> ne corrige rien, car les
    /// positions intermédiaires passeraient pour des gestes de l'utilisateur. Un nouvel ordre remplace le précédent.
    /// </summary>
    private void Settle(nint hwnd, Func<bool> reached, Func<bool>? done = null)
    {
        if (_platform.SettleDelayMs == 0) { done?.Invoke(); return; }
        var move = new PendingMove(reached, done);
        _settling[hwnd] = move;
        Delay(_platform.SettleDelayMs, () =>
        {
            if (_settling.GetValueOrDefault(hwnd) == move && Finish(hwnd, move) && move.Missed && !Paused) Evaluate(hwnd);
        });
    }

    /// <summary>Termine l'attente ; true si la fenêtre peut être réévaluée.</summary>
    private bool Finish(nint hwnd, PendingMove move)
    {
        _settling.Remove(hwnd);
        bool resume = move.Done?.Invoke() ?? true;
        return resume && !_settling.ContainsKey(hwnd);
    }

    private bool IsSettling(nint hwnd)
    {
        if (!_settling.TryGetValue(hwnd, out var move)) return false;
        if (move.Reached()) return !Finish(hwnd, move);
        move.Missed = true;
        return true;
    }

    private MoveResult MoveTo(nint hwnd, RectI rect, Action? done = null)
    {
        var res = _platform.SetRect(hwnd, rect);
        if (res != MoveResult.AccessDenied)
            Settle(hwnd, () => _platform.WindowRect(hwnd) is { } r && r.NearlyEquals(rect), () => { done?.Invoke(); return true; });
        return res;
    }

    private MoveResult Place(nint hwnd, RectI visible, Action? done = null)
    {
        var res = _platform.PlaceVisible(hwnd, visible);
        if (res != MoveResult.AccessDenied)
            Settle(hwnd, () => !_platform.IsMaximized(hwnd) && _platform.VisibleRect(hwnd) is { } r && r.NearlyEquals(visible), () => { done?.Invoke(); return true; });
        return res;
    }

    private void Maximize(nint hwnd)
    {
        _platform.Maximize(hwnd);
        Settle(hwnd, () => _platform.IsMaximized(hwnd));
    }

    private void Restore(nint hwnd)
    {
        _platform.Restore(hwnd);
        Settle(hwnd, () => !_platform.IsMaximized(hwnd));
    }

    private void ReportDenied(nint hwnd, WindowRecord rec)
    {
        if (rec.AccessDeniedReported) return;
        rec.AccessDeniedReported = true;
        string who = _platform.Facts(hwnd).ProcessName;
        Log.Warn($"Accès refusé (fenêtre administrateur ?) : {Describe(hwnd)}");
        Notify?.Invoke(L.F("« {0} » s'exécute en administrateur : Sector ne peut pas la déplacer. Utilisez « Démarrer en administrateur » dans le menu pour la gérer.", who));
    }

    // ───────────────────────────── Placement ─────────────────────────────

    /// <summary>Place une fenêtre dans des zones. <paramref name="maximize"/> null = conserver l'état agrandi actuel.</summary>
    private void Snap(nint hwnd, WindowRecord rec, MonitorState ms, IReadOnlyList<int> zones, bool? maximize = null)
    {
        if (_platform.IsHung(hwnd)) return;
        var asg = new ZoneAssignment(ms.Id, zones.ToArray());
        var visible = ZoneUnion(ms, asg);
        rec.Assignment = HasZones(ms) ? asg : null;
        rec.AcceptedRect = rec.AcceptedTarget = null;
        rec.Zoom = null;
        bool isMax = _platform.IsMaximized(hwnd);
        bool wantMax = maximize ?? isMax;
        if (wantMax && Mode == MaximizeMode.Button && HasZones(ms))
        {
            // « Agrandie » = agrandie dans la zone, par le même chemin que le bouton de légende.
            ZoneMaximize(hwnd, rec, ms, asg);
        }
        else if (wantMax)
        {
            if (isMax && MonitorOf(hwnd) == ms)
            {
                if (_platform.WindowRect(hwnd) is { } cur)
                {
                    if (HasZones(ms)) MaximizeIntoZone(hwnd, rec, ms, asg, cur);
                    else Apply(hwnd, rec, cur, ms.Info.WorkArea.Inflate(MaxInset(hwnd, rec, ms)));
                }
            }
            else
            {
                // Changement d'écran : placer à l'état normal sur la zone puis agrandir ; Evaluate fera le reste.
                if (Place(hwnd, visible) == MoveResult.AccessDenied) { ReportDenied(hwnd, rec); return; }
                Maximize(hwnd);
            }
        }
        else
        {
            var res = Place(hwnd, visible, () => rec.LastNormalRect = _platform.WindowRect(hwnd));
            if (res == MoveResult.AccessDenied) { ReportDenied(hwnd, rec); return; }
        }
        InvalidateStacks();
    }

    /// <summary>Replace une fenêtre affectée après un changement de disposition ou d'écrans.</summary>
    private void ReapplyWindow(nint hwnd, WindowRecord rec, MonitorState ms)
    {
        if (rec.Assignment is not { } a) return;
        // Là où le plein écran ne tient pas dans une zone, une vidéo ne doit pas en sortir parce qu'un réglage a changé.
        if (!Has(PlatformFeatures.FullscreenInZone) && _platform.WindowRect(hwnd) is { } full
            && WindowFilter.IsBorderlessFullscreen(full, ms.Info.Bounds, _platform.Facts(hwnd).HasCaption, false)) return;
        if (!HasZones(ms))
        {
            if (_platform.IsMaximized(hwnd)) Evaluate(hwnd); // redevient agrandie plein écran
            else rec.Assignment = null;
            return;
        }
        if (!IsValid(a, ms))
        {
            var vis = _platform.VisibleRect(hwnd) ?? ms.Info.WorkArea;
            a = new ZoneAssignment(ms.Id, [Math.Max(0, ZoneNavigator.MajorityZone(ms.Zones, vis))]);
        }
        if (_platform.IsMaximized(hwnd) || rec.InFullscreen)
        {
            rec.Assignment = a;
            if (rec.InFullscreen && _platform.WindowRect(hwnd) is { } cur) ApplyFullscreen(hwnd, rec, cur, ZoneUnion(ms, a));
            else Evaluate(hwnd);
        }
        else Snap(hwnd, rec, ms, a.Zones, maximize: false);
    }

    private void RescueOffscreenWindows()
    {
        var works = _monitors.Select(m => m.Info.WorkArea).ToList();
        foreach (var h in _platform.WindowsZOrder())
        {
            if (Track(h) is null || _platform.IsMinimized(h) || _platform.IsMaximized(h)) continue;
            if (_platform.VisibleRect(h) is { } vis && PlacementMath.RescueOffscreen(vis, works) is { } target)
            {
                Log.Info($"Fenêtre hors écran ramenée : {Describe(h)}");
                Place(h, target);
            }
        }
    }

    // ───────────────────────────── Glisser (Maj) ─────────────────────────────

    private KeyModifiers DragKey => Config.DragModifier.ToLowerInvariant() switch
    {
        "ctrl" or "control" => KeyModifiers.Control,
        "alt" => KeyModifiers.Alt,
        _ => KeyModifiers.Shift,
    };

    private void BeginDrag(nint hwnd)
    {
        if (Track(hwnd) is null) return;
        _settling.Remove(hwnd); // l'utilisateur reprend la main
        _dragHwnd = hwnd;
        _dragStart = _platform.WindowRect(hwnd) ?? default;
        _dragWasMax = _platform.IsMaximized(hwnd);
        _dragIsMove = null;
        _dragMon = null;
        _dragAnchor = -1;
        _dragSel = [];
        _dragTimer.Start();
    }

    private void UpdateDrag()
    {
        if (_dragHwnd == 0) return;
        if (_platform.WindowRect(_dragHwnd) is not { } r) return;
        if (_dragIsMove is null)
        {
            if (_dragWasMax) _dragIsMove = true; // une fenêtre agrandie est restaurée au début du glisser
            else if (r.Width != _dragStart.Width || r.Height != _dragStart.Height) _dragIsMove = false;
            else if (r != _dragStart) _dragIsMove = true;
        }
        if (_dragIsMove != true || !_platform.IsModifierDown(DragKey))
        {
            if (_dragSel.Count > 0 || _platform.ZonesVisible) { _dragSel = []; _platform.HideZones(); }
            return;
        }
        var c = _platform.Cursor();
        var ms = MonitorAtCursor();
        var shown = _monitors.Where(HasZones).ToList();
        if (ms is null || !HasZones(ms))
        {
            _dragSel = [];
            _dragMon = ms;
            _platform.ShowZones(shown, null, []);
            return;
        }
        int z = ZoneNavigator.ZoneAt(ms.Zones, c.X, c.Y);
        if (_platform.IsModifierDown(KeyModifiers.Control) && DragKey != KeyModifiers.Control)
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
        _platform.ShowZones(shown, ms.Id, _dragSel);
    }

    private void EndDrag(bool commit)
    {
        _dragTimer.Stop();
        var hwnd = _dragHwnd;
        _dragHwnd = 0;
        bool snap = commit && _dragIsMove == true && _dragSel.Count > 0 && _dragMon is not null && _platform.IsModifierDown(DragKey);
        _platform.HideZones();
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
            if (!_platform.IsMaximized(hwnd)) rec.LastNormalRect = _platform.WindowRect(hwnd);
            InvalidateStacks();
        }
    }

    // ───────────────────────────── Raccourcis ─────────────────────────────

    private DateTime _swapUntil;
    private const int SwapWindowMs = 2500;

    public void OnHotkey(HotkeyAction action)
    {
        if (Paused) return;
        Safe(() =>
        {
            Log.Debug($"Raccourci {action} (fenêtre active {Describe(TargetWindow())})");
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
        var h = TargetWindow();
        if (h == 0 || Track(h) is not { } rec || MonitorOf(h) is not { } ms) return null;
        return (h, rec, ms);
    }

    /// <summary>Rectangle de référence d'une fenêtre : ses zones, sinon sa zone majoritaire, sinon sa partie visible.</summary>
    private (MonitorState Mon, IReadOnlyList<int> Zones, RectI Rect) CurrentZone(nint hwnd, WindowRecord rec, MonitorState ms)
    {
        if (rec.Assignment is { } a && Find(a.MonitorId) is { } am && IsValid(a, am) && HasZones(am))
            return (am, a.Zones, ZoneUnion(am, a));
        var vis = _platform.VisibleRect(hwnd) ?? ms.Info.WorkArea;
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
        if (index >= zones.Count) { _platform.ShowMessage(ms, L.F("Pas de zone {0} sur cet écran", index + 1)); return; }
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
                    if (_platform.IsMaximized(h)) Evaluate(h);
                    break;
                case PlacementKind.Fullscreen:
                    rec.Assignment = z.Assignment ?? rec.Assignment;
                    Evaluate(h);
                    break;
                default:
                    if (_platform.IsMaximized(h)) Restore(h);
                    MoveTo(h, z.WindowRect);
                    rec.Assignment = z.Assignment;
                    rec.LastNormalRect = z.WindowRect;
                    break;
            }
            _platform.ShowMessage(ms, L.T("Retour dans la zone"));
            return;
        }
        if (_platform.WindowRect(h) is not { } wr) return;
        var kind = _platform.IsMaximized(h) ? PlacementKind.Maximized : rec.InFullscreen ? PlacementKind.Fullscreen : PlacementKind.Normal;
        rec.Zoom = new ZoomRecord(kind, wr, rec.Assignment);
        switch (kind)
        {
            case PlacementKind.Maximized:
                MoveTo(h, ms.Info.WorkArea.Inflate(MaxInset(h, rec, ms)));
                break;
            case PlacementKind.Fullscreen:
                rec.InFullscreen = false;
                MoveTo(h, ms.Info.Bounds);
                break;
            default:
                Maximize(h);
                break;
        }
        _platform.ShowMessage(ms, L.T("Écran entier — même raccourci pour revenir"));
    }

    public void ToggleZones() => ToggleZones(ActiveMonitor());

    public void ToggleZones(MonitorState? ms)
    {
        if (ms is null) return;
        if (ms.Layout.IsFull) { _platform.ShowMessage(ms, L.T("Aucune zone sur cet écran")); return; }
        if (!_store.IsSuspended(ms.Id))
        {
            var saved = new Dictionary<nint, ZoneAssignment>();
            foreach (var (h, rec) in _store.All.ToList())
            {
                if (!_platform.Exists(h) || rec.Zoom is not null || rec.Assignment is not { } a || a.MonitorId != ms.Id) continue;
                if (MonitorOf(h) != ms || _platform.IsMinimized(h) || !_platform.IsVisible(h)) continue; // agrandir la ferait réapparaître
                if (_platform.IsMaximized(h) || rec.InFullscreen || rec.PseudoMaximized) saved[h] = a;
            }
            _store.Suspend(ms.Id, saved);
            foreach (var h in saved.Keys)
            {
                var rec = _store.Get(h);
                if (rec.PseudoMaximized && !_platform.IsMaximized(h)) Maximize(h); // vrai agrandissement plein écran
                else if (_platform.IsMaximized(h)) MoveTo(h, ms.Info.WorkArea.Inflate(MaxInset(h, rec, ms)));
                else { rec.InFullscreen = false; MoveTo(h, ms.Info.Bounds); }
            }
            Log.Info($"Zones suspendues sur {ms.Label} ({saved.Count} fenêtre(s) agrandie(s)).");
            _platform.ShowMessage(ms, L.T("Écran entier — zones suspendues"));
        }
        else
        {
            var back = _store.Resume(ms.Id);
            foreach (var (h, a) in back)
            {
                if (!_platform.Exists(h)) continue;
                var r = _store.Get(h);
                r.Assignment = a;
                if (r.PseudoMaximized && _platform.IsMaximized(h) && Find(a.MonitorId) is { } pm) PseudoMaximize(h, r, ZoneUnion(pm, a));
                else Evaluate(h);
            }
            Log.Info($"Zones rétablies sur {ms.Label} ({back.Count} fenêtre(s)).");
            _platform.ShowMessage(ms, L.F("Zones rétablies — {0}", ms.Layout.Name));
        }
        InvalidateStacks();
        RaiseStateChanged();
    }

    private void BeginSwap()
    {
        if (Foreground() is not var (_, _, ms)) return;
        _swapUntil = DateTime.UtcNow.AddMilliseconds(SwapWindowMs);
        _swapTimer.Stop();
        _swapTimer.Start();
        SwapModeChanged?.Invoke(true);
        _platform.ShowMessage(ms, L.T("Échanger avec… (flèche)"));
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
        foreach (var w in _platform.WindowsZOrder())
        {
            if (w == h || Track(w) is not { } r || _platform.IsMinimized(w) || MonitorOf(w) != target) continue;
            if (r.Assignment is { } a ? a.MonitorId == target.Id && a.Zones.Contains(n.Index)
                : HasZones(target) && _platform.VisibleRect(w) is { } v && ZoneNavigator.MajorityZone(target.Zones, v) == n.Index)
            { other = w; break; }
        }
        Snap(h, rec, target, [n.Index]);
        if (other != 0) Snap(other, _store.Get(other), cur.Mon, cur.Zones);
        _platform.ShowMessage(target, other != 0 ? L.T("Fenêtres échangées") : L.T("Déplacée (zone vide)"));
    }

    private void CycleStack()
    {
        if (Foreground() is not var (h, rec, ms)) return;
        if (rec.Assignment is not { } a) { _platform.ShowMessage(ms, L.T("Fenêtre hors zone")); return; }
        var list = _store.WindowsInZone(a.MonitorId, a.Zones[0])
            .Where(w => _platform.Exists(w) && _platform.IsVisible(w) && !_platform.IsMinimized(w))
            .ToList();
        if (list.Count < 2) { _platform.ShowMessage(ms, L.T("Une seule fenêtre dans cette zone")); return; }
        var next = list[^1]; // la moins récemment activée : rotation complète de la pile
        _platform.Activate(next);
        _platform.ShowMessage(ms, L.F("Pile : {0} fenêtres", list.Count));
    }

    private void ShowZones()
    {
        var shown = _monitors.Where(HasZones).ToList();
        if (shown.Count == 0) { if (ActiveMonitor() is { } m) _platform.ShowMessage(m, L.T("Aucune zone active")); return; }
        _platform.FlashZones(shown, 1500);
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
        var back = _store.Resume(ms.Id); // un changement de disposition met fin à la suspension
        ApplyConfigChange();
        var fresh = Find(ms.Id);
        if (fresh is null) return;
        if (HasZones(fresh))
            foreach (var h in back.Keys) // agrandies sur l'écran entier par la suspension
                if (_store.TryGet(h) is { PseudoMaximized: true, Zoom: null, Assignment: { } a } rec && _platform.IsMaximized(h))
                    PseudoMaximize(h, rec, ZoneUnion(fresh, a));
        if (HasZones(fresh)) _platform.FlashZones([fresh], 900, fresh.Layout.Name);
        else _platform.ShowMessage(fresh, fresh.Layout.Name);
        Log.Info($"Disposition « {fresh.Layout.Name} » sur {fresh.Label}.");
    }

    /// <summary>Après un changement de configuration (marges, dispositions) : recalcule et replace.</summary>
    public void ApplyConfigChange()
    {
        ForgetIgnored();
        RefreshMonitors();
        foreach (var (h, rec) in _store.All.ToList())
            if (rec.Assignment is { } a && Find(a.MonitorId) is { } m && _platform.Exists(h) && !_platform.IsMinimized(h) && rec.Zoom is null)
                ReapplyWindow(h, rec, m);
        InvalidateStacks();
        RaiseStateChanged();
    }

    /// <summary>Oublie les fenêtres des applications ignorées : déjà placées, elles suivraient encore les zones.</summary>
    public void ForgetIgnored()
    {
        foreach (var h in _store.All.Select(kv => kv.Key).ToList())
        {
            if (!WindowFilter.IsIgnored(_platform.Facts(h), Config.IgnoredProcesses)) continue;
            _store.Remove(h);
            _settling.Remove(h);
            SyncSeamless(h);
        }
        InvalidateStacks();
    }

    public void FlashMonitor(MonitorState ms)
    {
        if (HasZones(ms)) _platform.FlashZones([ms], 1200, ms.Layout.Name);
        else _platform.ShowMessage(ms, ms.Layout.Name);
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
            if (!_platform.Exists(hwnd) || Track(hwnd, out var f) is not { } r) return;
            var rule = RuleMatcher.Match(Config.Rules, f.ProcessName, f.ClassName, f.Title);
            if (rule is null || rule.Action != RuleAction.Zone) return;
            var ms = _monitors.FirstOrDefault(m => m.Info.Number == rule.Monitor) ?? Primary;
            if (ms is null) return;
            var count = EffectiveZones(ms).Count;
            var zones = rule.Zones.Select(z => z - 1).Where(z => z >= 0 && z < count).ToList();
            if (zones.Count == 0) zones.Add(0);
            Log.Info($"Règle appliquée ({rule.Process} → écran {ms.Info.Number}, zones {string.Join(",", zones.Select(z => z + 1))}) : {Describe(hwnd)}");
            Snap(hwnd, r, ms, zones, maximize: rule.Maximize ? true : null);
        });
    }

    private void Delay(int ms, Action action)
    {
        IEngineTimer t = null!;
        t = _platform.CreateTimer(ms, () => { t.Stop(); t.Dispose(); Safe(action); });
        t.Start();
    }

    private string Describe(nint hwnd)
    {
        try
        {
            var f = _platform.Facts(hwnd);
            return $"0x{hwnd:X} {f.ProcessName} « {(f.Title.Length <= 40 ? f.Title : f.Title[..40] + "…")} »";
        }
        catch { return $"0x{hwnd:X}"; }
    }

    // ───────────────────────────── Instantanés (V2) ─────────────────────────────

    private IEnumerable<nint> ManagedWindows(bool includeMinimized) =>
        _platform.WindowsZOrder().Where(h => Track(h) is not null && (includeMinimized || !_platform.IsMinimized(h)));

    public Snapshot CaptureSnapshot(string name)
    {
        var snap = new Snapshot { Name = name };
        foreach (var h in ManagedWindows(includeMinimized: false).Reverse())
        {
            var f = _platform.Facts(h);
            var rec = _store.Get(h);
            var ms = MonitorOf(h);
            if (ms is null) continue;
            bool max = _platform.IsMaximized(h) || rec.PseudoMaximized;
            // Agrandie sur l'écran entier (modes Button et Off) : mémorisée sans zone.
            bool full = _platform.IsMaximized(h) && !rec.PseudoMaximized && Mode != MaximizeMode.Native;
            var zones = !full && rec.Assignment is { } a && a.MonitorId == ms.Id && HasZones(ms) && IsValid(a, ms) ? a.Zones.ToList() : new List<int>();
            snap.Entries.Add(new SnapshotEntry
            {
                Process = f.ProcessName, ClassName = f.ClassName, Title = f.Title, MonitorId = ms.Id,
                Zones = zones, Maximized = max,
                Rect = zones.Count == 0 && !max ? _platform.VisibleRect(h) : null,
            });
        }
        return snap;
    }

    public int RestoreSnapshot(Snapshot snap)
    {
        var live = ManagedWindows(includeMinimized: true)
            .Select(h => { var f = _platform.Facts(h); return new LiveWindow(h, f.ProcessName, f.ClassName, f.Title); })
            .ToList();
        int n = 0;
        foreach (var (e, w) in SnapshotMatcher.Match(snap.Entries, live))
        {
            var ms = Find(e.MonitorId) ?? Primary;
            if (ms is null) continue;
            var rec = _store.Get(w.Handle);
            if (_platform.IsMinimized(w.Handle)) _platform.Unminimize(w.Handle);
            if (e.Zones.Count > 0 && HasZones(ms) && e.Zones.All(z => z >= 0 && z < ms.Zones.Count))
                Snap(w.Handle, rec, ms, e.Zones, maximize: e.Maximized);
            else if (e.Maximized && Mode != MaximizeMode.Native)
            {
                // Agrandie sans zone : écran entier sur son écran.
                rec.Assignment = null;
                rec.PseudoMaximized = false;
                rec.PseudoRestoreRect = null;
                if (!_platform.IsMaximized(w.Handle) || MonitorOf(w.Handle) != ms)
                {
                    Place(w.Handle, ms.Info.WorkArea);
                    Maximize(w.Handle);
                }
            }
            else if (e.Maximized)
                Snap(w.Handle, rec, ms, [Math.Max(0, ZoneNavigator.MajorityZone(EffectiveZones(ms), _platform.VisibleRect(w.Handle) ?? ms.Info.WorkArea))], maximize: true);
            else if (e.Rect is { } r)
            {
                rec.Assignment = null;
                Place(w.Handle, r);
            }
            n++;
        }
        if (ActiveMonitor() is { } am) _platform.ShowMessage(am, L.F("Espace « {0} » : {1} fenêtre(s) replacée(s)", snap.Name, n));
        Log.Info($"Instantané « {snap.Name} » restauré : {n}/{snap.Entries.Count}.");
        SnapshotRestored?.Invoke(snap.Name);
        return n;
    }

    // ───────────────────────────── Piles (V2) ─────────────────────────────

    private void InvalidateStacks() { _stackDebounce.Stop(); _stackDebounce.Start(); }

    private void RefreshStacks() => _platform.ShowStacks(Paused ? [] : StackCounts().Where(s => s.Count >= 2).ToList());

    /// <summary>Nombre de fenêtres visibles par zone (pour les pastilles).</summary>
    private IEnumerable<(MonitorState Mon, int Zone, int Count)> StackCounts()
    {
        foreach (var ms in _monitors.Where(HasZones))
            for (int z = 0; z < ms.Zones.Count; z++)
            {
                var list = _store.WindowsInZone(ms.Id, z)
                    .Where(w => _platform.Exists(w) && _platform.IsVisible(w) && !_platform.IsMinimized(w))
                    .ToList();
                if (list.Any(w => _store.TryGet(w)?.InFullscreen == true)) continue;
                yield return (ms, z, list.Count);
            }
    }

    public void ShowMessage(string text)
    {
        if (ActiveMonitor() is { } m) _platform.ShowMessage(m, text);
    }
}
