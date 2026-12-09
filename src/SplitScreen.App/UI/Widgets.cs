using System.Drawing.Drawing2D;
using SplitScreen.App.Engine;
using SplitScreen.App.Native;
using SplitScreen.Core;

namespace SplitScreen.App.UI;

/// <summary>
/// Couleurs et polices. Le mode clair/sombre vient de Windows (<c>Application.SetColorMode(System)</c>) :
/// les couleurs système sont déjà adaptées, on n'ajoute que l'accent (celui de l'icône) et quelques nuances.
/// </summary>
internal static class Theme
{
    public static readonly Color Accent = Color.FromArgb(0, 120, 215);
    public static bool Dark => Application.IsDarkModeEnabled;
    public static Color AccentText => Dark ? Color.FromArgb(96, 170, 255) : Accent;
    public static Color Nav => Dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
    public static Color NavSelected => Dark ? Color.FromArgb(55, 55, 55) : Color.FromArgb(224, 230, 238);
    public static Color Content => Dark ? Color.FromArgb(25, 25, 25) : Color.FromArgb(251, 251, 251);
    public static Color Card => Dark ? Color.FromArgb(43, 43, 43) : Color.White;
    public static Color Border => Dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(218, 218, 218);
    public static Color Text => Dark ? Color.FromArgb(240, 240, 240) : Color.FromArgb(26, 26, 26);
    public static Color Muted => Dark ? Color.FromArgb(170, 170, 170) : Color.FromArgb(96, 96, 96);
    public static Color Danger => Dark ? Color.FromArgb(255, 128, 120) : Color.FromArgb(180, 30, 20);
    public static Color Ok => Dark ? Color.FromArgb(108, 203, 95) : Color.FromArgb(16, 124, 16);
    public static Color ScreenFill => Dark ? Color.FromArgb(58, 58, 64) : Color.FromArgb(230, 233, 238);
    public static Color ZoneFill => Color.FromArgb(Dark ? 90 : 60, Accent);

    public static readonly Font Title = new("Segoe UI Semibold", 16f);
    public static readonly Font Section = new("Segoe UI Semibold", 11f);
    public static readonly Font Body = new("Segoe UI", 9f);
    public static readonly Font Small = new("Segoe UI", 8.25f);
    public static readonly Font Bold = new("Segoe UI Semibold", 9f);
    public static readonly Font Icons = new("Segoe Fluent Icons", 12f);
}

/// <summary>Carte des écrans dans leur position réelle, avec les zones de leur disposition.</summary>
internal sealed class MonitorMap : Control
{
    private IReadOnlyList<MonitorState> _monitors = [];
    private Func<MonitorState, bool> _suspended = _ => false;
    private string? _selected;
    private PreviewTransform _t;

