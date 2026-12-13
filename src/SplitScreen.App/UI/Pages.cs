using SplitScreen.App.Engine;
using SplitScreen.Core;
using FormsTimer = System.Windows.Forms.Timer;

namespace SplitScreen.App.UI;

/// <summary>Page de la fenêtre principale : construite une fois, rechargée à chaque changement d'état.</summary>
internal abstract class Page : UserControl
{
    protected readonly SplitScreenContext Ctx;
    protected readonly AppCommands Cmd;
    /// <summary>Vrai pendant <see cref="Reload"/> : les événements de contrôles ne doivent rien modifier.</summary>
    protected bool Loading;

    protected Page(SplitScreenContext ctx)
    {
        Ctx = ctx;
        Cmd = ctx.Commands;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        Padding = new Padding(24, 16, 24, 12);
        SuspendLayout(); // reprise dans Mount : une seule mise en page pour toute la construction
    }

    /// <summary>Fin de construction : ajoute la racine et effectue la mise en page une seule fois.</summary>
    protected void Mount(TableLayoutPanel root)
    {
        Controls.Add(root);
        foreach (var t in Descendants(root).OfType<TableLayoutPanel>().Reverse()) t.ResumeLayout(false);
        ResumeLayout(true);
    }

    private static IEnumerable<Control> Descendants(Control c)
    {
        yield return c;
        foreach (Control child in c.Controls)
            foreach (var d in Descendants(child)) yield return d;
    }

    public abstract string Key { get; }
    public abstract string Title { get; }
    /// <summary>Glyphe Segoe Fluent Icons / MDL2 de la navigation.</summary>
    public abstract string Glyph { get; }

    /// <summary>Demande de navigation vers une autre page (clé).</summary>
    public event Action<string>? Navigate;
    protected void GoTo(string key) => Navigate?.Invoke(key);

    public void Reload()
    {
        Loading = true;
        SuspendLayout();
        try { OnReload(); }
        finally { Loading = false; ResumeLayout(true); }
    }

    protected abstract void OnReload();

    protected MonitorState? MonitorByNumber(int n) => Ctx.Engine.MonitorStates.FirstOrDefault(m => m.Info.Number == n);

    // ── Fabrique de contrôles ──

    protected static TableLayoutPanel Root(bool fill)
    {
        var t = new TableLayoutPanel
        {
            ColumnCount = 1, Dock = fill ? DockStyle.Fill : DockStyle.Top, AutoSize = !fill,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Padding = Padding.Empty,
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.SuspendLayout();
        return t;
    }

    /// <summary>Ajoute une ligne ; <paramref name="fill"/> : la ligne prend la hauteur restante.</summary>
    protected static T Add<T>(TableLayoutPanel t, T c, bool fill = false) where T : Control
    {
        t.RowCount++;
        t.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        if (c is not Label) c.Dock = DockStyle.Fill;
        else c.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        t.Controls.Add(c, 0, t.RowCount - 1);
        return c;
    }

    protected static Label Heading(string text) =>
        new() { Text = text, Font = Theme.Title, AutoSize = true, Margin = new Padding(0, 0, 0, 10), AccessibleRole = AccessibleRole.StaticText };

    protected static Label Section(string text) =>
        new() { Text = text, Font = Theme.Section, AutoSize = true, Margin = new Padding(0, 16, 0, 6) };

    protected static Label Hint(string text) =>
        new() { Text = text, ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };

    protected static Label Message() => new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0), Text = "" };

    protected static void ShowMessage(Label l, string text, bool error)
    {
        l.Text = text;
        l.ForeColor = error ? Theme.Danger : Theme.Ok;
        l.AccessibleName = text;
        l.AccessibilityNotifyClientsPublic();
    }

    protected static Button Btn(string text, Action click, string? accessible = null)
    {
        var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 8, 6), Padding = new Padding(8, 2, 8, 2) };
        b.Click += (_, _) => click();
        if (accessible is not null) b.AccessibleName = accessible;
        return b;
    }

    protected static FlowLayoutPanel Row(params Control[] controls)
    {
        var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 4, 0, 4) };
        f.Controls.AddRange(controls);
        return f;
    }

    protected static Label Inline(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(0, 6, 6, 0) };

    protected ListView List(params (string Title, int Width)[] columns)
    {
        var lv = new ListView
        {
            View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, GridLines = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Margin = new Padding(0, 4, 0, 4), MinimumSize = new Size(0, 120),
        };
        foreach (var (title, width) in columns) lv.Columns.Add(title, LogicalToDeviceUnits(width));
        // la dernière colonne occupe la largeur restante (pas de colonne vide à droite)
        lv.Resize += (_, _) => { if (lv.Columns.Count > 0) lv.Columns[^1].Width = -2; };
        return lv;
    }

    protected static bool Confirm(IWin32Window owner, string text) =>
        MessageBox.Show(owner, text, "SplitScreen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
}

