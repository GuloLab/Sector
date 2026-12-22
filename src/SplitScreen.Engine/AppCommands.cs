using SplitScreen.Core;

namespace SplitScreen.Engine;

/// <summary>Fenêtre ouverte proposée pour créer une règle ou ignorer une application.</summary>
internal sealed record OpenWindow(nint Handle, string Process, string ClassName, string Title)
{
    public override string ToString() => $"{Process} — {(Title.Length > 70 ? Title[..70] + "…" : Title)}";
}

/// <summary>
/// Service partagé par le menu de l'icône et la fenêtre principale : chaque action n'existe qu'ici
/// (pas de logique dupliquée). Toute modification est enregistrée aussitôt ; le moteur signale ensuite
/// <see cref="ZoneEngine.StateChanged"/> pour mettre à jour l'interface ouverte.
/// </summary>
internal sealed class AppCommands
{
    private readonly ZoneEngine _engine;
    private readonly HotkeyManager _hotkeys;
    private readonly IPlatform _platform;
    private readonly IAppHost _host;

    public AppCommands(ZoneEngine engine, HotkeyManager hotkeys, IPlatform platform, IAppHost host)
    {
        _engine = engine;
        _hotkeys = hotkeys;
        _platform = platform;
        _host = host;
    }

    private AppConfig Config => _engine.Config;
    private bool Has(PlatformFeatures feature) => _platform.Features.HasFlag(feature);

    /// <summary>Enregistre la configuration et prévient l'interface.</summary>
    private void Commit()
    {
        _host.SaveConfig();
        _engine.RaiseStateChanged();
    }

    // ── État général ──

    public void SetPaused(bool paused) => _engine.Paused = paused;

    public void SetMaximizeMode(MaximizeMode mode)
    {
        if (Config.MaximizeMode == mode) return;
        Config.MaximizeMode = mode;
        _host.SaveConfig();
        _engine.ApplyConfigChange(); // les fenêtres agrandies suivent le nouveau mode ; signale le changement
    }

    /// <summary>Le bouton « Agrandir dans la zone » réapparaît pour cet exécutable.</summary>
    public void ShowCaptionButtonFor(string process)
    {
        Config.CaptionButtonHiddenFor.RemoveAll(p => p.Equals(process, StringComparison.OrdinalIgnoreCase));
        Commit();
    }

    /// <summary>Libellés des modes, pour la page Options et le menu de l'icône. Sans bouton ajouté, « Button » et « Off » se valent.</summary>
    public IReadOnlyList<(MaximizeMode Mode, string Text)> MaximizeModes => Has(PlatformFeatures.CaptionButton)
        ?
        [
            (MaximizeMode.Button, L.T("Agrandir = écran entier ; bouton « Agrandir dans la zone » ajouté à côté")),
            (MaximizeMode.Native, L.T("Agrandir = dans la zone (sans bouton supplémentaire)")),
            (MaximizeMode.Off, L.T("Agrandir = écran entier (sans bouton supplémentaire)")),
        ]
        : [(MaximizeMode.Button, L.T("Agrandir = écran entier")), (MaximizeMode.Native, L.T("Agrandir = dans la zone"))];

    /// <summary>Mode de <see cref="MaximizeModes"/> en vigueur.</summary>
    public bool IsMaximizeMode(MaximizeMode mode) => Config.MaximizeMode == mode
        || (mode == MaximizeMode.Button && Config.MaximizeMode == MaximizeMode.Off && !Has(PlatformFeatures.CaptionButton));

    public void SetFullscreenInZone(bool on) { Config.FullscreenInZone = on; Commit(); }
    public void SetResnapOnDisplayChange(bool on) { Config.ResnapOnDisplayChange = on; Commit(); }
    public void SetStartMinimized(bool on) { Config.StartMinimized = on; Commit(); }
    public void SetCheckUpdates(bool on) { Config.CheckUpdates = on; Commit(); }
    public void SetUpdateFound(string? version) { if (Config.UpdateFound != version) { Config.UpdateFound = version; Commit(); } }
    public void SetLanguage(string code) { Config.Language = code; Commit(); }

