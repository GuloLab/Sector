using System.Drawing.Drawing2D;
using Sector.App.Native;
using Sector.Core;
using Sector.Engine;

namespace Sector.App.UI;

/// <summary>
/// Système visuel (Fluent, Windows 11) : toutes les couleurs, polices et mesures de l'interface viennent d'ici.
/// Le mode clair/sombre suit Windows (<c>Application.SetColorMode(System)</c>) ; l'accent est celui de Windows
/// s'il reste lisible (contraste ≥ 4,5:1 sur les cartes), sinon le bleu Windows par défaut.
/// </summary>
internal static class Theme
{
    public static bool Dark => Application.IsDarkModeEnabled;

    private static readonly Color[]? Palette = ReadAccentPalette();

    /// <summary>Accent de base (remplissage des zones, icône) : Sarcelle Sector en repli.</summary>
    public static Color Accent => Palette?[3] ?? Color.FromArgb(15, 118, 110);
    /// <summary>Accent lisible : texte, liens, contours de sélection, fond des boutons principaux.</summary>
    public static Color AccentText => Dark ? Readable(Palette?[1], Color.FromArgb(0x2D, 0xD4, 0xBF)) : Readable(Palette?[4], Color.FromArgb(0x0F, 0x76, 0x6E));
    public static Color AccentHover => Blend(AccentText, Dark ? Color.Black : Color.White, 0.1);
    public static Color AccentPressed => Blend(AccentText, Dark ? Color.Black : Color.White, 0.2);
    /// <summary>Texte posé sur l'accent.</summary>
    public static Color OnAccent => Contrast(AccentText, Color.White) >= Contrast(AccentText, Color.Black) ? Color.White : Color.Black;

    public static Color Window => Dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
    public static Color Nav => Window;
    public static Color Content => Window;
    public static Color NavHover => Dark ? Color.FromArgb(45, 45, 45) : Color.FromArgb(234, 234, 234);
    public static Color NavSelected => Dark ? Color.FromArgb(50, 50, 50) : Color.FromArgb(234, 234, 234);
    public static Color Card => Dark ? Color.FromArgb(43, 43, 43) : Color.White;
    public static Color CardHover => Dark ? Color.FromArgb(50, 50, 50) : Color.FromArgb(249, 249, 249);
    public static Color Border => Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(229, 229, 229);
    public static Color Divider => Dark ? Color.FromArgb(54, 54, 54) : Color.FromArgb(237, 237, 237);
    /// <summary>Bouton secondaire, champ de saisie.</summary>
    public static Color Subtle => Dark ? Color.FromArgb(55, 55, 55) : Color.FromArgb(251, 251, 251);
    public static Color SubtleHover => Dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(245, 245, 245);
    public static Color SubtlePressed => Dark ? Color.FromArgb(48, 48, 48) : Color.FromArgb(240, 240, 240);
    public static Color ControlBorder => Dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(209, 209, 209);
    public static Color Text => Dark ? Color.White : Color.FromArgb(26, 26, 26);
    public static Color Muted => Dark ? Color.FromArgb(200, 200, 200) : Color.FromArgb(95, 95, 95);
    public static Color Disabled => Dark ? Color.FromArgb(120, 120, 120) : Color.FromArgb(160, 160, 160);
    public static Color Danger => Dark ? Color.FromArgb(255, 153, 164) : Color.FromArgb(196, 43, 28);
    public static Color DangerFill => Dark ? Color.FromArgb(68, 39, 38) : Color.FromArgb(253, 231, 233);
    public static Color Ok => Dark ? Color.FromArgb(108, 203, 95) : Color.FromArgb(15, 123, 15);
    public static Color OkFill => Dark ? Color.FromArgb(57, 61, 27) : Color.FromArgb(223, 246, 221);
    public static Color Warning => Dark ? Color.FromArgb(252, 225, 0) : Color.FromArgb(138, 83, 0);
    public static Color WarningFill => Dark ? Color.FromArgb(67, 53, 25) : Color.FromArgb(255, 244, 206);
    public static Color ScreenFill => Dark ? Color.FromArgb(58, 58, 58) : Color.FromArgb(236, 236, 236);
    public static Color ZoneFill => Color.FromArgb(Dark ? 90 : 60, Accent);

