using System.Drawing.Text;
using System.Drawing.Drawing2D;
using SplitScreen.App.Native;
using SplitScreen.Core;

namespace SplitScreen.App.UI;

/// <summary>
/// Bouton « Agrandir dans la zone » posé à gauche des boutons de légende de la fenêtre active.
/// Fenêtre de SplitScreen (aucune injection dans l'application) : jamais activée, au premier plan tant que
/// sa fenêtre cible l'est, couleur de fond prélevée sur la barre de titre de la cible.
/// </summary>
internal sealed class CaptionButtonOverlay : Form
{
    /// <summary>Titre (invisible) de la fenêtre, pour que les scripts de test la retrouvent.</summary>
    public const string WindowTitle = "SplitScreen.CaptionButton";

    private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
    private static readonly nint HWND_TOPMOST = -1;

    private readonly ToolTip _tip = new() { ShowAlways = true, InitialDelay = 400 };
    private readonly ContextMenuStrip _menu = new() { RightToLeft = L.RightToLeft ? RightToLeft.Yes : RightToLeft.No };
    private readonly System.Windows.Forms.Timer _resample = new() { Interval = 400 };
    private int _resampleLeft;
    private nint _target;
    private string _process = "";
    private CaptionAction _action;
    private RectI _rect;
    private Color _back = Color.FromArgb(32, 32, 32);
    private bool _dark = true;

    // Glyphes des boutons de légende de Windows 11 (police d'icônes système ; Windows 10 : Segoe MDL2 Assets).
    private static readonly FontFamily IconFamily =
        Theme.HasFont("Segoe Fluent Icons") ? new FontFamily("Segoe Fluent Icons")
        : Theme.HasFont("Segoe MDL2 Assets") ? new FontFamily("Segoe MDL2 Assets") : FontFamily.GenericSansSerif;
    private const string ChromeMaximize = "\uE922", ChromeRestore = "\uE923";
    private bool _hover, _pressed;

    /// <summary>Clic sur le bouton (fenêtre cible).</summary>
    public event Action<nint>? Clicked;
    /// <summary>« Ne plus afficher ce bouton pour cette application » (exécutable).</summary>
    public event Action<string>? HideRequested;

