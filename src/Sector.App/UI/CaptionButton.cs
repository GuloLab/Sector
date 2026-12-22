using System.Drawing.Text;
using System.Drawing.Drawing2D;
using Sector.App.Native;
using Sector.Core;
using Sector.Engine;

namespace Sector.App.UI;

/// <summary>
/// Bouton « Agrandir dans la zone » posé à gauche des boutons de légende de la fenêtre active.
/// Fenêtre de Sector (aucune injection dans l'application), jamais activée, à transparence par pixel : seuls le glyphe et
/// le voile de survol sont dessinés, la vraie barre de titre reste visible dessous. Le moteur la cache pendant tout
/// changement de la fenêtre cible.
/// </summary>
internal sealed class CaptionButtonOverlay : Form
{
    /// <summary>Titre (invisible) de la fenêtre, pour que les scripts de test la retrouvent.</summary>
    public const string WindowTitle = "Sector.CaptionButton";

    private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000;

    private readonly ToolTip _tip = new() { ShowAlways = true, InitialDelay = 400 };
    private readonly ContextMenuStrip _menu = new() { RightToLeft = L.RightToLeft ? RightToLeft.Yes : RightToLeft.No };
    private nint _target;
    private string _process = "";
    private CaptionAction _action;
    private RectI _rect;
    /// <summary>Fond opaque, seulement si le bouton recouvre un titre, un onglet ou un bouton de l'application.</summary>
    private Color? _fill;
    private bool _dark = true;
    /// <summary>Affichage demandé ; le bouton n'est visible qu'une fois la barre de titre lue.</summary>
    private bool _wanted;
    /// <summary>Demande en cours : une lecture d'écran finie trop tard est ignorée.</summary>
    private int _request;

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
        // Pas de TopMost : à chaque affichage, WinForms donnerait le focus au bouton. WS_EX_TOPMOST suffit.
        Text = WindowTitle;
        AccessibleRole = AccessibleRole.PushButton;
        var hide = new ToolStripMenuItem(L.T("Ne plus afficher ce bouton pour cette application"));
        hide.Click += (_, _) => { if (_process.Length > 0) HideRequested?.Invoke(_process); };
        _menu.Items.Add(hide);
        // Fermé au clavier ou par un choix : rendre la main à la fenêtre que le menu a remplacée au premier plan.
        _menu.Closed += (_, _) => { if (WindowOps.IsOwnProcess(Win32.GetForegroundWindow())) Win32.SetForegroundWindow(_target); };
    }

    /// <summary>Fenêtre cible du bouton affiché (0 s'il est caché).</summary>
    public nint Target => _wanted ? _target : 0;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_LAYERED;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_DPICHANGED) { m.Result = 0; return; } // positionné en pixels physiques par le moteur
        if (m.Msg == Win32.WM_MOUSEACTIVATE) { m.Result = Win32.MA_NOACTIVATE; return; } // la cible reste active
        base.WndProc(ref m);
    }

    /// <summary>Affiche le bouton sur une fenêtre, sans l'activer.</summary>
    public void ShowFor(nint target, string process, RectI rect, CaptionAction action)
    {
        bool fresh = !_wanted || target != _target || rect != _rect;
        if (!fresh && action == _action) return;
        if (fresh) Hide();
        _target = target;
        _process = process;
        _rect = rect;
        _action = action;
        string text = action == CaptionAction.RestoreFloating ? L.T("Restaurer la taille") : L.T("Agrandir dans la zone");
        AccessibleName = text;
        AccessibleDescription = L.T("Clic droit : ne plus afficher ce bouton pour cette application");
        _wanted = true;
        _ = Handle;
        _tip.SetToolTip(this, text);
        if (fresh) ShowOnceRead(_request);
        else if (Visible) Render();
    }

    /// <summary>
    /// Lit la barre de titre à l'endroit du bouton, encore caché, puis l'affiche. À part : Windows peut faire attendre la lecture
    /// de l'écran jusqu'à l'image suivante, et parfois bien plus.
    /// </summary>
    private async void ShowOnceRead(int request)
    {
        try
        {
            var rect = _rect;
            var under = await Task.Run(() => LookUnder(rect));
            if (request != _request || IsDisposed) return;
            // Écran illisible (bureau sécurisé) : garder l'aspect précédent.
            if (under is { } u) (_dark, _fill) = (u.Dark, u.Fill);
            Render();
            Win32.ShowJustAbove(Handle, _target);
            Visible = true;
        }
        catch (Exception ex) { Log.Error("Affichage du bouton de légende", ex); }
    }

    public new void Hide()
    {
        _request++;
        _wanted = _hover = _pressed = false;
        if (Visible) Visible = false;
    }

    /// <summary>Glyphe clair ou foncé, et fond nu ou occupé (sa couleur).</summary>
    private static (bool Dark, Color? Fill)? LookUnder(RectI rect)
    {
        using var under = new Bitmap(rect.Width, rect.Height);
        try { using var g = Graphics.FromImage(under); g.CopyFromScreen(rect.Left, rect.Top, 0, 0, under.Size); }
        catch (System.ComponentModel.Win32Exception) { return null; }
        var pixels = new List<(byte, byte, byte)>(rect.Width * rect.Height);
        for (int y = 0; y < rect.Height; y++)
            for (int x = 0; x < rect.Width; x++) { var p = under.GetPixel(x, y); pixels.Add((p.R, p.G, p.B)); }
        var (c, busy) = CaptionButtonLogic.Backdrop(pixels);
        return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 128, busy ? Color.FromArgb(c.R, c.G, c.B) : null);
    }

    /// <summary>
    /// Même dessin que les boutons de légende de Windows 11 : fond de survol/appui translucide (blanc 6 % / 4,2 %
    /// en sombre, noir 3,7 % / 2,4 % en clair), glyphe de 10 px (à 96 ppp) de la police système, blanc ou noir 90 %,
    /// atténué à l'appui. « Agrandir dans la zone » = carré d'Agrandir partagé en quatre zones ; « Restaurer » =
    /// glyphe Restaurer de Windows.
    /// </summary>
    private void Render()
    {
        using var image = new Bitmap(_rect.Width, _rect.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(image)) Draw(g, image.Width, image.Height);
        if (!Win32.SetLayeredImage(Handle, _rect.Left, _rect.Top, image)) Log.Warn($"Bouton de légende non dessiné : {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
    }

    private void Draw(Graphics g, int width, int height)
    {
        Color Ink(double opacity) => Color.FromArgb((int)(255 * opacity), _dark ? Color.White : Color.Black);
        g.Clear(_fill ?? Color.FromArgb(1, 0, 0, 0)); // presque transparent : à 0, les clics traverseraient
        if (_hover || _pressed)
        {
            using var veil = new SolidBrush(Ink(_pressed ? (_dark ? 0.0419 : 0.0241) : (_dark ? 0.0605 : 0.0373)));
            g.FillRectangle(veil, 0, 0, width, height);
        }

        // Échelle déduite du bouton : la fenêtre, elle, peut encore avoir la densité de l'écran précédent.
        double scale = width / (double)CaptionButtonLogic.ButtonWidth96;
        string text = _action == CaptionAction.RestoreFloating ? ChromeRestore : ChromeMaximize;
        float em = (float)Math.Round(10 * scale);
        // Position : boîte englobante exacte du glyphe (contour), centrée et calée sur la grille de pixels.
        using var path = new GraphicsPath();
        path.AddString(text, IconFamily, (int)FontStyle.Regular, em, Point.Empty, StringFormat.GenericTypographic);
        var box = path.GetBounds();
        float dx = (float)Math.Round((width - box.Width) / 2 - box.X), dy = (float)Math.Round((height - box.Height) / 2 - box.Y);
        // Rendu : texte avec hinting (traits calés sur les pixels, comme DirectWrite pour les boutons de Windows).
        using var font = new Font(IconFamily, em, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Ink(_pressed ? (_dark ? 0.786 : 0.606) : (_dark ? 1.0 : 0.896)));
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.DrawString(text, font, brush, dx, dy, StringFormat.GenericTypographic);
        if (_action == CaptionAction.RestoreFloating) return;

        // Quatre zones : croix au milieu du carré, de l'épaisseur du trait du glyphe.
        var sq = new RectangleF(box.X + dx, box.Y + dy, box.Width, box.Height);
        int stroke = Math.Max(1, (int)Math.Round(scale));
        int cx = (int)Math.Round(sq.X + sq.Width / 2 - stroke / 2.0), cy = (int)Math.Round(sq.Y + sq.Height / 2 - stroke / 2.0);
        int l = (int)Math.Round(sq.X), t = (int)Math.Round(sq.Y), r = (int)Math.Round(sq.Right), b = (int)Math.Round(sq.Bottom);
        g.FillRectangle(brush, cx, t + stroke, stroke, b - t - 2 * stroke);
        g.FillRectangle(brush, l + stroke, cy, r - l - 2 * stroke, stroke);
    }

    /// <summary>Le bouton peut réapparaître sous le pointeur : le survol se lit au mouvement, pas à l'entrée.</summary>
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetState(true, _pressed); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetState(false, false); }

    private void SetState(bool hover, bool pressed)
    {
        if (!Visible || (hover == _hover && pressed == _pressed)) return;
        (_hover, _pressed) = (hover, pressed);
        Render();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) SetState(_hover, true);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right)
        {
            // Active, sinon Windows ne lui signalerait ni Échap ni un clic ailleurs, et il resterait ouvert.
            _menu.Show(this, e.Location);
            Win32.SetForegroundWindow(_menu.Handle);
            return;
        }
        if (e.Button != MouseButtons.Left || !_pressed) return;
        bool inside = ClientRectangle.Contains(e.Location);
        SetState(inside, false);
        if (inside && _target != 0) Clicked?.Invoke(_target);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _tip.Dispose(); _menu.Dispose(); }
        base.Dispose(disposing);
    }
}