    // Test ciblé plutôt que d'énumérer FontFamily.Families (toutes les polices installées).
    internal static bool HasFont(string name)
    {
        try { using var f = new FontFamily(name); return true; }
        catch (ArgumentException) { return false; }
    }

    private static readonly bool Variable = HasFont("Segoe UI Variable Text");
    private static string TextFamily => Variable ? "Segoe UI Variable Text" : "Segoe UI";
    private static string SemiboldFamily => Variable ? "Segoe UI Variable Text Semibold" : "Segoe UI Semibold";
    private static string DisplayFamily => Variable ? "Segoe UI Variable Display Semib" : "Segoe UI Semibold";
    public static readonly string IconFamily =
        HasFont("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static readonly Font Title = new(DisplayFamily, 20f);
    public static readonly Font Section = new(SemiboldFamily, 11f);
    public static readonly Font Body = new(TextFamily, 10.5f);
    public static readonly Font Small = new(TextFamily, 9f);
    public static readonly Font Bold = new(SemiboldFamily, 10.5f);
    public static readonly Font SmallBold = new(SemiboldFamily, 9f);
    public static readonly Font Icons = new(IconFamily, 12f);
    public static readonly Font SmallIcons = new(IconFamily, 10f);

    /// <summary>Rayon des cartes et des contrôles, en unités logiques (96 dpi).</summary>
    public const int CardRadius = 8, ControlRadius = 4;

    public static double Contrast(Color a, Color b) => ColorContrast.Ratio(a.R, a.G, a.B, b.R, b.G, b.B);

    private static Color Readable(Color? candidate, Color fallback) =>
        candidate is { } c && Contrast(c, Card) >= 4.5 && Contrast(c, Window) >= 4.5 ? c : fallback;

    public static Color Blend(Color a, Color b, double t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>Palette d'accent de Windows (8 nuances, de la plus claire à la plus sombre) ; null si absente.</summary>
    private static Color[]? ReadAccentPalette()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (key?.GetValue("AccentPalette") is not byte[] { Length: >= 32 } p) return null;
            return Enumerable.Range(0, 8).Select(i => Color.FromArgb(p[i * 4], p[i * 4 + 1], p[i * 4 + 2])).ToArray();
        }
        catch (Exception) { return null; }
    }

    /// <summary>Rectangle aux coins arrondis (rayon en pixels).</summary>
    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

/// <summary>
/// Bouton Fluent dessiné (secondaire, principal ou destructeur). Contrôle et non <see cref="Button"/> : en mode
/// sombre le bouton natif ignore le dessin personnalisé. Clavier : Entrée / Espace ; lecteurs d'écran : bouton.
/// </summary>
internal sealed class FluentButton : Control
{
    private bool _hover, _down;

    public FluentButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        SetStyle(ControlStyles.StandardDoubleClick, false); // deux clics rapides = deux clics
        TabStop = true;
        AutoSize = true;
        AccessibleRole = AccessibleRole.PushButton;
        AccessibleDefaultActionDescription = "Appuyer";
        Margin = new Padding(0, 0, 8, 6);
    }

    /// <summary>Bouton principal (fond d'accent) : un seul par écran.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Primary { get => _primary; set { _primary = value; Invalidate(); } }
    private bool _primary;

    /// <summary>Action destructrice : texte rouge (toujours confirmée par l'appelant).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Danger { get => _danger; set { _danger = value; Invalidate(); } }
    private bool _danger;

    /// <summary>Glyphe Fluent facultatif avant le texte.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? Glyph { get => _glyph; set { _glyph = value; Relayout(); } }
    private string? _glyph;

    /// <summary>Pastille de couleur à la place du glyphe.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color? Swatch { get => _swatch; set { _swatch = value; Glyph = " "; } }
    private Color? _swatch;

    public override Size GetPreferredSize(Size proposedSize)
    {
        var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        int glyph = string.IsNullOrEmpty(_glyph) ? 0 : LogicalToDeviceUnits(16 + 8);
        return new Size(text.Width + glyph + LogicalToDeviceUnits(28), Math.Max(LogicalToDeviceUnits(32), text.Height + LogicalToDeviceUnits(12)));
    }

