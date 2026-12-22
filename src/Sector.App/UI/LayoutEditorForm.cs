using Sector.Core;
using Sector.Engine;

namespace Sector.App.UI;

/// <summary>
/// Éditeur visuel de disposition : clic = couper verticalement, Maj+clic = couper horizontalement,
/// glisser un séparateur = redimensionner, clic droit = fusionner avec une zone voisine.
/// </summary>
internal sealed class LayoutEditorForm : Form
{
    private static LayoutEditorForm? _open;

    private readonly SectorContext _ctx;
    private readonly MonitorState _monitor;
    private readonly LayoutDraft _draft = new();
    private readonly Canvas _canvas;
    private readonly TextBox _name;
    private readonly ComboBox _from;
    private readonly Button _delete;
    private readonly Label _status;
    private string? _editingCustomId;

    /// <param name="layoutId">Disposition à charger (null = celle de l'écran).</param>
    public static void Open(SectorContext ctx, MonitorState ms, string? layoutId = null)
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

    private LayoutEditorForm(SectorContext ctx, MonitorState ms, string? layoutId)
    {
        _ctx = ctx;
        _monitor = ms;
        Text = L.F("Sector — disposition de l'{0}", L.Language == "fr" ? ms.Label.ToLowerInvariant() : ms.Label);
        Icon = ctx.AppIcon;
        Font = Theme.Body;
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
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

        _canvas = new Canvas { Dock = DockStyle.Fill, BackColor = Color.FromArgb(17, 19, 21) };
        _canvas.Paint += (_, e) => PaintCanvas(e.Graphics);
        _canvas.MouseDown += OnMouseDown;
        _canvas.MouseMove += OnMouseMove;
        _canvas.MouseUp += (_, _) => _draft.EndEdge();
        _canvas.Resize += (_, _) => _canvas.Invalidate();
        _draft.Changed += _canvas.Invalidate;

        Controls.Add(_canvas);
        Controls.Add(_status);
        Controls.Add(bottom);
        Controls.Add(top);

        _from.SelectedIndexChanged += (_, _) => { if (_from.SelectedItem is LayoutItem li) LoadLayout(li.Layout); };
        Preselect(layoutId ?? ms.Layout.Id);
        KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.Z) _draft.Undo(); };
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

    private void LoadLayout(LayoutDefinition l)
    {
        _draft.Load(l.Zones);
        bool custom = _ctx.Config.CustomLayouts.Any(c => c.Id == l.Id);
        _editingCustomId = custom ? l.Id : null;
        _name.Text = custom ? l.Name : L.F("{0} (perso)", l.Name);
        _delete.Visible = custom;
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

    /// <summary>Séparateur interne sous la souris, à 6 px près.</summary>
    private (bool Vertical, double Value)? EdgeAt(Point p)
    {
        var a = Area;
        var (x, y) = ToNorm(p);
        return _draft.EdgeAt(x, y, 6.0 / a.Width, 6.0 / a.Height);
    }

    // ── Interaction ──

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        var (x, y) = ToNorm(e.Location);
        if (e.Button == MouseButtons.Left)
        {
            if (EdgeAt(e.Location) is { } edge) _draft.BeginEdge(edge);
            else if (!_draft.Split(x, y, horizontal: (ModifierKeys & Keys.Shift) != 0)) Hint(L.T("Zone trop petite pour être coupée ici."));
        }
        else if (e.Button == MouseButtons.Right)
        {
            int i = _draft.ZoneAt(x, y);
            if (i >= 0) ShowMergeMenu(i, e.Location);
        }
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (_draft.DraggingEdge && e.Button == MouseButtons.Left)
        {
            var (x, y) = ToNorm(e.Location);
            _draft.MoveEdge(x, y);
            return;
        }
        var edge = EdgeAt(e.Location);
        _canvas.Cursor = edge is null ? Cursors.Cross : edge.Value.Vertical ? Cursors.SizeWE : Cursors.SizeNS;
    }

    private void ShowMergeMenu(int i, Point at)
    {
        var menu = new ContextMenuStrip();
        void Add(string label, Direction d)
        {
            int j = _draft.MergeCandidate(i, d);
            var item = new ToolStripMenuItem(label) { Enabled = j >= 0 };
            item.Click += (_, _) => _draft.Merge(i, j);
            menu.Items.Add(item);
        }
        Add(L.T("Fusionner avec la zone de gauche"), Direction.Left);
        Add(L.T("Fusionner avec la zone de droite"), Direction.Right);
        Add(L.T("Fusionner avec la zone du dessus"), Direction.Up);
        Add(L.T("Fusionner avec la zone du dessous"), Direction.Down);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Tout réinitialiser (une seule zone)"), null, (_, _) => _draft.Reset());
        FluentMenu.Apply(menu);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_canvas, at);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.Win32.SetCaptionColor(Handle, Theme.Window);
    }

    private void Hint(string text) => _status.Text = text;

    // ── Rendu ──

    private void PaintCanvas(Graphics g)
    {
        g.Clear(_canvas.BackColor);
        var a = Area;
        using var bg = new SolidBrush(Color.FromArgb(23, 27, 32));
        g.FillRectangle(bg, a);
        using var fill = new SolidBrush(Color.FromArgb(15, 118, 110));
        using var border = new Pen(Color.FromArgb(45, 212, 191), 2);
        using var big = new Font("Segoe UI", 20, FontStyle.Bold);
        using var small = new Font("Segoe UI", 9);
        var wa = _monitor.Info.WorkArea;
        for (int i = 0; i < _draft.Zones.Count; i++)
        {
            var r = ToScreen(_draft.Zones[i]);
            r.Inflate(-3, -3);
            g.FillRectangle(fill, r);
            g.DrawRectangle(border, r);
            var label = (i + 1).ToString();
            var s = g.MeasureString(label, big);
            g.DrawString(label, big, Brushes.White, r.Left + (r.Width - s.Width) / 2, r.Top + (r.Height - s.Height) / 2 - 8);
            var px = $"{(int)Math.Round(_draft.Zones[i].W * wa.Width)}×{(int)Math.Round(_draft.Zones[i].H * wa.Height)}";
            var s2 = g.MeasureString(px, small);
            g.DrawString(px, small, Brushes.Gainsboro, r.Left + (r.Width - s2.Width) / 2, r.Top + (r.Height + s.Height) / 2 - 4);
        }
    }

    // ── Enregistrement ──

    private void SaveAndApply()
    {
        var name = string.IsNullOrWhiteSpace(_name.Text) ? L.T("Ma disposition") : _name.Text.Trim();
        var (errors, id) = _ctx.Commands.SaveLayout(_monitor, _editingCustomId, name, _draft.Zones);
        if (errors.Count > 0) { MessageBox.Show(string.Join("\n", errors), L.T("Disposition invalide")); return; }
        _editingCustomId = id;
        _delete.Visible = true;
        Hint(L.F("« {0} » enregistrée et appliquée à l'écran {1}.", name, _monitor.Info.Number));
    }

    private void DeleteCustom()
    {
        if (_editingCustomId is null) return;
        if (MessageBox.Show(L.T("Supprimer cette disposition ? Les écrans qui l'utilisent reviendront à la disposition par défaut."),
                "Sector", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        _ctx.Commands.DeleteLayout(_editingCustomId);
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