    public CaptionButtonOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        TopMost = true;
        Text = WindowTitle;
        AccessibleRole = AccessibleRole.PushButton;
        var hide = new ToolStripMenuItem(L.T("Ne plus afficher ce bouton pour cette application"));
        hide.Click += (_, _) => { if (_process.Length > 0) HideRequested?.Invoke(_process); };
        _menu.Items.Add(hide);
        // À l'ouverture ou à l'activation, la barre de titre est encore en animation (fondu, teinte inactive) ;
        // Mica dépend aussi de la position : reprélever quelques fois après chaque apparition ou déplacement.
        _resample.Tick += (_, _) =>
        {
            if (--_resampleLeft <= 0 || !Visible) _resample.Stop();
            if (Visible) { SampleColors(_rect); Invalidate(); }
        };
    }

    /// <summary>Fenêtre cible du bouton affiché (0 s'il est caché).</summary>
    public nint Target => Visible ? _target : 0;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_DPICHANGED) { m.Result = 0; return; } // positionné en pixels physiques par le moteur
        if (m.Msg == Win32.WM_MOUSEACTIVATE) { m.Result = Win32.MA_NOACTIVATE; return; } // la cible reste active
        base.WndProc(ref m);
    }

    /// <summary>Affiche (ou déplace) le bouton sur une fenêtre, sans l'activer.</summary>
    public void ShowFor(nint target, string process, RectI rect, CaptionAction action)
    {
        bool fresh = !Visible || target != _target;
        if (fresh) SampleColors(rect);
        if (fresh || rect != _rect) { _resampleLeft = 3; _resample.Stop(); _resample.Start(); }
        bool changed = fresh || rect != _rect || action != _action;
        _target = target;
        _process = process;
        _rect = rect;
        if (action != _action || fresh)
        {
            _action = action;
            string text = action == CaptionAction.RestoreFloating ? L.T("Restaurer la taille") : L.T("Agrandir dans la zone");
            AccessibleName = text;
            AccessibleDescription = "SplitScreen — clic droit : ne plus afficher ce bouton pour cette application";
            _tip.SetToolTip(this, text);
        }
        if (!changed) return;
        _ = Handle;
        Win32.SetWindowPos(Handle, HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        if (!Visible) Visible = true;
        Invalidate();
    }

    public new void Hide()
    {
        _hover = _pressed = false;
        if (Visible) Visible = false;
    }

    /// <summary>Fond = couleur de la barre de titre juste à gauche du bouton (haut de la barre, sans icône) ; glyphe contrasté.</summary>
    private void SampleColors(RectI rect)
    {
        var c = Win32.ScreenPixel(rect.Left - 4, rect.Top + 2);
        if (c.IsEmpty) return;
        _back = c;
        _dark = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 128;
    }

    private static Color Blend(Color a, Color b, double t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>
    /// Même dessin que les boutons de légende de Windows 11 : fond de survol/appui translucide (blanc 6 % / 4,2 %
    /// en sombre, noir 3,7 % / 2,4 % en clair), glyphe de 10 px (à 96 ppp) de la police système, blanc ou noir 90 %,
    /// atténué à l'appui. « Agrandir dans la zone » = carré d'Agrandir partagé en quatre zones ; « Restaurer » =
    /// glyphe Restaurer de Windows.
    /// </summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var ink = _dark ? Color.White : Color.Black;
        g.Clear(_pressed ? Blend(_back, ink, _dark ? 0.0419 : 0.0241) : _hover ? Blend(_back, ink, _dark ? 0.0605 : 0.0373) : _back);
        var glyph = Blend(_back, ink, _pressed ? (_dark ? 0.786 : 0.606) : (_dark ? 1.0 : 0.896));
        int dpi = Win32.GetDpiForWindow(Handle) is var d and > 0 ? (int)d : 96;

        string text = _action == CaptionAction.RestoreFloating ? ChromeRestore : ChromeMaximize;
        float em = CaptionButtonLogic.Scale(10, dpi);
        // Position : boîte englobante exacte du glyphe (contour), centrée et calée sur la grille de pixels.
        using var path = new GraphicsPath();
        path.AddString(text, IconFamily, (int)FontStyle.Regular, em, Point.Empty, StringFormat.GenericTypographic);
        var box = path.GetBounds();
        float dx = (float)Math.Round((Width - box.Width) / 2 - box.X), dy = (float)Math.Round((Height - box.Height) / 2 - box.Y);
        // Rendu : texte avec hinting (traits calés sur les pixels, comme DirectWrite pour les boutons de Windows).
        using var font = new Font(IconFamily, em, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(glyph);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawString(text, font, brush, dx, dy, StringFormat.GenericTypographic);
        if (_action == CaptionAction.RestoreFloating) return;

        // Quatre zones : croix au milieu du carré, de l'épaisseur du trait du glyphe.
        var sq = new RectangleF(box.X + dx, box.Y + dy, box.Width, box.Height);
        int stroke = Math.Max(1, (int)Math.Round(dpi / 96.0));
        int cx = (int)Math.Round(sq.X + sq.Width / 2 - stroke / 2.0), cy = (int)Math.Round(sq.Y + sq.Height / 2 - stroke / 2.0);
        int l = (int)Math.Round(sq.X), t = (int)Math.Round(sq.Y), r = (int)Math.Round(sq.Right), b = (int)Math.Round(sq.Bottom);
        g.FillRectangle(brush, cx, t + stroke, stroke, b - t - 2 * stroke);
        g.FillRectangle(brush, l + stroke, cy, r - l - 2 * stroke, stroke);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right) { _menu.Show(this, e.Location); return; }
        if (e.Button != MouseButtons.Left || !_pressed) return;
        _pressed = false;
        Invalidate();
        if (ClientRectangle.Contains(e.Location) && _target != 0) Clicked?.Invoke(_target);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tip.Dispose(); _menu.Dispose(); _resample.Dispose(); }
        base.Dispose(disposing);
    }
}