    private void Relayout()
    {
        Invalidate();
        if (AutoSize) Parent?.PerformLayout(this, nameof(Text));
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Relayout(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Relayout(); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Focus(); Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Space && e.Modifiers == Keys.None) { e.Handled = true; e.SuppressKeyPress = true; OnClick(EventArgs.Empty); }
    }

    public void PerformClick() { if (Enabled) OnClick(EventArgs.Empty); }

    protected override AccessibleObject CreateAccessibilityInstance() => new ButtonAccessible(this);

    private sealed class ButtonAccessible(FluentButton owner) : ControlAccessibleObject(owner)
    {
        public override string? Name => owner.AccessibleName ?? owner.Text;
        public override void DoDefaultAction() => owner.PerformClick();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Content);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color bg, fg, border;
        if (!Enabled) { bg = Theme.Subtle; fg = Theme.Disabled; border = Theme.Border; }
        else if (_primary) { bg = _down ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.AccentText; fg = Theme.OnAccent; border = bg; }
        else { bg = _down ? Theme.SubtlePressed : _hover ? Theme.SubtleHover : Theme.Subtle; fg = _danger ? Theme.Danger : Theme.Text; border = Theme.ControlBorder; }
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = LogicalToDeviceUnits(Theme.ControlRadius);
        using (var path = Theme.Round(r, radius))
        {
            using (var b = new SolidBrush(bg)) g.FillPath(b, path);
            using (var p = new Pen(border)) g.DrawPath(p, path);
        }
        var content = ClientRectangle;
        if (!string.IsNullOrEmpty(_glyph))
        {
            var textW = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            int gw = LogicalToDeviceUnits(16), gap = LogicalToDeviceUnits(8);
            int x = (Width - gw - gap - textW) / 2;
            if (_swatch is { } color)
            {
                using var fill = new SolidBrush(Enabled ? color : Theme.Disabled);
                using var edge = new Pen(Theme.ControlBorder);
                using var square = Theme.Round(new RectangleF(x, (Height - gw) / 2f, gw, gw), LogicalToDeviceUnits(3));
                g.FillPath(fill, square);
                g.DrawPath(edge, square);
            }
            else TextRenderer.DrawText(g, _glyph, Theme.SmallIcons, new Rectangle(x, 0, gw, Height), fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            content = new Rectangle(x + gw + gap, 0, textW + 2, Height);
            TextRenderer.DrawText(g, Text, Font, content, fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }
        else
            TextRenderer.DrawText(g, Text, Font, content, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues) FocusRing.Draw(g, this, radius);
    }
}

/// <summary>Interrupteur Fluent (« Activé » / « Désactivé ») : clic, Espace ; lecteurs d'écran : case à cocher.</summary>
internal sealed class ToggleSwitch : Control
{
    private bool _checked, _hover;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        TabStop = true;
        AutoSize = true;
        AccessibleRole = AccessibleRole.CheckButton;
    }

    public event EventHandler? CheckedChanged;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private string StateText => _checked ? L.T("Activé") : L.T("Désactivé");

