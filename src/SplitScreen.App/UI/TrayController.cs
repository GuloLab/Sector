using System.Drawing.Drawing2D;
using SplitScreen.App.Engine;
using SplitScreen.App.Native;
using SplitScreen.Core;

namespace SplitScreen.App.UI;

/// <summary>
/// Icône de la zone de notification et son menu (reconstruit à chaque ouverture). Les actions passent par
/// <see cref="AppCommands"/>, partagé avec la fenêtre principale.
/// </summary>
internal sealed class TrayController : IDisposable
{
    private readonly SplitScreenContext _ctx;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly Icon _active = DrawIcon(Color.FromArgb(0, 120, 215));
    private readonly Icon _paused = DrawIcon(Color.Gray);
    private readonly System.Windows.Forms.Timer _click = new() { Interval = SystemInformation.DoubleClickTime };

    public TrayController(SplitScreenContext ctx)
    {
        _ctx = ctx;
        _menu.Opening += (_, e) => { e.Cancel = false; Build(); };
        _icon = new NotifyIcon { Icon = _active, Text = "SplitScreen", ContextMenuStrip = _menu, Visible = true };
        // Clic : afficher les zones ; double-clic : ouvrir la fenêtre (le clic simple attend d'être sûr).
        _click.Tick += (_, _) => { _click.Stop(); Engine.OnHotkey(HotkeyAction.ShowZones); };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) { _click.Stop(); _click.Start(); } };
        _icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) { _click.Stop(); Cmd.OpenMainWindow(); } };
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
        _icon.Text = Engine.Paused ? "SplitScreen (en pause)" : "SplitScreen";
    }

    private void Build()
    {
        _menu.Items.Clear();
        var open = new ToolStripMenuItem("Ouvrir SplitScreen") { Font = new Font(_menu.Font, FontStyle.Bold) };
        open.Click += (_, _) => Cmd.OpenMainWindow();
        _menu.Items.Add(open);
        _menu.Items.Add(new ToolStripSeparator());
        Engine.RefreshMonitors();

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
            var suspend = new ToolStripMenuItem("Écran entier temporaire (zones suspendues)")
            {
                Checked = Engine.IsSuspended(ms), Enabled = !ms.Layout.IsFull, ShortcutKeyDisplayString = Cmd.KeyText(HotkeyAction.ToggleZones),
            };
            suspend.Click += (_, _) => Cmd.ToggleZones(ms);
            sub.DropDownItems.Add(suspend);
            var edit = new ToolStripMenuItem("Créer / modifier une disposition…");
            edit.Click += (_, _) => Cmd.EditLayout(ms, null);
            sub.DropDownItems.Add(edit);
            var show = new ToolStripMenuItem("Montrer les zones");
            show.Click += (_, _) => Cmd.FlashMonitor(ms);
            sub.DropDownItems.Add(show);
            _menu.Items.Add(sub);
        }

        var showAll = new ToolStripMenuItem("Afficher les zones") { ShortcutKeyDisplayString = Cmd.KeyText(HotkeyAction.ShowZones) };
        showAll.Click += (_, _) => Cmd.ShowAllZones();
        _menu.Items.Add(showAll);
        _menu.Items.Add(BuildSnapshots());
        _menu.Items.Add(new ToolStripSeparator());

        var maxInZone = new ToolStripMenuItem("Bouton Agrandir");
        foreach (var (mode, text) in AppCommands.MaximizeModes)
        {
            var item = new ToolStripMenuItem(text) { Checked = Config.MaximizeMode == mode };
            item.Click += (_, _) => Cmd.SetMaximizeMode(mode);
            maxInZone.DropDownItems.Add(item);
        }
        var fsInZone = new ToolStripMenuItem("Plein écran (F11, vidéo) dans la zone") { Checked = Config.FullscreenInZone };
        fsInZone.Click += (_, _) => Cmd.SetFullscreenInZone(!Config.FullscreenInZone);
        var gap = new ToolStripMenuItem("Marge entre zones");
        foreach (int g in new[] { 0, 4, 8, 12, 16, 24 })
        {
            var item = new ToolStripMenuItem($"{g} px") { Checked = Config.Gap == g };
            item.Click += (_, _) => Cmd.SetGap(g);
            gap.DropDownItems.Add(item);
        }
        _menu.Items.AddRange([maxInZone, fsInZone, gap, BuildRules()]);
        _menu.Items.Add(new ToolStripSeparator());

        var autostart = new ToolStripMenuItem("Démarrer avec Windows") { Checked = Cmd.AutoStartEnabled };
        autostart.Click += (_, _) => Cmd.SetAutoStart(!autostart.Checked);
        var elevated = new ToolStripMenuItem(Cmd.IsElevated
            ? "Lancé en administrateur ✓ (gère aussi les fenêtres admin)"
            : "Démarrer en administrateur (gérer les fenêtres admin)…");
        elevated.Click += (_, _) => Cmd.ToggleElevatedTask(null);
        _menu.Items.AddRange([autostart, elevated]);

        var cfg = new ToolStripMenuItem("Configuration");
        cfg.DropDownItems.Add("Ouvrir config.json", null, (_, _) => Cmd.OpenConfigFile());
        cfg.DropDownItems.Add("Recharger la configuration", null, (_, _) => Cmd.ReloadConfig());
        cfg.DropDownItems.Add("Ouvrir les journaux", null, (_, _) => Cmd.OpenLogs());
        _menu.Items.Add(cfg);
        _menu.Items.Add("Aide — raccourcis", null, (_, _) =>
            MessageBox.Show(Cmd.HelpText(), "SplitScreen — raccourcis", MessageBoxButtons.OK, MessageBoxIcon.Information));

        var pause = new ToolStripMenuItem("Pause") { Checked = Engine.Paused };
        pause.Click += (_, _) => Cmd.SetPaused(!Engine.Paused);
        _menu.Items.Add(pause);
        _menu.Items.Add("Quitter", null, (_, _) => Cmd.Exit());
    }

    private ToolStripMenuItem BuildSnapshots()
    {
        var root = new ToolStripMenuItem("Espaces de travail");
        root.DropDownItems.Add("Enregistrer l'espace actuel…", null, (_, _) => SaveSnapshot());
        if (Config.Snapshots.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var s in Config.Snapshots.ToList())
        {
            var item = new ToolStripMenuItem($"{s.Name} ({s.Entries.Count} fenêtres)") { ShortcutKeyDisplayString = s.Hotkey ?? "" };
            item.DropDownItems.Add("Restaurer", null, (_, _) => Cmd.RestoreSnapshot(s));
            item.DropDownItems.Add("Remplacer par l'espace actuel", null, (_, _) => Cmd.ReplaceSnapshot(s));
            item.DropDownItems.Add("Supprimer", null, (_, _) => Cmd.DeleteSnapshot(s));
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(new ToolStripSeparator());
        root.DropDownItems.Add("Gérer les espaces…", null, (_, _) => Cmd.OpenMainWindow("workspaces"));
        return root;
    }

    private void SaveSnapshot()
    {
        var input = InputDialog.Ask("Enregistrer l'espace de travail",
            "Nom de l'espace (ex. « Dev ») et raccourci facultatif (ex. « Ctrl+Alt+Win+F1 ») :",
            $"Espace {Config.Snapshots.Count + 1}", $"{DefaultHotkeys.Mod}+F{Math.Min(12, Config.Snapshots.Count + 1)}");
        if (input is not var (name, hotkey) || string.IsNullOrWhiteSpace(name)) return;
        if (!string.IsNullOrWhiteSpace(hotkey) && Hotkey.Parse(hotkey) is null)
        {
            MessageBox.Show($"Raccourci « {hotkey} » invalide : l'espace est enregistré sans raccourci.", "SplitScreen");
            hotkey = null;
        }
        Cmd.SaveSnapshot(name, hotkey);
        if (_ctx.Hotkeys.SnapshotProblems.TryGetValue(name.Trim(), out var p))
            Balloon("Raccourcis", $"Espace « {name.Trim()} » : {p}.", ToolTipIcon.Warning);
    }

    private ToolStripMenuItem BuildRules()
    {
        var root = new ToolStripMenuItem("Règles par application");
        var fg = Win32.GetForegroundWindow();
        root.DropDownItems.Add("Toujours ouvrir l'application active dans sa zone actuelle", null, (_, _) => AddRuleFromActive(fg, ignore: false));
        root.DropDownItems.Add("Ne jamais gérer l'application active", null, (_, _) => AddRuleFromActive(fg, ignore: true));
        if (Config.Rules.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var r in Config.Rules.ToList())
        {
            var item = new ToolStripMenuItem(RuleLogic.Describe(r));
            item.DropDownItems.Add("Supprimer", null, (_, _) => Cmd.DeleteRule(r));
            root.DropDownItems.Add(item);
        }
        root.DropDownItems.Add(new ToolStripSeparator());
        root.DropDownItems.Add("Gérer les règles…", null, (_, _) => Cmd.OpenMainWindow("rules"));
        return root;
    }

    private void AddRuleFromActive(nint hwnd, bool ignore)
    {
        var done = Cmd.AddRuleFromActive(hwnd, ignore);
        if (done is null) Balloon("Règles", "Activez d'abord la fenêtre de l'application, puis ouvrez le menu.", ToolTipIcon.Info);
        else Balloon("Règle ajoutée", done, ToolTipIcon.Info);
    }

    public void Balloon(string title, string text, ToolTipIcon icon)
    {
        try { _icon.ShowBalloonTip(5000, title, text, icon); }
        catch (Exception ex) { Log.Warn("Bulle : " + ex.Message); }
    }

    private static Icon DrawIcon(Color accent)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var b = new SolidBrush(accent);
            using var light = new SolidBrush(Color.FromArgb(220, accent));
            g.FillRectangle(b, 2, 4, 13, 11);
            g.FillRectangle(light, 17, 4, 13, 11);
            g.FillRectangle(light, 2, 17, 13, 11);
            g.FillRectangle(b, 17, 17, 13, 11);
        }
        return Icon.FromHandle(bmp.GetHicon());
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

/// <summary>Petite boîte de saisie : nom + raccourci facultatif.</summary>
internal static class InputDialog
{
    public static (string Name, string? Hotkey)? Ask(string title, string prompt, string defName, string defHotkey)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12),
            TopMost = true,
        };
        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        var label = new Label { Text = prompt, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 8) };
        layout.Controls.Add(label, 0, 0);
        layout.SetColumnSpan(label, 2);
        layout.Controls.Add(new Label { Text = "Nom :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        var name = new TextBox { Text = defName, Width = 280 };
        layout.Controls.Add(name, 1, 1);
        layout.Controls.Add(new Label { Text = "Raccourci :", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 2);
        var hk = new TextBox { Text = defHotkey, Width = 280 };
        layout.Controls.Add(hk, 1, 2);
        var ok = new Button { Text = "Enregistrer", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Annuler", DialogResult = DialogResult.Cancel, AutoSize = true };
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
