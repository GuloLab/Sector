using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.Desktop.UI;

/// <summary>
/// Éditeur visuel de disposition : clic = couper verticalement, Maj+clic = couper horizontalement, glisser un
/// séparateur = redimensionner, clic droit = fusionner avec une zone voisine.
/// </summary>
internal sealed class EditorWindow : Window
{
    private sealed record Choice(LayoutDefinition Layout) { public override string ToString() => Layout.Name; }

    private readonly DesktopHost _host;
    private readonly MonitorState _monitor;
    private readonly LayoutDraft _draft = new();
    private readonly ComboBox _from = new() { Width = 220 };
    private readonly TextBox _name = new() { Width = 220 };
    private readonly Button _delete;
    private readonly TextBlock _status;
    private string? _customId;

    /// <param name="layoutId">Disposition à charger (null = celle de l'écran).</param>
    public EditorWindow(DesktopHost host, MonitorState ms, string? layoutId)
    {
        _host = host;
        _monitor = ms;
        Title = L.F("SplitScreen — disposition de l'{0}", L.Language == "fr" ? ms.Label.ToLowerInvariant() : ms.Label);
        Icon = Ui.Icon(true);
        (Width, Height, MinWidth, MinHeight) = (900, 640, 640, 480);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FlowDirection = L.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        _from.ItemsSource = host.Config.AllLayouts().Select(l => new Choice(l)).ToList();
        _from.Named(L.T("Partir de :"));
        _name.Named(L.T("Nom :"));
        _from.SelectionChanged += (_, _) => { if (_from.SelectedItem is Choice c) LoadLayout(c.Layout); };
        _delete = Ui.Btn(L.T("Supprimer cette disposition"), Delete);
        _status = Ui.Text(L.T("Clic : couper verticalement · Maj+clic : couper horizontalement · glisser un trait : redimensionner · clic droit : fusionner · Ctrl+Z : annuler"));
        var canvas = new Canvas(this) { Margin = new(0, 8) };
        _draft.Changed += canvas.InvalidateVisual;

        var root = new DockPanel { Margin = new(12) };
        Control top = Ui.Row(Ui.Text(L.T("Partir de :")), _from, Ui.Text(L.T("Nom :")), _name);
        Control bottom = Ui.Line(_delete, Ui.Btn(L.T("Fermer"), Close), Ui.Btn(L.T("Enregistrer et appliquer"), Save, primary: true));
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new(0, 0, 0, 8);
        root.Children.AddRange([top, bottom, _status, canvas]);
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Z && e.KeyModifiers == Avalonia.Input.KeyModifiers.Control && !_name.IsFocused) _draft.Undo(); };
        Preselect(layoutId ?? ms.Layout.Id);
    }

    public void Preselect(string layoutId) => _from.SelectedIndex = Math.Max(0, _from.Items.OfType<Choice>().ToList().FindIndex(c => c.Layout.Id == layoutId));

    private void LoadLayout(LayoutDefinition l)
    {
        bool custom = LayoutOps.IsCustom(_host.Config, l.Id);
        _customId = custom ? l.Id : null;
        _name.Text = custom ? l.Name : L.F("{0} (perso)", l.Name);
        _delete.IsVisible = custom;
        _draft.Load(l.Zones);
    }

    private async void Save()
    {
        var name = string.IsNullOrWhiteSpace(_name.Text) ? L.T("Ma disposition") : _name.Text.Trim();
        var (errors, id) = _host.Commands.SaveLayout(_monitor, _customId, name, _draft.Zones);
        if (errors.Count > 0) { await Ui.Info(this, L.T("Disposition invalide"), string.Join("\n", errors)); return; }
        _customId = id;
        _delete.IsVisible = true;
        _status.Text = L.F("« {0} » enregistrée et appliquée à l'écran {1}.", name, _monitor.Info.Number);
    }

    private async void Delete()
    {
        if (_customId is not { } id || !await Ui.Confirm(this, L.T("Supprimer cette disposition ? Les écrans qui l'utilisent reviendront à la disposition par défaut."))) return;
        _host.Commands.DeleteLayout(id);
        Close();
    }

    /// <summary>Dessin des zones et souris ; toujours de gauche à droite, comme l'écran qu'il représente.</summary>
    private sealed class Canvas : Control
    {
        private static readonly IBrush Back = new SolidColorBrush(Color.FromRgb(20, 22, 28));
        private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.FromRgb(180, 210, 255)), 2);
        private static readonly Cursor Cut = new(StandardCursorType.Cross), EastWest = new(StandardCursorType.SizeWestEast), NorthSouth = new(StandardCursorType.SizeNorthSouth);
        private readonly EditorWindow _owner;

        public Canvas(EditorWindow owner)
        {
            _owner = owner;
            FlowDirection = FlowDirection.LeftToRight;
            this.Named(L.T("Zones"));
        }

        private LayoutDraft Draft => _owner._draft;

        private Rect Area
        {
            get
            {
                var wa = _owner._monitor.Info.WorkArea;
                var t = PreviewTransform.Fit([new RectI(0, 0, wa.Width, wa.Height)], (int)Bounds.Width, (int)Bounds.Height).Apply(new RectI(0, 0, wa.Width, wa.Height));
                return new(t.Left, t.Top, Math.Max(1, t.Width), Math.Max(1, t.Height));
            }
        }

        private Point Normalized(PointerEventArgs e)
        {
            var (p, a) = (e.GetPosition(this), Area);
            return new((p.X - a.X) / a.Width, (p.Y - a.Y) / a.Height);
        }

        private (bool Vertical, double Value)? EdgeAt(Point p) { var a = Area; return Draft.EdgeAt(p.X, p.Y, 6 / a.Width, 6 / a.Height); }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            var p = Normalized(e);
            var pressed = e.GetCurrentPoint(this).Properties;
            if (pressed.IsLeftButtonPressed)
            {
                if (EdgeAt(p) is { } edge) Draft.BeginEdge(edge);
                else if (!Draft.Split(p.X, p.Y, horizontal: e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift)))
                    _owner._status.Text = L.T("Zone trop petite pour être coupée ici.");
            }
            else if (pressed.IsRightButtonPressed && Draft.ZoneAt(p.X, p.Y) is >= 0 and var i) ShowMergeMenu(i);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            var p = Normalized(e);
            if (Draft.DraggingEdge) { Draft.MoveEdge(p.X, p.Y); return; }
            Cursor = EdgeAt(p) is not { } edge ? Cut : edge.Vertical ? EastWest : NorthSouth;
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e) => Draft.EndEdge();

        private void ShowMergeMenu(int i)
        {
            var menu = new MenuFlyout();
            foreach (var (text, d) in new[]
            {
                (L.T("Fusionner avec la zone de gauche"), Direction.Left), (L.T("Fusionner avec la zone de droite"), Direction.Right),
                (L.T("Fusionner avec la zone du dessus"), Direction.Up), (L.T("Fusionner avec la zone du dessous"), Direction.Down),
            })
            {
                int j = Draft.MergeCandidate(i, d);
                var item = new MenuItem { Header = text, IsEnabled = j >= 0 };
                item.Click += (_, _) => Draft.Merge(i, j);
                menu.Items.Add(item);
            }
            var reset = new MenuItem { Header = L.T("Tout réinitialiser (une seule zone)") };
            reset.Click += (_, _) => Draft.Reset();
            menu.Items.Add(new Separator());
            menu.Items.Add(reset);
            menu.ShowAt(this, showAtPointer: true);
        }

        public override void Render(DrawingContext g)
        {
            var a = Area;
            g.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // reçoit la souris partout
            g.FillRectangle(Back, a);
            var wa = _owner._monitor.Info.WorkArea;
            for (int i = 0; i < Draft.Zones.Count; i++)
            {
                var z = Draft.Zones[i];
                var r = new Rect(a.X + z.X * a.Width, a.Y + z.Y * a.Height, z.W * a.Width, z.H * a.Height).Deflate(3);
                g.DrawRectangle(Ui.Accent, Edge, r);
                Draw((i + 1).ToString(), 26, -10);
                Draw($"{(int)Math.Round(z.W * wa.Width)}×{(int)Math.Round(z.H * wa.Height)}", 12, 16);

                void Draw(string text, double size, double dy)
                {
                    var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, Brushes.White);
                    g.DrawText(f, new Point(r.Center.X - f.Width / 2, r.Center.Y - f.Height / 2 + dy));
                }
            }
        }
    }
}