    public override Size GetPreferredSize(Size proposedSize)
    {
        int text = Math.Max(TextRenderer.MeasureText(L.T("Désactivé"), Font).Width, TextRenderer.MeasureText(L.T("Activé"), Font).Width);
        return new Size(text + LogicalToDeviceUnits(16 + 40 + 4), LogicalToDeviceUnits(32));
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled) Checked = !Checked; }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys keyData) => keyData == Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None && Enabled) { e.Handled = e.SuppressKeyPress = true; Checked = !Checked; }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SwitchAccessible(this);

    private sealed class SwitchAccessible(ToggleSwitch owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleStates State => base.State | (owner._checked ? AccessibleStates.Checked : AccessibleStates.None);
        public override string? Value => owner.StateText;
        public override string DefaultAction => owner._checked ? L.T("Désactiver") : L.T("Activer");
        public override void DoDefaultAction() { if (owner.Enabled) owner.Checked = !owner.Checked; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        int trackW = LogicalToDeviceUnits(40), trackH = LogicalToDeviceUnits(20);
        var textRect = new Rectangle(0, 0, Width - trackW - LogicalToDeviceUnits(16), Height);
        TextRenderer.DrawText(g, StateText, Font, textRect, Enabled ? Theme.Text : Theme.Disabled, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(Width - trackW - LogicalToDeviceUnits(4), (Height - trackH) / 2f, trackW, trackH);
        using (var path = Theme.Round(track, trackH / 2f))
        {
            if (_checked)
            {
                using var b = new SolidBrush(!Enabled ? Theme.Disabled : _hover ? Theme.AccentHover : Theme.AccentText);
                g.FillPath(b, path);
            }
            else
            {
                using var b = new SolidBrush(_hover ? Theme.SubtleHover : Theme.Subtle);
                using var p = new Pen(Enabled ? Theme.Muted : Theme.Disabled);
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
        }
        float knob = LogicalToDeviceUnits(_hover ? 14 : 12);
        float kx = _checked ? track.Right - LogicalToDeviceUnits(4) - knob : track.Left + LogicalToDeviceUnits(4);
        using (var b = new SolidBrush(_checked ? Theme.OnAccent : Enabled ? Theme.Muted : Theme.Disabled))
            g.FillEllipse(b, kx, track.Top + (trackH - knob) / 2f, knob, knob);
        if (Focused && ShowFocusCues)
        {
            var ring = Rectangle.Round(track);
            ring.Inflate(LogicalToDeviceUnits(3), LogicalToDeviceUnits(3));
            using var path = Theme.Round(ring, ring.Height / 2f);
            using var pen = new Pen(Theme.Text, LogicalToDeviceUnits(2));
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>Anneau de focus Fluent : 2 px de la couleur du texte, à l'intérieur du contrôle.</summary>
internal static class FocusRing
{
    public static void Draw(Graphics g, Control c, float radius)
    {
        float w = c.LogicalToDeviceUnits(2);
        var r = new RectangleF(w / 2, w / 2, c.Width - w - 1, c.Height - w - 1);
        using var path = Theme.Round(r, radius);
        using var pen = new Pen(Theme.Text, w);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.DrawPath(pen, path);
    }
}

/// <summary>
/// Rangée qui passe à la ligne (boutons, vignettes). Étirée dans une carte, sa hauteur est recalculée à sa largeur
/// réelle : en taille automatique, un FlowLayoutPanel dans un TableLayoutPanel garde la hauteur d'une première mise
/// en page étroite et laisse des rangées vides sous son contenu. Non étirée, elle reste en taille automatique.
/// </summary>
internal sealed class WrapPanel : FlowLayoutPanel
{
    public WrapPanel()
    {
        WrapContents = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
    }

    protected override void OnDockChanged(EventArgs e)
    {
        AutoSize = Dock == DockStyle.None;
        base.OnDockChanged(e);
    }

    // Après chaque mise en page (largeur changée, contenu ajouté, retiré ou redimensionné).
    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (AutoSize || Width <= 0) return;
        int h = GetPreferredSize(new Size(Width, 0)).Height;
        if (Height != h) Height = h;
    }
}

/// <summary>Carte : fond <see cref="Theme.Card"/>, bordure fine et coins arrondis. Une idée par carte.</summary>
internal sealed class CardPanel : TableLayoutPanel
{
    public CardPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Card;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Padding = new Padding(20, 16, 20, 16);
        Margin = new Padding(0, 0, 0, 12);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Content);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), LogicalToDeviceUnits(Theme.CardRadius));
        using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, path);
        using (var p = new Pen(Theme.Border)) g.DrawPath(p, path);
    }
}

