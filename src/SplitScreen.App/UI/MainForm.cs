using System.Drawing.Drawing2D;
using SplitScreen.Core;
using SplitScreen.Engine;
using FormsTimer = System.Windows.Forms.Timer;

namespace SplitScreen.App.UI;

/// <summary>
/// Fenêtre principale (« Centre de contrôle »). Une seule instance ; la fermer ne quitte pas SplitScreen.
/// Navigation à gauche (recherche d'un réglage, 6 pages, Options séparé en bas). Les pages sont créées à la
/// première visite et rechargées sur <see cref="ZoneEngine.StateChanged"/> (regroupé par un minuteur
/// de 100 ms : un changement au clavier apparaît en moins de 500 ms).
/// </summary>
internal sealed class MainForm : Form
{
    private static readonly string[] Order = ["home", "screens", "hotkeys", "rules", "workspaces", "options"];
    private const int NavWidth = 268, NavItemHeight = 40, NavSeparator = 17;

    private readonly SplitScreenContext _ctx;
    private readonly ListBox _nav, _results;
    private readonly SearchBox _search;
    private readonly Panel _left, _host;
    private readonly Dictionary<string, Page> _pages = new();
    private readonly FormsTimer _refresh = new() { Interval = 100 };
    private readonly string _statePath;
    private Page? _current;
    private int _hoverIndex = -1;

    /// <summary>Réglages proposés par la recherche (texte affiché, page, texte du contrôle à atteindre).</summary>
    private static readonly SettingsSearch.Entry[] SearchEntries =
    [
        new(L.T("Mettre en pause ou reprendre"), "home", L.T("Mettre en pause")),
        new(L.T("Afficher les zones"), "home"),
        new(L.T("Suspendre les zones d'un écran"), "home", L.T("Suspendre les zones")),
        new(L.T("Choisir la disposition d'un écran"), "screens", L.T("Carte des écrans")),
        new(L.T("Nouvelle disposition"), "screens"),
        new(L.T("Modifier la disposition actuelle"), "screens"),
        new(L.T("Dupliquer une disposition"), "screens", L.T("Dupliquer")),
        new(L.T("Renommer une disposition"), "screens", L.T("Renommer")),
        new(L.T("Supprimer une disposition"), "screens", L.T("Supprimer")),
        new(L.T("Marge entre zones"), "screens"),
        new(L.T("Disposition des nouveaux écrans"), "screens", L.T("Disposition des écrans jamais vus")),
        new(L.T("Modifier un raccourci"), "hotkeys", L.T("Nouvelle combinaison")),
        new(L.T("Désactiver un raccourci"), "hotkeys", L.T("Désactiver")),
        new(L.T("Réinitialiser les raccourcis"), "hotkeys", L.T("Tout réinitialiser")),
        new(L.T("Touche du glisser (Maj, Ctrl, Alt)"), "hotkeys", L.T("Touche du glisser")),
        new(L.T("Ajouter une règle depuis une fenêtre"), "rules", L.T("Ajouter depuis une fenêtre ouverte")),
        new(L.T("Ajouter une règle à la main"), "rules", L.T("Ajouter à la main")),
        new(L.T("Ne jamais gérer une application"), "rules", L.T("Ne jamais gérer")),
        new(L.T("Tester une règle"), "rules", L.T("Tester")),
        new(L.T("Applications ignorées"), "rules"),
        new(L.T("Enregistrer l'espace actuel"), "workspaces"),
        new(L.T("Restaurer un espace de travail"), "workspaces", L.T("Restaurer")),
        new(L.T("Raccourci d'un espace de travail"), "workspaces", L.T("Raccourci de l'espace")),
        new(L.T("Fenêtres mémorisées"), "workspaces"),
        new(L.T("Bouton Agrandir des fenêtres"), "options"),
        new(L.T("Réafficher le bouton Agrandir dans la zone"), "options", L.T("Réafficher le bouton")),
        new(L.T("Plein écran (F11, vidéo) limité à la zone"), "options"),
        new(L.T("Replacer les fenêtres après un changement d'écrans"), "options"),
        new(L.T("Démarrer avec Windows"), "options", L.T("Démarrer SplitScreen avec Windows")),
        new(L.T("Démarrer en administrateur"), "options", L.T("Fenêtres lancées en administrateur")),
        new(L.T("Ouvrir config.json"), "options"),
        new(L.T("Recharger la configuration"), "options"),
        new(L.T("Ouvrir les journaux"), "options"),
        new(L.T("Aide — raccourcis"), "options", L.T("Aide des raccourcis")),
        new(L.T("Quitter SplitScreen"), "options"),
    ];

