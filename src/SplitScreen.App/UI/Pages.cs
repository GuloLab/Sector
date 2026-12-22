using SplitScreen.App.Native;
using SplitScreen.Core;
using SplitScreen.Engine;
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
        Padding = new Padding(32, 4, 32, 20);
        SuspendLayout(); // reprise dans Mount : une seule mise en page pour toute la construction
    }

    /// <summary>Fin de construction : ajoute la racine et effectue la mise en page une seule fois.</summary>
    protected void Mount(TableLayoutPanel root)
    {
        Controls.Add(root);
        foreach (var t in Descendants(root).OfType<TableLayoutPanel>().Reverse()) t.ResumeLayout(false);
        ResumeLayout(true);
    }

    /// <summary>Retire et libère tous les contrôles : libérer pendant un foreach en saute un sur deux, Clear seul n'en libère aucun.</summary>
    protected static void Empty(Control parent)
    {
        while (parent.Controls.Count > 0) parent.Controls[^1].Dispose(); // Dispose le retire de son parent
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
        try { Batch(OnReload); }
        finally { Loading = false; }
    }

    // Rendue visible (ouverture de la fenêtre, changement de page), chaque conteneur imbriqué refait sa mise en page.
    protected override void OnVisibleChanged(EventArgs e) => Batch(() => base.OnVisibleChanged(e));

    /// <summary>
    /// Exécute <paramref name="action"/> avec une seule mise en page par conteneur. Sinon chaque carte ou tableau qui
    /// change de taille relance celle de toute la page : une trentaine de fois (près d'une seconde) à l'ouverture de l'accueil.
    /// </summary>
    private void Batch(Action action)
    {
        var panels = Descendants(this).OfType<Panel>().ToList(); // ordre préfixe : un parent avant ses enfants
        SuspendLayout();
        foreach (var p in panels) p.SuspendLayout();
        try { action(); }
        finally
        {
            // du plus profond au plus haut : un parent encore suspendu diffère les demandes de ses enfants
            for (int i = panels.Count - 1; i >= 0; i--) if (!panels[i].IsDisposed) panels[i].ResumeLayout(true);
            ResumeLayout(true);
        }
    }

    protected abstract void OnReload();

    /// <summary>
    /// Résultat de recherche : fait défiler jusqu'au premier contrôle dont le texte contient <paramref name="text"/>
    /// et donne le focus au premier contrôle utilisable à partir de lui. Faux si rien ne correspond.
    /// </summary>
    public virtual bool Reveal(string text)
    {
        var want = SettingsSearch.Fold(text);
        var hit = Descendants(this).Skip(1).FirstOrDefault(c => c.Visible &&
            (SettingsSearch.Fold(c.Text).Contains(want) || SettingsSearch.Fold(c.AccessibleName).Contains(want)));
        if (hit is null) return false;
        ScrollControlIntoView(hit);
        if (hit.CanSelect) hit.Select();
        else SelectNextControl(hit, true, true, true, false);
        return true;
    }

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

    /// <summary>Remplace les colonnes d'un tableau.</summary>
    protected static void Columns(TableLayoutPanel t, params ColumnStyle[] styles)
    {
        t.ColumnStyles.Clear();
        t.ColumnCount = styles.Length;
        foreach (var s in styles) t.ColumnStyles.Add(s);
    }

    protected static Label Heading(string text) =>
        new() { Text = text, Font = Theme.Title, AutoSize = true, Margin = new Padding(0, 12, 0, 16), AccessibleRole = AccessibleRole.StaticText };

    /// <summary>En-tête de page : titre à gauche, actions à droite.</summary>
    protected static TableLayoutPanel Header(string title, params Control[] actions)
    {
        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        Columns(t, [new ColumnStyle(SizeType.Percent, 100), .. actions.Select(_ => new ColumnStyle(SizeType.AutoSize))]);
        var heading = Heading(title);
        t.Controls.Add(heading, 0, 0);
        for (int i = 0; i < actions.Length; i++)
        {
            actions[i].Anchor = AnchorStyles.Right;
            actions[i].Margin = new Padding(8, 0, 0, 4);
            t.Controls.Add(actions[i], i + 1, 0);
        }
        // Fenêtre étroite : le champ de recherche rétrécit (jusqu'à 140 px) plutôt que le titre, qui serait coupé
        // en plusieurs lignes (« Racc / ourci / s »).
        if (actions.OfType<SearchBox>().FirstOrDefault() is { } search)
        {
            int width96 = search.Width;
            t.Resize += (_, _) =>
            {
                int others = heading.GetPreferredSize(Size.Empty).Width + heading.Margin.Horizontal
                    + actions.Sum(a => a.Margin.Horizontal + (a == search ? 0 : a.Width));
                int w = Math.Clamp(t.Width - others, t.LogicalToDeviceUnits(140), t.LogicalToDeviceUnits(width96));
                if (search.Width != w) search.Width = w;
            };
        }
        return t;
    }

    /// <summary>Carte : titre et aide facultatifs ; <paramref name="fill"/> : elle prend la hauteur restante.</summary>
    protected static CardPanel Card(string? title = null, string? hint = null, bool fill = false)
    {
        var c = new CardPanel { AutoSize = !fill, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        if (title is not null) Add(c, CardTitle(title));
        if (hint is not null) Add(c, Hint(hint));
        return c;
    }

    protected static Label CardTitle(string text) =>
        new() { Text = text, Font = Theme.Section, AutoSize = true, Margin = new Padding(0, 0, 0, 4), AccessibleRole = AccessibleRole.StaticText };

    /// <summary>Titre de carte avec une action à droite (lien ou bouton).</summary>
    protected static TableLayoutPanel TitleRow(Label title, Control action)
    {
        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        Columns(t, new ColumnStyle(SizeType.Percent, 100), new ColumnStyle(SizeType.AutoSize));
        title.Anchor = AnchorStyles.Left;
        action.Anchor = AnchorStyles.Right;
        t.Controls.Add(title, 0, 0);
        t.Controls.Add(action, 1, 0);
        return t;
    }

    protected static Label Hint(string text) =>
        new() { Text = text, ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };

    protected static InfoBar Message() => new();

    protected static void ShowMessage(InfoBar l, string text, bool error) =>
        l.Show(text, error ? InfoBar.Kind.Error : InfoBar.Kind.Success);

    protected static FluentButton Btn(string text, Action click, string? accessible = null, bool primary = false, bool danger = false, string? glyph = null)
    {
        var b = new FluentButton { Text = text, Primary = primary, Danger = danger, Glyph = glyph };
        b.Click += (_, _) => click();
        if (accessible is not null) b.AccessibleName = accessible;
        return b;
    }

    protected static LinkLabel Link(string text, Action click)
    {
        var l = new LinkLabel
        {
            Text = text, AutoSize = true, LinkColor = Theme.AccentText, ActiveLinkColor = Theme.AccentText, VisitedLinkColor = Theme.AccentText,
            LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(8, 0, 0, 4),
        };
        l.LinkClicked += (_, _) => click();
        return l;
    }

    protected static FlowLayoutPanel Row(params Control[] controls)
    {
        var f = new WrapPanel { Margin = new Padding(0, 6, 0, 0) };
        f.Controls.AddRange(controls);
        return f;
    }

    protected static Label Inline(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(0, 7, 8, 0) };

    protected ListView List(params (string Title, int Width)[] columns)
    {
        var lv = new ListView
        {
            View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, GridLines = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Margin = new Padding(0, 4, 0, 4), MinimumSize = new Size(0, 120),
            BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text,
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

/// <summary>Glyphes Segoe Fluent Icons / MDL2 utilisés dans les pages.</summary>
internal static class Glyphs
{
    public const string Add = "", Edit = "", Copy = "", Rename = "", Delete = "",
        Pause = "", Play = "", View = "", Save = "", Restore = "", Refresh = "";
}

// ───────────────────────────── Accueil ─────────────────────────────

internal sealed class HomePage : Page
{
    private readonly StatusBadge _badge;
    private readonly Label _status, _statusHint, _zonesCount, _rulesCount, _spacesCount;
    private readonly FluentButton _pause;
    private readonly FlowLayoutPanel _cards;
    private readonly TableLayoutPanel _keys, _spaces, _pair;
    private readonly CardPanel _keysCard, _spacesCard;
    private readonly Dictionary<string, (MonitorMap Map, Label Title, Label Layout, FluentButton Toggle, FluentButton Show)> _cardParts = new();
    private string? _spacesSignature; // null ≠ "" (liste vide) : le premier Reload construit toujours la carte
    private bool _stacked;

    public HomePage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        _pause = Btn(L.T("Mettre en pause"), () => Cmd.SetPaused(!Ctx.Engine.Paused), glyph: Glyphs.Pause);
        Add(root, Header(L.T("Accueil"), _pause, Btn(L.T("Afficher les zones"), Cmd.ShowAllZones, primary: true, glyph: Glyphs.View)));

        // État
        var state = Card();
        Columns(state, new ColumnStyle(SizeType.AutoSize), new ColumnStyle(SizeType.Percent, 100), new ColumnStyle(SizeType.AutoSize));
        _badge = new StatusBadge { Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 16, 0) };
        // libellés directement dans la colonne extensible : ils passent à la ligne au lieu d'être coupés
        _status = new Label { AutoSize = true, Font = Theme.Section, Margin = Padding.Empty, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom };
        _statusHint = new Label { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 2, 0, 0), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
        var counters = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(16, 0, 0, 0) };
        counters.Controls.AddRange([Counter(L.T("zones"), out _zonesCount), Counter(L.T("règles"), out _rulesCount), Counter(L.T("espaces"), out _spacesCount)]);
        state.RowCount = 2;
        state.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        state.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        state.Controls.Add(_badge, 0, 0);
        state.SetRowSpan(_badge, 2);
        state.Controls.Add(_status, 1, 0);
        state.Controls.Add(_statusHint, 1, 1);
        state.Controls.Add(counters, 2, 0);
        state.SetRowSpan(counters, 2);
        Add(root, state);

        // Écrans
        var screens = Card();
        Add(screens, TitleRow(CardTitle(L.T("Écrans")), Link(L.T("Modifier les dispositions ›"), () => GoTo("screens"))));
        _cards = new WrapPanel { Margin = new Padding(0, 8, 0, 0) };
        Add(screens, _cards);
        Add(root, screens);

        // Raccourcis essentiels + espaces de travail, côte à côte (empilés si la fenêtre est étroite)
        _keysCard = Card();
        Add(_keysCard, TitleRow(CardTitle(L.T("Raccourcis essentiels")), Link(L.T("Tous ›"), () => GoTo("hotkeys"))));
        _keys = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 4, 0, 4) };
        Columns(_keys, new ColumnStyle(SizeType.Percent, 100), new ColumnStyle(SizeType.AutoSize));
        Add(_keysCard, _keys);
        Add(_keysCard, Hint(L.F("Mod = {0}", DefaultHotkeys.Mod.Replace("+", " + "))));

        _spacesCard = Card();
        Add(_spacesCard, TitleRow(CardTitle(L.T("Espaces de travail")), Link(L.T("Gérer ›"), () => GoTo("workspaces"))));
        _spaces = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 4, 0, 4) };
        Columns(_spaces, new ColumnStyle(SizeType.Percent, 100), new ColumnStyle(SizeType.AutoSize));
        Add(_spacesCard, _spaces);
        var save = Add(_spacesCard, Btn(L.T("Enregistrer l'espace actuel…"), SaveSpace, glyph: Glyphs.Save));
        save.Dock = DockStyle.None;
        save.Anchor = AnchorStyles.Left;

        _pair = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        Columns(_pair, new ColumnStyle(SizeType.Percent, 50), new ColumnStyle(SizeType.Percent, 50));
        _keysCard.Dock = _spacesCard.Dock = DockStyle.Fill;
        _keysCard.Margin = new Padding(0, 0, 6, 12);
        _spacesCard.Margin = new Padding(6, 0, 0, 12);
        _pair.Controls.Add(_keysCard, 0, 0);
        _pair.Controls.Add(_spacesCard, 1, 0);
        Add(root, _pair);
        Mount(root);
    }

    public override string Key => "home";
    public override string Title => L.T("Accueil");
    public override string Glyph => "\uE80F";

    private static FlowLayoutPanel Counter(string caption, out Label value)
    {
        var f = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(20, 0, 0, 0) };
        value = new Label { AutoSize = true, Font = Theme.Title, Margin = Padding.Empty };
        f.Controls.Add(value);
        f.Controls.Add(new Label { Text = caption, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = Padding.Empty });
        return f;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_pair is null) return;
        bool stack = ClientSize.Width < LogicalToDeviceUnits(820);
        if (stack == _stacked) return;
        _stacked = stack;
        _pair.SuspendLayout();
        Columns(_pair, stack ? [new ColumnStyle(SizeType.Percent, 100)] : [new ColumnStyle(SizeType.Percent, 50), new ColumnStyle(SizeType.Percent, 50)]);
        _pair.SetCellPosition(_spacesCard, stack ? new TableLayoutPanelCellPosition(0, 1) : new TableLayoutPanelCellPosition(1, 0));
        _keysCard.Margin = stack ? new Padding(0, 0, 0, 12) : new Padding(0, 0, 6, 12);
        _spacesCard.Margin = stack ? new Padding(0, 0, 0, 12) : new Padding(6, 0, 0, 12);
        _pair.ResumeLayout(true);
    }

    protected override void OnReload()
    {
        var engine = Ctx.Engine;
        bool paused = engine.Paused;
        var mons = engine.MonitorStates.OrderBy(m => m.Info.Number).ToList();
        int active = mons.Count(m => !m.Layout.IsFull && !engine.IsSuspended(m));
        _badge.Active = !paused;
        _status.Text = paused ? L.T("SplitScreen est en pause")
            : active == 0 ? L.T("Aucun écran n'a de zones actives")
            : active > 1 ? L.F("Les zones sont actives sur {0} écrans", active)
            : L.F("Les zones sont actives sur {0} écran", active);
        _statusHint.Text = paused ? L.T("Les fenêtres ne sont plus placées dans les zones. Reprenez pour les y replacer.")
            : L.F("Glissez une fenêtre en maintenant {0} pour la déposer dans une zone ({0}+Ctrl : sur plusieurs zones).", Ctx.Config.DragModifier);
        _pause.Text = paused ? L.T("Reprendre") : L.T("Mettre en pause");
        _pause.Glyph = paused ? Glyphs.Play : Glyphs.Pause;
        _zonesCount.Text = mons.Where(m => !m.Layout.IsFull && !engine.IsSuspended(m)).Sum(m => m.Zones.Count).ToString();
        _rulesCount.Text = Ctx.Config.Rules.Count.ToString();
        _spacesCount.Text = Ctx.Config.Snapshots.Count.ToString();

        if (!mons.Select(m => m.Id).ToHashSet().SetEquals(_cardParts.Keys)) BuildCards(mons);
        foreach (var m in mons)
        {
            var p = _cardParts[m.Id];
            bool suspended = engine.IsSuspended(m);
            p.Map.SetData([m], engine.IsSuspended);
            p.Title.Text = m.Label;
            p.Layout.Text = suspended ? L.F("{0} — zones suspendues", m.Layout.Name) : m.Layout.Name;
            p.Toggle.Text = suspended ? L.T("Rétablir") : L.T("Suspendre");
            p.Toggle.Enabled = !m.Layout.IsFull;
            p.Toggle.AccessibleName = suspended ? L.F("Rétablir les zones de l'écran {0}", m.Info.Number) : L.F("Suspendre les zones de l'écran {0}", m.Info.Number);
            p.Show.AccessibleName = L.F("Montrer les zones de l'écran {0}", m.Info.Number);
        }

        _keys.SuspendLayout();
        Empty(_keys);
        _keys.RowCount = 0;
        foreach (var a in HotkeyLabels.Essentials)
        {
            var label = new Label { Text = HotkeyLabels.For(a), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) };
            var caps = new KeyCapsView { Anchor = AnchorStyles.Right };
            caps.SetCombo(Cmd.KeyText(a));
            caps.AccessibleName = L.F("{0} : {1}", label.Text, caps.AccessibleName);
            _keys.Controls.Add(label);
            _keys.Controls.Add(caps);
        }
        _keys.ResumeLayout();

        var snaps = Ctx.Config.Snapshots;
        string sig = string.Join("|", snaps.Select(s => $"{s.Name}:{s.Entries.Count}:{s.Hotkey}"));
        if (sig != _spacesSignature)
        {
            _spacesSignature = sig;
            _spaces.SuspendLayout();
            Empty(_spaces);
            _spaces.RowCount = 0;
            if (snaps.Count == 0)
            {
                var empty = Hint(L.T("Aucun espace : un espace mémorise la place de chaque fenêtre ouverte."));
                _spaces.Controls.Add(empty);
                _spaces.SetColumnSpan(empty, 2);
            }
            foreach (var s in snaps.Take(4))
            {
                var t = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 12, 4) };
                t.Controls.Add(new Label { Text = s.Name, AutoSize = true, Margin = Padding.Empty });
                string count = s.Entries.Count > 1 ? L.F("{0} fenêtres", s.Entries.Count) : L.F("{0} fenêtre", s.Entries.Count);
                string detail = count + (string.IsNullOrEmpty(s.Hotkey) ? "" : " · " + string.Join(" + ", HotkeyLabels.KeyCaps(s.Hotkey)));
                t.Controls.Add(new Label { Text = detail, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = Padding.Empty });
                var snap = s;
                var restore = Btn(L.T("Restaurer"), () => Cmd.RestoreSnapshot(snap), accessible: L.F("Restaurer l'espace {0}", s.Name));
                restore.Anchor = AnchorStyles.Right;
                restore.Margin = new Padding(0, 4, 0, 4);
                _spaces.Controls.Add(t);
                _spaces.Controls.Add(restore);
            }
            _spaces.ResumeLayout();
        }
    }

    private void SaveSpace()
    {
        var name = TextPrompt.Ask(FindForm(), L.T("Enregistrer l'espace de travail"), L.T("Nom de l'espace (ex. « Dev ») :"), L.F("Espace {0}", Ctx.Config.Snapshots.Count + 1));
        if (name is null) return;
        if (SnapshotOps.NameTaken(Ctx.Config, name) && !Confirm(FindForm()!, L.F("L'espace « {0} » existe déjà. Le remplacer ?", name))) return;
        Cmd.SaveSnapshot(name, null);
    }

    private void BuildCards(List<MonitorState> mons)
    {
        _cards.SuspendLayout();
        Empty(_cards);
        _cardParts.Clear();
        foreach (var m in mons)
        {
            var id = m.Id;
            var tile = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 24, 4) };
            var map = new MonitorMap { Selectable = false, ShowCaptions = false, TabStop = false, Size = new Size(220, 110), BackColor = Theme.Card, Margin = new Padding(0, 0, 0, 6) };
            var title = new Label { AutoSize = true, Font = Theme.Bold, Margin = Padding.Empty, MaximumSize = new Size(220, 0) };
            var layout = new Label { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 0, 0, 4), MaximumSize = new Size(220, 0) };
            var toggle = Btn(L.T("Suspendre"), () => { if (Cmd.Monitor(id) is { } ms) Cmd.ToggleZones(ms); });
            var show = Btn(L.T("Montrer"), () => { if (Cmd.Monitor(id) is { } ms) Cmd.FlashMonitor(ms); });
            tile.Controls.Add(map);
            tile.Controls.Add(title);
            tile.Controls.Add(layout);
            tile.Controls.Add(Row(toggle, show));
            _cards.Controls.Add(tile);
            _cardParts[id] = (map, title, layout, toggle, show);
        }
        _cards.ResumeLayout();
    }
}