/// <summary>Ligne de réglage : libellé (et aide) à gauche, contrôle à droite, séparateur au-dessus.</summary>
internal sealed class SettingRow : TableLayoutPanel
{
    public SettingRow(string label, string? hint, Control control, bool divider = true)
    {
        Divider = divider;
        ColumnCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;
        Padding = new Padding(0, 10, 0, 10);
        MinimumSize = new Size(0, 56);
        // Colonne extensible et libellés ancrés des deux côtés : dans une fenêtre étroite, ils passent à la ligne au
        // lieu d'être coupés sous le contrôle de droite.
        var text = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 16, 0), Anchor = AnchorStyles.Left | AnchorStyles.Right };
        text.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        const AnchorStyles wrap = AnchorStyles.Left | AnchorStyles.Right;
        Label = new Label { Text = label, AutoSize = true, Margin = Padding.Empty, Anchor = wrap };
        text.Controls.Add(Label);
        if (hint is not null) text.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 2, 0, 0), Anchor = wrap });
        Controls.Add(text, 0, 0);
        control.Anchor = AnchorStyles.Right;
        control.Margin = new Padding(0);
        Controls.Add(control, 1, 0);
        if (control.AccessibleName is null) control.AccessibleName = label;
    }

    public Label Label { get; }
    private bool Divider { get; }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!Divider) return;
        using var p = new Pen(Theme.Divider);
        e.Graphics.DrawLine(p, 0, 0, Width, 0);
    }
}

/// <summary>Touches de clavier dessinées (« Mod » « M »). Le nom accessible est la combinaison complète.</summary>
internal sealed class KeyCapsView : Control
{
    private IReadOnlyList<string> _caps = [];