    public MonitorMap()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = "Carte des écrans";
    }

    /// <summary>Légende « Écran n · disposition » sous chaque écran.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool ShowCaptions { get; set; } = true;

    /// <summary>La sélection est possible (page Écrans) ; sinon carte en lecture seule.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Selectable { get; set; } = true;

    public event Action<MonitorState>? SelectionChanged;

    public string? SelectedId => _selected;

    public MonitorState? Selected => _monitors.FirstOrDefault(m => m.Id == _selected);

    public void SetData(IReadOnlyList<MonitorState> monitors, Func<MonitorState, bool> suspended)
    {
        _monitors = monitors.OrderBy(m => m.Info.Number).ToList();
        _suspended = suspended;
        if (_selected is null || _monitors.All(m => m.Id != _selected))
            _selected = (_monitors.FirstOrDefault(m => m.Info.IsPrimary) ?? _monitors.FirstOrDefault())?.Id;
        AccessibleDescription = string.Join(" ; ", _monitors.Select(Describe));
        Invalidate();
    }

    public void Select(string id)
    {
        if (_monitors.All(m => m.Id != id) || id == _selected) return;
        _selected = id;
        Invalidate();
        if (Selected is { } s) { AccessibilityNotifyClients(AccessibleEvents.Focus, 0); SelectionChanged?.Invoke(s); }
    }

    private string Describe(MonitorState m) =>
        $"Écran {m.Info.Number}{(m.Info.IsPrimary ? " (principal)" : "")} : {m.Layout.Name}{(_suspended(m) ? ", zones suspendues" : "")}";

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_monitors.Count == 0) return;
        int pad = LogicalToDeviceUnits(8);
        int label = ShowCaptions ? Theme.Small.Height + LogicalToDeviceUnits(6) : 0;
        _t = PreviewTransform.Fit(_monitors.Select(m => m.Info.Bounds), Width, Height - label, pad);
        using var zoneText = new Font("Segoe UI Semibold", 9f);
        foreach (var m in _monitors)
        {
            var r = ToRect(_t.Apply(m.Info.Bounds));
            r.Inflate(-LogicalToDeviceUnits(3), -LogicalToDeviceUnits(3));
            bool sel = Selectable && m.Id == _selected;
            using (var fill = new SolidBrush(Theme.ScreenFill)) g.FillRectangle(fill, r);
            bool zones = !m.Layout.IsFull && !_suspended(m);
            if (zones)
            {
                using var zf = new SolidBrush(Theme.ZoneFill);
                using var zp = new Pen(Theme.Accent, 1);
                for (int i = 0; i < m.Zones.Count; i++)
                {
                    var z = ToRect(_t.Apply(m.Zones[i]));
                    z.Inflate(-1, -1);
                    if (z.Width < 2 || z.Height < 2) continue;
                    g.FillRectangle(zf, z);
                    g.DrawRectangle(zp, z);
                    TextRenderer.DrawText(g, (i + 1).ToString(), zoneText, z, Theme.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
            else
            {
                string txt = _suspended(m) ? "Zones suspendues" : "Écran entier";
                TextRenderer.DrawText(g, txt, Theme.Small, r, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
            using (var border = new Pen(sel ? Theme.AccentText : Theme.Border, LogicalToDeviceUnits(sel ? 3 : 1)))
                g.DrawRectangle(border, r);
            if (!ShowCaptions) continue;
            var font = sel ? Theme.Bold : Theme.Small;
            string caption = $"Écran {m.Info.Number} · {m.Layout.Name}";
            if (TextRenderer.MeasureText(caption, font).Width > r.Width) caption = $"Écran {m.Info.Number}";
            var cap = new Rectangle(r.Left - LogicalToDeviceUnits(20), r.Bottom + LogicalToDeviceUnits(4), r.Width + LogicalToDeviceUnits(40), font.Height + 2);
            TextRenderer.DrawText(g, caption, font, cap, sel ? Theme.AccentText : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }
        if (Focused && Selectable && Selected is { } s)
        {
            var fr = ToRect(_t.Apply(s.Info.Bounds));
            ControlPaint.DrawFocusRectangle(g, fr);
        }
    }

    private static Rectangle ToRect(RectI r) => Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Selectable) return;
        Focus();
        var (x, y) = _t.Unapply(e.X, e.Y);
        var hit = _monitors.FirstOrDefault(m => m.Info.Bounds.Contains((int)x, (int)y));
        if (hit is not null) Select(hit.Id);
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Selectable || _monitors.Count == 0) return;
        int i = _monitors.ToList().FindIndex(m => m.Id == _selected);
        if (e.KeyCode is Keys.Right or Keys.Down) Select(_monitors[(i + 1) % _monitors.Count].Id);
        else if (e.KeyCode is Keys.Left or Keys.Up) Select(_monitors[(i - 1 + _monitors.Count) % _monitors.Count].Id);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

/// <summary>Vignette cliquable d'une disposition, aux proportions de l'écran choisi.</summary>
internal sealed class LayoutThumb : Control
{
    public LayoutThumb(LayoutDefinition layout)
    {
        Definition = layout;
        // Contrôle dessiné (et non Button : en mode sombre le bouton natif ignore le dessin personnalisé).
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.Selectable | ControlStyles.StandardClick, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleDefaultActionDescription = "Appliquer";
        Size = new Size(150, 118);
        Margin = new Padding(0, 0, 10, 10);
        AccessibleName = layout.Name;
        Text = layout.Name;
    }

    public LayoutDefinition Definition { get; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public double Aspect { get; set; } = 16 / 9.0;
    /// <summary>Marge entre zones déjà mise à l'échelle de la vignette.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int ThumbGap { get; set; } = 2;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool Current { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public bool IsDefaultLayout { get; set; }
    private bool _hover;

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new ThumbAccessible(this);

    private sealed class ThumbAccessible(LayoutThumb owner) : ControlAccessibleObject(owner)
    {
        public override void DoDefaultAction() => owner.OnClick(EventArgs.Empty);
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Content);
        int pad = LogicalToDeviceUnits(6);
        var card = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var bg = new SolidBrush(Current ? Theme.NavSelected : Theme.Card)) g.FillRectangle(bg, card);
        int textH = Theme.Small.Height * 2 + LogicalToDeviceUnits(2);
        var area = new Rectangle(pad, pad, Width - 2 * pad, Height - 2 * pad - textH);
        // zone de l'écran aux bonnes proportions, centrée
        double w = area.Width, h = w / Aspect;
        if (h > area.Height) { h = area.Height; w = h * Aspect; }
        var screen = RectI.FromXYWH(area.Left + (int)((area.Width - w) / 2), area.Top + (int)((area.Height - h) / 2), (int)w, (int)h);
        using (var sf = new SolidBrush(Theme.ScreenFill)) g.FillRectangle(sf, screen.Left, screen.Top, screen.Width, screen.Height);
        var zones = ZoneCalculator.ToPixels(Definition, screen, ThumbGap);
        using var zf = new SolidBrush(Theme.ZoneFill);
        using var zp = new Pen(Theme.Accent);
        foreach (var z in zones)
        {
            if (z.Width < 2 || z.Height < 2) continue;
            g.FillRectangle(zf, z.Left, z.Top, z.Width - 1, z.Height - 1);
            g.DrawRectangle(zp, z.Left, z.Top, z.Width - 1, z.Height - 1);
        }
        var tr = new Rectangle(pad / 2, Height - textH - pad / 2, Width - pad, textH);
        TextRenderer.DrawText(g, Definition.Name + (IsDefaultLayout ? " ★" : ""), Current ? Theme.Bold : Theme.Small, tr, Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        var border = Current || Focused ? Theme.AccentText : _hover ? Theme.Muted : Theme.Border;
        using (var bp = new Pen(border, LogicalToDeviceUnits(Current ? 2 : 1))) g.DrawRectangle(bp, card);
        if (Focused && ShowFocusCues)
        {
            var f = card;
            f.Inflate(-LogicalToDeviceUnits(3), -LogicalToDeviceUnits(3));
            ControlPaint.DrawFocusRectangle(g, f);
        }
    }
}

/// <summary>
/// Champ de capture d'un raccourci : on appuie sur la combinaison, elle s'affiche et est proposée.
/// Échap annule, Retour arrière ou Suppr (seuls) effacent, Tab (seul) passe au contrôle suivant.
/// Les raccourcis de SplitScreen sont libérés pendant la capture (sinon ils déclencheraient leur action).
/// </summary>
internal sealed class HotkeyBox : TextBox
{
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_SYSCHAR = 0x106;
    private string _value = "";

    public HotkeyBox()
    {
        ShortcutsEnabled = false;
        PlaceholderText = "Cliquez puis appuyez sur la combinaison";
        AccessibleDescription = "Champ de capture : appuyez sur la combinaison de touches à utiliser. Échap annule, Retour arrière efface.";
    }

    /// <summary>Combinaison complète saisie (null = effacée).</summary>
    public event Action<Hotkey?>? Captured;
    /// <summary>Frappe refusée (touche non prise en charge, modificateur manquant).</summary>
    public event Action<string>? Rejected;
    public event Action? CaptureStarted;
    public event Action? CaptureEnded;

    /// <summary>Valeur affichée hors capture (« Ctrl+Alt+Win+Z », ou vide).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public string Value
    {
        get => _value;
        set { _value = value ?? ""; if (!Focused) Text = _value; }
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        CaptureStarted?.Invoke();
        SelectAll();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Text = _value;
        CaptureEnded?.Invoke();
    }

    public override bool PreProcessMessage(ref Message msg)
    {
        // Toutes les touches vont au champ (pas de navigation, de mnémonique ni de menu système)…
        if (msg.Msg is WM_KEYDOWN or WM_SYSKEYDOWN or WM_KEYUP or WM_SYSKEYUP or WM_CHAR or WM_SYSCHAR)
        {
            var key = (Keys)(int)msg.WParam & Keys.KeyCode;
            // … sauf Tab / Maj+Tab sans autre modificateur : navigation au clavier conservée.
            if (msg.Msg == WM_KEYDOWN && key == Keys.Tab && CurrentModifiers() is KeyModifiers.None or KeyModifiers.Shift)
                return base.PreProcessMessage(ref msg);
            return false;
        }
        return base.PreProcessMessage(ref msg);
    }

    private static KeyModifiers CurrentModifiers()
    {
        var m = KeyModifiers.None;
        if (Down(0x11)) m |= KeyModifiers.Control;
        if (Down(0x12)) m |= KeyModifiers.Alt;
        if (Down(0x10)) m |= KeyModifiers.Shift;
        if (Down(0x5B) || Down(0x5C)) m |= KeyModifiers.Win;
        return m;
        static bool Down(int vk) => (Win32.GetKeyState(vk) & 0x8000) != 0;
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_KEYDOWN or WM_SYSKEYDOWN:
                OnKey((int)m.WParam & 0xFF);
                return;
            case WM_KEYUP or WM_SYSKEYUP:
                if (CurrentModifiers() == KeyModifiers.None && Text.EndsWith('…')) Text = _value;
                return;
            case WM_CHAR or WM_SYSCHAR:
                return;
        }
        base.WndProc(ref m);
    }

    private void OnKey(int vk)
    {
        var mods = CurrentModifiers();
        if (mods == KeyModifiers.None)
        {
            switch (vk)
            {
                case 0x1B: Text = _value; SelectAll(); return;                       // Échap : annuler
                case 0x08 or 0x2E: Text = ""; Captured?.Invoke(null); return;        // effacer
            }
        }
        var r = HotkeyCapture.FromKeys(mods, vk);
        switch (r.State)
        {
            case CaptureState.Partial: Text = r.Display; break;
            case CaptureState.Complete: Text = r.Display; Captured?.Invoke(r.Hotkey); break;
            case CaptureState.Invalid: Text = r.Display; Rejected?.Invoke(r.Error ?? "Combinaison invalide."); break;
        }
        SelectionStart = Text.Length;
    }
}

/// <summary>Boîte de saisie d'un texte (renommer, nommer un espace).</summary>
internal static class TextPrompt
{
    public static string? Ask(IWin32Window? owner, string title, string label, string initial)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12), AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96),
        };
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = label, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 6) });
        var box = new TextBox { Text = initial, Width = 360, AccessibleName = label };
        layout.Controls.Add(box);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Annuler", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(buttons);
        f.Controls.Add(layout);
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        f.Shown += (_, _) => { box.Focus(); box.SelectAll(); };
        return f.ShowDialog(owner) == DialogResult.OK && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }
}
