using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App.UI;

// ───────────────────────────── Raccourcis ─────────────────────────────

internal sealed class HotkeysPage : Page
{
    private readonly ListView _list;
    private readonly Dictionary<HotkeyAction, ListViewItem> _items = new();
    private readonly SearchBox _filter;
    private readonly HotkeyBox _box;
    private readonly InfoBar _msg;
    private readonly ComboBox _drag;
    private static readonly string[] DragKeys = ["Shift", "Ctrl", "Alt"];

    public HotkeysPage(SplitScreenContext ctx) : base(ctx)
    {
        var root = Root(fill: true);
        _filter = new SearchBox(L.T("Filtrer par action ou touche")) { Width = 280 };
        _filter.Box.TextChanged += (_, _) => Fill();
        Add(root, Header(L.T("Raccourcis"), _filter,
            Btn(L.T("Tout réinitialiser…"), () => { if (Confirm(FindForm()!, L.T("Rétablir tous les raccourcis par défaut ?"))) { Cmd.ResetAllHotkeys(); ShowMessage(_msg!, L.T("Tous les raccourcis par défaut sont rétablis."), false); } }, glyph: Glyphs.Refresh)));

        var basics = Card();
        var mod = new KeyCapsView();
        mod.SetCombo(DefaultHotkeys.Mod);
        Add(basics, new SettingRow(L.T("Mod : touches communes aux raccourcis"), L.T("Chaque raccourci de SplitScreen commence par ces touches."), mod, divider: false));
        _drag = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, AccessibleName = L.T("Touche du glisser") };
        _drag.Items.AddRange(DragKeys);
        _drag.SelectedIndexChanged += (_, _) => { if (!Loading && _drag.SelectedItem is string k) Cmd.SetDragModifier(k); };
        Add(basics, new SettingRow(L.T("Touche à maintenir pendant un glisser"), L.T("Pour déposer une fenêtre dans une zone avec la souris."), _drag));
        Add(root, basics);
        _msg = Add(root, Message());

        var card = Card(hint: L.T("Sélectionnez une action, cliquez dans « Nouvelle combinaison » puis appuyez sur les touches. Elle s'applique aussitôt si elle est libre ; Échap annule."), fill: true);
        _list = Add(card, List((L.T("Action"), 400), (L.T("Combinaison"), 190), (L.T("État"), 200)), fill: true);
        _list.AccessibleName = L.T("Raccourcis");
        // Groupes en lignes d'en-tête dessinées par l'application : les groupes natifs de la liste gardent un
        // titre bleu foncé illisible en mode sombre, et Windows ne permet pas d'en changer la couleur.
        foreach (HotkeyAction a in Enum.GetValues<HotkeyAction>())
            _items[a] = new ListViewItem([HotkeyLabels.For(a), "", ""]) { Tag = a };
        _list.SelectedIndexChanged += (_, _) => { SkipHeader(); ShowSelected(); _msg!.Text = ""; };

