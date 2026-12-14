using SplitScreen.App.Engine;
using SplitScreen.Core;

namespace SplitScreen.App.UI;

/// <summary>
/// Éditeur visuel de disposition : clic = couper verticalement, Maj+clic = couper horizontalement,
/// glisser un séparateur = redimensionner, clic droit = fusionner avec une zone voisine.
/// </summary>
internal sealed class LayoutEditorForm : Form
{
    private const double MinSize = 0.05;
    private const double Snap = 0.01;
    private const double Eps = 1e-6;
    private static LayoutEditorForm? _open;

    private readonly SplitScreenContext _ctx;
    private readonly MonitorState _monitor;
    private readonly List<NormRect> _zones = new();
    private readonly Canvas _canvas;
    private readonly TextBox _name;
    private readonly ComboBox _from;
    private readonly Button _delete;
    private readonly Label _status;
    private string? _editingCustomId;

    // séparateur en cours de déplacement
    private bool? _dragVertical;
    private double _dragValue;

    /// <param name="layoutId">Disposition à charger (null = celle de l'écran).</param>
    public static void Open(SplitScreenContext ctx, MonitorState ms, string? layoutId = null)
    {
        if (_open is { IsDisposed: false })
        {
            if (layoutId is not null) _open.Preselect(layoutId);
            _open.Activate();
            return;
        }
        _open = new LayoutEditorForm(ctx, ms, layoutId);
        _open.Show();
        _open.Activate();
    }