// ───────────────────────────── Écrans et dispositions ─────────────────────────────

internal sealed class ScreensPage : Page
{
    private readonly MonitorMap _map;
    private readonly Label _monitorInfo, _galleryTitle;
    private readonly FlowLayoutPanel _gallery;
    private readonly NumericUpDown _gap;
    private readonly ComboBox _default;
    private readonly FluentButton _rename, _delete;
    private readonly InfoBar _msg;
    private readonly FormsTimer _gapDebounce = new() { Interval = 250 };
    private readonly ContextMenuStrip _thumbMenu = new();
    private string _layoutSignature = "";

    public ScreensPage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading(L.T("Écrans et dispositions")));

        var step1 = Card(L.T("1. Choisissez un écran"), L.T("Cliquez sur un écran de la carte, ou utilisez les flèches."));
        _map = new MonitorMap { Height = 190, BackColor = Theme.Card, Margin = new Padding(0, 0, 0, 4) };
        _map.SelectionChanged += _ => Reload();
        Add(step1, _map);
        _monitorInfo = Add(step1, new Label { AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 4, 0, 0) });
        Add(root, step1);

        var step2 = Card();
        _galleryTitle = CardTitle("");
        var add = Btn(L.T("Nouvelle disposition…"), () => { if (_map.Selected is { } ms) Cmd.EditLayout(ms, LayoutDefinition.FullId); }, primary: true, glyph: Glyphs.Add);
        Add(step2, TitleRow(_galleryTitle, add));
        Add(step2, Hint(L.T("Un clic applique la disposition tout de suite. Clic droit : plus d'actions. ★ = disposition des nouveaux écrans.")));
        _gallery = new WrapPanel { Margin = Padding.Empty };
        Add(step2, _gallery);
        _rename = Btn(L.T("Renommer…"), RenameCurrent, glyph: Glyphs.Rename);
        _delete = Btn(L.T("Supprimer…"), DeleteCurrent, danger: true, glyph: Glyphs.Delete);
        Add(step2, Row(
            Btn(L.T("Modifier la disposition actuelle…"), () => { if (_map.Selected is { } ms) Cmd.EditLayout(ms, ms.Layout.Id); }, glyph: Glyphs.Edit),
            Btn(L.T("Dupliquer"), DuplicateCurrent, glyph: Glyphs.Copy), _rename, _delete));
        Add(root, step2);
        _msg = Add(root, Message());

        var settings = Card(L.T("Réglages"));
        _gap = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 80, AccessibleName = L.T("Marge entre zones, en pixels") };
        _gap.ValueChanged += (_, _) =>
        {
            if (Loading) return;
            RefreshThumbs(); // aperçu immédiat dans les vignettes, application aux fenêtres après une courte pause
            _gapDebounce.Stop();
            _gapDebounce.Start();
        };
        _gapDebounce.Tick += (_, _) => { _gapDebounce.Stop(); Cmd.SetGap((int)_gap.Value); };
        Add(settings, new SettingRow(L.T("Marge entre zones"), L.T("En pixels à 100 % d'échelle ; l'aperçu des vignettes suit aussitôt."), _gap, divider: false));
        _default = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = L.T("Disposition des nouveaux écrans") };
        _default.SelectedIndexChanged += (_, _) => { if (!Loading && _default.SelectedItem is LayoutChoice c) Cmd.SetDefaultLayout(c.Layout.Id); };
        Add(settings, new SettingRow(L.T("Disposition des écrans jamais vus"), L.T("Appliquée la première fois qu'un écran est branché."), _default));
        Add(root, settings);
        Mount(root);

        _thumbMenu.Opening += (_, e) => e.Cancel = _thumbMenu.SourceControl is not LayoutThumb;
        _thumbMenu.Items.Add(L.T("Appliquer"), null, (_, _) => { if (MenuLayout() is { } l && _map.Selected is { } ms) Cmd.SetLayout(ms, l.Id); });
        _thumbMenu.Items.Add(L.T("Modifier…"), null, (_, _) => { if (MenuLayout() is { } l && _map.Selected is { } ms) Cmd.EditLayout(ms, l.Id); });
        _thumbMenu.Items.Add(L.T("Dupliquer"), null, (_, _) => { if (MenuLayout() is { } l) Duplicate(l); });
        _thumbMenu.Items.Add(L.T("Renommer…"), null, (_, _) => { if (MenuLayout() is { } l) Rename(l); });
        _thumbMenu.Items.Add(L.T("Définir pour les nouveaux écrans"), null, (_, _) => { if (MenuLayout() is { } l) Cmd.SetDefaultLayout(l.Id); });
        _thumbMenu.Items.Add(L.T("Supprimer…"), null, (_, _) => { if (MenuLayout() is { } l) Delete(l); });
        FluentMenu.Apply(_thumbMenu);
    }

    public override string Key => "screens";
    public override string Title => L.T("Écrans et dispositions");
    public override string Glyph => "\uE7F4";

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
        _monitorInfo.Text = ms is null ? "" : engine.IsSuspended(ms) ? L.F("Écran choisi : {0} · zones suspendues", ms.Label) : L.F("Écran choisi : {0}", ms.Label);
        _galleryTitle.Text = ms is null ? L.T("2. Choisissez une disposition") : L.F("2. Choisissez la disposition de l'écran {0}", ms.Info.Number);
        if (!_gap.Focused) _gap.Value = Math.Clamp(Ctx.Config.Gap, 0, 100);

        var all = Ctx.Config.AllLayouts();
        string sig = string.Join("|", all.Select(l => l.Id + ":" + l.Name + ":" + l.Zones.Count + ":" + string.Join(",", l.Zones)));
        if (sig != _layoutSignature)
        {
            _layoutSignature = sig;
            var focusedId = (_gallery.Controls.OfType<LayoutThumb>().FirstOrDefault(t => t.Focused))?.Definition.Id;
            _gallery.SuspendLayout();
            Empty(_gallery);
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
        int thumbW = LogicalToDeviceUnits(140);
        double scale = thumbW / (double)Math.Max(1, wa.Width);
        int gapPx = ms is null ? (int)_gap.Value : ZoneCalculator.ScaleGap((int)_gap.Value, ms.Info.Dpi);
        int thumbGap = _gap.Value == 0 ? 0 : Math.Max(1, (int)Math.Round(gapPx * scale * 3)); // exagéré ×3 pour rester visible
        foreach (var t in _gallery.Controls.OfType<LayoutThumb>())
        {
            t.Aspect = wa.Width / (double)Math.Max(1, wa.Height);
            t.ThumbGap = thumbGap;
            t.Current = ms is not null && ms.Layout.Id == t.Definition.Id;
            t.IsDefaultLayout = t.Definition.Id == Ctx.Config.DefaultLayoutId;
            t.AccessibleName = (t.Current, t.IsDefaultLayout) switch
            {
                (true, true) => L.F("{0} (actuelle) (nouveaux écrans)", t.Definition.Name),
                (true, false) => L.F("{0} (actuelle)", t.Definition.Name),
                (false, true) => L.F("{0} (nouveaux écrans)", t.Definition.Name),
                _ => t.Definition.Name,
            };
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
        ShowMessage(_msg, L.F("« {0} » créée. Cliquez dessus pour l'appliquer, ou « Modifier… » pour la retoucher.", copy.Name), false);
    }

    private void Rename(LayoutDefinition l)
    {
        if (!LayoutOps.IsCustom(Ctx.Config, l.Id)) { ShowMessage(_msg, L.T("Les modèles fournis ne se renomment pas : dupliquez-les d'abord."), true); return; }
        var name = TextPrompt.Ask(FindForm(), L.T("Renommer la disposition"), L.T("Nouveau nom :"), l.Name);
        if (name is not null && Cmd.RenameLayout(l.Id, name)) ShowMessage(_msg, L.F("Disposition renommée « {0} ».", name), false);
    }

    private void Delete(LayoutDefinition l)
    {
        if (!LayoutOps.IsCustom(Ctx.Config, l.Id)) { ShowMessage(_msg, L.T("Les modèles fournis ne peuvent pas être supprimés."), true); return; }
        if (!Confirm(FindForm()!, L.F("Supprimer la disposition « {0} » ?\nLes écrans qui l'utilisent reprendront la disposition par défaut.", l.Name))) return;
        Cmd.DeleteLayout(l.Id);
        ShowMessage(_msg, L.F("« {0} » supprimée.", l.Name), false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _gapDebounce.Dispose(); _thumbMenu.Dispose(); }
        base.Dispose(disposing);
    }
}