        _box = new HotkeyBox { Width = 260, AccessibleName = L.T("Nouvelle combinaison"), Margin = new Padding(0, 2, 8, 0) };
        _box.CaptureStarted += Cmd.SuspendHotkeys;
        _box.CaptureEnded += Cmd.ResumeHotkeys;
        _box.Captured += OnCaptured;
        _box.Rejected += e => _msg!.Show(e, InfoBar.Kind.Warning);
        Add(card, Row(Inline(L.T("Nouvelle combinaison :")), new FieldFrame(_box),
            Btn(L.T("Désactiver"), () => { if (Selected() is { } a) Apply(a, ""); }),
            Btn(L.T("Réinitialiser"), () => { if (Selected() is { } a) { Cmd.ResetHotkey(a); ShowMessage(_msg!, L.T("Raccourci par défaut rétabli."), false); } })));
        Add(root, card, fill: true);
        Mount(root);
        Fill();
    }

    public override string Key => "hotkeys";
    public override string Title => L.T("Raccourcis");
    public override string Glyph => "";

    private HotkeyAction? Selected() => _list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is HotkeyAction a ? a : null;

    private int _lastIndex;

    /// <summary>Une ligne d'en-tête n'est pas sélectionnable : on passe à l'action voisine, dans le sens du déplacement.</summary>
    private void SkipHeader()
    {
        if (_list.SelectedIndices.Count == 0) return;
        int i = _list.SelectedIndices[0];
        if (_list.Items[i].Tag is string)
        {
            int j = i < _lastIndex && i > 0 ? i - 1 : i + 1;
            if (j >= _list.Items.Count || _list.Items[j].Tag is string) j = i + 1 < _list.Items.Count ? i + 1 : i - 1;
            if (j >= 0 && j < _list.Items.Count) { _list.Items[j].Selected = _list.Items[j].Focused = true; _list.Items[j].EnsureVisible(); }
            return;
        }
        _lastIndex = i;
    }

    /// <summary>Affiche les actions qui correspondent au filtre (libellé ou combinaison, sans casse ni accents).</summary>
    private void Fill()
    {
        var q = SettingsSearch.Fold(_filter.Box.Text);
        var keep = Selected();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var group in HotkeyLabels.Groups)
        {
            var shown = _items.Where(p => HotkeyLabels.GroupOf(p.Key) == group && (q.Length == 0 ||
                SettingsSearch.Fold(p.Value.Text).Contains(q) || SettingsSearch.Fold(p.Value.SubItems[1].Text).Contains(q))).ToList();
            if (shown.Count == 0) continue;
            _list.Items.Add(new ListViewItem([group.ToUpperInvariant(), "", ""]) { Tag = group, Font = Theme.SmallBold, ForeColor = Theme.Muted });
            foreach (var (_, it) in shown) _list.Items.Add(it);
        }
        _list.EndUpdate();
        if (keep is { } k && _list.Items.Contains(_items[k])) _items[k].Selected = true;
        else if (_list.Items.Count > 1) _list.Items[1].Selected = true;
    }

    protected override void OnReload()
    {
        var cfg = Ctx.Config;
        foreach (var (a, it) in _items)
        {
            var configured = cfg.Hotkeys.GetValueOrDefault(a) ?? "";
            string state = configured.Length == 0 ? L.T("désactivé")
                : Cmd.HotkeyProblems.TryGetValue(a, out var p) ? p
                : Cmd.EffectiveHotkeys.ContainsKey(a) ? L.T("actif")
                : L.T("inactif");
            string combo = Cmd.EffectiveHotkeys.TryGetValue(a, out var eff) ? eff : configured;
            it.SubItems[1].Text = string.Join(" + ", HotkeyLabels.KeyCaps(combo));
            it.SubItems[2].Text = state;
            it.ForeColor = state == L.T("actif") ? Theme.Text : state == L.T("désactivé") ? Theme.Muted : Theme.Danger;
        }
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 1) _list.Items[1].Selected = true;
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
        if (conflicts.Count > 0) { _msg.Show(L.F("{0} Choisissez une autre combinaison.", string.Join(" ", conflicts)), InfoBar.Kind.Warning); return; }
        Apply(a, hk.Value.ToString());
    }

    private void Apply(HotkeyAction a, string text)
    {
        _list.Focus(); // fin de capture : les raccourcis sont réenregistrés
        Cmd.SetHotkey(a, text);
        string problem = Cmd.HotkeyProblems.TryGetValue(a, out var p) ? p : "";
        if (text.Length == 0) ShowMessage(_msg, L.F("« {0} » : raccourci désactivé.", HotkeyLabels.For(a)), false);
        else if (problem.Length > 0) _msg.Show(L.F("« {0} » : {1}.", text, problem), InfoBar.Kind.Warning);
        else ShowMessage(_msg, L.F("« {0} » : {1} enregistré.", HotkeyLabels.For(a), text), false);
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
    private readonly InfoBar _msg;
    private readonly Label _test;
    private readonly ListBox _ignored;
    private readonly TextBox _ignoredText;
    private readonly ContextMenuStrip _fromWindow = new(), _ignoreFromWindow = new();
    private readonly TableLayoutPanel _editor;
    /// <summary>Copie en cours d'édition ; recopiée dans la configuration dès qu'elle est valide.</summary>
    private WindowRule? _draft;
    /// <summary>Règle de la configuration que le brouillon remplace ; null pour une nouvelle règle.</summary>
    private WindowRule? _edited;

    public RulesPage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading(L.T("Règles par application")));

        var rules = Card(L.T("Règles"), L.T("Une règle place automatiquement les nouvelles fenêtres d'une application dans une zone, ou demande de ne jamais la gérer."));
        _list = Add(rules, List((L.T("Application"), 170), (L.T("Classe"), 150), (L.T("Titre contient"), 140), (L.T("Action"), 260)));
        _list.Height = 170;
        _list.AccessibleName = L.T("Règles");
        _list.SelectedIndexChanged += (_, _) => { if (!Loading) Edit(_list.SelectedItems.Count > 0 ? (int)_list.SelectedItems[0].Tag! : -1); };

        var fromBtn = Btn(L.T("Ajouter depuis une fenêtre ouverte ▾"), () => { }, primary: true, glyph: Glyphs.Add);
        fromBtn.Click += (_, _) => ShowWindowsMenu(_fromWindow, fromBtn, w =>
        {
            var rule = Cmd.RuleFromWindow(w.Handle, ignore: false);
            rule.ClassName = null;
            Cmd.AddRule(rule);
            Edit(Ctx.Config.Rules.Count - 1);
            ShowMessage(_msg!, L.F("Règle ajoutée pour {0} (zone actuelle de la fenêtre). Ajustez-la ci-dessous.", rule.Process), false);
        });
        Add(rules, Row(fromBtn, Btn(L.T("Ajouter à la main"), NewDraft), Btn(L.T("Tester : fenêtres correspondantes"), TestDraft),
            Btn(L.T("Supprimer la règle…"), DeleteSelected, danger: true, glyph: Glyphs.Delete)));
        _test = Add(rules, Hint(""));
        _test.Visible = false; // vide, il réserverait une ligne sous les boutons
        _test.TextChanged += (_, _) => _test.Visible = _test.Text.Length > 0;
        Add(root, rules);
        _msg = Add(root, Message());

        var edit = Card(L.T("Règle sélectionnée"), L.T("Les modifications sont enregistrées dès que la règle est complète."));
        _editor = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Card, Margin = new Padding(0, 4, 0, 0) };
        _editor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _editor.SuspendLayout(); // repris par Mount
        _process = Field(L.T("Exécutable"), L.F("Exécutable, par exemple {0}", RuleLogic.ExampleProcess()));
        _class = Field(L.T("Classe de fenêtre (facultatif)"), L.T("Classe de fenêtre, facultatif"));
        _title = Field(L.T("Titre contient (facultatif)"), L.T("Le titre contient, facultatif"));
        _zone = new RadioButton { Text = L.T("Placer dans une zone"), AutoSize = true, Margin = new Padding(0, 3, 16, 3) };
        _ignore = new RadioButton { Text = L.T("Ne jamais gérer cette application"), AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        _zone.CheckedChanged += (_, _) => DraftChanged();
        _ignore.CheckedChanged += (_, _) => DraftChanged();
        EditorRow(L.T("Action"), Row(_zone, _ignore));
        _monitor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, AccessibleName = L.T("Écran") };
        _monitor.SelectedIndexChanged += (_, _) => { if (!Loading) { BuildZoneBoxes(); DraftChanged(); } };
        EditorRow(L.T("Écran"), _monitor);
        _zones = new WrapPanel { Margin = new Padding(0, 2, 0, 2), AccessibleName = L.T("Zones") };
        EditorRow(L.T("Zones (plusieurs = étirée)"), _zones);
        _maximize = new CheckBox { Text = L.T("Agrandie dans la zone"), AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        _maximize.CheckedChanged += (_, _) => DraftChanged();
        EditorRow("", _maximize);
        _process.TextChanged += (_, _) => DraftChanged();
        _class.TextChanged += (_, _) => DraftChanged();
        _title.TextChanged += (_, _) => DraftChanged();
        Add(edit, _editor);
        Add(root, edit);

        var ignored = Card(L.T("Applications ignorées"), L.T("SplitScreen ne touche jamais aux fenêtres de ces exécutables (en plus des règles « ne jamais gérer »)."));
        _ignored = new ListBox { Height = 110, IntegralHeight = false, AccessibleName = L.T("Applications ignorées"), Margin = new Padding(0, 4, 0, 4), BorderStyle = BorderStyle.FixedSingle };
        Add(ignored, _ignored);
        _ignoredText = new TextBox { Width = 200, AccessibleName = L.T("Exécutable à ignorer"), PlaceholderText = "obs64.exe", Margin = new Padding(0, 5, 8, 0) };
        var ignoreBtn = Btn(L.T("Depuis une fenêtre ▾"), () => { });
        ignoreBtn.Click += (_, _) => ShowWindowsMenu(_ignoreFromWindow, ignoreBtn, w => AddIgnored(w.Process));
        Add(ignored, Row(new FieldFrame(_ignoredText), Btn(L.T("Ajouter"), () => AddIgnored(_ignoredText.Text), glyph: Glyphs.Add), ignoreBtn,
            Btn(L.T("Retirer"), () => { if (_ignored.SelectedItem is string p) Cmd.RemoveIgnoredProcess(p); }, glyph: Glyphs.Delete)));
        Add(root, ignored);
        Mount(root);
        FluentMenu.Apply(_fromWindow);
        FluentMenu.Apply(_ignoreFromWindow);
    }

    public override string Key => "rules";
    public override string Title => L.T("Règles par application");
    public override string Glyph => "";

    private TextBox Field(string label, string accessible)
    {
        var t = new TextBox { Width = 320, AccessibleName = accessible, Margin = new Padding(0, 3, 0, 3) };
        EditorRow(label, new FieldFrame(t));
        return t;
    }

    private void EditorRow(string label, Control c)
    {
        _editor.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 7, 16, 0) });
        // Rangée qui passe à la ligne : étirée, sa hauteur suit sa largeur réelle (sinon le tableau la mesure plus
        // étroite, sur deux lignes, et laisse la différence vide sous sa dernière ligne).
        if (c is WrapPanel) c.Dock = DockStyle.Fill;
        _editor.Controls.Add(c);
    }

    private void ShowWindowsMenu(ContextMenuStrip menu, Control anchor, Action<OpenWindow> pick)
    {
        menu.Items.Clear();
        var windows = Cmd.OpenWindows();
        if (windows.Count == 0) menu.Items.Add(new ToolStripMenuItem(L.T("(aucune fenêtre)")) { Enabled = false });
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
        if (_edited is not null && !rules.Contains(_edited)) _edited = _draft = null; // supprimée ailleurs
        if (_edited is not null) _list.Items[rules.IndexOf(_edited)].Selected = true;

        var monitors = Ctx.Engine.MonitorStates.OrderBy(m => m.Info.Number).ToList();
        int want = _draft?.Monitor ?? 1;
        _monitor.Items.Clear();
        int max = Math.Max(monitors.Count, want);
        for (int n = 1; n <= max; n++)
        {
            var m = monitors.FirstOrDefault(x => x.Info.Number == n);
            _monitor.Items.Add(m is null ? L.F("Écran {0} (absent)", n) : m.Label);
        }
        _monitor.SelectedIndex = Math.Clamp(want - 1, 0, max - 1); // vidée ci-dessus
        if (_draft is null || (!_process.Focused && !_class.Focused && !_title.Focused)) LoadDraftIntoEditor(); // ne pas remplacer le texte en cours de frappe

        _ignored.Items.Clear();
        foreach (var p in Ctx.Config.IgnoredProcesses) _ignored.Items.Add(p);
    }

    private void Edit(int index)
    {
        _edited = Ctx.Config.Rules.ElementAtOrDefault(index);
        _draft = _edited is null ? null : RuleLogic.Clone(_edited);
        _msg.Text = _test.Text = "";
        Reload();
    }

    private void NewDraft()
    {
        _list.SelectedItems.Clear();
        _edited = null;
        _draft = new WindowRule { Process = "", Monitor = 1, Zones = [1] };
        Reload();
        _process.Focus();
        ShowMessage(_msg, L.T("Nouvelle règle : indiquez l'exécutable ; elle est enregistrée dès qu'elle est complète."), false);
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
                var cb = new CheckBox { Text = z.ToString(), AutoSize = true, Checked = selected.Contains(z), Margin = new Padding(0, 3, 10, 3), AccessibleName = L.F("Zone {0}", z) };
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
        if (errors.Count > 0) { _msg.Show(L.F("{0} (non enregistrée)", string.Join(" ", errors)), InfoBar.Kind.Warning); return; }
        if (RuleLogic.Store(Ctx.Config, _edited, _draft) is not { } stored) { Edit(-1); return; } // supprimée entre-temps
        _edited = stored;
        Cmd.UpdateRule(stored);
        ShowMessage(_msg, L.F("Règle enregistrée : {0}.", RuleLogic.Describe(_draft)), false);
    }

    private void DeleteSelected()
    {
        if (_edited is not { } r) return;
        if (!Confirm(FindForm()!, L.F("Supprimer la règle « {0} » ?", RuleLogic.Describe(r)))) return;
        _edited = _draft = null;
        Cmd.DeleteRule(r);
        ShowMessage(_msg, L.T("Règle supprimée."), false);
    }

    private void TestDraft()
    {
        if (_draft is null || string.IsNullOrWhiteSpace(_draft.Process)) { _test.Text = L.T("Sélectionnez ou créez d'abord une règle."); return; }
        var matches = Cmd.MatchingWindows(_draft);
        _test.Text = matches.Count == 0
            ? L.T("Aucune fenêtre ouverte ne correspond à cette règle.")
            : L.F("{0} fenêtre(s) correspondent : {1}", matches.Count, string.Join(" · ", matches.Take(6).Select(m => m.Title.Length > 50 ? m.Title[..50] + "…" : m.Title)));
        _test.AccessibleName = _test.Text;
    }

    private void AddIgnored(string text)
    {
        if (!Cmd.AddIgnoredProcess(text)) { ShowMessage(_msg, L.F("Nom d'exécutable invalide (ex. {0}, sans chemin).", "obs64.exe"), true); return; }
        _ignoredText.Text = "";
        ShowMessage(_msg, L.F("{0} ajouté aux applications ignorées.", RuleLogic.NormalizeProcess(text)), false);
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
    private readonly InfoBar _msg;
    private readonly FluentButton _restore, _replace, _rename, _delete, _clearKey;

    public WorkspacesPage(SplitScreenContext ctx) : base(ctx)
    {
        var root = Root(fill: true);
        Add(root, Header(L.T("Espaces de travail"), Btn(L.T("Enregistrer l'espace actuel…"), SaveCurrent, primary: true, glyph: Glyphs.Save)));

        var spaces = Card(L.T("Espaces"), L.T("Un espace mémorise la place de chaque fenêtre ouverte. Restaurez-le d'un double-clic, d'un bouton ou par son raccourci."), fill: true);
        _list = Add(spaces, List((L.T("Nom"), 240), (L.T("Fenêtres"), 90), (L.T("Raccourci"), 190), (L.T("État"), 200)), fill: true);
        _list.AccessibleName = L.T("Espaces de travail");
        _list.SelectedIndexChanged += (_, _) => { if (!Loading) { ShowDetail(); _msg!.Text = ""; } };
        _list.ItemActivate += (_, _) => Restore();
        _restore = Btn(L.T("Restaurer"), Restore, glyph: Glyphs.Restore);
        _replace = Btn(L.T("Remplacer par l'espace actuel"), Replace);
        _rename = Btn(L.T("Renommer…"), Rename, glyph: Glyphs.Rename);
        _delete = Btn(L.T("Supprimer…"), Delete, danger: true, glyph: Glyphs.Delete);
        Add(spaces, Row(_restore, _replace, _rename, _delete));
        _hotkey = new HotkeyBox { Width = 260, AccessibleName = L.T("Raccourci de l'espace"), Margin = new Padding(0, 2, 8, 0) };
        _hotkey.CaptureStarted += Cmd.SuspendHotkeys;
        _hotkey.CaptureEnded += Cmd.ResumeHotkeys;
        _hotkey.Captured += OnCaptured;
        _hotkey.Rejected += e => _msg!.Show(e, InfoBar.Kind.Warning);
        _clearKey = Btn(L.T("Effacer"), () => { if (Selected() is { } s) { Cmd.SetSnapshotHotkey(s, null); ShowMessage(_msg!, L.T("Raccourci effacé."), false); } });
        Add(spaces, Row(Inline(L.T("Raccourci :")), new FieldFrame(_hotkey), _clearKey));
        Add(root, spaces, fill: true);
        _msg = Add(root, Message());

        var detail = Card(L.T("Fenêtres mémorisées"), fill: true);
        _detail = Add(detail, List((L.T("Application"), 150), (L.T("Titre"), 320), (L.T("Écran"), 90), (L.T("Emplacement"), 200)), fill: true);
        _detail.AccessibleName = L.T("Fenêtres mémorisées");
        Add(root, detail, fill: true);
        Mount(root);
    }

    public override string Key => "workspaces";
    public override string Title => L.T("Espaces de travail");
    public override string Glyph => "";

    private Snapshot? Selected() => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as Snapshot : null;

    protected override void OnReload()
    {
        var keep = Selected();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var s in Ctx.Config.Snapshots)
        {
            string state = string.IsNullOrEmpty(s.Hotkey) ? "" : Cmd.SnapshotHotkeyProblems.TryGetValue(s.Name, out var p) ? p : L.T("actif");
            var it = new ListViewItem([s.Name, s.Entries.Count.ToString(), string.Join(" + ", HotkeyLabels.KeyCaps(s.Hotkey)), state]) { Tag = s };
            if (state.Length > 0 && state != L.T("actif")) it.ForeColor = Theme.Danger;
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
                _detail.Items.Add(new ListViewItem([e.Process, e.Title, mon is null ? L.T("absent") : L.F("Écran {0}", mon.Info.Number), SnapshotOps.Placement(e)]));
            }
        _detail.EndUpdate();
    }

    private void SaveCurrent()
    {
        var name = TextPrompt.Ask(FindForm(), L.T("Enregistrer l'espace de travail"), L.T("Nom de l'espace (ex. « Dev ») :"), L.F("Espace {0}", Ctx.Config.Snapshots.Count + 1));
        if (name is null) return;
        if (SnapshotOps.NameTaken(Ctx.Config, name) && !Confirm(FindForm()!, L.F("L'espace « {0} » existe déjà. Le remplacer ?", name))) return;
        var snap = Cmd.SaveSnapshot(name, null);
        foreach (ListViewItem it in _list.Items) it.Selected = ReferenceEquals(it.Tag, snap);
        ShowMessage(_msg, L.F("Espace « {0} » enregistré ({1} fenêtres). Ajoutez-lui un raccourci si besoin.", snap.Name, snap.Entries.Count), false);
    }

    private void Restore()
    {
        if (Selected() is not { } s) return;
        int n = Cmd.RestoreSnapshot(s);
        ShowMessage(_msg, L.F("Espace « {0} » restauré : {1} fenêtre(s) replacée(s).", s.Name, n), false);
    }

    private void Replace()
    {
        if (Selected() is not { } s || !Confirm(FindForm()!, L.F("Remplacer « {0} » par la disposition actuelle des fenêtres ?", s.Name))) return;
        Cmd.ReplaceSnapshot(s);
        ShowMessage(_msg, L.F("Espace « {0} » mis à jour ({1} fenêtres).", s.Name, s.Entries.Count), false);
    }

    private void Rename()
    {
        if (Selected() is not { } s) return;
        var name = TextPrompt.Ask(FindForm(), L.T("Renommer l'espace"), L.T("Nouveau nom :"), s.Name);
        if (name is null) return;
        if (!Cmd.RenameSnapshot(s, name)) ShowMessage(_msg, L.F("Un autre espace s'appelle déjà « {0} ».", name), true);
    }

    private void Delete()
    {
        if (Selected() is not { } s || !Confirm(FindForm()!, L.F("Supprimer l'espace de travail « {0} » ?", s.Name))) return;
        Cmd.DeleteSnapshot(s);
        ShowMessage(_msg, L.F("Espace « {0} » supprimé.", s.Name), false);
    }

    private void OnCaptured(Hotkey? hk)
    {
        if (Selected() is not { } s) return;
        if (hk is null) { _list.Focus(); Cmd.SetSnapshotHotkey(s, null); ShowMessage(_msg, L.T("Raccourci effacé."), false); return; }
        var conflicts = Cmd.HotkeyConflictsFor(hk.Value, null, s);
        if (conflicts.Count > 0) { _msg.Show(L.F("{0} Choisissez une autre combinaison.", string.Join(" ", conflicts)), InfoBar.Kind.Warning); return; }
        _list.Focus();
        Cmd.SetSnapshotHotkey(s, hk.Value.ToString());
        ShowMessage(_msg, L.F("Raccourci {0} enregistré pour « {1} ».", hk.Value, s.Name), false);
    }
}
