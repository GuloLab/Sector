using SplitScreen.Core;

namespace SplitScreen.App.UI;

// ───────────────────────────── Raccourcis ─────────────────────────────

internal sealed class HotkeysPage : Page
{
    private readonly ListView _list;
    private readonly HotkeyBox _box;
    private readonly Label _msg;
    private readonly ComboBox _drag;
    private static readonly string[] DragKeys = ["Shift", "Ctrl", "Alt"];

    public HotkeysPage(SplitScreenContext ctx) : base(ctx)
    {
        var root = Root(fill: true);
        Add(root, Heading("Raccourcis"));
        Add(root, Hint("Sélectionnez une action, cliquez dans le champ puis appuyez sur la nouvelle combinaison. Elle s'applique aussitôt si elle est libre."));
        _list = Add(root, List(("Action", 320), ("Combinaison", 190), ("État", 260)), fill: true);
        _list.AccessibleName = "Raccourcis";
        foreach (HotkeyAction a in Enum.GetValues<HotkeyAction>())
            _list.Items.Add(new ListViewItem([HotkeyLabels.For(a), "", ""]) { Tag = a });
        _list.SelectedIndexChanged += (_, _) => { ShowSelected(); _msg!.Text = ""; };

        _box = new HotkeyBox { Width = 230, AccessibleName = "Nouvelle combinaison", Margin = new Padding(0, 2, 8, 0) };
        _box.CaptureStarted += Cmd.SuspendHotkeys;
        _box.CaptureEnded += Cmd.ResumeHotkeys;
        _box.Captured += OnCaptured;
        _box.Rejected += e => ShowMessage(_msg!, e, true);
        Add(root, Row(Inline("Nouvelle combinaison :"), _box,
            Btn("Désactiver", () => { if (Selected() is { } a) Apply(a, ""); }),
            Btn("Réinitialiser", () => { if (Selected() is { } a) { Cmd.ResetHotkey(a); ShowMessage(_msg!, "Raccourci par défaut rétabli.", false); } }),
            Btn("Tout réinitialiser…", () => { if (Confirm(FindForm()!, "Rétablir tous les raccourcis par défaut ?")) { Cmd.ResetAllHotkeys(); ShowMessage(_msg!, "Tous les raccourcis par défaut sont rétablis.", false); } })));
        _msg = Add(root, Message());

        _drag = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, AccessibleName = "Touche du glisser" };
        _drag.Items.AddRange(DragKeys);
        _drag.SelectedIndexChanged += (_, _) => { if (!Loading && _drag.SelectedItem is string k) Cmd.SetDragModifier(k); };
        Add(root, Row(Inline("Touche à maintenir pendant un glisser pour déposer dans une zone :"), _drag));
        Mount(root);
    }

    public override string Key => "hotkeys";
    public override string Title => "Raccourcis";
    public override string Glyph => "";

    private HotkeyAction? Selected() => _list.SelectedItems.Count > 0 ? (HotkeyAction)_list.SelectedItems[0].Tag! : null;

    protected override void OnReload()
    {
        var cfg = Ctx.Config;
        foreach (ListViewItem it in _list.Items)
        {
            var a = (HotkeyAction)it.Tag!;
            var configured = cfg.Hotkeys.GetValueOrDefault(a) ?? "";
            string state = configured.Length == 0 ? "désactivé"
                : Cmd.HotkeyProblems.TryGetValue(a, out var p) ? p
                : Cmd.EffectiveHotkeys.ContainsKey(a) ? "actif"
                : "inactif";
            it.SubItems[1].Text = Cmd.EffectiveHotkeys.TryGetValue(a, out var eff) ? eff : configured;
            it.SubItems[2].Text = state;
            it.ForeColor = state is "actif" or "désactivé" ? _list.ForeColor : Theme.Danger;
        }
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true;
        ShowSelected();
        _drag.SelectedItem = DragKeys.FirstOrDefault(k => k.Equals(cfg.DragModifier, StringComparison.OrdinalIgnoreCase)) ?? "Shift";
    }

    private void ShowSelected()
    {
        if (Selected() is { } a) _box.Value = Ctx.Config.Hotkeys.GetValueOrDefault(a) ?? "";
    }

    private void OnCaptured(Hotkey? hk)
    {
        if (Selected() is not { } a) return;
        if (hk is null) { Apply(a, ""); return; }
        var conflicts = Cmd.HotkeyConflictsFor(hk.Value, a, null);
        if (conflicts.Count > 0) { ShowMessage(_msg, string.Join(" ", conflicts) + " Choisissez une autre combinaison.", true); return; }
        Apply(a, hk.Value.ToString());
    }

    private void Apply(HotkeyAction a, string text)
    {
        _list.Focus(); // fin de capture : les raccourcis sont réenregistrés
        Cmd.SetHotkey(a, text);
        string problem = Cmd.HotkeyProblems.TryGetValue(a, out var p) ? p : "";
        if (text.Length == 0) ShowMessage(_msg, $"« {HotkeyLabels.For(a)} » : raccourci désactivé.", false);
        else if (problem.Length > 0) ShowMessage(_msg, $"« {text} » : {problem}.", true);
        else ShowMessage(_msg, $"« {HotkeyLabels.For(a)} » : {text} enregistré.", false);
    }
}

