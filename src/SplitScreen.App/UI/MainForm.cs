using SplitScreen.Core;
using FormsTimer = System.Windows.Forms.Timer;

namespace SplitScreen.App.UI;

/// <summary>
/// Fenêtre principale (« Centre de contrôle »). Une seule instance ; la fermer ne quitte pas SplitScreen.
/// Les pages sont créées à la première visite et rechargées sur <see cref="Engine.ZoneEngine.StateChanged"/>
/// (regroupé par un minuteur de 100 ms : un changement au clavier apparaît en moins de 500 ms).
/// </summary>
internal sealed class MainForm : Form
{
    private static readonly string[] Order = ["home", "screens", "hotkeys", "rules", "workspaces", "options"];

    private readonly SplitScreenContext _ctx;
    private readonly ListBox _nav;
    private readonly Panel _host;
    private readonly Dictionary<string, Page> _pages = new();
    private readonly FormsTimer _refresh = new() { Interval = 100 };
    private readonly string _statePath;
    private Page? _current;

    public MainForm(SplitScreenContext ctx, string? page)
    {
        _ctx = ctx;
        _statePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ctx.ConfigPath))!, "ui-state.json");
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Text = "SplitScreen";
        Icon = ctx.AppIcon;
        Font = Theme.Body;
        BackColor = Theme.Content;
        ForeColor = Theme.Text;
        MinimumSize = new Size(780, 520);
        ClientSize = new Size(1080, 740);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        _nav = new ListBox
        {
            Dock = DockStyle.Left, Width = 230, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 40, BackColor = Theme.Nav, ForeColor = Theme.Text, IntegralHeight = false,
            AccessibleName = "Navigation", AccessibleDescription = "Pages de SplitScreen (Ctrl+1 à Ctrl+6)",
        };
        _nav.DrawItem += DrawNavItem;
        _nav.SelectedIndexChanged += (_, _) => { if (_nav.SelectedIndex >= 0) ShowPage(Order[_nav.SelectedIndex]); };
        _host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Content };
        Controls.Add(_host);
        Controls.Add(_nav);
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
        "home" => "Accueil", "screens" => "Écrans et dispositions", "hotkeys" => "Raccourcis",
        "rules" => "Règles par application", "workspaces" => "Espaces de travail", _ => "Options",
    };

    private static readonly Dictionary<string, string> Glyphs = new()
    {
        ["home"] = "", ["screens"] = "", ["hotkeys"] = "", ["rules"] = "", ["workspaces"] = "", ["options"] = "",
    };

    private static readonly Font IconFont = new(
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets", 12f);

    private void OnStateChanged()
    {
        if (IsDisposed || !Visible) return;
        _refresh.Stop();
        _refresh.Start();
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

    private void DrawNavItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        var g = e.Graphics;
        using (var bg = new SolidBrush(selected ? Theme.NavSelected : Theme.Nav)) g.FillRectangle(bg, e.Bounds);
        if (selected)
        {
            int bar = LogicalToDeviceUnits(3), inset = LogicalToDeviceUnits(10);
            using var accent = new SolidBrush(Theme.AccentText);
            g.FillRectangle(accent, e.Bounds.Left + LogicalToDeviceUnits(4), e.Bounds.Top + inset, bar, e.Bounds.Height - 2 * inset);
        }
        string key = Order[e.Index];
        int iconX = e.Bounds.Left + LogicalToDeviceUnits(16);
        var iconRect = new Rectangle(iconX, e.Bounds.Top, LogicalToDeviceUnits(24), e.Bounds.Height);
        TextRenderer.DrawText(g, Glyphs[key], IconFont, iconRect, Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
        var textRect = new Rectangle(iconRect.Right + LogicalToDeviceUnits(12), e.Bounds.Top, e.Bounds.Width - iconRect.Right - LogicalToDeviceUnits(16), e.Bounds.Height);
        TextRenderer.DrawText(g, PageTitle(key), selected ? Theme.Bold : Theme.Body, textRect, Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        if ((e.State & DrawItemState.Focus) != 0 && _nav.Focused) ControlPaint.DrawFocusRectangle(g, e.Bounds);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _nav.ItemHeight = LogicalToDeviceUnits(40);
        _nav.Width = LogicalToDeviceUnits(230);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _nav.ItemHeight = LogicalToDeviceUnits(40);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Ctrl+1..6 : page directe ; Ctrl+Tab / Ctrl+Maj+Tab : page suivante / précédente.
        if ((keyData & Keys.Control) != 0 && (keyData & Keys.Alt) == 0)
        {
            var key = keyData & Keys.KeyCode;
            if (key is >= Keys.D1 and <= Keys.D6) { _nav.SelectedIndex = key - Keys.D1; return true; }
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