internal static class AccessibilityExtensions
{
    /// <summary>Annonce un changement de nom (lecteurs d'écran) pour les messages d'état.</summary>
    public static void AccessibilityNotifyClientsPublic(this Control c)
    {
        if (c.IsHandleCreated) c.AccessibilityObject.RaiseAutomationNotification(
            System.Windows.Forms.Automation.AutomationNotificationKind.Other,
            System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent, c.Text);
    }
}

// ───────────────────────────── Accueil ─────────────────────────────

internal sealed class HomePage : Page
{
    private readonly Label _status;
    private readonly Button _pause;
    private readonly FlowLayoutPanel _cards;
    private readonly TableLayoutPanel _keys;
    private readonly Label _drag;
    private readonly Dictionary<string, (MonitorMap Map, Label Title, Label Layout, Button Toggle, Button Show)> _cardParts = new();

    public HomePage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading("Accueil"));
        _status = new Label { AutoSize = true, Font = Theme.Section, Margin = new Padding(0, 6, 16, 0) };
        _pause = Btn("Mettre en pause", () => Cmd.SetPaused(!Ctx.Engine.Paused));
        Add(root, Row(_status, _pause, Btn("Afficher les zones", Cmd.ShowAllZones)));
        Add(root, Section("Écrans"));
        _cards = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty };
        Add(root, _cards);
        Add(root, Section("Raccourcis essentiels"));
        _keys = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 4) };
        _keys.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _keys.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Add(root, _keys);
        _drag = Hint("");
        Add(root, _drag);
        var all = new LinkLabel { Text = "Tous les raccourcis…", AutoSize = true, LinkColor = Theme.AccentText, ActiveLinkColor = Theme.AccentText, Margin = new Padding(0, 4, 0, 0) };
        all.LinkClicked += (_, _) => GoTo("hotkeys");
        Add(root, all);
        Mount(root);
    }

    public override string Key => "home";
    public override string Title => "Accueil";
    public override string Glyph => "";

    protected override void OnReload()
    {
        bool paused = Ctx.Engine.Paused;
        _status.Text = paused ? "⏸  SplitScreen est en pause" : "●  SplitScreen est actif";
        _status.ForeColor = paused ? Theme.Muted : Theme.Ok;
        _pause.Text = paused ? "Reprendre" : "Mettre en pause";

        var mons = Ctx.Engine.MonitorStates.OrderBy(m => m.Info.Number).ToList();
        if (!mons.Select(m => m.Id).ToHashSet().SetEquals(_cardParts.Keys)) BuildCards(mons);
        foreach (var m in mons)
        {
            var p = _cardParts[m.Id];
            bool suspended = Ctx.Engine.IsSuspended(m);
            p.Map.SetData([m], Ctx.Engine.IsSuspended);
            p.Title.Text = m.Label;
            p.Layout.Text = m.Layout.Name + (suspended ? " — zones suspendues (écran entier)" : "");
            p.Toggle.Text = suspended ? "Rétablir les zones" : "Suspendre les zones";
            p.Toggle.Enabled = !m.Layout.IsFull;
            p.Toggle.AccessibleName = $"{p.Toggle.Text} sur l'écran {m.Info.Number}";
            p.Show.AccessibleName = $"Montrer les zones de l'écran {m.Info.Number}";
        }

        _keys.SuspendLayout();
        _keys.Controls.Clear();
        _keys.RowCount = 0;
        foreach (var a in HotkeyLabels.Essentials)
        {
            var k = Cmd.KeyText(a);
            _keys.Controls.Add(new Label { Text = k.Length > 0 ? k : "(désactivé)", Font = Theme.Bold, AutoSize = true, Margin = new Padding(0, 2, 18, 2) });
            _keys.Controls.Add(new Label { Text = HotkeyLabels.For(a), AutoSize = true, Margin = new Padding(0, 2, 0, 2) });
        }
        _keys.ResumeLayout();
        _drag.Text = $"Glisser une fenêtre en maintenant {Ctx.Config.DragModifier} : la déposer dans une zone ({Ctx.Config.DragModifier}+Ctrl : sur plusieurs zones). " +
                     "Agrandir ou F11 : la fenêtre remplit seulement sa zone.";
    }

    private void BuildCards(List<MonitorState> mons)
    {
        _cards.SuspendLayout();
        foreach (Control c in _cards.Controls) c.Dispose();
        _cards.Controls.Clear();
        _cardParts.Clear();
        foreach (var m in mons)
        {
            var id = m.Id;
            var card = new TableLayoutPanel
            {
                ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.Card,
                Padding = new Padding(10), Margin = new Padding(0, 0, 12, 12),
            };
            var title = new Label { AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 0, 0, 2) };
            var layout = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 6), MaximumSize = new Size(300, 0) };
            var map = new MonitorMap { Selectable = false, ShowCaptions = false, TabStop = false, Size = new Size(300, 130), BackColor = Theme.Card, Margin = new Padding(0, 0, 0, 6) };
            var toggle = Btn("Suspendre les zones", () => { if (Cmd.Monitor(id) is { } ms) Cmd.ToggleZones(ms); });
            var show = Btn("Montrer", () => { if (Cmd.Monitor(id) is { } ms) Cmd.FlashMonitor(ms); });
            card.Controls.Add(title);
            card.Controls.Add(layout);
            card.Controls.Add(map);
            card.Controls.Add(Row(toggle, show));
            _cards.Controls.Add(card);
            _cardParts[id] = (map, title, layout, toggle, show);
        }
        _cards.ResumeLayout();
    }
}