    private LayoutEditorForm(SplitScreenContext ctx, MonitorState ms, string? layoutId)
    {
        _ctx = ctx;
        _monitor = ms;
        Text = L.F("SplitScreen — disposition de l'{0}", L.Language == "fr" ? ms.Label.ToLowerInvariant() : ms.Label);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        RightToLeft = L.RightToLeft ? RightToLeft.Yes : RightToLeft.No;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(900, 640);
        MinimumSize = new Size(640, 480);
        KeyPreview = true;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), WrapContents = true };
        top.Controls.Add(new Label { Text = L.T("Partir de :"), AutoSize = true, Margin = new Padding(0, 7, 4, 0) });
        _from = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        foreach (var l in ctx.Config.AllLayouts()) _from.Items.Add(new LayoutItem(l));
        top.Controls.Add(_from);
        top.Controls.Add(new Label { Text = L.T("Nom :"), AutoSize = true, Margin = new Padding(16, 7, 4, 0) });
        _name = new TextBox { Width = 220 };
        top.Controls.Add(_name);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var save = new Button { Text = L.T("Enregistrer et appliquer"), AutoSize = true };
        var cancel = new Button { Text = L.T("Fermer"), AutoSize = true };
        _delete = new Button { Text = L.T("Supprimer cette disposition"), AutoSize = true, Visible = false };
        save.Click += (_, _) => SaveAndApply();
        cancel.Click += (_, _) => Close();
        _delete.Click += (_, _) => DeleteCustom();
        bottom.Controls.AddRange([save, cancel, _delete]);

        _status = new Label
        {
            Dock = DockStyle.Bottom, AutoSize = false, Height = 44, Padding = new Padding(10, 4, 10, 4),
            Text = L.T("Clic : couper verticalement · Maj+clic : couper horizontalement · glisser un trait : redimensionner · clic droit : fusionner · Ctrl+Z : annuler"),
        };

        _canvas = new Canvas { Dock = DockStyle.Fill, BackColor = Color.FromArgb(40, 42, 50) };
        _canvas.Paint += (_, e) => PaintCanvas(e.Graphics);
        _canvas.MouseDown += OnMouseDown;
        _canvas.MouseMove += OnMouseMove;
        _canvas.MouseUp += (_, _) => _dragVertical = null;
        _canvas.Resize += (_, _) => _canvas.Invalidate();

        Controls.Add(_canvas);
        Controls.Add(_status);
        Controls.Add(bottom);
        Controls.Add(top);

        _from.SelectedIndexChanged += (_, _) => { if (_from.SelectedItem is LayoutItem li) LoadLayout(li.Layout); };
        Preselect(layoutId ?? ms.Layout.Id);
        KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.Z) Undo(); };
    }

    private void Preselect(string layoutId)
    {
        int idx = _from.Items.OfType<LayoutItem>().ToList().FindIndex(l => l.Layout.Id == layoutId);
        _from.SelectedIndex = Math.Max(0, idx);
    }

    private sealed record LayoutItem(LayoutDefinition Layout)
    {
        public override string ToString() => Layout.Name;
    }

    private readonly Stack<List<NormRect>> _history = new();

    private void Push() => _history.Push(_zones.ToList());

    private void Undo()
    {
        if (_history.Count == 0) return;
        _zones.Clear();
        _zones.AddRange(_history.Pop());
        _canvas.Invalidate();
    }

    private void LoadLayout(LayoutDefinition l)
    {
        _history.Clear();
        _zones.Clear();
        _zones.AddRange(l.Zones);
        bool custom = _ctx.Config.CustomLayouts.Any(c => c.Id == l.Id);
        _editingCustomId = custom ? l.Id : null;
        _name.Text = custom ? l.Name : L.F("{0} (perso)", l.Name);
        _delete.Visible = custom;
        _canvas.Invalidate();
    }

    // ── Géométrie écran ↔ normalisé ──

    private Rectangle Area
    {
        get
        {
            var c = _canvas.ClientRectangle;
            c.Inflate(-16, -16);
            double ratio = (double)_monitor.Info.WorkArea.Width / Math.Max(1, _monitor.Info.WorkArea.Height);
            int w = c.Width, h = (int)(w / ratio);
            if (h > c.Height) { h = c.Height; w = (int)(h * ratio); }
            return new Rectangle(c.Left + (c.Width - w) / 2, c.Top + (c.Height - h) / 2, Math.Max(1, w), Math.Max(1, h));
        }
    }

    private Rectangle ToScreen(NormRect z)
    {
        var a = Area;
        int l = a.Left + (int)Math.Round(z.X * a.Width), t = a.Top + (int)Math.Round(z.Y * a.Height);
        int r = a.Left + (int)Math.Round(z.Right * a.Width), b = a.Top + (int)Math.Round(z.Bottom * a.Height);
        return Rectangle.FromLTRB(l, t, r, b);
    }

    private (double X, double Y) ToNorm(Point p)
    {
        var a = Area;
        return ((p.X - a.Left) / (double)a.Width, (p.Y - a.Top) / (double)a.Height);
    }

    private static double SnapValue(double v) => Math.Round(v / Snap) * Snap;

    private int ZoneAt(double x, double y) => _zones.FindIndex(z => x >= z.X && x < z.Right && y >= z.Y && y < z.Bottom);

    /// <summary>Séparateur interne (vertical ou horizontal) sous la souris, à 6 px près.</summary>
    private (bool Vertical, double Value)? EdgeAt(Point p)
    {
        var a = Area;
        var (x, y) = ToNorm(p);
        double tolX = 6.0 / a.Width, tolY = 6.0 / a.Height;
        foreach (var z in _zones)
        {
            if (y >= z.Y && y <= z.Bottom)
                foreach (var v in new[] { z.X, z.Right })
                    if (v > Eps && v < 1 - Eps && Math.Abs(x - v) <= tolX) return (true, v);
            if (x >= z.X && x <= z.Right)
                foreach (var v in new[] { z.Y, z.Bottom })
                    if (v > Eps && v < 1 - Eps && Math.Abs(y - v) <= tolY) return (false, v);
        }
        return null;
    }

    // ── Interaction ──

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        var (x, y) = ToNorm(e.Location);
        if (e.Button == MouseButtons.Left)
        {
            if (EdgeAt(e.Location) is { } edge)
            {
                Push();
                _dragVertical = edge.Vertical;
                _dragValue = edge.Value;
                return;
            }
            int i = ZoneAt(x, y);
            if (i < 0) return;
            bool horizontal = (ModifierKeys & Keys.Shift) != 0;
            Split(i, horizontal ? SnapValue(y) : SnapValue(x), horizontal);
        }
        else if (e.Button == MouseButtons.Right)
        {
            int i = ZoneAt(x, y);
            if (i >= 0) ShowMergeMenu(i, e.Location);
        }
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (_dragVertical is { } vertical && e.Button == MouseButtons.Left)
        {
            var (x, y) = ToNorm(e.Location);
            MoveEdge(vertical, _dragValue, SnapValue(vertical ? x : y));
            return;
        }
        var edge = EdgeAt(e.Location);
        _canvas.Cursor = edge is null ? Cursors.Cross : edge.Value.Vertical ? Cursors.SizeWE : Cursors.SizeNS;
    }

    private void Split(int i, double at, bool horizontal)
    {
        var z = _zones[i];
        if (horizontal)
        {
            if (at - z.Y < MinSize - Eps || z.Bottom - at < MinSize - Eps) { Hint(L.T("Zone trop petite pour être coupée ici.")); return; }
            Push();
            _zones[i] = z with { H = at - z.Y };
            _zones.Insert(i + 1, new NormRect(z.X, at, z.W, z.Bottom - at));
        }
        else
        {
            if (at - z.X < MinSize - Eps || z.Right - at < MinSize - Eps) { Hint(L.T("Zone trop petite pour être coupée ici.")); return; }
            Push();
            _zones[i] = z with { W = at - z.X };
            _zones.Insert(i + 1, new NormRect(at, z.Y, z.Right - at, z.H));
        }
        Renumber();
    }

    private void MoveEdge(bool vertical, double from, double to)
    {
        if (Math.Abs(to - from) < Eps || to <= Eps || to >= 1 - Eps) return;
        // Toutes les zones bordées par ce trait doivent garder la taille minimale.
        foreach (var z in _zones)
        {
            if (vertical)
            {
                if (Math.Abs(z.X - from) < Eps && z.Right - to < MinSize - Eps) return;
                if (Math.Abs(z.Right - from) < Eps && to - z.X < MinSize - Eps) return;
            }
            else
            {
                if (Math.Abs(z.Y - from) < Eps && z.Bottom - to < MinSize - Eps) return;
                if (Math.Abs(z.Bottom - from) < Eps && to - z.Y < MinSize - Eps) return;
            }
        }
        for (int i = 0; i < _zones.Count; i++)
        {
            var z = _zones[i];
            if (vertical)
            {
                if (Math.Abs(z.X - from) < Eps) z = z with { X = to, W = z.Right - to };
                else if (Math.Abs(z.Right - from) < Eps) z = z with { W = to - z.X };
            }
            else
            {
                if (Math.Abs(z.Y - from) < Eps) z = z with { Y = to, H = z.Bottom - to };
                else if (Math.Abs(z.Bottom - from) < Eps) z = z with { H = to - z.Y };
            }
            _zones[i] = z;
        }
        _dragValue = to;
        _canvas.Invalidate();
    }

    private void ShowMergeMenu(int i, Point at)
    {
        var menu = new ContextMenuStrip();
        void Add(string label, Direction d)
        {
            int j = MergeCandidate(i, d);
            var item = new ToolStripMenuItem(label) { Enabled = j >= 0 };
            item.Click += (_, _) => Merge(i, j);
            menu.Items.Add(item);
        }
        Add(L.T("Fusionner avec la zone de gauche"), Direction.Left);
        Add(L.T("Fusionner avec la zone de droite"), Direction.Right);
        Add(L.T("Fusionner avec la zone du dessus"), Direction.Up);
        Add(L.T("Fusionner avec la zone du dessous"), Direction.Down);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Tout réinitialiser (une seule zone)"), null, (_, _) => { Push(); _zones.Clear(); _zones.Add(new NormRect(0, 0, 1, 1)); _canvas.Invalidate(); });
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_canvas, at);
    }

    /// <summary>Zone voisine partageant un côté entier (la fusion donne un rectangle).</summary>
    private int MergeCandidate(int i, Direction d)
    {
        var z = _zones[i];
        static bool Eq(double a, double b) => Math.Abs(a - b) < Eps;
        return _zones.FindIndex(o => !ReferenceEquals(o, z) && d switch
        {
            Direction.Left => Eq(o.Right, z.X) && Eq(o.Y, z.Y) && Eq(o.H, z.H),
            Direction.Right => Eq(o.X, z.Right) && Eq(o.Y, z.Y) && Eq(o.H, z.H),
            Direction.Up => Eq(o.Bottom, z.Y) && Eq(o.X, z.X) && Eq(o.W, z.W),
            _ => Eq(o.Y, z.Bottom) && Eq(o.X, z.X) && Eq(o.W, z.W),
        });
    }

    private void Merge(int i, int j)
    {
        if (j < 0) return;
        Push();
        var a = _zones[i];
        var b = _zones[j];
        double l = Math.Min(a.X, b.X), t = Math.Min(a.Y, b.Y), r = Math.Max(a.Right, b.Right), btm = Math.Max(a.Bottom, b.Bottom);
        _zones[Math.Min(i, j)] = new NormRect(l, t, r - l, btm - t);
        _zones.RemoveAt(Math.Max(i, j));
        Renumber();
    }

    /// <summary>Numérotation en ordre de lecture (haut → bas, gauche → droite).</summary>
    private void Renumber()
    {
        var sorted = _zones.OrderBy(z => Math.Round(z.Y, 4)).ThenBy(z => Math.Round(z.X, 4)).ToList();
        _zones.Clear();
        _zones.AddRange(sorted);
        _canvas.Invalidate();
    }

    private void Hint(string text) => _status.Text = text;

    // ── Rendu ──

    private void PaintCanvas(Graphics g)
    {
        g.Clear(_canvas.BackColor);
        var a = Area;
        using var bg = new SolidBrush(Color.FromArgb(20, 22, 28));
        g.FillRectangle(bg, a);
        using var fill = new SolidBrush(Color.FromArgb(0, 90, 170));
        using var border = new Pen(Color.FromArgb(180, 210, 255), 2);
        using var big = new Font("Segoe UI", 20, FontStyle.Bold);
        using var small = new Font("Segoe UI", 9);
        var wa = _monitor.Info.WorkArea;
        for (int i = 0; i < _zones.Count; i++)
        {
            var r = ToScreen(_zones[i]);
            r.Inflate(-3, -3);
            g.FillRectangle(fill, r);
            g.DrawRectangle(border, r);
            var label = (i + 1).ToString();
            var s = g.MeasureString(label, big);
            g.DrawString(label, big, Brushes.White, r.Left + (r.Width - s.Width) / 2, r.Top + (r.Height - s.Height) / 2 - 8);
            var px = $"{(int)Math.Round(_zones[i].W * wa.Width)}×{(int)Math.Round(_zones[i].H * wa.Height)}";
            var s2 = g.MeasureString(px, small);
            g.DrawString(px, small, Brushes.Gainsboro, r.Left + (r.Width - s2.Width) / 2, r.Top + (r.Height + s.Height) / 2 - 4);
        }
    }

    // ── Enregistrement ──

    private void SaveAndApply()
    {
        var name = string.IsNullOrWhiteSpace(_name.Text) ? L.T("Ma disposition") : _name.Text.Trim();
        string id = _editingCustomId ?? "custom-" + Guid.NewGuid().ToString("N")[..8];
        var layout = new LayoutDefinition(id, name, _zones.ToList());
        var errors = layout.Validate();
        if (errors.Count > 0) { MessageBox.Show(string.Join("\n", errors), L.T("Disposition invalide")); return; }
        var cfg = _ctx.Config;
        int existing = cfg.CustomLayouts.FindIndex(l => l.Id == id);
        if (existing >= 0) cfg.CustomLayouts[existing] = layout;
        else cfg.CustomLayouts.Add(layout);
        _editingCustomId = id;
        _delete.Visible = true;
        var ms = _ctx.Engine.MonitorStates.FirstOrDefault(m => m.Id == _monitor.Id) ?? _monitor;
        _ctx.Engine.SetLayout(ms, id); // enregistre la configuration
        Hint(L.F("« {0} » enregistrée et appliquée à l'écran {1}.", name, ms.Info.Number));
    }

    private void DeleteCustom()
    {
        if (_editingCustomId is null) return;
        if (MessageBox.Show(L.T("Supprimer cette disposition ? Les écrans qui l'utilisent reviendront à la disposition par défaut."),
                "SplitScreen", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        _ctx.Config.CustomLayouts.RemoveAll(l => l.Id == _editingCustomId);
        _ctx.SaveConfig();
        _ctx.Engine.ApplyConfigChange();
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        if (_open == this) _open = null;
    }

    private sealed class Canvas : Panel
    {
        public Canvas() { DoubleBuffered = true; ResizeRedraw = true; }
    }
}