    /// <summary>Quitte puis relance SplitScreen (nouvelle langue) ; la fenêtre principale se rouvre.</summary>
    public void Restart() => _host.Restart();

    public void SetGap(int gap)
    {
        gap = Math.Clamp(gap, 0, 100);
        if (Config.Gap == gap) return;
        Config.Gap = gap;
        _host.SaveConfig();
        _engine.ApplyConfigChange(); // replace les fenêtres et signale le changement
    }

    public void SetDragModifier(string key)
    {
        Config.DragModifier = key;
        Commit();
    }

    // ── Écrans et dispositions ──

    public MonitorState? Monitor(string id) => _engine.MonitorStates.FirstOrDefault(m => m.Id == id);

    public void SetLayout(MonitorState ms, string layoutId) => _engine.SetLayout(ms, layoutId);
    public void ToggleZones(MonitorState ms) => _engine.ToggleZones(ms);
    public void FlashMonitor(MonitorState ms) => _engine.FlashMonitor(ms);
    public void ShowAllZones() => _engine.OnHotkey(HotkeyAction.ShowZones);

    public void SetDefaultLayout(string id)
    {
        if (Config.FindLayout(id) is null) return;
        Config.DefaultLayoutId = id;
        Commit();
    }

    public void EditLayout(MonitorState ms, string? layoutId) => _host.OpenEditor(ms, layoutId);

    public LayoutDefinition DuplicateLayout(string id)
    {
        var copy = LayoutOps.Duplicate(Config, id);
        Commit();
        return copy;
    }

    public bool RenameLayout(string id, string name)
    {
        if (!LayoutOps.Rename(Config, id, name)) return false;
        _host.SaveConfig();
        _engine.ApplyConfigChange(); // les états d'écran portent la définition : la rafraîchir
        return true;
    }

    /// <summary>
    /// Enregistre la disposition de l'éditeur et l'applique à l'écran. Renvoie ses erreurs (rien n'est alors enregistré) ou
    /// son identifiant.
    /// </summary>
    /// <param name="id">Disposition personnalisée modifiée, null pour en créer une.</param>
    public (IReadOnlyList<string> Errors, string Id) SaveLayout(MonitorState ms, string? id, string name, IEnumerable<NormRect> zones)
    {
        id ??= LayoutOps.NewId(Config);
        var layout = new LayoutDefinition(id, name, zones.ToList());
        var errors = layout.Validate();
        if (errors.Count > 0) return (errors, id);
        int existing = Config.CustomLayouts.FindIndex(l => l.Id == id);
        if (existing >= 0) Config.CustomLayouts[existing] = layout;
        else Config.CustomLayouts.Add(layout);
        _engine.SetLayout(Monitor(ms.Id) ?? ms, id); // enregistre la configuration
        return (errors, id);
    }

    public void DeleteLayout(string id)
    {
        LayoutOps.Remove(Config, id);
        _host.SaveConfig();
        _engine.ApplyConfigChange();
    }

    // ── Raccourcis ──

    public IReadOnlyDictionary<HotkeyAction, string> EffectiveHotkeys => _hotkeys.Effective;
    public IReadOnlyDictionary<HotkeyAction, string> HotkeyProblems => _hotkeys.Problems;
    public IReadOnlyDictionary<string, string> SnapshotHotkeyProblems => _hotkeys.SnapshotProblems;

    public string KeyText(HotkeyAction a) => _hotkeys.Effective.TryGetValue(a, out var k) ? k : "";

    /// <summary>Libère les raccourcis pendant une capture (sinon la combinaison déclencherait l'action).</summary>
    public void SuspendHotkeys() => _hotkeys.Suspend();

    /// <summary>Réenregistre les raccourcis après une capture, sans bulle (l'état s'affiche dans la page).</summary>
    public void ResumeHotkeys()
    {
        if (_hotkeys.Suspended) { _hotkeys.RegisterAll(Config); _engine.RaiseStateChanged(); }
    }