// ───────────────────────────── Écrans et dispositions ─────────────────────────────

internal sealed class ScreensPage : Page
{
    private readonly MonitorMap _map;
    private readonly Label _galleryTitle;
    private readonly FlowLayoutPanel _gallery;
    private readonly NumericUpDown _gap;
    private readonly ComboBox _default;
    private readonly Button _rename, _delete;
    private readonly Label _msg;
    private readonly FormsTimer _gapDebounce = new() { Interval = 250 };
    private readonly ContextMenuStrip _thumbMenu = new();
    private string _layoutSignature = "";

    public ScreensPage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading("Écrans et dispositions"));
        Add(root, Hint("Choisissez un écran sur la carte (clic ou flèches), puis cliquez sur une disposition pour l'appliquer."));
        _map = new MonitorMap { Height = 190, BackColor = Theme.Content, Margin = new Padding(0, 0, 0, 8) };
        _map.SelectionChanged += _ => Reload();
        Add(root, _map);
        _galleryTitle = Add(root, Section(""));
        _gallery = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty };
        Add(root, _gallery);
        _rename = Btn("Renommer…", RenameCurrent);
        _delete = Btn("Supprimer…", DeleteCurrent);
        Add(root, Row(
            Btn("Nouvelle disposition…", () => { if (_map.Selected is { } ms) Cmd.EditLayout(ms, LayoutDefinition.FullId); }),
            Btn("Modifier la disposition actuelle…", () => { if (_map.Selected is { } ms) Cmd.EditLayout(ms, ms.Layout.Id); }),
            Btn("Dupliquer", DuplicateCurrent), _rename, _delete));
        _msg = Add(root, Message());

        Add(root, Section("Réglages"));
        _gap = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 70, AccessibleName = "Marge entre zones, en pixels", Margin = new Padding(0, 2, 6, 0) };
        _gap.ValueChanged += (_, _) =>
        {
            if (Loading) return;
            RefreshThumbs(); // aperçu immédiat dans les vignettes, application aux fenêtres après une courte pause
            _gapDebounce.Stop();
            _gapDebounce.Start();
        };
        _gapDebounce.Tick += (_, _) => { _gapDebounce.Stop(); Cmd.SetGap((int)_gap.Value); };
        Add(root, Row(Inline("Marge entre zones :"), _gap, Inline("px (à 100 % d'échelle)")));
        _default = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = "Disposition des nouveaux écrans" };
        _default.SelectedIndexChanged += (_, _) => { if (!Loading && _default.SelectedItem is LayoutChoice c) Cmd.SetDefaultLayout(c.Layout.Id); };
        Add(root, Row(Inline("Disposition des écrans jamais vus :"), _default));
        Mount(root);

        _thumbMenu.Opening += (_, e) => e.Cancel = _thumbMenu.SourceControl is not LayoutThumb;
        _thumbMenu.Items.Add("Appliquer", null, (_, _) => { if (MenuLayout() is { } l && _map.Selected is { } ms) Cmd.SetLayout(ms, l.Id); });
        _thumbMenu.Items.Add("Modifier…", null, (_, _) => { if (MenuLayout() is { } l && _map.Selected is { } ms) Cmd.EditLayout(ms, l.Id); });
        _thumbMenu.Items.Add("Dupliquer", null, (_, _) => { if (MenuLayout() is { } l) Duplicate(l); });
        _thumbMenu.Items.Add("Renommer…", null, (_, _) => { if (MenuLayout() is { } l) Rename(l); });
        _thumbMenu.Items.Add("Définir pour les nouveaux écrans", null, (_, _) => { if (MenuLayout() is { } l) Cmd.SetDefaultLayout(l.Id); });
        _thumbMenu.Items.Add("Supprimer…", null, (_, _) => { if (MenuLayout() is { } l) Delete(l); });
    }

    public override string Key => "screens";
    public override string Title => "Écrans et dispositions";
    public override string Glyph => "";

    private sealed record LayoutChoice(LayoutDefinition Layout)
    {
        public override string ToString() => Layout.Name;
    }

    private LayoutDefinition? MenuLayout() => (_thumbMenu.SourceControl as LayoutThumb)?.Definition;

    protected override void OnReload()
    {
        var engine = Ctx.Engine;
        _map.SetData(engine.MonitorStates, engine.IsSuspended);
        var ms = _map.Selected;
        _galleryTitle.Text = ms is null ? "Dispositions" : $"Disposition de l'écran {ms.Info.Number}{(engine.IsSuspended(ms) ? " (zones suspendues)" : "")}";
        if (!_gap.Focused) _gap.Value = Math.Clamp(Ctx.Config.Gap, 0, 100);

        var all = Ctx.Config.AllLayouts();
        string sig = string.Join("|", all.Select(l => l.Id + ":" + l.Name + ":" + l.Zones.Count + ":" + string.Join(",", l.Zones)));
        if (sig != _layoutSignature)
        {
            _layoutSignature = sig;
            var focusedId = (_gallery.Controls.OfType<LayoutThumb>().FirstOrDefault(t => t.Focused))?.Definition.Id;
            _gallery.SuspendLayout();
            foreach (Control c in _gallery.Controls) c.Dispose();
            _gallery.Controls.Clear();
            foreach (var l in all)
            {
                var t = new LayoutThumb(l) { ContextMenuStrip = _thumbMenu };
                var id = l.Id;
                t.Click += (_, _) => { if (_map.Selected is { } m) Cmd.SetLayout(m, id); };
                _gallery.Controls.Add(t);
            }
            _gallery.ResumeLayout();
            if (focusedId is not null) _gallery.Controls.OfType<LayoutThumb>().FirstOrDefault(t => t.Definition.Id == focusedId)?.Focus();

            _default.Items.Clear();
            foreach (var l in all) _default.Items.Add(new LayoutChoice(l));
        }
        _default.SelectedItem = _default.Items.OfType<LayoutChoice>().FirstOrDefault(c => c.Layout.Id == Ctx.Config.DefaultLayoutId);
        bool custom = ms is not null && LayoutOps.IsCustom(Ctx.Config, ms.Layout.Id);
        _rename.Enabled = _delete.Enabled = custom;
        RefreshThumbs();
    }

    private void RefreshThumbs()
    {
        var ms = _map.Selected;
        var wa = ms?.Info.WorkArea ?? new RectI(0, 0, 1920, 1040);
        int thumbW = LogicalToDeviceUnits(138);
        double scale = thumbW / (double)Math.Max(1, wa.Width);
        int gapPx = ms is null ? (int)_gap.Value : ZoneCalculator.ScaleGap((int)_gap.Value, ms.Info.Dpi);
        int thumbGap = _gap.Value == 0 ? 0 : Math.Max(1, (int)Math.Round(gapPx * scale * 3)); // exagéré ×3 pour rester visible
        foreach (var t in _gallery.Controls.OfType<LayoutThumb>())
        {
            t.Aspect = wa.Width / (double)Math.Max(1, wa.Height);
            t.ThumbGap = thumbGap;
            t.Current = ms is not null && ms.Layout.Id == t.Definition.Id;
            t.IsDefaultLayout = t.Definition.Id == Ctx.Config.DefaultLayoutId;
            t.AccessibleName = t.Definition.Name + (t.Current ? " (actuelle)" : "") + (t.IsDefaultLayout ? " (nouveaux écrans)" : "");
            t.Invalidate();
        }
    }

    private LayoutDefinition? Current() => _map.Selected?.Layout;

    private void DuplicateCurrent() { if (Current() is { } l) Duplicate(l); }
    private void RenameCurrent() { if (Current() is { } l) Rename(l); }
    private void DeleteCurrent() { if (Current() is { } l) Delete(l); }

    private void Duplicate(LayoutDefinition l)
    {
        var copy = Cmd.DuplicateLayout(l.Id);
        ShowMessage(_msg, $"« {copy.Name} » créée. Cliquez dessus pour l'appliquer, ou « Modifier… » pour la retoucher.", false);
    }

    private void Rename(LayoutDefinition l)
    {
        if (!LayoutOps.IsCustom(Ctx.Config, l.Id)) { ShowMessage(_msg, "Les modèles fournis ne se renomment pas : dupliquez-les d'abord.", true); return; }
        var name = TextPrompt.Ask(FindForm(), "Renommer la disposition", "Nouveau nom :", l.Name);
        if (name is not null && Cmd.RenameLayout(l.Id, name)) ShowMessage(_msg, $"Disposition renommée « {name} ».", false);
    }

    private void Delete(LayoutDefinition l)
    {
        if (!LayoutOps.IsCustom(Ctx.Config, l.Id)) { ShowMessage(_msg, "Les modèles fournis ne peuvent pas être supprimés.", true); return; }
        if (!Confirm(FindForm()!, $"Supprimer la disposition « {l.Name} » ?\nLes écrans qui l'utilisent reprendront la disposition par défaut.")) return;
        Cmd.DeleteLayout(l.Id);
        ShowMessage(_msg, $"« {l.Name} » supprimée.", false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _gapDebounce.Dispose(); _thumbMenu.Dispose(); }
        base.Dispose(disposing);
    }
}

