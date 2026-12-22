using System.Drawing.Drawing2D;
using Sector.App.Native;
using Sector.Core;
using Sector.Engine;

namespace Sector.App.UI;

/// <summary>
/// Icône de la zone de notification et son menu (reconstruit à chaque ouverture). Les actions passent par
/// <see cref="AppCommands"/>, partagé avec la fenêtre principale.
/// </summary>
internal sealed class TrayController : IDisposable
{
    private readonly SectorContext _ctx;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new() { RightToLeft = L.RightToLeft ? RightToLeft.Yes : RightToLeft.No };
    private readonly Icon _active = DrawIcon(active: true);
    private readonly Icon _paused = DrawIcon(active: false);
    private Action? _told; // clic sur la dernière bulle
    private readonly System.Windows.Forms.Timer _click = new() { Interval = SystemInformation.DoubleClickTime };

    public TrayController(SectorContext ctx)
    {
        _ctx = ctx;
        _menu.Opening += (_, e) => { e.Cancel = false; Build(); };
        _icon = new NotifyIcon { Icon = _active, Text = "Sector", ContextMenuStrip = _menu, Visible = true };
        // Clic : afficher les zones ; double-clic : ouvrir la fenêtre (le clic simple attend d'être sûr).
        _click.Tick += (_, _) => { _click.Stop(); Engine.OnHotkey(HotkeyAction.ShowZones); };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) { _click.Stop(); _click.Start(); } };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) { _click.Stop(); Cmd.OpenMainWindow(); } };
        _icon.BalloonTipClicked += (_, _) => _told?.Invoke();
        _menu.Items.Add("…"); // le menu doit contenir un élément pour que Opening soit déclenché
        ctx.Engine.StateChanged += UpdateIcon;
    }

    public Icon AppIcon => _active;

    private ZoneEngine Engine => _ctx.Engine;
    private AppConfig Config => _ctx.Config;
    private AppCommands Cmd => _ctx.Commands;

    private void UpdateIcon()
    {
        _icon.Icon = Engine.Paused ? _paused : _active;
        _icon.Text = Engine.Paused ? L.T("Sector (en pause)") : "Sector";
    }

    private void Build()
    {
        _menu.Items.Clear();
        Engine.RefreshMonitors();
        bool paused = Engine.Paused;
        int active = Engine.MonitorStates.Count(m => !m.Layout.IsFull && !Engine.IsSuspended(m));
        _menu.Items.Add(new ToolStripLabel(paused ? L.T("Sector · en pause")
            : active > 1 ? L.F("Sector · zones actives sur {0} écrans", active) : L.F("Sector · zones actives sur {0} écran", active))
        {
            Font = Theme.Bold, ForeColor = Theme.Text, Padding = new Padding(4, 6, 4, 6), Margin = new Padding(0, 0, 0, 2),
        });
        var pause = new ToolStripMenuItem(paused ? L.T("Reprendre") : L.T("Mettre en pause"));
        pause.Click += (_, _) => Cmd.SetPaused(!Engine.Paused);
        _menu.Items.Add(pause);
        _menu.Items.Add(new ToolStripSeparator());

        foreach (var ms in Engine.MonitorStates)
        {
            var sub = new ToolStripMenuItem(ms.Label);
            foreach (var layout in Config.AllLayouts())
            {
                var id = layout.Id;
                var item = new ToolStripMenuItem(layout.Name) { Checked = ms.Layout.Id == id };
                item.Click += (_, _) => Cmd.SetLayout(ms, id);
                sub.DropDownItems.Add(item);
            }
            sub.DropDownItems.Add(new ToolStripSeparator());
            var suspend = new ToolStripMenuItem(L.T("Écran entier temporaire (zones suspendues)"))
            {
                Checked = Engine.IsSuspended(ms), Enabled = !ms.Layout.IsFull, ShortcutKeyDisplayString = Cmd.KeyText(HotkeyAction.ToggleZones),
            };
            suspend.Click += (_, _) => Cmd.ToggleZones(ms);
            sub.DropDownItems.Add(suspend);
            var edit = new ToolStripMenuItem(L.T("Créer / modifier une disposition…"));
            edit.Click += (_, _) => Cmd.EditLayout(ms, null);
            sub.DropDownItems.Add(edit);
            var show = new ToolStripMenuItem(L.T("Montrer les zones"));
            show.Click += (_, _) => Cmd.FlashMonitor(ms);
            sub.DropDownItems.Add(show);
            _menu.Items.Add(sub);
        }

        var showAll = new ToolStripMenuItem(L.T("Afficher les zones")) { ShortcutKeyDisplayString = Cmd.KeyText(HotkeyAction.ShowZones) };
        showAll.Click += (_, _) => Cmd.ShowAllZones();
        _menu.Items.Add(showAll);
        _menu.Items.Add(BuildSnapshots());
        _menu.Items.Add(BuildRules());
        if (Config.Wallpaper.Enabled) _menu.Items.Add(BuildWallpaper());
        _menu.Items.Add(new ToolStripSeparator());

        var maxInZone = new ToolStripMenuItem(L.T("Bouton Agrandir"));
        foreach (var (mode, text) in Cmd.MaximizeModes)
        {
            var item = new ToolStripMenuItem(text) { Checked = Cmd.IsMaximizeMode(mode) };
            item.Click += (_, _) => Cmd.SetMaximizeMode(mode);
            maxInZone.DropDownItems.Add(item);
        }
        var fsInZone = new ToolStripMenuItem(L.T("Plein écran (F11, vidéo) dans la zone")) { Checked = Config.FullscreenInZone };
        fsInZone.Click += (_, _) => Cmd.SetFullscreenInZone(!Config.FullscreenInZone);
        var gap = new ToolStripMenuItem(L.T("Marge entre zones"));
        foreach (int g in new[] { 0, 4, 8, 12, 16, 24 })
        {
            var item = new ToolStripMenuItem($"{g} px") { Checked = Config.Gap == g };
            item.Click += (_, _) => Cmd.SetGap(g);
            gap.DropDownItems.Add(item);
        }
        var autostart = new ToolStripMenuItem(L.T("Démarrer avec Windows")) { Checked = Cmd.AutoStartEnabled };
        autostart.Click += (_, _) => Cmd.SetAutoStart(!autostart.Checked);
        var minimized = new ToolStripMenuItem(L.T("Démarrer réduit dans la zone de notification")) { Checked = Config.StartMinimized };
        minimized.Click += (_, _) => Cmd.SetStartMinimized(!Config.StartMinimized);
        var elevated = new ToolStripMenuItem(WindowOps.IsProcessElevated()
            ? L.T("Lancé en administrateur ✓ (gère aussi les fenêtres admin)")
            : L.T("Démarrer en administrateur (gérer les fenêtres admin)…"));
        elevated.Click += (_, _) => _ctx.ToggleElevatedTask(null);
        var cfg = new ToolStripMenuItem(L.T("Configuration"));
        cfg.DropDownItems.Add(L.T("Ouvrir config.json"), null, (_, _) => Cmd.OpenConfigFile());
        cfg.DropDownItems.Add(L.T("Recharger la configuration"), null, (_, _) => Cmd.ReloadConfig());
        cfg.DropDownItems.Add(L.T("Ouvrir les journaux"), null, (_, _) => Cmd.OpenLogs());
        var help = new ToolStripMenuItem(L.T("Aide — raccourcis"));
        help.Click += (_, _) => MessageBox.Show(Cmd.HelpText(), L.T("Sector — raccourcis"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        var options = new ToolStripMenuItem(L.T("Options"));
        options.DropDownItems.AddRange([fsInZone, gap, new ToolStripSeparator(), autostart, minimized, elevated, new ToolStripSeparator(), cfg, help]);
        _menu.Items.AddRange([maxInZone, options]);
        _menu.Items.Add(new ToolStripSeparator());

        var open = new ToolStripMenuItem(L.T("Ouvrir Sector")) { Font = Theme.Bold };
        open.Click += (_, _) => Cmd.OpenMainWindow();
        _menu.Items.Add(open);
        _menu.Items.Add(L.T("Quitter"), null, (_, _) => Cmd.Exit());
        FluentMenu.Apply(_menu);
    }

    private ToolStripMenuItem BuildSnapshots()
    {
        var root = new ToolStripMenuItem(L.T("Espaces de travail"));
        root.DropDownItems.Add(L.T("Enregistrer l'espace actuel…"), null, (_, _) => SaveSnapshot());
        if (Config.Snapshots.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var s in Config.Snapshots.ToList())
        {
            var item = new ToolStripMenuItem(L.F("{0} ({1} fenêtres)", s.Name, s.Entries.Count)) { ShortcutKeyDisplayString = s.Hotkey ?? "" };
            item.DropDownItems.Add(L.T("Restaurer"), null, (_, _) => Cmd.RestoreSnapshot(s));
            item.DropDownItems.Add(L.T("Remplacer par l'espace actuel"), null, (_, _) => Cmd.ReplaceSnapshot(s));
            item.DropDownItems.Add(L.T("Supprimer"), null, (_, _) => Cmd.DeleteSnapshot(s));
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(new ToolStripSeparator());
        root.DropDownItems.Add(L.T("Gérer les espaces…"), null, (_, _) => Cmd.OpenMainWindow("workspaces"));
        return root;
    }

    private ToolStripMenuItem BuildWallpaper()
    {
        var root = new ToolStripMenuItem(L.T("Fond d'écran"));
        var service = _ctx.Wallpaper;
        if (service.HasSlideshow && !service.Released)
        {
            root.DropDownItems.Add(new ToolStripMenuItem(L.T("Image suivante"), null, (_, _) => service.Step(1)) { ShortcutKeyDisplayString = Config.Wallpaper.NextHotkey ?? "" });
            root.DropDownItems.Add(L.T("Image précédente"), null, (_, _) => service.Step(-1));
            root.DropDownItems.Add(service.Paused ? L.T("Reprendre le diaporama") : L.T("Mettre le diaporama en pause"), null, (_, _) => service.SetPaused(!service.Paused));
            root.DropDownItems.Add(new ToolStripSeparator());
        }
        foreach (var p in Config.Wallpaper.Profiles)
        {
            var name = p.Name;
            root.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => Cmd.SelectWallpaperProfile(name)) { Checked = p == Config.Wallpaper.Active(), ShortcutKeyDisplayString = p.Hotkey ?? "" });
        }
        root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (id, file, rotates) in service.Images())
        {
            var item = new ToolStripMenuItem(L.F("Écran {0}", Engine.MonitorStates.First(m => m.Id == id).Info.Number) + " · " + service.NameOf(file).Replace("&", "&&"));
            item.DropDownItems.Add(L.T("Ouvrir l'emplacement"), null, (_, _) => Cmd.OpenWallpaperFolder(file));
            if (rotates) item.DropDownItems.Add(L.T("Ne plus jamais l'afficher"), null, (_, _) => Cmd.ExcludeWallpaper(file));
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(L.T("Régler le fond d'écran…"), null, (_, _) => Cmd.OpenMainWindow("wallpaper"));
        return root;
    }

    private void SaveSnapshot()
    {
        var input = InputDialog.Ask(L.T("Enregistrer l'espace de travail"),
            L.T("Nom de l'espace (ex. « Dev ») et raccourci facultatif (ex. « Ctrl+Alt+Win+F1 ») :"),
            L.F("Espace {0}", Config.Snapshots.Count + 1), $"{DefaultHotkeys.Mod}+F{Math.Min(12, Config.Snapshots.Count + 1)}");
        if (input is not var (name, hotkey) || string.IsNullOrWhiteSpace(name)) return;
        if (!string.IsNullOrWhiteSpace(hotkey) && Hotkey.Parse(hotkey) is null)
        {
            MessageBox.Show(L.F("Raccourci « {0} » invalide : l'espace est enregistré sans raccourci.", hotkey), "Sector");
            hotkey = null;
        }
        Cmd.SaveSnapshot(name, hotkey);
        if (_ctx.Hotkeys.SnapshotProblems.TryGetValue(name.Trim(), out var p))
            Balloon(L.T("Raccourcis"), L.F("Espace « {0} » : {1}.", name.Trim(), p), ToolTipIcon.Warning);
    }

    private ToolStripMenuItem BuildRules()
    {
        var root = new ToolStripMenuItem(L.T("Règles par application"));
        var fg = Win32.GetForegroundWindow();
        root.DropDownItems.Add(L.T("Toujours ouvrir l'application active dans sa zone actuelle"), null, (_, _) => AddRuleFromActive(fg, ignore: false));
        root.DropDownItems.Add(L.T("Ne jamais gérer l'application active"), null, (_, _) => AddRuleFromActive(fg, ignore: true));
        if (Config.Rules.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var r in Config.Rules.ToList())
        {
            var item = new ToolStripMenuItem(RuleLogic.Describe(r));
            item.DropDownItems.Add(L.T("Supprimer"), null, (_, _) => Cmd.DeleteRule(r));
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(new ToolStripSeparator());
        root.DropDownItems.Add(L.T("Gérer les règles…"), null, (_, _) => Cmd.OpenMainWindow("rules"));
        return root;
    }

    private void AddRuleFromActive(nint hwnd, bool ignore)
    {
        var done = Cmd.AddRuleFromActive(hwnd, ignore);
        if (done is null) Balloon(L.T("Règles"), L.T("Activez d'abord la fenêtre de l'application, puis ouvrez le menu."), ToolTipIcon.Info);
        else Balloon(L.T("Règle ajoutée"), done, ToolTipIcon.Info);
    }

    public void Balloon(string title, string text, ToolTipIcon icon, Action? clicked = null)
    {
        _told = clicked;
        try { _icon.ShowBalloonTip(5000, title, text, icon); }
        catch (Exception ex) { Log.Warn("Bulle : " + ex.Message); }
    }

    private static Icon DrawIcon(bool active)
    {
        var topColor = active ? Color.FromArgb(15, 118, 110) : Color.FromArgb(142, 142, 147);
        var bottomColor = active ? Color.FromArgb(20, 184, 166) : Color.FromArgb(102, 142, 142, 147);
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            g.ScaleTransform(0.5f, 0.5f);
            using var top = InterlockHalf();
            using var bottom = (GraphicsPath)top.Clone();
            using var rot = new Matrix();
            rot.RotateAt(180f, new PointF(32f, 32f));
            bottom.Transform(rot);
            using var bTop = new SolidBrush(topColor);
            using var bBottom = new SolidBrush(bottomColor);
            g.FillPath(bTop, top);
            g.FillPath(bBottom, bottom);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static GraphicsPath InterlockHalf()
    {
        var path = new GraphicsPath();
        path.AddLine(18, 6, 52, 6);
        path.AddArc(48, 6, 8, 8, 270, 90);
        path.AddLine(56, 10, 56, 14);
        path.AddArc(48, 10, 8, 8, 0, 90);
        path.AddLine(52, 18, 22, 18);
        path.AddArc(20, 18, 4, 4, 270, -90);
        path.AddLine(20, 20, 20, 24);
        path.AddArc(20, 22, 4, 4, 180, -90);
        path.AddLine(22, 26, 26, 26);
        path.AddArc(24, 26, 4, 4, 270, 90);
        path.AddLine(28, 28, 28, 36);
        path.AddArc(24, 34, 4, 4, 0, 90);
        path.AddLine(26, 38, 18, 38);
        path.AddArc(8, 18, 20, 20, 90, 90);
        path.AddLine(8, 28, 8, 16);
        path.AddArc(8, 6, 20, 20, 180, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        _ctx.Engine.StateChanged -= UpdateIcon;
        _click.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _active.Dispose();
        _paused.Dispose();
    }
}

/// <summary>Menus au rendu Fluent (clair ou sombre selon Windows) : survol arrondi, coche d'accent, séparateurs fins.</summary>
internal static class FluentMenu
{
    private static readonly FluentMenuRenderer Renderer = new();

    /// <summary>Applique le rendu au menu et à tous ses sous-menus.</summary>
    public static void Apply(ToolStripDropDown menu)
    {
        menu.Renderer = Renderer;
        menu.Font = Theme.Body;
        menu.ForeColor = Theme.Text;
        menu.Padding = new Padding(4, 4, 4, 4);
        foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
        {
            item.Padding = new Padding(4, 5, 4, 5);
            if (item.HasDropDownItems) Apply(item.DropDown);
        }
    }

    internal static Color Back => Theme.Dark ? Color.FromArgb(44, 44, 44) : Color.FromArgb(249, 249, 249);

    private sealed class FluentMenuRenderer() : ToolStripProfessionalRenderer(new Palette())
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(Back);
            e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var p = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using var path = Theme.Round(r, e.ToolStrip?.LogicalToDeviceUnits(Theme.ControlRadius) ?? 4);
            using var b = new SolidBrush(Theme.Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(234, 234, 234));
            g.FillPath(b, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Disabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Text;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, "", Theme.SmallIcons, e.ImageRectangle, Theme.AccentText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var p = new Pen(Theme.Divider);
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(p, 8, y, e.Item.Width - 8, y);
        }
    }

    private sealed class Palette : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Back;
        public override Color SeparatorDark => Theme.Divider;
        public override Color SeparatorLight => Back;
    }
}

/// <summary>Petite boîte de saisie : nom + raccourci facultatif.</summary>
internal static class InputDialog
{
    public static (string Name, string? Hotkey)? Ask(string title, string prompt, string defName, string defHotkey)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12),
            TopMost = true, RightToLeft = L.RightToLeft ? RightToLeft.Yes : RightToLeft.No,
        };
        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        var label = new Label { Text = prompt, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 8) };
        layout.Controls.Add(label, 0, 0);
        layout.SetColumnSpan(label, 2);
        layout.Controls.Add(new Label { Text = L.T("Nom :"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        var name = new TextBox { Text = defName, Width = 280 };
        layout.Controls.Add(name, 1, 1);
        layout.Controls.Add(new Label { Text = L.T("Raccourci :"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        var hk = new TextBox { Text = defHotkey, Width = 280 };
        layout.Controls.Add(hk, 1, 2);
        var ok = new Button { Text = L.T("Enregistrer"), DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = L.T("Annuler"), DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(buttons, 0, 3);
        layout.SetColumnSpan(buttons, 2);
        f.Controls.Add(layout);
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        return f.ShowDialog() == DialogResult.OK ? (name.Text, string.IsNullOrWhiteSpace(hk.Text) ? null : hk.Text.Trim()) : null;
    }
}