// ───────────────────────────── Règles par application ─────────────────────────────

internal sealed class RulesPage : Page
{
    private readonly ListView _list;
    private readonly TextBox _process, _class, _title;
    private readonly RadioButton _zone, _ignore;
    private readonly ComboBox _monitor;
    private readonly FlowLayoutPanel _zones;
    private readonly CheckBox _maximize;
    private readonly Label _msg, _test;
    private readonly ListBox _ignored;
    private readonly TextBox _ignoredText;
    private readonly ContextMenuStrip _fromWindow = new(), _ignoreFromWindow = new();
    private readonly TableLayoutPanel _editor;
    /// <summary>Copie en cours d'édition ; recopiée dans la configuration dès qu'elle est valide.</summary>
    private WindowRule? _draft;
    private int _draftIndex = -1;

    public RulesPage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading("Règles par application"));
        Add(root, Hint("Une règle place automatiquement les nouvelles fenêtres d'une application dans une zone, ou demande de ne jamais la gérer."));
        _list = Add(root, List(("Application", 170), ("Classe", 150), ("Titre contient", 140), ("Action", 260)));
        _list.Height = 170;
        _list.AccessibleName = "Règles";
        _list.SelectedIndexChanged += (_, _) => { if (!Loading) Edit(_list.SelectedItems.Count > 0 ? (int)_list.SelectedItems[0].Tag! : -1); };

        var fromBtn = Btn("Ajouter depuis une fenêtre ouverte ▾", () => { });
        fromBtn.Click += (_, _) => ShowWindowsMenu(_fromWindow, fromBtn, w =>
        {
            var rule = Cmd.RuleFromWindow(w.Handle, ignore: false);
            rule.ClassName = null;
            Cmd.AddRule(rule);
            Edit(Ctx.Config.Rules.Count - 1);
            ShowMessage(_msg!, $"Règle ajoutée pour {rule.Process} (zone actuelle de la fenêtre). Ajustez-la ci-dessous.", false);
        });
        Add(root, Row(fromBtn, Btn("Ajouter à la main", NewDraft), Btn("Supprimer la règle…", DeleteSelected), Btn("Tester : fenêtres correspondantes", TestDraft)));

        _editor = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Card, Padding = new Padding(12), Margin = new Padding(0, 4, 0, 4) };
        _editor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _editor.SuspendLayout(); // repris par Mount
        _process = Field("Exécutable :", "Exécutable, par exemple outlook.exe");
        _class = Field("Classe de fenêtre (facultatif) :", "Classe de fenêtre, facultatif");
        _title = Field("Titre contient (facultatif) :", "Le titre contient, facultatif");
        _zone = new RadioButton { Text = "Placer dans une zone", AutoSize = true, Margin = new Padding(0, 3, 16, 3) };
        _ignore = new RadioButton { Text = "Ne jamais gérer cette application", AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        _zone.CheckedChanged += (_, _) => DraftChanged();
        _ignore.CheckedChanged += (_, _) => DraftChanged();
        EditorRow("Action :", Row(_zone, _ignore));
        _monitor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, AccessibleName = "Écran" };
        _monitor.SelectedIndexChanged += (_, _) => { if (!Loading) { BuildZoneBoxes(); DraftChanged(); } };
        EditorRow("Écran :", _monitor);
        _zones = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 2, 0, 2), AccessibleName = "Zones" };
        EditorRow("Zones (plusieurs = étirée) :", _zones);
        _maximize = new CheckBox { Text = "Agrandie dans la zone", AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        _maximize.CheckedChanged += (_, _) => DraftChanged();
        EditorRow("", _maximize);
        _process.TextChanged += (_, _) => DraftChanged();
        _class.TextChanged += (_, _) => DraftChanged();
        _title.TextChanged += (_, _) => DraftChanged();
        Add(root, _editor);
        _msg = Add(root, Message());
        _test = Add(root, Hint(""));

        Add(root, Section("Applications ignorées"));
        Add(root, Hint("SplitScreen ne touche jamais aux fenêtres de ces exécutables (en plus des règles « ne jamais gérer »)."));
        _ignored = new ListBox { Height = 110, IntegralHeight = false, AccessibleName = "Applications ignorées", Margin = new Padding(0, 4, 0, 4) };
        Add(root, _ignored);
        _ignoredText = new TextBox { Width = 200, AccessibleName = "Exécutable à ignorer", PlaceholderText = "obs64.exe", Margin = new Padding(0, 2, 8, 0) };
        var ignoreBtn = Btn("Depuis une fenêtre ▾", () => { });
        ignoreBtn.Click += (_, _) => ShowWindowsMenu(_ignoreFromWindow, ignoreBtn, w => AddIgnored(w.Process));
        Add(root, Row(_ignoredText, Btn("Ajouter", () => AddIgnored(_ignoredText.Text)), ignoreBtn,
            Btn("Retirer", () => { if (_ignored.SelectedItem is string p) Cmd.RemoveIgnoredProcess(p); })));
        Mount(root);
    }

    public override string Key => "rules";
    public override string Title => "Règles par application";
    public override string Glyph => "";

    private TextBox Field(string label, string accessible)
    {
        var t = new TextBox { Width = 320, AccessibleName = accessible, Margin = new Padding(0, 2, 0, 2) };
        EditorRow(label, t);
        return t;
    }

    private void EditorRow(string label, Control c)
    {
        _editor.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 6, 12, 0) });
        _editor.Controls.Add(c);
    }

    private void ShowWindowsMenu(ContextMenuStrip menu, Control anchor, Action<OpenWindow> pick)
    {
        menu.Items.Clear();
        var windows = Cmd.OpenWindows();
        if (windows.Count == 0) menu.Items.Add(new ToolStripMenuItem("(aucune fenêtre)") { Enabled = false });
        foreach (var w in windows) menu.Items.Add(w.ToString(), null, (_, _) => pick(w));
        menu.Show(anchor, new Point(0, anchor.Height));
    }

    protected override void OnReload()
    {
        var rules = Ctx.Config.Rules;
        _list.BeginUpdate();
        _list.Items.Clear();
        for (int i = 0; i < rules.Count; i++)
        {
            var r = rules[i];
            _list.Items.Add(new ListViewItem([r.Process, r.ClassName ?? "", r.TitleContains ?? "", RuleLogic.ActionText(r)]) { Tag = i });
        }
        _list.EndUpdate();
        if (_draftIndex >= rules.Count) { _draftIndex = -1; _draft = null; }
        if (_draftIndex >= 0) _list.Items[_draftIndex].Selected = true;

        var monitors = Ctx.Engine.MonitorStates.OrderBy(m => m.Info.Number).ToList();
        int want = _draft?.Monitor ?? 1;
        _monitor.Items.Clear();
        int max = Math.Max(monitors.Count, want);
        for (int n = 1; n <= max; n++)
        {
            var m = monitors.FirstOrDefault(x => x.Info.Number == n);
            _monitor.Items.Add(m is null ? $"Écran {n} (absent)" : m.Label);
        }
        if (!_process.Focused && !_class.Focused && !_title.Focused) LoadDraftIntoEditor();

        _ignored.Items.Clear();
        foreach (var p in Ctx.Config.IgnoredProcesses) _ignored.Items.Add(p);
    }

    private void Edit(int index)
    {
        _draftIndex = index;
        _draft = index >= 0 && index < Ctx.Config.Rules.Count ? RuleLogic.Clone(Ctx.Config.Rules[index]) : null;
        _msg.Text = _test.Text = "";
        Reload();
    }

    private void NewDraft()
    {
        _list.SelectedItems.Clear();
        _draftIndex = -1;
        _draft = new WindowRule { Process = "", Monitor = 1, Zones = [1] };
        Reload();
        _process.Focus();
        ShowMessage(_msg, "Nouvelle règle : indiquez l'exécutable ; elle est enregistrée dès qu'elle est complète.", false);
    }

    private void LoadDraftIntoEditor()
    {
        bool was = Loading;
        Loading = true;
        try
        {
            _editor.Enabled = _draft is not null;
            var d = _draft ?? new WindowRule { Process = "" };
            _process.Text = d.Process;
            _class.Text = d.ClassName ?? "";
            _title.Text = d.TitleContains ?? "";
            _zone.Checked = d.Action == RuleAction.Zone;
            _ignore.Checked = d.Action == RuleAction.Ignore;
            _monitor.SelectedIndex = Math.Clamp(d.Monitor - 1, 0, Math.Max(0, _monitor.Items.Count - 1));
            _maximize.Checked = d.Maximize;
            BuildZoneBoxes();
            UpdateEnabled();
        }
        finally { Loading = was; }
    }

    private void BuildZoneBoxes()
    {
        bool was = Loading;
        Loading = true;
        try
        {
            int monitorNumber = _monitor.SelectedIndex + 1;
            int count = MonitorByNumber(monitorNumber) is { } m && !m.Layout.IsFull ? m.Layout.Zones.Count : 4;
            var selected = _draft?.Zones ?? [];
            count = Math.Clamp(Math.Max(count, selected.DefaultIfEmpty(1).Max()), 1, 9);
            _zones.Controls.Clear();
            for (int z = 1; z <= count; z++)
            {
                var cb = new CheckBox { Text = z.ToString(), AutoSize = true, Checked = selected.Contains(z), Margin = new Padding(0, 3, 10, 3), AccessibleName = $"Zone {z}" };
                cb.CheckedChanged += (_, _) => DraftChanged();
                _zones.Controls.Add(cb);
            }
        }
        finally { Loading = was; }
    }

    private void UpdateEnabled()
    {
        bool zone = _zone.Checked;
        _monitor.Enabled = _zones.Enabled = _maximize.Enabled = zone;
    }

    private void DraftChanged()
    {
        UpdateEnabled();
        if (Loading || _draft is null) return;
        _draft.Process = RuleLogic.NormalizeProcess(_process.Text);
        _draft.ClassName = string.IsNullOrWhiteSpace(_class.Text) ? null : _class.Text.Trim();
        _draft.TitleContains = string.IsNullOrWhiteSpace(_title.Text) ? null : _title.Text.Trim();
        _draft.Action = _ignore.Checked ? RuleAction.Ignore : RuleAction.Zone;
        _draft.Monitor = Math.Max(1, _monitor.SelectedIndex + 1);
        _draft.Zones = _zones.Controls.OfType<CheckBox>().Where(c => c.Checked).Select(c => int.Parse(c.Text)).ToList();
        _draft.Maximize = _maximize.Checked;
        var errors = RuleLogic.Validate(_draft);
        if (errors.Count > 0) { ShowMessage(_msg, string.Join(" ", errors) + " (non enregistrée)", true); return; }
        if (_draftIndex >= 0 && _draftIndex < Ctx.Config.Rules.Count) Ctx.Config.Rules[_draftIndex] = RuleLogic.Clone(_draft);
        else { Ctx.Config.Rules.Add(RuleLogic.Clone(_draft)); _draftIndex = Ctx.Config.Rules.Count - 1; }
        Cmd.UpdateRule(Ctx.Config.Rules[_draftIndex]);
        ShowMessage(_msg, "Règle enregistrée : " + RuleLogic.Describe(_draft) + ".", false);
    }

    private void DeleteSelected()
    {
        if (_draftIndex < 0 || _draftIndex >= Ctx.Config.Rules.Count) return;
        var r = Ctx.Config.Rules[_draftIndex];
        if (!Confirm(FindForm()!, $"Supprimer la règle « {RuleLogic.Describe(r)} » ?")) return;
        _draft = null;
        _draftIndex = -1;
        Cmd.DeleteRule(r);
        ShowMessage(_msg, "Règle supprimée.", false);
    }

    private void TestDraft()
    {
        if (_draft is null || string.IsNullOrWhiteSpace(_draft.Process)) { _test.Text = "Sélectionnez ou créez d'abord une règle."; return; }
        var matches = Cmd.MatchingWindows(_draft);
        _test.Text = matches.Count == 0
            ? "Aucune fenêtre ouverte ne correspond à cette règle."
            : $"{matches.Count} fenêtre(s) correspondent : " + string.Join(" · ", matches.Take(6).Select(m => m.Title.Length > 50 ? m.Title[..50] + "…" : m.Title));
        _test.AccessibleName = _test.Text;
    }

    private void AddIgnored(string text)
    {
        if (!Cmd.AddIgnoredProcess(text)) { ShowMessage(_msg, "Nom d'exécutable invalide (ex. obs64.exe, sans chemin).", true); return; }
        _ignoredText.Text = "";
        ShowMessage(_msg, $"{RuleLogic.NormalizeProcess(text)} ajouté aux applications ignorées.", false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _fromWindow.Dispose(); _ignoreFromWindow.Dispose(); }
        base.Dispose(disposing);
    }
}