    /// <summary>Conflits d'une combinaison : Windows, autres actions/espaces, autre application.</summary>
    /// <param name="wallpaper">Profil de fond d'écran, vide pour « image suivante ».</param>
    public IReadOnlyList<string> HotkeyConflictsFor(Hotkey hk, HotkeyAction? action, Snapshot? snapshot, string? wallpaper = null)
    {
        var list = HotkeyConflicts.Find(Config, hk, action, snapshot, forWallpaper: wallpaper).ToList();
        bool unchanged = action is { } a ? Hotkey.Parse(Config.Hotkeys.GetValueOrDefault(a)) == hk
                       : wallpaper is not null ? Hotkey.Parse(WallpaperHotkey(wallpaper)) == hk
                       : snapshot is not null && Hotkey.Parse(snapshot.Hotkey) == hk;
        if (list.Count == 0 && !unchanged && !_hotkeys.IsAvailable(hk))
            list.Add(L.F("« {0} » est déjà utilisé par une autre application.", hk.Label()));
        return list;
    }

    /// <summary>Change un raccourci (chaîne vide = désactivé) ; renvoie les problèmes d'enregistrement.</summary>
    public void SetHotkey(HotkeyAction action, string text)
    {
        Config.Hotkeys[action] = text;
        _host.SaveConfig();
        _hotkeys.RegisterAll(Config);
        _engine.RaiseStateChanged();
    }

    public void ResetHotkey(HotkeyAction action) => SetHotkey(action, DefaultHotkeys.Create()[action]);

    public void ResetAllHotkeys()
    {
        Config.Hotkeys = DefaultHotkeys.Create();
        _host.SaveConfig();
        _hotkeys.RegisterAll(Config);
        _engine.RaiseStateChanged();
    }

    // ── Règles ──

    /// <summary>Fenêtres d'application ouvertes (hors SplitScreen), ordre Z, sans doublon de processus+titre.</summary>
    public List<OpenWindow> OpenWindows()
    {
        var list = new List<OpenWindow>();
        foreach (var h in _platform.WindowsZOrder())
        {
            var f = _platform.Facts(h);
            if (string.IsNullOrEmpty(f.ProcessName) || string.IsNullOrWhiteSpace(f.Title)) continue;
            if (!WindowFilter.IsManageable(f, [])) continue;
            list.Add(new OpenWindow(h, f.ProcessName, f.ClassName, f.Title));
        }
        return list;
    }

    /// <summary>Fenêtres ouvertes auxquelles la règle s'appliquerait.</summary>
    public List<OpenWindow> MatchingWindows(WindowRule rule) =>
        OpenWindows().Where(w => RuleMatcher.Match([rule], w.Process, w.ClassName, w.Title) is not null).ToList();

    /// <summary>Règle préremplie depuis une fenêtre : sa zone actuelle (ou « ignorer »).</summary>
    public WindowRule RuleFromWindow(nint hwnd, bool ignore)
    {
        var f = _platform.Facts(hwnd);
        if (ignore) return new WindowRule { Process = f.ProcessName, Action = RuleAction.Ignore };
        var mon = _engine.MonitorStates.FirstOrDefault(m => m.Info.Handle == _platform.MonitorFromWindow(hwnd)) ?? _engine.Primary;
        int zone = 1, monitor = 1;
        if (mon is not null)
        {
            var vis = _platform.VisibleRect(hwnd) ?? mon.Info.WorkArea;
            zone = ZoneNavigator.MajorityZone(_engine.EffectiveZones(mon), vis) + 1;
            monitor = mon.Info.Number;
        }
        return new WindowRule { Process = f.ProcessName, Monitor = monitor, Zones = [Math.Max(1, zone)], Maximize = _platform.IsMaximized(hwnd) };
    }

    public void AddRule(WindowRule rule) { Config.Rules.Add(rule); Commit(); }