    public KeyCapsView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AutoSize = true;
        Font = Theme.Small;
        AccessibleRole = AccessibleRole.StaticText;
        Margin = new Padding(0, 4, 0, 4);
    }

    /// <summary>Combinaison au format de la configuration (« Ctrl+Alt+Win+M ») ; vide = « désactivé ».</summary>
    public void SetCombo(string? combo)
    {
        _caps = HotkeyLabels.KeyCaps(combo);
        AccessibleName = string.IsNullOrEmpty(combo) ? L.T("désactivé") : combo;
        Invalidate();
        Parent?.PerformLayout(this, "Caps");
    }

    private int CapHeight => Font.Height + LogicalToDeviceUnits(6);

    public override Size GetPreferredSize(Size proposedSize)
    {
        if (_caps.Count == 0) return new Size(TextRenderer.MeasureText(L.T("désactivé"), Font).Width, CapHeight);
        int w = _caps.Sum(c => CapWidth(c)) + (_caps.Count - 1) * LogicalToDeviceUnits(4);
        return new Size(w + 1, CapHeight + LogicalToDeviceUnits(2));
    }

    private int CapWidth(string c) => Math.Max(CapHeight, TextRenderer.MeasureText(c, Font, Size.Empty, TextFormatFlags.NoPadding).Width + LogicalToDeviceUnits(14));

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        if (_caps.Count == 0)
        {
            TextRenderer.DrawText(g, L.T("désactivé"), Font, ClientRectangle, Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            return;
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int x = 0, h = CapHeight;
        float radius = LogicalToDeviceUnits(Theme.ControlRadius);
        using var fill = new SolidBrush(Theme.Subtle);
        using var border = new Pen(Theme.ControlBorder);
        using var shadow = new Pen(Theme.ControlBorder, LogicalToDeviceUnits(2));
        foreach (var c in _caps)
        {
            int w = CapWidth(c);
            var r = new RectangleF(x + 0.5f, 0.5f, w - 1, h);
            using (var path = Theme.Round(new RectangleF(r.X, r.Y + LogicalToDeviceUnits(1), r.Width, r.Height), radius)) g.DrawPath(shadow, path);
            using (var path = Theme.Round(r, radius)) { g.FillPath(fill, path); g.DrawPath(border, path); }
            TextRenderer.DrawText(g, c, Font, new Rectangle(x, 0, w, h + 1), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            x += w + LogicalToDeviceUnits(4);
        }
    }
}

/// <summary>Pastille d'état ronde avec un glyphe (vert = actif, gris = en pause).</summary>
internal sealed class StatusBadge : Control
{
    public StatusBadge()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        Size = new Size(40, 40);
        AccessibleRole = AccessibleRole.Graphic;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Active { get => _active; set { _active = value; AccessibleName = value ? L.T("Actif") : L.T("En pause"); Invalidate(); } }
    private bool _active = true;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(_active ? Theme.OkFill : Theme.SubtlePressed)) g.FillEllipse(b, 0, 0, Width - 1, Height - 1);
        TextRenderer.DrawText(g, _active ? "" : "", Theme.Icons, ClientRectangle, _active ? Theme.Ok : Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// Barre d'information (succès, erreur, avertissement) : fond teinté arrondi, glyphe, texte. Masquée quand vide.
/// </summary>
internal sealed class InfoBar : Label
{
    public enum Kind { Success, Error, Warning }
    private Kind _kind = Kind.Success;

    public InfoBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        AutoSize = true;
        Margin = new Padding(0, 0, 0, 12);
        Padding = new Padding(40, 10, 14, 10);
        Visible = false;
        AccessibleRole = AccessibleRole.Alert;
    }

    public void Show(string text, Kind kind)
    {
        _kind = kind;
        Text = text;
        AccessibleName = text;
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Visible = !string.IsNullOrEmpty(Text);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Content);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (fill, fg, glyph) = _kind switch
        {
            Kind.Error => (Theme.DangerFill, Theme.Danger, ""),
            Kind.Warning => (Theme.WarningFill, Theme.Warning, ""),
            _ => (Theme.OkFill, Theme.Ok, ""),
        };
        using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), LogicalToDeviceUnits(Theme.ControlRadius)))
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        int pad = LogicalToDeviceUnits(14);
        TextRenderer.DrawText(g, glyph, Theme.SmallIcons, new Rectangle(pad, Padding.Top, LogicalToDeviceUnits(16), Font.Height), fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        var text = new Rectangle(Padding.Left, Padding.Top, Width - Padding.Horizontal, Height - Padding.Vertical);
        TextRenderer.DrawText(g, Text, Font, text, Theme.Text, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Champ de recherche : <see cref="FieldFrame"/> avec une loupe.</summary>
internal sealed class SearchBox(string placeholder) : FieldFrame(new TextBox { PlaceholderText = placeholder, AccessibleName = placeholder }, "");

/// <summary>
/// Cadre Fluent d'un champ de saisie : fond discret, bordure fine, trait inférieur d'accent au focus, glyphe
/// facultatif à gauche. Remplace la bordure native (blanche et épaisse en mode sombre).
/// </summary>
internal class FieldFrame : Panel
{
    private readonly string? _glyph;

    public FieldFrame(TextBox box, string? glyph = null)
    {
        _glyph = glyph;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Padding = new Padding(glyph is null ? 10 : 36, 7, 10, 7);
        Size = new Size(box.Width + Padding.Horizontal, 34);
        Margin = box.Margin;
        Box = box;
        box.BorderStyle = BorderStyle.None;
        box.Dock = DockStyle.Fill;
        box.Margin = Padding.Empty;
        box.BackColor = Theme.Subtle;
        box.ForeColor = Theme.Text;
        box.Font = Theme.Body;
        box.GotFocus += (_, _) => Invalidate();
        box.LostFocus += (_, _) => Invalidate();
        box.EnabledChanged += (_, _) => Invalidate();
        Controls.Add(box);
    }

    public TextBox Box { get; }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Window);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = LogicalToDeviceUnits(Theme.ControlRadius);
        using (var path = Theme.Round(r, radius))
        {
            using (var b = new SolidBrush(Theme.Subtle)) g.FillPath(b, path);
            using (var p = new Pen(Theme.ControlBorder)) g.DrawPath(p, path);
        }
        bool focus = Box.Focused;
        int line = LogicalToDeviceUnits(focus ? 2 : 1);
        using (var b = new SolidBrush(!Box.Enabled ? Theme.Border : focus ? Theme.AccentText : Theme.Muted))
            g.FillRectangle(b, radius / 2, Height - line, Width - radius, line);
        if (_glyph is not null)
            TextRenderer.DrawText(g, _glyph, Theme.SmallIcons, new Rectangle(LogicalToDeviceUnits(10), 0, LogicalToDeviceUnits(18), Height), Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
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
        AccessibleName = L.T("Carte des écrans");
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
        (m.Info.IsPrimary ? L.F("Écran {0} (principal) : {1}", m.Info.Number, m.Layout.Name) : L.F("Écran {0} : {1}", m.Info.Number, m.Layout.Name)) is var desc && _suspended(m) ? L.F("{0}, zones suspendues", desc) : desc;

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
                string txt = _suspended(m) ? L.T("Zones suspendues") : L.T("Écran entier");
                TextRenderer.DrawText(g, txt, Theme.Small, r, Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            }
            using (var border = new Pen(sel ? Theme.AccentText : Theme.Border, LogicalToDeviceUnits(sel ? 3 : 1)))
                g.DrawRectangle(border, r);
            if (!ShowCaptions) continue;
            var font = sel ? Theme.Bold : Theme.Small;
            string caption = L.F("Écran {0} · {1}", m.Info.Number, m.Layout.Name);
            if (TextRenderer.MeasureText(caption, font).Width > r.Width) caption = L.F("Écran {0}", m.Info.Number);
            var cap = new Rectangle(r.Left - LogicalToDeviceUnits(20), r.Bottom + LogicalToDeviceUnits(4), r.Width + LogicalToDeviceUnits(40), font.Height + 2);
            TextRenderer.DrawText(g, caption, font, cap, sel ? Theme.AccentText : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }
        if (Focused && ShowFocusCues && Selectable && Selected is { } s)
        {
            var fr = ToRect(_t.Apply(s.Info.Bounds));
            fr.Inflate(-1, -1);
            using var ring = new Pen(Theme.Text, LogicalToDeviceUnits(2)) { DashStyle = DashStyle.Solid };
            g.DrawRectangle(ring, fr);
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
        Size = new Size(156, 124);
        Margin = new Padding(0, 0, 12, 12);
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
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = LogicalToDeviceUnits(8);
        float radius = LogicalToDeviceUnits(Theme.CardRadius);
        int stroke = LogicalToDeviceUnits(Current ? 2 : 1);
        var cardF = new RectangleF(stroke / 2f, stroke / 2f, Width - stroke - 0.5f, Height - stroke - 0.5f);
        using (var path = Theme.Round(cardF, radius))
        {
            using (var bg = new SolidBrush(_hover && !Current ? Theme.CardHover : Theme.Card)) g.FillPath(bg, path);
            using var bp = new Pen(Current ? Theme.AccentText : _hover ? Theme.ControlBorder : Theme.Border, stroke);
            g.DrawPath(bp, path);
        }
        g.SmoothingMode = SmoothingMode.None;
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
        string name = (Current ? "✓ " : "") + Definition.Name + (IsDefaultLayout ? " ★" : "");
        TextRenderer.DrawText(g, name, Current ? Theme.SmallBold : Theme.Small, tr, Current ? Theme.AccentText : Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        if (Focused && ShowFocusCues) FocusRing.Draw(g, this, radius);
    }
}

/// <summary>
/// Champ de capture d'un raccourci : on appuie sur la combinaison, elle s'affiche et est proposée.
/// Échap annule, Retour arrière ou Suppr (seuls) effacent, Tab (seul) passe au contrôle suivant.
/// Les raccourcis de Sector sont libérés pendant la capture (sinon ils déclencheraient leur action).
/// </summary>
internal sealed class HotkeyBox : TextBox
{
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_SYSCHAR = 0x106;
    private string _value = "";

    public HotkeyBox()
    {
        ShortcutsEnabled = false;
        PlaceholderText = L.T("Cliquez puis appuyez sur la combinaison");
        AccessibleDescription = L.T("Champ de capture : appuyez sur la combinaison de touches à utiliser. Échap annule, Retour arrière efface.");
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
            case CaptureState.Invalid: Text = r.Display; Rejected?.Invoke(r.Error ?? L.T("Combinaison invalide.")); break;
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
            Padding = new Padding(12), AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96), RightToLeft = L.RightToLeft ? RightToLeft.Yes : RightToLeft.No,
        };
        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = label, AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 6) });
        var box = new TextBox { Text = initial, Width = 360, AccessibleName = label };
        layout.Controls.Add(box);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = L.T("Annuler"), DialogResult = DialogResult.Cancel, AutoSize = true };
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