// ───────────────────────────── Espaces de travail ─────────────────────────────

internal sealed class WorkspacesPage : Page
{
    private readonly ListView _list, _detail;
    private readonly HotkeyBox _hotkey;
    private readonly Label _msg;
    private readonly Button _restore, _replace, _rename, _delete, _clearKey;

    public WorkspacesPage(SplitScreenContext ctx) : base(ctx)
    {
        var root = Root(fill: true);
        Add(root, Heading("Espaces de travail"));
        Add(root, Hint("Un espace mémorise la place de chaque fenêtre ouverte. Restaurez-le d'un clic ou par son raccourci."));
        _list = Add(root, List(("Nom", 240), ("Fenêtres", 90), ("Raccourci", 190), ("État", 200)), fill: true);
        _list.AccessibleName = "Espaces de travail";
        _list.SelectedIndexChanged += (_, _) => { if (!Loading) { ShowDetail(); _msg!.Text = ""; } };
        _list.ItemActivate += (_, _) => Restore();
        _restore = Btn("Restaurer", Restore);
        _replace = Btn("Remplacer par l'espace actuel", Replace);
        _rename = Btn("Renommer…", Rename);
        _delete = Btn("Supprimer…", Delete);
        Add(root, Row(Btn("Enregistrer l'espace actuel…", SaveCurrent), _restore, _replace, _rename, _delete));
        _hotkey = new HotkeyBox { Width = 230, AccessibleName = "Raccourci de l'espace", Margin = new Padding(0, 2, 8, 0) };
        _hotkey.CaptureStarted += Cmd.SuspendHotkeys;
        _hotkey.CaptureEnded += Cmd.ResumeHotkeys;
        _hotkey.Captured += OnCaptured;
        _hotkey.Rejected += e => ShowMessage(_msg!, e, true);
        _clearKey = Btn("Effacer", () => { if (Selected() is { } s) { Cmd.SetSnapshotHotkey(s, null); ShowMessage(_msg!, "Raccourci effacé.", false); } });
        Add(root, Row(Inline("Raccourci :"), _hotkey, _clearKey));
        _msg = Add(root, Message());
        Add(root, Section("Fenêtres mémorisées"));
        _detail = Add(root, List(("Application", 150), ("Titre", 320), ("Écran", 90), ("Emplacement", 200)), fill: true);
        _detail.AccessibleName = "Fenêtres mémorisées";
        Mount(root);
    }