    /// <summary>Règle modifiée en place : enregistrée seulement si elle est valide.</summary>
    public bool UpdateRule(WindowRule rule)
    {
        if (RuleLogic.Validate(rule).Count > 0) return false;
        Commit();
        return true;
    }

    public void DeleteRule(WindowRule rule) { Config.Rules.Remove(rule); Commit(); }

    /// <summary>Menu de l'icône : règle pour la fenêtre active (remplace une règle générale existante).</summary>
    public string? AddRuleFromActive(nint hwnd, bool ignore)
    {
        if (hwnd == 0 || _platform.Facts(hwnd).IsOwnProcess) return null;
        var rule = RuleFromWindow(hwnd, ignore);
        if (string.IsNullOrEmpty(rule.Process)) return null;
        Config.Rules.RemoveAll(r => r.Process.Equals(rule.Process, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(r.TitleContains));
        AddRule(rule);
        return ignore
            ? L.F("{0} ne sera plus géré (prend effet pour les nouvelles fenêtres).", rule.Process)
            : L.F("{0} s'ouvrira sur l'écran {1}, zone {2}.", rule.Process, rule.Monitor, rule.Zones[0]);
    }

    public bool AddIgnoredProcess(string process)
    {
        var p = RuleLogic.NormalizeProcess(process);
        if (p.Length == 0 || p.IndexOfAny(['\\', '/', ':']) >= 0) return false;
        if (Config.IgnoredProcesses.Contains(p, StringComparer.OrdinalIgnoreCase)) return true;
        Config.IgnoredProcesses.Add(p);
        _engine.ForgetIgnored();
        Commit();
        return true;
    }

    public void RemoveIgnoredProcess(string process)
    {
        Config.IgnoredProcesses.RemoveAll(p => p.Equals(process, StringComparison.OrdinalIgnoreCase));
        Commit();
    }

    // ── Espaces de travail ──

    public Snapshot SaveSnapshot(string name, string? hotkey)
    {
        var snap = _engine.CaptureSnapshot(name.Trim());
        snap.Hotkey = Hotkey.Parse(hotkey) is { } hk ? hk.ToString() : null;
        SnapshotOps.AddOrReplace(Config, snap);
        _host.SaveConfig();
        _hotkeys.RegisterAll(Config);
        _engine.RaiseStateChanged();
        _engine.ShowMessage(L.F("Espace « {0} » enregistré ({1} fenêtres)", snap.Name, snap.Entries.Count));
        return snap;
    }

    public int RestoreSnapshot(Snapshot s) => _engine.RestoreSnapshot(s);

    public void ReplaceSnapshot(Snapshot s)
    {
        s.Entries = _engine.CaptureSnapshot(s.Name).Entries;
        Commit();
    }

    public bool RenameSnapshot(Snapshot s, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || SnapshotOps.NameTaken(Config, name, s)) return false;
        s.Name = name.Trim();
        _host.SaveConfig();
        _hotkeys.RegisterAll(Config);
        _engine.RaiseStateChanged();
        return true;
    }

    public void SetSnapshotHotkey(Snapshot s, string? hotkey)
    {
        s.Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : hotkey;
        _host.SaveConfig();
        _hotkeys.RegisterAll(Config);
        _engine.RaiseStateChanged();
    }

    public void DeleteSnapshot(Snapshot s)
    {
        Config.Snapshots.Remove(s);
        _host.SaveConfig();
        _hotkeys.RegisterAll(Config);
        _engine.RaiseStateChanged();
    }

    // ── Fonds d'écran (WallpaperService suit la configuration) ──

    public bool HasWallpaper => Has(PlatformFeatures.Wallpaper);

    /// <summary>Enregistre aussi les raccourcis : ceux des fonds d'écran n'existent que si la fonction est active.</summary>
    private void CommitWallpaperKeys()
    {
        _host.SaveConfig();
        _hotkeys.RegisterAll(Config);
        _engine.RaiseStateChanged();
    }