// ───────────────────────────── Options ─────────────────────────────

internal sealed partial class OptionsPage : Page
{
    private readonly ToggleSwitch _fs, _resnap, _autostart, _minimized;
    private readonly List<(MaximizeMode Mode, RadioButton Radio)> _modes = new();
    private readonly ListBox _hidden;
    private readonly Label _adminState;
    private readonly FluentButton _admin, _showAgain;
    private readonly TextBox _help;
    private readonly ComboBox _language;
    private readonly FluentButton _restart;

    private static readonly (string Code, string Name)[] Languages = MainPages.Languages();

    public OptionsPage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading(L.T("Options")));

        var max = Card(L.T("Bouton Agrandir des fenêtres"), L.T("Ce que fait le bouton ajouté à côté de Réduire, Agrandir et Fermer."));
        var modes = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, 8), AccessibleName = L.T("Bouton Agrandir") };
        foreach (var (mode, text) in Cmd.MaximizeModes)
        {
            var r = new RadioButton { Text = text, AutoSize = true, Margin = new Padding(0, 3, 0, 3) };
            r.CheckedChanged += (_, _) => { if (!Loading && r.Checked) Cmd.SetMaximizeMode(mode); };
            modes.Controls.Add(r);
            _modes.Add((mode, r));
        }
        Add(max, modes);
        Add(max, Hint(L.T("Clic droit sur le bouton « Agrandir dans la zone » pour le masquer dans une application. Applications sans ce bouton :")));
        _hidden = new ListBox { Height = 76, IntegralHeight = false, AccessibleName = L.T("Applications sans bouton Agrandir dans la zone"), Margin = new Padding(0, 0, 0, 4), BorderStyle = BorderStyle.FixedSingle };
        _hidden.SelectedIndexChanged += (_, _) => _showAgain!.Enabled = _hidden.SelectedItem is string;
        Add(max, _hidden);
        _showAgain = Btn(L.T("Réafficher le bouton pour cette application"), () => { if (_hidden.SelectedItem is string p) Cmd.ShowCaptionButtonFor(p); }, glyph: Glyphs.View);
        Add(max, Row(_showAgain));
        Add(root, max);

        var behavior = Card(L.T("Comportement"));
        _fs = Check(v => Cmd.SetFullscreenInZone(v), L.T("Plein écran (F11, vidéo) limité à la zone"));
        _resnap = Check(v => Cmd.SetResnapOnDisplayChange(v), L.T("Replacer les fenêtres dans leurs zones après un changement d'écrans"));
        Add(behavior, new SettingRow(L.T("Plein écran (F11, vidéo) limité à la zone"), L.T("Une vidéo ou une page en plein écran reste dans sa zone."), _fs, divider: false));
        Add(behavior, new SettingRow(L.T("Replacer les fenêtres après un changement d'écrans"), L.T("Branchement, débranchement ou changement de résolution."), _resnap));
        Add(root, behavior);

        var lang = Card(L.T("Langue"));
        _language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = L.T("Langue de l'interface") };
        _language.Items.AddRange([.. Languages.Select(l => l.Name)]);
        _language.SelectedIndexChanged += (_, _) =>
        {
            if (Loading || _language.SelectedIndex < 0) return;
            Cmd.SetLanguage(Languages[_language.SelectedIndex].Code);
            _restart!.Visible = true;
        };
        Add(lang, new SettingRow(L.T("Langue de l'interface"), L.T("Appliquée au prochain lancement de SplitScreen."), _language, divider: false));
        _restart = Btn(L.T("Redémarrer SplitScreen"), Cmd.Restart, glyph: Glyphs.Refresh);
        _restart.Visible = false;
        Add(lang, Row(_restart));
        Add(root, lang);

        var start = Card(L.T("Démarrage"));
        _autostart = Check(v => Cmd.SetAutoStart(v), L.T("Démarrer SplitScreen avec Windows"));
        Add(start, new SettingRow(L.T("Démarrer SplitScreen avec Windows"), null, _autostart, divider: false));
        _minimized = Check(Cmd.SetStartMinimized, L.T("Démarrer réduit dans la zone de notification"));
        Add(start, new SettingRow(L.T("Démarrer réduit dans la zone de notification"), L.T("Au démarrage de l'ordinateur, SplitScreen n'ouvre pas sa fenêtre : double-cliquez sur son icône pour l'afficher."), _minimized));
        _adminState = new Label { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 2, 0, 0), Anchor = AnchorStyles.Left | AnchorStyles.Right };
        _admin = Btn("", () => Ctx.ToggleElevatedTask(FindForm()));
        var adminRow = new SettingRow(L.T("Fenêtres lancées en administrateur"), null, _admin);
        ((TableLayoutPanel)adminRow.Label.Parent!).Controls.Add(_adminState);
        Add(start, adminRow);
        Add(root, start);

        _checkUpdates = Check(Cmd.SetCheckUpdates, L.T("Vérifier au démarrage"));
        _install = Btn(L.T("Télécharger et installer"), InstallUpdate, primary: true);
        _cancel = Btn(L.T("Annuler"), () => _download?.Cancel());
        _look = Btn(L.T("Chercher une nouvelle version"), LookForUpdate, glyph: Glyphs.Refresh);
        _releasePage = Btn(L.T("Voir sur GitHub"), OpenReleasePage);
        Add(root, UpdateCard());

        var config = Card(L.T("Configuration"));
        var path = Hint(ctx.ConfigPath);
        path.Font = Theme.Small;
        Add(config, path);
        Add(config, Row(Btn(L.T("Ouvrir config.json"), Cmd.OpenConfigFile), Btn(L.T("Recharger la configuration"), Cmd.ReloadConfig, glyph: Glyphs.Refresh), Btn(L.T("Ouvrir les journaux"), Cmd.OpenLogs)));
        Add(root, config);

        var help = Card(L.T("Aide — raccourcis"));
        _help = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text,
            WordWrap = true, Height = 230, TabStop = true, AccessibleName = L.T("Aide des raccourcis"), ScrollBars = ScrollBars.Vertical,
        };
        Add(help, _help);
        Add(root, help);

        var about = Card(L.T("À propos"));
        Add(about, new Label { Text = L.F("SplitScreen {0} — gestionnaire d'écrans virtuels pour Windows 11", Application.ProductVersion.Split('+')[0]), AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        var support = Link(SupportAddress, () => OpenLink("mailto:" + SupportAddress, SupportAddress));
        support.Margin = new Padding(0, 7, 0, 0);
        Add(about, Row(Inline(L.T("Assistance :")), support));
        Add(about, Row(Btn(L.T("Quitter SplitScreen"), () => { if (Confirm(FindForm()!, L.T("Quitter SplitScreen ? Les fenêtres agrandies retrouveront tout l'écran."))) Cmd.Exit(); }, danger: true)));
        Add(root, about);
        Mount(root);
    }

    private const string SupportAddress = "splitscreen@gulolab.fr";

    /// <summary>
    /// Ouvre la messagerie ou le navigateur. Lancé en administrateur, SplitScreen n'utilise pas les associations
    /// (voir WindowOps.OpenWithShell) : l'adresse est copiée, comme sur un PC sans messagerie.
    /// </summary>
    private void OpenLink(string link, string address)
    {
        if (!Native.WindowOps.IsProcessElevated())
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
                return;
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
        Clipboard.SetText(address);
        MessageBox.Show(FindForm(), L.F("Adresse copiée : {0}", address), "SplitScreen", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public override string Key => "options";
    public override string Title => L.T("Options");
    public override string Glyph => "\uE713";

    private ToggleSwitch Check(Action<bool> changed, string accessible)
    {
        var c = new ToggleSwitch { AccessibleName = accessible };
        c.CheckedChanged += (_, _) => { if (!Loading) changed(c.Checked); };
        return c;
    }

    protected override void OnReload()
    {
        var cfg = Ctx.Config;
        foreach (var (mode, radio) in _modes) radio.Checked = Cmd.IsMaximizeMode(mode);
        _hidden.Items.Clear();
        foreach (var p in cfg.CaptionButtonHiddenFor) _hidden.Items.Add(p);
        _showAgain.Enabled = _hidden.SelectedItem is string;
        _fs.Checked = cfg.FullscreenInZone;
        _resnap.Checked = cfg.ResnapOnDisplayChange;
        int li = Array.FindIndex(Languages, l => l.Code == cfg.Language?.Trim().ToLowerInvariant());
        _language.SelectedIndex = li < 0 ? 0 : li;
        _autostart.Checked = Cmd.AutoStartEnabled;
        _minimized.Checked = cfg.StartMinimized;
        _checkUpdates.Checked = cfg.CheckUpdates;
        ShowUpdate();
        _adminState.Text = WindowOps.IsProcessElevated()
            ? L.T("SplitScreen est lancé en administrateur : il gère aussi ces fenêtres.")
            : L.T("Elles ne peuvent être gérées que si SplitScreen est lui aussi lancé en administrateur.");
        _admin.Text = WindowOps.IsProcessElevated() ? L.T("Supprimer le démarrage en administrateur…") : L.T("Démarrer en administrateur…");
        _help.Text = Cmd.HelpText().Replace("\t", "  —  ").Replace("\n", Environment.NewLine);
    }
}