// ───────────────────────────── Options ─────────────────────────────

internal sealed class OptionsPage : Page
{
    private readonly CheckBox _fs, _resnap, _autostart;
    private readonly List<(MaximizeMode Mode, RadioButton Radio)> _modes = new();
    private readonly ListBox _hidden;
    private readonly Label _adminState;
    private readonly Button _admin;
    private readonly TextBox _help;

    public OptionsPage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading("Options"));
        Add(root, Section("Comportement"));
        Add(root, Inline("Bouton Agrandir des fenêtres :"));
        var modes = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(12, 0, 0, 4), AccessibleName = "Bouton Agrandir" };
        foreach (var (mode, text) in AppCommands.MaximizeModes)
        {
            var r = new RadioButton { Text = text, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
            r.CheckedChanged += (_, _) => { if (!Loading && r.Checked) Cmd.SetMaximizeMode(mode); };
            modes.Controls.Add(r);
            _modes.Add((mode, r));
        }
        Add(root, modes);
        Add(root, Hint("Clic droit sur le bouton « Agrandir dans la zone » pour le masquer dans une application. Applications sans ce bouton :"));
        _hidden = new ListBox { Height = 70, IntegralHeight = false, AccessibleName = "Applications sans bouton Agrandir dans la zone", Margin = new Padding(0, 0, 0, 4) };
        Add(root, _hidden);
        Add(root, Row(Btn("Réafficher le bouton pour cette application", () => { if (_hidden.SelectedItem is string p) Cmd.ShowCaptionButtonFor(p); })));
        _fs = Check("Plein écran (F11, vidéo) limité à la zone", v => Cmd.SetFullscreenInZone(v));
        _resnap = Check("Replacer les fenêtres dans leurs zones après un changement d'écrans", v => Cmd.SetResnapOnDisplayChange(v));
        Add(root, _fs);
        Add(root, _resnap);

        Add(root, Section("Démarrage"));
        _autostart = Check("Démarrer SplitScreen avec Windows", v => Cmd.SetAutoStart(v));
        Add(root, _autostart);
        _adminState = new Label { AutoSize = true, Margin = new Padding(0, 8, 0, 4) };
        Add(root, _adminState);
        _admin = Btn("", () => Cmd.ToggleElevatedTask(FindForm()));
        Add(root, Row(_admin));

        Add(root, Section("Configuration"));
        Add(root, Hint(ctx.ConfigPath));
        Add(root, Row(Btn("Ouvrir config.json", Cmd.OpenConfigFile), Btn("Recharger la configuration", Cmd.ReloadConfig), Btn("Ouvrir les journaux", Cmd.OpenLogs)));

        Add(root, Section("Aide — raccourcis"));
        _help = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Content, ForeColor = Theme.Text,
            WordWrap = true, Height = 230, TabStop = true, AccessibleName = "Aide des raccourcis",
        };
        Add(root, _help);

        Add(root, Section("À propos"));
        Add(root, new Label { Text = $"SplitScreen {Application.ProductVersion.Split('+')[0]} — gestionnaire d'écrans virtuels", AutoSize = true });
        Add(root, Row(Btn("Quitter SplitScreen", () => { if (Confirm(FindForm()!, "Quitter SplitScreen ? Les fenêtres agrandies retrouveront tout l'écran.")) Cmd.Exit(); })));
        Mount(root);
    }

    public override string Key => "options";
    public override string Title => "Options";
    public override string Glyph => "";

    private CheckBox Check(string text, Action<bool> changed)
    {
        var c = new CheckBox { Text = text, AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
        c.CheckedChanged += (_, _) => { if (!Loading) changed(c.Checked); };
        return c;
    }

    protected override void OnReload()
    {
        var cfg = Ctx.Config;
        foreach (var (mode, radio) in _modes) radio.Checked = cfg.MaximizeMode == mode;
        _hidden.Items.Clear();
        foreach (var p in cfg.CaptionButtonHiddenFor) _hidden.Items.Add(p);
        _fs.Checked = cfg.FullscreenInZone;
        _resnap.Checked = cfg.ResnapOnDisplayChange;
        _autostart.Checked = Cmd.AutoStartEnabled;
        _adminState.Text = Cmd.IsElevated
            ? "SplitScreen est lancé en administrateur : il gère aussi les fenêtres administrateur."
            : "Les fenêtres lancées en administrateur ne peuvent être gérées que si SplitScreen l'est aussi.";
        _admin.Text = Cmd.IsElevated ? "Supprimer le démarrage en administrateur…" : "Démarrer en administrateur à chaque session…";
        _help.Text = Cmd.HelpText().Replace("\t", "  —  ").Replace("\n", Environment.NewLine);
    }
}
