using System.Drawing.Drawing2D;
using System.Drawing.Text;
using SplitScreen.App.Engine;
using SplitScreen.App.Native;
using SplitScreen.Core;
using FormsTimer = System.Windows.Forms.Timer;

namespace SplitScreen.App.UI;

/// <summary>
/// Fenêtre superposée : jamais activée, transparente aux clics, toujours au premier plan, positionnée
/// en pixels physiques (le changement de DPI est ignoré volontairement).
/// </summary>
internal abstract class OverlayWindow : Form
{
    private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOPMOST = 0x8, WS_EX_LAYERED = 0x80000;
    private static readonly nint HWND_TOPMOST = -1;

    protected OverlayWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        TopMost = true;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_LAYERED;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_DPICHANGED) { m.Result = 0; return; }
        if (m.Msg == Win32.WM_MOUSEACTIVATE) { m.Result = Win32.MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    /// <summary>Affiche sans activer, aux coordonnées physiques données.</summary>
    protected void ShowAt(RectI r)
    {
        _ = Handle; // crée la fenêtre si nécessaire
        Win32.SetWindowPos(Handle, HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        if (!Visible) Visible = true;
        Invalidate();
    }

    protected static Font PixelFont(float px, FontStyle style = FontStyle.Regular) =>
        new("Segoe UI", Math.Max(6f, px), style, GraphicsUnit.Pixel);

    protected static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Superposition des zones d'un moniteur (glisser avec Maj, Mod+Espace, changement de disposition).</summary>
internal sealed class ZoneOverlayForm : OverlayWindow
{
    private static readonly Color Key = Color.FromArgb(255, 0, 255);
    private RectI _bounds;
    private IReadOnlyList<RectI> _zones = [];
    private IReadOnlyList<int> _highlight = [];
    private string? _caption;

    public ZoneOverlayForm()
    {
        BackColor = Key;
        TransparencyKey = Key;
        Opacity = 0.82;
    }

    public void ShowZones(RectI monitorBounds, IReadOnlyList<RectI> zones, IReadOnlyList<int> highlight, string? caption)
    {
        bool changed = _bounds != monitorBounds || !_zones.SequenceEqual(zones) || !_highlight.SequenceEqual(highlight) || _caption != caption;
        _bounds = monitorBounds;
        _zones = zones;
        _highlight = highlight;
        _caption = caption;
        if (!Visible || changed) ShowAt(monitorBounds);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Key);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var fill = new SolidBrush(Color.FromArgb(28, 30, 38));
        // Zone visée : remplie de l'accent (lisible sous le blanc) avec un libellé d'action explicite.
        var accent = Theme.Contrast(Theme.Accent, Color.White) >= 3 ? Theme.Accent : Color.FromArgb(0, 95, 184);
        using var hi = new SolidBrush(accent);
        using var border = new Pen(Color.FromArgb(150, 160, 180), 2);
        using var hiBorder = new Pen(Color.White, 3);
        using var text = new SolidBrush(Color.White);
        for (int i = 0; i < _zones.Count; i++)
        {
            var z = _zones[i].Offset(-_bounds.Left, -_bounds.Top);
            var r = new Rectangle(z.Left + 2, z.Top + 2, Math.Max(1, z.Width - 4), Math.Max(1, z.Height - 4));
            bool on = _highlight.Contains(i);
            g.FillRectangle(on ? hi : fill, r);
            g.DrawRectangle(on ? hiBorder : border, r);
            using var f = PixelFont(Math.Min(r.Width, r.Height) / 4f, FontStyle.Bold);
            var label = (i + 1).ToString();
            var size = g.MeasureString(label, f);
            float y = r.Top + (r.Height - size.Height) / 2;
            g.DrawString(label, f, text, r.Left + (r.Width - size.Width) / 2, y);
            if (on && _highlight[0] == i)
            {
                using var small = PixelFont(Math.Clamp(Math.Min(r.Width, r.Height) / 18f, 12, 22), FontStyle.Regular);
                const string drop = "Relâcher pour placer ici";
                var ds = g.MeasureString(drop, small);
                if (ds.Width < r.Width - 8) g.DrawString(drop, small, text, r.Left + (r.Width - ds.Width) / 2, y + size.Height);
            }
        }
        if (!string.IsNullOrEmpty(_caption))
        {
            using var f = PixelFont(Math.Max(16, _bounds.Height / 36f), FontStyle.Bold);
            var size = g.MeasureString(_caption, f);
            var box = new Rectangle((int)((_bounds.Width - size.Width) / 2 - 16), (int)(_bounds.Height * 0.06), (int)size.Width + 32, (int)size.Height + 12);
            using var bg = new SolidBrush(Color.FromArgb(10, 10, 14));
            g.FillRectangle(bg, box);
            g.DrawString(_caption, f, text, box.Left + 16, box.Top + 6);
        }
    }
}

internal sealed class OverlayManager : IDisposable
{
    private readonly Dictionary<string, ZoneOverlayForm> _forms = new();
    private readonly FormsTimer _flash = new();

    public OverlayManager() => _flash.Tick += (_, _) => { _flash.Stop(); Hide(); };

    public bool Visible => _forms.Values.Any(f => f.Visible);

    public void Show(IReadOnlyList<MonitorState> monitors, string? highlightMonitor, IReadOnlyList<int> highlight, string? caption)
    {
        _flash.Stop();
        var ids = monitors.Select(m => m.Id).ToHashSet();
        foreach (var (id, f) in _forms) if (!ids.Contains(id) && f.Visible) f.Hide();
        foreach (var m in monitors)
        {
            if (!_forms.TryGetValue(m.Id, out var f)) _forms[m.Id] = f = new ZoneOverlayForm();
            f.ShowZones(m.Info.Bounds, m.Zones, m.Id == highlightMonitor ? highlight : [], caption ?? (highlightMonitor is null ? m.Layout.Name : null));
        }
    }

    public void Flash(IReadOnlyList<MonitorState> monitors, int ms, string? caption = null)
    {
        Show(monitors, null, [], caption);
        _flash.Interval = ms;
        _flash.Start();
    }

    public void Hide()
    {
        foreach (var f in _forms.Values) if (f.Visible) f.Hide();
    }

    public void Dispose()
    {
        _flash.Dispose();
        foreach (var f in _forms.Values) f.Dispose();
        _forms.Clear();
    }
}

/// <summary>Message bref affiché au centre d'un moniteur.</summary>
internal sealed class Osd : IDisposable
{
    private readonly OsdForm _form = new();
    private readonly FormsTimer _timer = new() { Interval = 1300 };

    public Osd() => _timer.Tick += (_, _) => { _timer.Stop(); _form.Hide(); };

    public void Show(MonitorState ms, string text)
    {
        _timer.Stop();
        _form.Display(ms.Info.WorkArea, ms.Info.Dpi, text);
        _timer.Start();
    }

    public void Dispose()
    {
        _timer.Dispose();
        _form.Dispose();
    }

    private sealed class OsdForm : OverlayWindow
    {
        private string _text = "";
        private int _dpi = 96;

        public OsdForm()
        {
            BackColor = Color.FromArgb(24, 26, 32);
            Opacity = 0.92;
        }

        public void Display(RectI work, int dpi, string text)
        {
            _text = text;
            _dpi = dpi;
            using var f = PixelFont(18 * dpi / 96f, FontStyle.Bold);
            var size = TextRenderer.MeasureText(text, f);
            int pad = 18 * dpi / 96;
            int w = size.Width + pad * 2, h = size.Height + pad;
            ShowAt(RectI.FromXYWH(work.Left + (work.Width - w) / 2, work.Top + (int)(work.Height * 0.82) - h / 2, w, h));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var f = PixelFont(18 * _dpi / 96f, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, _text, f, ClientRectangle, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }
}

/// <summary>Pastilles « ⧉ n » en haut des zones qui contiennent plusieurs fenêtres (V2).</summary>
internal sealed class StackBadges : IDisposable
{
    private readonly ZoneEngine _engine;
    private readonly Dictionary<(string, int), BadgeForm> _forms = new();
    private readonly FormsTimer _debounce = new() { Interval = 250 };

    public StackBadges(ZoneEngine engine)
    {
        _engine = engine;
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
    }

    public void Invalidate() { _debounce.Stop(); _debounce.Start(); }

    private void Refresh()
    {
        try
        {
            var seen = new HashSet<(string, int)>();
            if (!_engine.Paused)
                foreach (var (ms, zone, count) in _engine.StackCounts())
                {
                    if (count < 2) continue;
                    var key = (ms.Id, zone);
                    seen.Add(key);
                    if (!_forms.TryGetValue(key, out var f)) _forms[key] = f = new BadgeForm();
                    f.Display(ms.Zones[zone], ms.Info.Dpi, count);
                }
            foreach (var (key, f) in _forms.ToList())
                if (!seen.Contains(key)) { f.Dispose(); _forms.Remove(key); }
        }
        catch (Exception ex) { Log.Error("Pastilles", ex); }
    }

    public void Dispose()
    {
        _debounce.Dispose();
        foreach (var f in _forms.Values) f.Dispose();
        _forms.Clear();
    }

    private sealed class BadgeForm : OverlayWindow
    {
        private string _text = "";
        private int _dpi = 96;

        public BadgeForm()
        {
            BackColor = Color.FromArgb(0, 103, 192);
            Opacity = 0.85;
        }

        public void Display(RectI zone, int dpi, int count)
        {
            _text = $"⧉ {count}";
            _dpi = dpi;
            int w = 46 * dpi / 96, h = 20 * dpi / 96;
            ShowAt(RectI.FromXYWH((int)zone.CenterX - w / 2, zone.Top, w, h));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var f = PixelFont(12 * _dpi / 96f, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, _text, f, ClientRectangle, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }
}
