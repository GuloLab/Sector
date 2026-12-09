using System.Drawing.Drawing2D;
using SplitScreen.App.Engine;
using SplitScreen.App.Native;
using SplitScreen.Core;

namespace SplitScreen.App.UI;

/// <summary>Icône de la zone de notification et son menu (reconstruit à chaque ouverture).</summary>
internal sealed class TrayController : IDisposable
{
    private readonly SplitScreenContext _ctx;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly Icon _active = DrawIcon(Color.FromArgb(0, 120, 215));
    private readonly Icon _paused = DrawIcon(Color.Gray);

    public TrayController(SplitScreenContext ctx)
    {
        _ctx = ctx;
        _menu.Opening += (_, e) => { e.Cancel = false; Build(); };
        _icon = new NotifyIcon { Icon = _active, Text = "SplitScreen", ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) _ctx.Engine.OnHotkey(HotkeyAction.ShowZones); };
        _menu.Items.Add("…"); // le menu doit contenir un élément pour que Opening soit déclenché
    }

    private ZoneEngine Engine => _ctx.Engine;
    private AppConfig Config => _ctx.Config;

    private string Key(HotkeyAction a) => _ctx.Hotkeys.Effective.TryGetValue(a, out var k) ? k : "";

    private void Build()
    {
        _menu.Items.Clear();
        var title = new ToolStripMenuItem("SplitScreen") { Enabled = false, Font = new Font(_menu.Font, FontStyle.Bold) };
        _menu.Items.Add(title);
        Engine.RefreshMonitors();

        foreach (var ms in Engine.MonitorStates)
        {
            var sub = new ToolStripMenuItem(ms.Label);
            foreach (var layout in Config.AllLayouts())
            {
                var id = layout.Id;
                var item = new ToolStripMenuItem(layout.Name) { Checked = ms.Layout.Id == id };
                item.Click += (_, _) => Engine.SetLayout(ms, id);
                sub.DropDownItems.Add(item);
            }
            sub.DropDownItems.Add(new ToolStripSeparator());
            var suspend = new ToolStripMenuItem("Écran entier temporaire (zones suspendues)")
            {
                Checked = Engine.IsSuspended(ms), Enabled = !ms.Layout.IsFull, ShortcutKeyDisplayString = Key(HotkeyAction.ToggleZones),
            };
            suspend.Click += (_, _) => Engine.ToggleZones(ms);
            sub.DropDownItems.Add(suspend);
            var edit = new ToolStripMenuItem("Créer / modifier une disposition…");
            edit.Click += (_, _) => LayoutEditorForm.Open(_ctx, ms);
            sub.DropDownItems.Add(edit);
            var show = new ToolStripMenuItem("Montrer les zones");
            show.Click += (_, _) => Engine.FlashMonitor(ms);
            sub.DropDownItems.Add(show);
            _menu.Items.Add(sub);
        }

        var showAll = new ToolStripMenuItem("Afficher les zones") { ShortcutKeyDisplayString = Key(HotkeyAction.ShowZones) };
        showAll.Click += (_, _) => Engine.OnHotkey(HotkeyAction.ShowZones);
        _menu.Items.Add(showAll);
        _menu.Items.Add(BuildSnapshots());
        _menu.Items.Add(new ToolStripSeparator());

        var maxInZone = new ToolStripMenuItem("Agrandir dans la zone") { Checked = Config.MaximizeInZone };
        maxInZone.Click += (_, _) => { Config.MaximizeInZone = !Config.MaximizeInZone; _ctx.SaveConfig(); };
        var fsInZone = new ToolStripMenuItem("Plein écran (F11, vidéo) dans la zone") { Checked = Config.FullscreenInZone };
        fsInZone.Click += (_, _) => { Config.FullscreenInZone = !Config.FullscreenInZone; _ctx.SaveConfig(); };
        var gap = new ToolStripMenuItem("Marge entre zones");
        foreach (int g in new[] { 0, 4, 8, 12, 16, 24 })
        {
            var item = new ToolStripMenuItem($"{g} px") { Checked = Config.Gap == g };
            item.Click += (_, _) => { Config.Gap = g; _ctx.SaveConfig(); Engine.ApplyConfigChange(); };
            gap.DropDownItems.Add(item);
        }
        _menu.Items.AddRange([maxInZone, fsInZone, gap, BuildRules()]);
        _menu.Items.Add(new ToolStripSeparator());

        var autostart = new ToolStripMenuItem("Démarrer avec Windows") { Checked = AutoStart.IsEnabled() };
        autostart.Click += (_, _) => AutoStart.Set(!autostart.Checked);
        var elevated = new ToolStripMenuItem(WindowOps.IsProcessElevated()
            ? "Lancé en administrateur ✓ (gère aussi les fenêtres admin)"
            : "Démarrer en administrateur (gérer les fenêtres admin)…");
        elevated.Click += (_, _) => ToggleElevatedTask();
        _menu.Items.AddRange([autostart, elevated]);

        var cfg = new ToolStripMenuItem("Configuration");
        cfg.DropDownItems.Add("Ouvrir config.json", null, (_, _) => OpenConfig());
        cfg.DropDownItems.Add("Recharger la configuration", null, (_, _) => _ctx.ReloadConfig());
        cfg.DropDownItems.Add("Ouvrir les journaux", null, (_, _) => WindowOps.OpenWithShell(Log.Directory));
        _menu.Items.Add(cfg);
        _menu.Items.Add("Aide — raccourcis", null, (_, _) => ShowHelp());

        var pause = new ToolStripMenuItem("Pause") { Checked = Engine.Paused };
        pause.Click += (_, _) =>
        {
            Engine.Paused = !Engine.Paused;
            _icon.Icon = Engine.Paused ? _paused : _active;
            _icon.Text = Engine.Paused ? "SplitScreen (en pause)" : "SplitScreen";
        };
        _menu.Items.Add(pause);
        _menu.Items.Add("Quitter", null, (_, _) => _ctx.Exit());
    }

    private ToolStripMenuItem BuildSnapshots()
    {
        var root = new ToolStripMenuItem("Espaces de travail");
        root.DropDownItems.Add("Enregistrer l'espace actuel…", null, (_, _) => SaveSnapshot());
        if (Config.Snapshots.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var s in Config.Snapshots.ToList())
        {
            var item = new ToolStripMenuItem($"{s.Name} ({s.Entries.Count} fenêtres)") { ShortcutKeyDisplayString = s.Hotkey ?? "" };
            item.DropDownItems.Add("Restaurer", null, (_, _) => Engine.RestoreSnapshot(s));
            item.DropDownItems.Add("Remplacer par l'espace actuel", null, (_, _) =>
            {
                var fresh = Engine.CaptureSnapshot(s.Name);
                s.Entries = fresh.Entries;
                _ctx.SaveConfig();
            });
            item.DropDownItems.Add("Supprimer", null, (_, _) =>
            {
                Config.Snapshots.Remove(s);
                _ctx.SaveConfig();
                _ctx.ReregisterHotkeys();
            });
            root.DropDownItems.Add(item);
        }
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
        var snap = Engine.CaptureSnapshot(name.Trim());
        snap.Hotkey = string.IsNullOrWhiteSpace(hotkey) ? null : Hotkey.Parse(hotkey)!.Value.ToString();
        Config.Snapshots.RemoveAll(s => s.Name.Equals(snap.Name, StringComparison.OrdinalIgnoreCase));
        Config.Snapshots.Add(snap);
        _ctx.SaveConfig();
        _ctx.ReregisterHotkeys();
        Engine.ShowMessage($"Espace « {snap.Name} » enregistré ({snap.Entries.Count} fenêtres)");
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
            string label = r.Action == RuleAction.Ignore
                ? $"{r.Process} : ignorée"
                : $"{r.Process} → écran {r.Monitor}, zone {string.Join("+", r.Zones)}{(r.Maximize ? " (agrandie)" : "")}";
            var item = new ToolStripMenuItem(label);
            item.DropDownItems.Add("Supprimer", null, (_, _) => { Config.Rules.Remove(r); _ctx.SaveConfig(); });
            root.DropDownItems.Add(item);
        }
        return root;
    }

    private void AddRuleFromActive(nint hwnd, bool ignore)
    {
        if (hwnd == 0 || WindowOps.IsOwnProcess(hwnd)) { Balloon("Règles", "Activez d'abord la fenêtre de l'application, puis ouvrez le menu.", ToolTipIcon.Info); return; }
        var f = WindowOps.Facts(hwnd);
        if (string.IsNullOrEmpty(f.ProcessName)) return;
        Config.Rules.RemoveAll(r => r.Process.Equals(f.ProcessName, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(r.TitleContains));
        if (ignore)
        {
            Config.Rules.Add(new WindowRule { Process = f.ProcessName, Action = RuleAction.Ignore });
            Balloon("Règle ajoutée", $"{f.ProcessName} ne sera plus géré (prend effet pour les nouvelles fenêtres).", ToolTipIcon.Info);
        }
        else
        {
            var mon = Engine.MonitorStates.FirstOrDefault(m => m.Info.Handle == Monitors.FromWindow(hwnd));
            if (mon is null) return;
            var vis = Win32.VisibleRect(hwnd) ?? mon.Info.WorkArea;
            var zones = Engine.EffectiveZones(mon);
            int zone = ZoneNavigator.MajorityZone(zones, vis) + 1;
            Config.Rules.Add(new WindowRule { Process = f.ProcessName, Monitor = mon.Info.Number, Zones = [zone], Maximize = Win32.IsZoomed(hwnd) });
            Balloon("Règle ajoutée", $"{f.ProcessName} s'ouvrira sur l'écran {mon.Info.Number}, zone {zone}.", ToolTipIcon.Info);
        }
        _ctx.SaveConfig();
    }

    private void ToggleElevatedTask()
    {
        if (WindowOps.IsProcessElevated() && AutoStart.IsElevatedTaskInstalled())
        {
            if (MessageBox.Show("Supprimer le démarrage automatique en administrateur ?", "SplitScreen", MessageBoxButtons.YesNo) == DialogResult.Yes)
                AutoStart.SetElevatedTask(false);
            return;
        }
        var answer = MessageBox.Show(
            "Windows empêche une application normale de déplacer les fenêtres lancées en administrateur.\n\n" +
            "SplitScreen peut créer une tâche planifiée qui le lance en administrateur à chaque ouverture de session " +
            "(une confirmation Windows va s'afficher). Relancez ensuite votre session ou démarrez la tâche.\n\nContinuer ?",
            "SplitScreen", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes && AutoStart.SetElevatedTask(true))
            Balloon("SplitScreen", "Tâche créée : SplitScreen démarrera en administrateur à la prochaine session.", ToolTipIcon.Info);
    }

    private void OpenConfig()
    {
        if (!File.Exists(_ctx.ConfigPath)) _ctx.SaveConfig();
        WindowOps.OpenWithShell(_ctx.ConfigPath);
    }

    private void ShowHelp()
    {
        string K(HotkeyAction a) => Key(a) is { Length: > 0 } k ? k : "(désactivé)";
        var text =
            $"{K(HotkeyAction.ZoomWindow)}\tfenêtre active : écran entier ↔ sa zone\n" +
            $"{K(HotkeyAction.ToggleZones)}\técran entier ↔ zones (tout l'écran)\n" +
            $"{K(HotkeyAction.MoveLeft)} / Up / Right / Down\tenvoyer dans la zone voisine\n" +
            $"{K(HotkeyAction.SendToZone1)} … 9\tenvoyer dans la zone n°\n" +
            $"{K(HotkeyAction.SwapStart)} puis flèche\téchanger avec la zone voisine\n" +
            $"{K(HotkeyAction.NextLayout)} / PageUp\tdisposition suivante / précédente\n" +
            $"{K(HotkeyAction.CycleStack)}\tfenêtre suivante de la zone\n" +
            $"{K(HotkeyAction.ShowZones)}\tafficher les zones et leurs numéros\n\n" +
            $"Glisser une fenêtre en maintenant {Config.DragModifier} : déposer dans une zone\n" +
            $"{Config.DragModifier}+Ctrl pendant le glisser : étendre sur plusieurs zones\n" +
            "Agrandir (bouton, double-clic, Win+↑) ou F11 : la fenêtre remplit seulement sa zone.";
        MessageBox.Show(text, "SplitScreen — raccourcis", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
