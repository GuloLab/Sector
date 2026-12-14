using SplitScreen.App.Engine;
using SplitScreen.App.Native;
using SplitScreen.Core;

namespace SplitScreen.App.UI;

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
    private readonly SplitScreenContext _ctx;

    public AppCommands(SplitScreenContext ctx) => _ctx = ctx;

    private ZoneEngine Engine => _ctx.Engine;
    private AppConfig Config => _ctx.Config;

    /// <summary>Enregistre la configuration et prévient l'interface.</summary>
    private void Commit()
    {
        _ctx.SaveConfig();
        Engine.RaiseStateChanged();
    }

    // ── État général ──

    public void SetPaused(bool paused) => Engine.Paused = paused;

    public void SetMaximizeMode(MaximizeMode mode)
    {
        if (Config.MaximizeMode == mode) return;
        Config.MaximizeMode = mode;
        _ctx.SaveConfig();
        Engine.ApplyConfigChange(); // les fenêtres agrandies suivent le nouveau mode ; signale le changement
    }

    /// <summary>Le bouton « Agrandir dans la zone » réapparaît pour cet exécutable.</summary>
    public void ShowCaptionButtonFor(string process)
    {
        Config.CaptionButtonHiddenFor.RemoveAll(p => p.Equals(process, StringComparison.OrdinalIgnoreCase));
        Commit();
    }

    /// <summary>Libellés des modes, pour la page Options et le menu de l'icône.</summary>
    public static IReadOnlyList<(MaximizeMode Mode, string Text)> MaximizeModes { get; } =
    [
        (MaximizeMode.Button, L.T("Agrandir = écran entier ; bouton « Agrandir dans la zone » ajouté à côté")),
        (MaximizeMode.Native, L.T("Agrandir = dans la zone (sans bouton supplémentaire)")),
        (MaximizeMode.Off, L.T("Agrandir = écran entier (sans bouton supplémentaire)")),
    ];
    public void SetFullscreenInZone(bool on) { Config.FullscreenInZone = on; Commit(); }
    public void SetResnapOnDisplayChange(bool on) { Config.ResnapOnDisplayChange = on; Commit(); }
    public void SetLanguage(string code) { Config.Language = code; Commit(); }

    /// <summary>Quitte puis relance SplitScreen (nouvelle langue) ; la fenêtre principale se rouvre.</summary>
    public void Restart() { Program.RestartRequested = true; Exit(); }

    public void SetGap(int gap)
    {
        gap = Math.Clamp(gap, 0, 100);
        if (Config.Gap == gap) return;
        Config.Gap = gap;
        _ctx.SaveConfig();
        Engine.ApplyConfigChange(); // replace les fenêtres et signale le changement
    }

    public void SetDragModifier(string key)
    {
        Config.DragModifier = key;
        Commit();
    }

    // ── Écrans et dispositions ──

    public MonitorState? Monitor(string id) => Engine.MonitorStates.FirstOrDefault(m => m.Id == id);

    public void SetLayout(MonitorState ms, string layoutId) => Engine.SetLayout(ms, layoutId);
    public void ToggleZones(MonitorState ms) => Engine.ToggleZones(ms);
    public void FlashMonitor(MonitorState ms) => Engine.FlashMonitor(ms);
    public void ShowAllZones() => Engine.OnHotkey(HotkeyAction.ShowZones);

    public void SetDefaultLayout(string id)
    {
        if (Config.FindLayout(id) is null) return;
        Config.DefaultLayoutId = id;
        Commit();
    }

    public void EditLayout(MonitorState ms, string? layoutId) => LayoutEditorForm.Open(_ctx, ms, layoutId);

    public LayoutDefinition DuplicateLayout(string id)
    {
        var copy = LayoutOps.Duplicate(Config, id);
        Commit();
        return copy;
    }

    public bool RenameLayout(string id, string name)
    {
        if (!LayoutOps.Rename(Config, id, name)) return false;
        _ctx.SaveConfig();
        Engine.ApplyConfigChange(); // les états d'écran portent la définition : la rafraîchir
        return true;
    }

    public void DeleteLayout(string id)
    {
        LayoutOps.Remove(Config, id);
        _ctx.SaveConfig();
        Engine.ApplyConfigChange();
    }

    // ── Raccourcis ──

    public IReadOnlyDictionary<HotkeyAction, string> EffectiveHotkeys => _ctx.Hotkeys.Effective;
    public IReadOnlyDictionary<HotkeyAction, string> HotkeyProblems => _ctx.Hotkeys.Problems;
    public IReadOnlyDictionary<string, string> SnapshotHotkeyProblems => _ctx.Hotkeys.SnapshotProblems;

    public string KeyText(HotkeyAction a) => _ctx.Hotkeys.Effective.TryGetValue(a, out var k) ? k : "";

    /// <summary>Libère les raccourcis pendant une capture (sinon la combinaison déclencherait l'action).</summary>
    public void SuspendHotkeys() => _ctx.Hotkeys.Suspend();

    /// <summary>Réenregistre les raccourcis après une capture, sans bulle (l'état s'affiche dans la page).</summary>
    public void ResumeHotkeys()
    {
        if (_ctx.Hotkeys.Suspended) { _ctx.Hotkeys.RegisterAll(Config); Engine.RaiseStateChanged(); }
    }

    /// <summary>Conflits d'une combinaison : Windows, autres actions/espaces, autre application.</summary>
    public IReadOnlyList<string> HotkeyConflictsFor(Hotkey hk, HotkeyAction? action, Snapshot? snapshot)
    {
        var list = HotkeyConflicts.Find(Config, hk, action, snapshot).ToList();
        bool unchanged = action is { } a ? Hotkey.Parse(Config.Hotkeys.GetValueOrDefault(a)) == hk
                       : snapshot is not null && Hotkey.Parse(snapshot.Hotkey) == hk;
        if (list.Count == 0 && !unchanged && !_ctx.Hotkeys.IsAvailable(hk))
            list.Add(L.F("« {0} » est déjà utilisé par une autre application.", hk));
        return list;
    }

    /// <summary>Change un raccourci (chaîne vide = désactivé) ; renvoie les problèmes d'enregistrement.</summary>
    public void SetHotkey(HotkeyAction action, string text)
    {
        Config.Hotkeys[action] = text;
        _ctx.SaveConfig();
        _ctx.Hotkeys.RegisterAll(Config);
        Engine.RaiseStateChanged();
    }

    public void ResetHotkey(HotkeyAction action) => SetHotkey(action, DefaultHotkeys.Create()[action]);

    public void ResetAllHotkeys()
    {
        Config.Hotkeys = DefaultHotkeys.Create();
        _ctx.SaveConfig();
        _ctx.Hotkeys.RegisterAll(Config);
        Engine.RaiseStateChanged();
    }

    // ── Règles ──

    /// <summary>Fenêtres d'application ouvertes (hors SplitScreen), ordre Z, sans doublon de processus+titre.</summary>
    public List<OpenWindow> OpenWindows()
    {
        var list = new List<OpenWindow>();
        foreach (var h in WindowOps.TopLevelWindowsZOrder())
        {
            var f = WindowOps.Facts(h);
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
        var f = WindowOps.Facts(hwnd);
        if (ignore) return new WindowRule { Process = f.ProcessName, Action = RuleAction.Ignore };
        var mon = Engine.MonitorStates.FirstOrDefault(m => m.Info.Handle == Monitors.FromWindow(hwnd)) ?? Engine.Primary;
        int zone = 1, monitor = 1;
        if (mon is not null)
        {
            var vis = Win32.VisibleRect(hwnd) ?? mon.Info.WorkArea;
            zone = ZoneNavigator.MajorityZone(Engine.EffectiveZones(mon), vis) + 1;
            monitor = mon.Info.Number;
        }
        return new WindowRule { Process = f.ProcessName, Monitor = monitor, Zones = [Math.Max(1, zone)], Maximize = Win32.IsZoomed(hwnd) };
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
        if (hwnd == 0 || WindowOps.IsOwnProcess(hwnd)) return null;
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
        var snap = Engine.CaptureSnapshot(name.Trim());
        snap.Hotkey = Hotkey.Parse(hotkey) is { } hk ? hk.ToString() : null;
        SnapshotOps.AddOrReplace(Config, snap);
        _ctx.SaveConfig();
        _ctx.Hotkeys.RegisterAll(Config);
        Engine.RaiseStateChanged();
        Engine.ShowMessage(L.F("Espace « {0} » enregistré ({1} fenêtres)", snap.Name, snap.Entries.Count));
        return snap;
    }

    public int RestoreSnapshot(Snapshot s) => Engine.RestoreSnapshot(s);

    public void ReplaceSnapshot(Snapshot s)
    {
        s.Entries = Engine.CaptureSnapshot(s.Name).Entries;
        Commit();
    }

    public bool RenameSnapshot(Snapshot s, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || SnapshotOps.NameTaken(Config, name, s)) return false;
        s.Name = name.Trim();
        _ctx.SaveConfig();
        _ctx.Hotkeys.RegisterAll(Config);
        Engine.RaiseStateChanged();
        return true;
    }

    public void SetSnapshotHotkey(Snapshot s, string? hotkey)
    {
        s.Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : hotkey;
        _ctx.SaveConfig();
        _ctx.Hotkeys.RegisterAll(Config);
        Engine.RaiseStateChanged();
    }

    public void DeleteSnapshot(Snapshot s)
    {
        Config.Snapshots.Remove(s);
        _ctx.SaveConfig();
        _ctx.Hotkeys.RegisterAll(Config);
        Engine.RaiseStateChanged();
    }

    // ── Système ──

    public bool AutoStartEnabled => AutoStart.IsEnabled();

    public void SetAutoStart(bool on) { AutoStart.Set(on); Engine.RaiseStateChanged(); }

    public bool IsElevated => WindowOps.IsProcessElevated();

    /// <summary>Crée (ou supprime, si déjà lancé en administrateur) la tâche de démarrage élevé, avec confirmation.</summary>
    public void ToggleElevatedTask(IWin32Window? owner)
    {
        if (WindowOps.IsProcessElevated() && AutoStart.IsElevatedTaskInstalled())
        {
            if (MessageBox.Show(owner, L.T("Supprimer le démarrage automatique en administrateur ?"), "SplitScreen", MessageBoxButtons.YesNo) == DialogResult.Yes)
                AutoStart.SetElevatedTask(false);
            Engine.RaiseStateChanged();
            return;
        }
        var answer = MessageBox.Show(owner,
            L.T("Windows empêche une application normale de déplacer les fenêtres lancées en administrateur.\n\nSplitScreen peut créer une tâche planifiée qui le lance en administrateur à chaque ouverture de session (une confirmation Windows va s'afficher). Relancez ensuite votre session ou démarrez la tâche.\n\nContinuer ?"),
            "SplitScreen", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes && AutoStart.SetElevatedTask(true))
            _ctx.Balloon("SplitScreen", L.T("Tâche créée : SplitScreen démarrera en administrateur à la prochaine session."), ToolTipIcon.Info);
        Engine.RaiseStateChanged();
    }

    public void OpenConfigFile()
    {
        if (!File.Exists(_ctx.ConfigPath)) _ctx.SaveConfig();
        WindowOps.OpenWithShell(_ctx.ConfigPath);
    }

    public void ReloadConfig() => _ctx.ReloadConfig();

    public void OpenLogs() => WindowOps.OpenWithShell(Log.Directory);

    public string ConfigPath => _ctx.ConfigPath;

    public void OpenMainWindow(string? page = null) => _ctx.OpenMainWindow(page);

    public void Exit() => _ctx.Exit();

    /// <summary>Texte d'aide des raccourcis (menu « Aide » et page Options).</summary>
    public string HelpText()
    {
        string K(HotkeyAction a) => KeyText(a) is { Length: > 0 } k ? k : L.T("(désactivé)");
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
                MaximizeMode.Button => L.T("Bouton à gauche de Réduire : agrandir dans la zone ; Agrandir (bouton, double-clic, Win+↑) : écran entier.\n"),
                MaximizeMode.Native => L.T("Agrandir (bouton, double-clic, Win+↑) : la fenêtre remplit seulement sa zone.\n"),
                _ => "",
            }) +
            (Config.FullscreenInZone ? L.T("F11 (plein écran) : la fenêtre remplit seulement sa zone.") : "");
    }
}