    public override string Key => "workspaces";
    public override string Title => "Espaces de travail";
    public override string Glyph => "";

    private Snapshot? Selected() => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as Snapshot : null;

    protected override void OnReload()
    {
        var keep = Selected();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var s in Ctx.Config.Snapshots)
        {
            string state = string.IsNullOrEmpty(s.Hotkey) ? "" : Cmd.SnapshotHotkeyProblems.TryGetValue(s.Name, out var p) ? p : "actif";
            var it = new ListViewItem([s.Name, s.Entries.Count.ToString(), s.Hotkey ?? "", state]) { Tag = s };
            if (state.Length > 0 && state != "actif") it.ForeColor = Theme.Danger;
            _list.Items.Add(it);
            if (ReferenceEquals(s, keep)) it.Selected = true;
        }
        _list.EndUpdate();
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true;
        ShowDetail();
    }

    private void ShowDetail()
    {
        var s = Selected();
        _restore.Enabled = _replace.Enabled = _rename.Enabled = _delete.Enabled = _hotkey.Enabled = _clearKey.Enabled = s is not null;
        _hotkey.Value = s?.Hotkey ?? "";
        _detail.BeginUpdate();
        _detail.Items.Clear();
        if (s is not null)
            foreach (var e in s.Entries)
            {
                var mon = Ctx.Engine.MonitorStates.FirstOrDefault(m => m.Id == e.MonitorId);
                _detail.Items.Add(new ListViewItem([e.Process, e.Title, mon is null ? "absent" : $"Écran {mon.Info.Number}", SnapshotOps.Placement(e)]));
            }
        _detail.EndUpdate();
    }

    private void SaveCurrent()
    {
        var name = TextPrompt.Ask(FindForm(), "Enregistrer l'espace de travail", "Nom de l'espace (ex. « Dev ») :", $"Espace {Ctx.Config.Snapshots.Count + 1}");
        if (name is null) return;
        if (SnapshotOps.NameTaken(Ctx.Config, name) && !Confirm(FindForm()!, $"L'espace « {name} » existe déjà. Le remplacer ?")) return;
        var snap = Cmd.SaveSnapshot(name, null);
        foreach (ListViewItem it in _list.Items) it.Selected = ReferenceEquals(it.Tag, snap);
        ShowMessage(_msg, $"Espace « {snap.Name} » enregistré ({snap.Entries.Count} fenêtres). Ajoutez-lui un raccourci si besoin.", false);
    }

    private void Restore()
    {
        if (Selected() is not { } s) return;
        int n = Cmd.RestoreSnapshot(s);
        ShowMessage(_msg, $"Espace « {s.Name} » restauré : {n} fenêtre(s) replacée(s).", false);
    }

    private void Replace()
    {
        if (Selected() is not { } s || !Confirm(FindForm()!, $"Remplacer « {s.Name} » par la disposition actuelle des fenêtres ?")) return;
        Cmd.ReplaceSnapshot(s);
        ShowMessage(_msg, $"Espace « {s.Name} » mis à jour ({s.Entries.Count} fenêtres).", false);
    }

    private void Rename()
    {
        if (Selected() is not { } s) return;
        var name = TextPrompt.Ask(FindForm(), "Renommer l'espace", "Nouveau nom :", s.Name);
        if (name is null) return;
        if (!Cmd.RenameSnapshot(s, name)) ShowMessage(_msg, $"Un autre espace s'appelle déjà « {name} ».", true);
    }

    private void Delete()
    {
        if (Selected() is not { } s || !Confirm(FindForm()!, $"Supprimer l'espace de travail « {s.Name} » ?")) return;
        Cmd.DeleteSnapshot(s);
        ShowMessage(_msg, $"Espace « {s.Name} » supprimé.", false);
    }

    private void OnCaptured(Hotkey? hk)
    {
        if (Selected() is not { } s) return;
        if (hk is null) { _list.Focus(); Cmd.SetSnapshotHotkey(s, null); ShowMessage(_msg, "Raccourci effacé.", false); return; }
        var conflicts = Cmd.HotkeyConflictsFor(hk.Value, null, s);
        if (conflicts.Count > 0) { ShowMessage(_msg, string.Join(" ", conflicts) + " Choisissez une autre combinaison.", true); return; }
        _list.Focus();
        Cmd.SetSnapshotHotkey(s, hk.Value.ToString());
        ShowMessage(_msg, $"Raccourci {hk.Value} enregistré pour « {s.Name} ».", false);
    }
}