    private static readonly Dictionary<string, string> Glyphs = new()
    {
        ["home"] = "", ["screens"] = "", ["hotkeys"] = "", ["rules"] = "", ["workspaces"] = "", ["options"] = "",
    };

    public MainForm(SplitScreenContext ctx, string? page)
    {
        _ctx = ctx;
        _statePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ctx.ConfigPath))!, "ui-state.json");
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Text = "SplitScreen";
        RightToLeft = L.RightToLeft ? RightToLeft.Yes : RightToLeft.No;
        Icon = ctx.AppIcon;
        Font = Theme.Body;
        BackColor = Theme.Content;
        ForeColor = Theme.Text;
        MinimumSize = new Size(880, 600);
        ClientSize = new Size(1160, 800);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        _left = new Panel { Dock = DockStyle.Left, Width = NavWidth, BackColor = Theme.Nav, Padding = new Padding(12, 8, 8, 8) };
        _nav = new ListBox
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawVariable,
            BackColor = Theme.Nav, ForeColor = Theme.Text, IntegralHeight = false,
            AccessibleName = L.T("Navigation"), AccessibleDescription = L.T("Pages de SplitScreen (Ctrl+1 à Ctrl+6)"),
        };
        _nav.MeasureItem += (_, e) => e.ItemHeight = LogicalToDeviceUnits(NavItemHeight + (Order[e.Index] == "options" ? NavSeparator : 0));
        _nav.DrawItem += DrawNavItem;
        _nav.MouseMove += (_, e) => SetHover(_nav.IndexFromPoint(e.Location));
        _nav.MouseLeave += (_, _) => SetHover(-1);
        _nav.SelectedIndexChanged += (_, _) => { if (_nav.SelectedIndex >= 0) ShowPage(Order[_nav.SelectedIndex]); };

        _search = new SearchBox(L.T("Rechercher un réglage")) { Dock = DockStyle.Top };
        _search.Box.AccessibleDescription = L.T("Tapez quelques lettres, flèche bas pour choisir, Entrée pour ouvrir (Ctrl+F)");
        _search.Box.TextChanged += (_, _) => UpdateResults();
        _search.Box.KeyDown += OnSearchKey;
        _results = new ListBox
        {
            Dock = DockStyle.Top, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, IntegralHeight = false,
            Visible = false, AccessibleName = L.T("Résultats de la recherche"), DrawMode = DrawMode.OwnerDrawFixed,
        };
        _results.DrawItem += DrawResult;
        _results.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; OpenResult(); }
            else if (e.KeyCode == Keys.Escape) { e.Handled = true; _search.Box.Focus(); }
            else if (e.KeyCode == Keys.Up && _results.SelectedIndex <= 0) { e.Handled = true; _search.Box.Focus(); }
        };
        _results.MouseClick += (_, _) => OpenResult();
        _left.Controls.Add(_nav);
        _left.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12, BackColor = Theme.Nav });
        _left.Controls.Add(_results);
        _left.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4, BackColor = Theme.Nav });
        _left.Controls.Add(_search);

        _host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Content };
        Controls.Add(_host);
        Controls.Add(_left);
        foreach (var key in Order) _nav.Items.Add(PageTitle(key));
        ResumeLayout(false);

        var state = UiState.Parse(TryRead(_statePath));
        var screens = Screen.AllScreens.Select(s => new RectI(s.WorkingArea.Left, s.WorkingArea.Top, s.WorkingArea.Right, s.WorkingArea.Bottom));
        if (state.RestorableBounds(screens, MinimumSize.Width / 2, MinimumSize.Height / 2) is { } b)
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(b.Left, b.Top, b.Width, b.Height);
            if (state.Maximized) WindowState = FormWindowState.Maximized;
        }
        string first = page ?? state.Page;
        int idx = Array.IndexOf(Order, first);
        _nav.SelectedIndex = idx < 0 ? 0 : idx;
        ActiveControl = _nav; // focus initial : la navigation (flèches pour changer de page)

        _refresh.Tick += (_, _) => { _refresh.Stop(); _current?.Reload(); };
        _ctx.Engine.StateChanged += OnStateChanged;
    }

    private static string? TryRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (IOException) { return null; }
    }

    private static string PageTitle(string key) => key switch
    {
        "home" => L.T("Accueil"), "screens" => L.T("Écrans et dispositions"), "hotkeys" => L.T("Raccourcis"),
        "rules" => L.T("Règles par application"), "workspaces" => L.T("Espaces de travail"), _ => L.T("Options"),
    };

    private void OnStateChanged()
    {
        if (IsDisposed || !Visible) return;
        _refresh.Stop();
        _refresh.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Barre de titre de la couleur de la fenêtre : un seul fond, comme les applications de Windows 11.
        Native.Win32.SetCaptionColor(Handle, Theme.Window);
    }

    /// <summary>Affiche une page (clé) ; inconnue = accueil.</summary>
    public void ShowPage(string key)
    {
        int idx = Array.IndexOf(Order, key);
        if (idx < 0) { key = "home"; idx = 0; }
        if (_nav.SelectedIndex != idx) { _nav.SelectedIndex = idx; return; } // rappelle ShowPage
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long built = 0;
        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                "home" => new HomePage(_ctx),
                "screens" => new ScreensPage(_ctx),
                "hotkeys" => new HotkeysPage(_ctx),
                "rules" => new RulesPage(_ctx),
                "workspaces" => new WorkspacesPage(_ctx),
                _ => (Page)new OptionsPage(_ctx),
            };
            page.Navigate += ShowPage;
            page.Visible = false;
            _pages[key] = page;
            _host.Controls.Add(page);
            built = sw.ElapsedMilliseconds;
        }
        page.Reload();
        Log.Debug($"Page {key} : construite en {built} ms, chargée en {sw.ElapsedMilliseconds - built} ms.");
        page.Visible = true;
        page.BringToFront();
        foreach (var p in _pages.Values) if (p != page) p.Visible = false;
        _current = page;
        Text = $"SplitScreen — {page.Title}";
        AccessibilityObject.RaiseAutomationNotification(System.Windows.Forms.Automation.AutomationNotificationKind.Other,
            System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent, page.Title);
    }

    // ── Recherche ──

    private void UpdateResults()
    {
        var found = SettingsSearch.Find(_search.Box.Text, SearchEntries).Take(6).ToList();
        _results.BeginUpdate();
        _results.Items.Clear();
        foreach (var r in found) _results.Items.Add(r);
        _results.EndUpdate();
        _results.ItemHeight = LogicalToDeviceUnits(44);
        _results.Height = found.Count * _results.ItemHeight;
        _results.Visible = _search.Box.Text.Trim().Length > 0;
        if (_results.Visible && found.Count == 0)
        {
            _results.Items.Add(L.T("Aucun réglage trouvé"));
            _results.Height = _results.ItemHeight;
        }
        if (_results.Visible)
            _search.Box.AccessibilityObject.RaiseAutomationNotification(System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                System.Windows.Forms.Automation.AutomationNotificationProcessing.ImportantMostRecent,
                found.Count == 0 ? L.T("Aucun réglage trouvé")
                : found.Count > 1 ? L.F("{0} résultats", found.Count) : L.F("{0} résultat", found.Count));
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Down when _results.Visible && _results.Items.Count > 0 && _results.Items[0] is SettingsSearch.Entry:
                e.Handled = e.SuppressKeyPress = true;
                _results.Focus();
                _results.SelectedIndex = 0;
                break;
            case Keys.Enter:
                e.Handled = e.SuppressKeyPress = true;
                if (_results.Items.Count > 0 && _results.SelectedIndex < 0) _results.SelectedIndex = 0;
                OpenResult();
                break;
            case Keys.Escape when _search.Box.Text.Length > 0:
                e.Handled = e.SuppressKeyPress = true;
                _search.Box.Clear();
                break;
        }
    }

    private void OpenResult()
    {
        if (_results.SelectedItem is not SettingsSearch.Entry entry) return;
        _search.Box.Clear();
        ShowPage(entry.Page);
        _pages[entry.Page].Reveal(entry.Target ?? entry.Text);
    }

    private void DrawResult(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var g = e.Graphics;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(selected ? Theme.CardHover : Theme.Card)) g.FillRectangle(bg, e.Bounds);
        var pad = LogicalToDeviceUnits(10);
        if (_results.Items[e.Index] is SettingsSearch.Entry entry)
        {
            var top = new Rectangle(e.Bounds.Left + pad, e.Bounds.Top + LogicalToDeviceUnits(4), e.Bounds.Width - 2 * pad, e.Bounds.Height / 2);
            TextRenderer.DrawText(g, entry.Text, Theme.Body, top, Theme.Text, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis);
            var bottom = new Rectangle(top.Left, top.Bottom, top.Width, e.Bounds.Height / 2 - LogicalToDeviceUnits(4));
            TextRenderer.DrawText(g, PageTitle(entry.Page), Theme.Small, bottom, Theme.Muted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis);
        }
        else
            TextRenderer.DrawText(g, _results.Items[e.Index].ToString(), Theme.Small, Rectangle.Inflate(e.Bounds, -pad, 0), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        if (selected)
        {
            using var accent = new SolidBrush(Theme.AccentText);
            g.FillRectangle(accent, e.Bounds.Left, e.Bounds.Top + LogicalToDeviceUnits(10), LogicalToDeviceUnits(3), e.Bounds.Height - LogicalToDeviceUnits(20));
        }
    }

    // ── Navigation ──

    private void SetHover(int index)
    {
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        _nav.Invalidate();
    }

    private void DrawNavItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var g = e.Graphics;
        using (var bg = new SolidBrush(Theme.Nav)) g.FillRectangle(bg, e.Bounds);
        string key = Order[e.Index];
        var item = e.Bounds;
        if (key == "options")
        {
            int sep = LogicalToDeviceUnits(NavSeparator);
            using var line = new Pen(Theme.Divider);
            int y = item.Top + sep / 2;
            g.DrawLine(line, item.Left + LogicalToDeviceUnits(8), y, item.Right - LogicalToDeviceUnits(8), y);
            item = new Rectangle(item.Left, item.Top + sep, item.Width, item.Height - sep);
        }
        bool selected = (e.State & DrawItemState.Selected) != 0;
        var pill = Rectangle.Inflate(item, -LogicalToDeviceUnits(2), -LogicalToDeviceUnits(2));
        if (selected || e.Index == _hoverIndex)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Theme.Round(pill, LogicalToDeviceUnits(Theme.ControlRadius));
            using var bg = new SolidBrush(selected ? Theme.NavSelected : Theme.NavHover);
            g.FillPath(bg, path);
        }
        if (selected)
        {
            int bar = LogicalToDeviceUnits(3), h = LogicalToDeviceUnits(16);
            using var path = Theme.Round(new Rectangle(pill.Left, pill.Top + (pill.Height - h) / 2, bar, h), bar / 2f);
            using var accent = new SolidBrush(Theme.AccentText);
            g.FillPath(accent, path);
        }
        g.SmoothingMode = SmoothingMode.None;
        var iconRect = new Rectangle(item.Left + LogicalToDeviceUnits(14), item.Top, LogicalToDeviceUnits(20), item.Height);
        TextRenderer.DrawText(g, Glyphs[key], Theme.Icons, iconRect, Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        var textRect = new Rectangle(iconRect.Right + LogicalToDeviceUnits(14), item.Top, item.Right - iconRect.Right - LogicalToDeviceUnits(18), item.Height);
        TextRenderer.DrawText(g, PageTitle(key), selected ? Theme.Bold : Theme.Body, textRect, Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if ((e.State & DrawItemState.Focus) != 0 && _nav.Focused && (e.State & DrawItemState.NoFocusRect) == 0)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Theme.Round(pill, LogicalToDeviceUnits(Theme.ControlRadius));
            using var pen = new Pen(Theme.Text, LogicalToDeviceUnits(2));
            g.DrawPath(pen, path);
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _left.Width = LogicalToDeviceUnits(NavWidth);
        // hauteurs variables : mesurées à l'ajout, on réinsère donc les éléments
        int sel = _nav.SelectedIndex;
        _nav.BeginUpdate();
        _nav.Items.Clear();
        foreach (var key in Order) _nav.Items.Add(PageTitle(key));
        _nav.SelectedIndex = sel;
        _nav.EndUpdate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Ctrl+1..6 : page directe ; Ctrl+Tab / Ctrl+Maj+Tab : page suivante / précédente ; Ctrl+F : recherche.
        if ((keyData & Keys.Control) != 0 && (keyData & Keys.Alt) == 0)
        {
            var key = keyData & Keys.KeyCode;
            if (key is >= Keys.D1 and <= Keys.D6) { _nav.SelectedIndex = key - Keys.D1; return true; }
            if (key == Keys.F) { _search.Box.Focus(); _search.Box.SelectAll(); return true; }
            if (key == Keys.Tab)
            {
                int d = (keyData & Keys.Shift) != 0 ? -1 : 1;
                _nav.SelectedIndex = (_nav.SelectedIndex + d + Order.Length) % Order.Length;
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        SaveState();
    }

    private void SaveState()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        var state = new UiState
        {
            X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, Maximized = WindowState == FormWindowState.Maximized,
            Page = _nav.SelectedIndex >= 0 ? Order[_nav.SelectedIndex] : "home",
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(_statePath, state.Serialize());
        }
        catch (Exception ex) { Log.Warn("État de la fenêtre : " + ex.Message); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ctx.Engine.StateChanged -= OnStateChanged;
            _refresh.Dispose();
        }
        base.Dispose(disposing);
    }
}