    public void SetWallpaperEnabled(bool on) { Config.Wallpaper.Enabled = on; CommitWallpaperKeys(); }

    public void SelectWallpaperProfile(string name)
    {
        if (Config.Wallpaper.Profiles.All(p => p.Name != name) || Config.Wallpaper.Active()?.Name == name) return;
        Config.Wallpaper.ActiveProfile = name;
        Commit();
    }

    /// <summary>Ajoute un profil et l'applique ; son nom est complété s'il est déjà pris.</summary>
    public void AddWallpaperProfile(WallpaperProfile profile, string name)
    {
        var cfg = Config.Wallpaper;
        var copy = new WallpaperProfile { Name = WallpaperLogic.FreeName(cfg, name.Trim()), Surfaces = profile.Surfaces.Select(s => s.For(s.Monitors)).ToList() };
        cfg.Profiles.Add(copy);
        cfg.ActiveProfile = copy.Name;
        Commit();
    }

    public bool RenameWallpaperProfile(WallpaperProfile profile, string name)
    {
        var cfg = Config.Wallpaper;
        name = name.Trim();
        if (name.Length == 0 || cfg.Profiles.Any(p => p != profile && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return false;
        foreach (var t in cfg.Triggers.Where(t => t.Profile == profile.Name)) t.Profile = name;
        if (cfg.ActiveProfile == profile.Name) cfg.ActiveProfile = name;
        profile.Name = name;
        CommitWallpaperKeys();
        return true;
    }

    /// <summary>Supprime un profil et ses déclencheurs ; le dernier ne peut pas l'être.</summary>
    public void DeleteWallpaperProfile(WallpaperProfile profile)
    {
        var cfg = Config.Wallpaper;
        if (cfg.Profiles.Count < 2) return;
        cfg.Profiles.Remove(profile);
        cfg.Triggers.RemoveAll(t => t.Profile == profile.Name);
        if (cfg.ActiveProfile == profile.Name) cfg.ActiveProfile = cfg.Profiles[0].Name;
        CommitWallpaperKeys();
    }

    /// <param name="profile">Vide : « image suivante ».</param>
    public string? WallpaperHotkey(string profile) =>
        profile.Length == 0 ? Config.Wallpaper.NextHotkey : Config.Wallpaper.Profiles.FirstOrDefault(p => p.Name == profile)?.Hotkey;

    public void SetWallpaperHotkey(string profile, string? hotkey)
    {
        if (profile.Length == 0) Config.Wallpaper.NextHotkey = hotkey;
        else if (Config.Wallpaper.Profiles.FirstOrDefault(p => p.Name == profile) is { } p) p.Hotkey = hotkey;
        CommitWallpaperKeys();
    }

    public IReadOnlyDictionary<string, string> WallpaperHotkeyProblems => _hotkeys.WallpaperProblems;

    /// <summary>Modifie la liste des déclencheurs.</summary>
    public void EditWallpaperTriggers(Action<List<WallpaperTrigger>> change) { change(Config.Wallpaper.Triggers); Commit(); }

    /// <summary>Ne plus jamais montrer cette image dans un diaporama. Le fichier n'est pas touché.</summary>
    public void ExcludeWallpaper(string file)
    {
        if (!Config.Wallpaper.Excluded.Contains(file, StringComparer.OrdinalIgnoreCase)) Config.Wallpaper.Excluded.Add(file);
        Commit();
    }

    public void OpenWallpaperFolder(string file) { if (Path.GetDirectoryName(file) is { } d && Directory.Exists(d)) _host.OpenPath(d); }

    public void ClearExcludedWallpapers() { Config.Wallpaper.Excluded.Clear(); Commit(); }

    /// <summary>Change le réglage de chacun des écrans choisis.</summary>
    /// <param name="extend">Une seule image étendue sur ces écrans, celle du premier.</param>
    public void EditWallpaper(IReadOnlyList<string> screens, bool extend, Action<WallpaperSurface> change)
    {
        if (screens.Count == 0 || Config.Wallpaper.Active() is not { } profile) return;
        var present = _engine.MonitorStates.Select(m => m.Id).ToList();
        var models = screens.ToDictionary(id => id, id => (WallpaperLogic.SurfaceOf(profile, id) ?? new()).For([]));
        foreach (var m in models.Values) change(m);
        if (extend || models.Values.Select(m => System.Text.Json.JsonSerializer.Serialize(m)).Distinct().Count() == 1)
            WallpaperLogic.Assign(profile, models.Keys, present, models[screens[0]], extend);
        else foreach (var (id, m) in models) WallpaperLogic.Assign(profile, [id], present, m, extend: false);
        Commit();
    }

    // ── Système ──

    public bool AutoStartEnabled => _platform.AutoStart;

    public void SetAutoStart(bool on) { _platform.AutoStart = on; _engine.RaiseStateChanged(); }

    public void OpenConfigFile()
    {
        if (!File.Exists(_host.ConfigPath)) _host.SaveConfig();
        _host.OpenPath(_host.ConfigPath);
    }

    public void ReloadConfig() => _host.ReloadConfig();

    public void OpenLogs() => _host.OpenPath(Log.Directory);

    public string ConfigPath => _host.ConfigPath;

    public void OpenMainWindow(string? page = null) => _host.OpenMainWindow(page);

    public void Exit() => _host.Exit();

    /// <summary>Texte d'aide des raccourcis (menu « Aide » et page Options).</summary>
    public string HelpText()
    {
        string K(HotkeyAction a) => KeyText(a) is { Length: > 0 } k ? HotkeyLabels.Display(k) : L.T("(désactivé)");
        return
            L.F("{0}\tfenêtre active : écran entier ↔ sa zone\n", K(HotkeyAction.ZoomWindow)) +
            L.F("{0}\técran entier ↔ zones (tout l'écran)\n", K(HotkeyAction.ToggleZones)) +
            L.F("{0} / Up / Right / Down\tenvoyer dans la zone voisine\n", K(HotkeyAction.MoveLeft)) +
            L.F("{0} … 9\tenvoyer dans la zone n°\n", K(HotkeyAction.SendToZone1)) +
            L.F("{0} puis flèche\téchanger avec la zone voisine\n", K(HotkeyAction.SwapStart)) +
            L.F("{0} / PageUp\tdisposition suivante / précédente\n", K(HotkeyAction.NextLayout)) +
            L.F("{0}\tfenêtre suivante de la zone\n", K(HotkeyAction.CycleStack)) +
            L.F("{0}\tafficher les zones et leurs numéros\n", K(HotkeyAction.ShowZones)) +
            L.F("{0}\tfenêtre active : agrandir dans sa zone ↔ taille libre\n\n", K(HotkeyAction.MaximizeInZone)) +
            L.F("Glisser une fenêtre en maintenant {0} : déposer dans une zone\n", Config.DragModifier) +
            L.F("{0}+Ctrl pendant le glisser : étendre sur plusieurs zones\n", Config.DragModifier) +
            (Config.MaximizeMode switch
            {
                MaximizeMode.Native when !Has(PlatformFeatures.CaptionButton) => L.T("Agrandir (bouton, double-clic) : la fenêtre remplit seulement sa zone.\n"),
                MaximizeMode.Button when Has(PlatformFeatures.CaptionButton) => L.T("Bouton à gauche de Réduire : agrandir dans la zone ; Agrandir (bouton, double-clic, Win+↑) : écran entier.\n"),
                MaximizeMode.Native => L.T("Agrandir (bouton, double-clic, Win+↑) : la fenêtre remplit seulement sa zone.\n"),
                _ => "",
            }) +
            (Config.FullscreenInZone && Has(PlatformFeatures.FullscreenInZone) ? L.T("F11 (plein écran) : la fenêtre remplit seulement sa zone.") : "");
    }
}
