using SplitScreen.App.Native;
using SplitScreen.Core;
using SplitScreen.Engine;

namespace SplitScreen.App.UI;

/// <summary>Fonds d'écran : choisir des écrans sur la carte, puis leur image. Chaque changement s'applique aussitôt.</summary>
internal sealed class WallpaperPage : Page
{
    private readonly ToggleSwitch _enabled, _extend, _physical;
    private readonly InfoBar _msg = Message();
    private readonly FluentButton _takeBack, _browse;
    private readonly CardPanel _screensCard, _imageCard, _advancedCard;
    private readonly WallpaperMap _map;
    private readonly ComboBox _source, _fit, _backdrop;
    private readonly Label _file;
    private readonly SettingRow _fileRow, _colorsRow, _fitRow, _backdropColorsRow;
    private readonly ColorsEditor _colors, _backdropColors;
    private readonly NumericUpDown _bezel;
    private readonly LinkLabel _advanced;
    private bool _showAdvanced, _asking, _rendering, _again;
    /// <summary>Images réduites pour l'aperçu ; utilisées par un seul rendu à la fois.</summary>
    private readonly Dictionary<string, SourceImage> _sources = new(StringComparer.OrdinalIgnoreCase);

    public WallpaperPage(SplitScreenContext ctx) : base(ctx)
    {
        AutoScroll = true;
        var root = Root(fill: false);
        Add(root, Heading(L.T("Fonds d'écran")));

        var main = Card();
        _enabled = new ToggleSwitch { AccessibleName = L.T("Gérer les fonds d'écran") };
        _enabled.CheckedChanged += (_, _) => { if (!Loading) Toggle(_enabled.Checked); };
        Add(main, new SettingRow(L.T("Gérer les fonds d'écran"), L.T("Une image par écran, ou étendue sur plusieurs. Désactiver remet le fond d'avant."), _enabled, divider: false));
        Add(root, main);
        Add(root, _msg);
        _takeBack = Btn(L.T("Reprendre la main"), ctx.Wallpaper.TakeBack, glyph: Glyphs.Refresh);
        Add(root, Row(_takeBack));

        _screensCard = Card(L.T("1. Choisissez un écran"), L.T("Ctrl+clic, ou Ctrl+flèches puis Espace : en choisir plusieurs."));
        _map = new WallpaperMap { Height = 200, BackColor = Theme.Card, Margin = new Padding(0, 0, 0, 4) };
        _map.SelectionChanged += Reload;
        _map.Resize += (_, _) => RenderPreview();
        Add(_screensCard, _map);
        Add(_screensCard, Row(Btn(L.T("Choisir tous les écrans"), () => _map.Choose(Ctx.Engine.MonitorStates.Select(m => m.Id)))));
        _extend = Toggle(v => Edit(_ => { }, v), L.T("Une seule image étendue sur ces écrans"));
        Add(_screensCard, new SettingRow(L.T("Une seule image étendue sur ces écrans"), L.T("Sinon, chaque écran a la sienne."), _extend));
        Add(root, _screensCard);

        _imageCard = Card(L.T("2. Choisissez l'image"));
        _source = Choice(L.T("Contenu"), [L.T("Image"), L.T("Couleur unie"), L.T("Dégradé")], i => Edit(s => s.Source = (WallpaperSource)i));
        Add(_imageCard, new SettingRow(L.T("Contenu"), null, _source, divider: false));
        _browse = Btn(L.T("Parcourir…"), Browse, primary: true);
        _fileRow = new SettingRow(L.T("Image"), "", _browse);
        _file = (Label)_fileRow.Label.Parent!.Controls[1];
        Add(_imageCard, _fileRow);
        _colors = new ColorsEditor(change => Edit(s => change(s.Colors)));
        _colorsRow = Add(_imageCard, new SettingRow(L.T("Couleurs"), null, _colors));
        _fit = Choice(L.T("Ajustement"), [L.T("Remplir l'écran"), L.T("Image entière"), L.T("Étirer"), L.T("Centrer"), L.T("Mosaïque")], i => Edit(s => s.Fit = (WallpaperFit)i));
        _fitRow = Add(_imageCard, new SettingRow(L.T("Ajustement"), L.T("« Remplir » rogne ce qui dépasse ; « Image entière » peut laisser des bandes."), _fit));
        _advanced = Link("", () => { _showAdvanced = !_showAdvanced; Reload(); });
        _advanced.Margin = new Padding(0, 8, 0, 0);
        Add(_imageCard, Row(_advanced));
        Add(root, _imageCard);

        _advancedCard = Card(L.T("Réglages avancés"));
        _backdrop = Choice(L.T("Autour de l'image"), [L.T("Couleur dominante"), L.T("Couleur unie"), L.T("Dégradé"), L.T("Image floutée")], i => Edit(s => s.Backdrop = (WallpaperBackdrop)i));
        Add(_advancedCard, new SettingRow(L.T("Autour de l'image"), L.T("Là où elle ne couvre pas l'écran, ou est transparente."), _backdrop, divider: false));
        _backdropColors = new ColorsEditor(change => Edit(s => change(s.BackdropColors)));
        _backdropColorsRow = Add(_advancedCard, new SettingRow(L.T("Couleurs autour de l'image"), null, _backdropColors));
        _physical = Toggle(v => Edit(s => s.PhysicalSize = v), L.T("Même taille réelle sur tous les écrans"));
        Add(_advancedCard, new SettingRow(L.T("Même taille réelle sur tous les écrans"), L.T("Image étendue : aligne des écrans de densités différentes. Demande que chaque écran annonce sa taille."), _physical));
        _bezel = new NumericUpDown { Minimum = 0, Maximum = 200, Width = 80, AccessibleName = L.T("Bords entre les écrans, en millimètres") };
        _bezel.ValueChanged += (_, _) => { if (!Loading) Edit(s => s.BezelMm = (double)_bezel.Value); };
        Add(_advancedCard, new SettingRow(L.T("Bords entre les écrans"), L.T("Image étendue : largeur en millimètres des deux bords réunis. L'image semble passer derrière."), _bezel));
        Add(_advancedCard, Row(Btn(L.T("Rétablir les valeurs par défaut"), () => Edit(s =>
        {
            var def = new WallpaperSurface();
            (s.Backdrop, s.BackdropColors, s.PhysicalSize, s.BezelMm) = (def.Backdrop, def.BackdropColors, def.PhysicalSize, def.BezelMm);
        }), glyph: Glyphs.Restore)));
        Add(root, _advancedCard);
        Mount(root);
    }

    public override string Key => "wallpaper";
    public override string Title => L.T("Fonds d'écran");
    public override string Glyph => "\uE771";

    private ToggleSwitch Toggle(Action<bool> changed, string accessible)
    {
        var c = new ToggleSwitch { AccessibleName = accessible };
        c.CheckedChanged += (_, _) => { if (!Loading) changed(c.Checked); };
        return c;
    }

    private ComboBox Choice(string accessible, string[] items, Action<int> changed)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = accessible };
        c.Items.AddRange(items);
        c.SelectedIndexChanged += (_, _) => { if (!Loading && c.SelectedIndex >= 0) changed(c.SelectedIndex); };
        return c;
    }

    private void Edit(Action<WallpaperSurface> change, bool? extend = null) => Cmd.EditWallpaper(_map.Chosen, extend ?? _extend.Checked, change);

    private async void Toggle(bool on)
    {
        if (!on) { Cmd.SetWallpaperEnabled(false); return; }
        _asking = true; // une page rechargée pendant la lecture ne remet pas l'interrupteur à zéro
        try
        {
            if ((await Ctx.Wallpaper.ReadAsync()).Managed && !IsDisposed && !Confirm(FindForm()!,
                    L.T("Windows change lui-même le fond d'écran (Windows à la une, ou une image par bureau virtuel).\nEn désactivant ensuite cette fonction, seule l'image actuelle pourra être remise.\n\nContinuer ?")))
                on = false;
            if (on) Cmd.SetWallpaperEnabled(true);
        }
        catch (Exception ex)
        {
            Log.Error("Lecture du fond d'écran", ex);
            if (!IsDisposed) ShowMessage(_msg, L.F("Le fond d'écran de Windows ne peut pas être lu : {0}", ex.Message), true);
        }
        finally { _asking = false; }
        if (!IsDisposed) Reload();
    }

    private void Browse()
    {
        using var dialog = new OpenFileDialog
        {
            Title = L.T("Choisissez l'image"), CheckFileExists = true,
            Filter = L.T("Images") + "|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.avif",
        };
        if (File.Exists(_file.Text)) dialog.InitialDirectory = Path.GetDirectoryName(_file.Text);
        if (dialog.ShowDialog(FindForm()) == DialogResult.OK) Edit(s => s.File = dialog.FileName);
    }

    public override bool Reveal(string text)
    {
        if (!Ctx.Config.Wallpaper.Enabled) return base.Reveal(L.T("Gérer les fonds d'écran"));
        if (!_showAdvanced) { _showAdvanced = true; Reload(); }
        return base.Reveal(text);
    }

    protected override void OnReload()
    {
        var cfg = Ctx.Config.Wallpaper;
        var service = Ctx.Wallpaper;
        var profile = cfg.Enabled ? cfg.Active() : null;
        bool locked = service.Locked;
        if (!_asking) _enabled.Checked = cfg.Enabled;
        _enabled.Enabled = !locked;
        _takeBack.Visible = cfg.Enabled && service.Released && !locked;

        if (locked) _msg.Show(L.T("L'administrateur de ce PC interdit de changer le fond d'écran."), InfoBar.Kind.Warning);
        else if (_takeBack.Visible) _msg.Show(L.T("Le fond d'écran a été changé hors de SplitScreen, qui n'y touche plus."), InfoBar.Kind.Warning);
        else if (cfg.Enabled && service.Problems.Count > 0) _msg.Show(string.Join("\n", service.Problems.Values.Distinct()), InfoBar.Kind.Error);
        else _msg.Text = "";

        _screensCard.Visible = _imageCard.Visible = profile is not null && !locked;
        _advancedCard.Visible = _imageCard.Visible && _showAdvanced;
        if (profile is null) return;

        // Les écrans d'une image étendue se choisissent ensemble.
        _map.SetData(Ctx.Engine.MonitorStates, id => WallpaperLogic.SurfaceOf(profile, id) is { Monitors.Count: > 1 } s ? s.Monitors : [id]);
        var chosen = _map.Chosen;
        var surface = chosen.Count > 0 ? WallpaperLogic.SurfaceOf(profile, chosen[0]) ?? new() : new();
        bool extended = chosen.Count > 1 && surface.Monitors.Count > 1 && chosen.All(surface.Monitors.Contains);
        _extend.Checked = extended;
        _extend.Enabled = chosen.Count > 1;
        _source.SelectedIndex = (int)surface.Source;
        bool image = surface.Source == WallpaperSource.Image;
        _fileRow.Visible = _fitRow.Visible = image;
        _file.Text = surface.File.Length > 0 ? surface.File : L.T("JPEG, PNG, BMP, GIF, TIFF, WebP ; HEIC et AVIF si Windows sait les ouvrir.");
        _colorsRow.Visible = !image;
        _colors.Set(surface.Colors, surface.Source == WallpaperSource.Gradient);
        _fit.SelectedIndex = (int)surface.Fit;
        _advanced.Text = _showAdvanced ? L.T("Masquer les réglages avancés") : L.T("Afficher les réglages avancés");
        _backdrop.SelectedIndex = (int)surface.Backdrop;
        _backdrop.Enabled = image;
        _backdropColorsRow.Visible = image && surface.Backdrop is WallpaperBackdrop.Color or WallpaperBackdrop.Gradient;
        _backdropColors.Set(surface.BackdropColors, surface.Backdrop == WallpaperBackdrop.Gradient);
        _physical.Checked = surface.PhysicalSize;
        _physical.Enabled = extended && Ctx.Engine.MonitorStates.Where(m => chosen.Contains(m.Id)).All(m => m.Info is { MmWidth: > 0, MmHeight: > 0 });
        _bezel.Enabled = extended;
        if (!_bezel.Focused) _bezel.Value = (decimal)Math.Clamp(surface.BezelMm, 0, 200);
        RenderPreview();
    }

    /// <summary>Recompose l'aperçu en arrière-plan, avec le même code que l'image finale.</summary>
    private async void RenderPreview()
    {
        if (_rendering) { _again = true; return; }
        _rendering = true;
        try
        {
            do
            {
                _again = false;
                if (Ctx.Config.Wallpaper is not { Enabled: true } cfg || cfg.Active() is not { } profile || IsDisposed) return;
                var plans = WallpaperLogic.Plan(profile, Ctx.Engine.MonitorStates.OrderByDescending(m => m.Info.IsPrimary)
                    .Select(m => new WallpaperScreen(m.Id, m.Info.Bounds, m.Info.Dpi, m.Info.MmWidth, m.Info.MmHeight)).ToList())
                    .Select(p => p with { Surface = p.Surface.For(p.Surface.Monitors) }).ToList(); // copie : la page modifie l'original
                var sizes = _map.PreviewSizes();
                var images = await Task.Run(() => Render(plans, sizes));
                if (IsDisposed) { foreach (var i in images.Values) i.Dispose(); return; }
                _map.SetPreviews(images);
            } while (_again);
        }
        catch (Exception ex) { Log.Error("Aperçu du fond d'écran", ex); }
        finally
        {
            _rendering = false;
            if (IsDisposed) DropSources([]);
        }
    }

    private Dictionary<string, Bitmap> Render(List<WallpaperPlan> plans, IReadOnlyDictionary<string, Size> sizes)
    {
        var files = plans.Where(p => p.Surface.Source == WallpaperSource.Image).Select(p => p.Surface.File).Distinct().ToList();
        DropSources(files);
        foreach (var f in files.Where(f => !_sources.ContainsKey(f)))
            try { _sources[f] = WallpaperComposer.Load(f, 1200); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { } // l'écran reste vide ; le service donne la raison
        var images = new Dictionary<string, Bitmap>();
        foreach (var p in plans)
        {
            SourceImage? source = null;
            if (!sizes.TryGetValue(p.MonitorId, out var size) || (p.Surface.Source == WallpaperSource.Image && !_sources.TryGetValue(p.Surface.File, out source))) continue;
            images[p.MonitorId] = WallpaperComposer.Draw(p, source, size.Width, size.Height);
        }
        return images;
    }

    private void DropSources(IReadOnlyCollection<string> keep)
    {
        foreach (var f in _sources.Keys.Except(keep, StringComparer.OrdinalIgnoreCase).ToList())
            if (_sources.Remove(f, out var old)) old.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && !_rendering) DropSources([]);
    }

    /// <summary>Une couleur, ou deux et un angle pour un dégradé.</summary>
    private sealed class ColorsEditor : FlowLayoutPanel
    {
        private readonly FluentButton _from, _to;
        private readonly NumericUpDown _angle;
        private bool _loading;

        public ColorsEditor(Action<Action<WallpaperColors>> edit)
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WrapContents = false;
            _from = Btn("", () => { if (Pick(_from!) is { } c) edit(x => x.From = c); }, L.T("Première couleur"));
            _to = Btn("", () => { if (Pick(_to!) is { } c) edit(x => x.To = c); }, L.T("Seconde couleur"));
            _angle = new NumericUpDown { Minimum = 0, Maximum = 359, Width = 70, Margin = new Padding(0, 4, 0, 0), AccessibleName = L.T("Angle du dégradé, en degrés") };
            _angle.ValueChanged += (_, _) => { if (!_loading) edit(x => x.Angle = (int)_angle.Value); };
            Controls.AddRange([_from, _to, _angle]);
        }

        public void Set(WallpaperColors c, bool gradient)
        {
            _loading = true;
            foreach (var (button, text) in new[] { (_from, c.From), (_to, c.To) })
                if (button.Text != text) { button.Text = text; button.Swatch = Color.FromArgb(255, Color.FromArgb(WallpaperLogic.Rgb(text))); }
            if (!_angle.Focused) _angle.Value = Math.Clamp(c.Angle, 0, 359);
            _to.Visible = _angle.Visible = gradient;
            _loading = false;
        }

        private string? Pick(FluentButton button)
        {
            using var dialog = new ColorDialog { FullOpen = true, Color = button.Swatch ?? Color.Black };
            return dialog.ShowDialog(FindForm()) == DialogResult.OK ? $"#{dialog.Color.ToArgb() & 0xFFFFFF:X6}" : null;
        }
    }
}

/// <summary>
/// Carte des écrans avec l'aperçu de leur fond. Clic ou flèches : choisir un écran ; Ctrl+clic, ou Ctrl+flèches puis
/// Espace : en ajouter ou en retirer.
/// </summary>
internal sealed class WallpaperMap : Control
{
    private IReadOnlyList<MonitorState> _monitors = [];
    private Func<string, IReadOnlyList<string>> _group = id => [id];
    private readonly List<string> _chosen = new();
    private Dictionary<string, Bitmap> _previews = new();
    private int _focus;

    public WallpaperMap()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.List;
        AccessibleName = L.T("Carte des écrans");
    }

    public event Action? SelectionChanged;

    /// <summary>Écrans choisis, dans l'ordre du choix ; au moins un dès qu'il y a des écrans.</summary>
    public IReadOnlyList<string> Chosen => _chosen;

    /// <param name="group">Écrans choisis avec un écran donné (image étendue).</param>
    public void SetData(IReadOnlyList<MonitorState> monitors, Func<string, IReadOnlyList<string>> group)
    {
        _monitors = monitors.OrderBy(m => m.Info.Number).ToList();
        _group = group;
        _chosen.RemoveAll(id => _monitors.All(m => m.Id != id));
        _focus = Math.Clamp(_focus, 0, Math.Max(0, _monitors.Count - 1));
        if (_chosen.Count == 0 && _monitors.Count > 0) _chosen.AddRange(Present(_monitors[_focus].Id));
        Describe();
        Invalidate();
    }

    private IEnumerable<string> Present(string id) => _group(id).Where(g => _monitors.Any(m => m.Id == g));

    public void Choose(IEnumerable<string> ids)
    {
        _chosen.Clear();
        _chosen.AddRange(ids);
        Changed();
    }

    private void Toggle(string id)
    {
        if (!_chosen.Contains(id)) _chosen.Add(id);
        else if (_chosen.Count > 1) _chosen.Remove(id);
        Changed();
    }

    private void Changed()
    {
        Describe();
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.Focus, 0);
        SelectionChanged?.Invoke();
    }

    private void Describe() =>
        AccessibleDescription = L.F("Écrans choisis : {0}", string.Join(", ", _monitors.Where(m => _chosen.Contains(m.Id)).Select(m => m.Info.Number)));

    private int CaptionHeight => Theme.Small.Height + LogicalToDeviceUnits(6);

    private PreviewTransform Transform() => PreviewTransform.Fit(_monitors.Select(m => m.Info.Bounds), Width, Height - CaptionHeight, LogicalToDeviceUnits(8));

    private Rectangle Area(PreviewTransform t, MonitorState m)
    {
        var r = t.Apply(m.Info.Bounds);
        int gap = LogicalToDeviceUnits(3);
        return Rectangle.FromLTRB(r.Left + gap, r.Top + gap, Math.Max(r.Left + gap + 1, r.Right - gap), Math.Max(r.Top + gap + 1, r.Bottom - gap));
    }

    public IReadOnlyDictionary<string, Size> PreviewSizes()
    {
        var t = Transform();
        return _monitors.ToDictionary(m => m.Id, m => Area(t, m).Size);
    }

    public void SetPreviews(Dictionary<string, Bitmap> previews)
    {
        foreach (var b in _previews.Values) b.Dispose();
        _previews = previews;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_monitors.Count == 0) return;
        var t = Transform();
        for (int i = 0; i < _monitors.Count; i++)
        {
            var m = _monitors[i];
            var r = Area(t, m);
            bool chosen = _chosen.Contains(m.Id);
            if (_previews.TryGetValue(m.Id, out var preview)) g.DrawImage(preview, r);
            else using (var fill = new SolidBrush(Theme.ScreenFill)) g.FillRectangle(fill, r);
            using (var border = new Pen(chosen ? Theme.AccentText : Theme.Border, LogicalToDeviceUnits(chosen ? 3 : 1))) g.DrawRectangle(border, r);
            if (Focused && ShowFocusCues && i == _focus)
            {
                var inner = Rectangle.Inflate(r, -LogicalToDeviceUnits(4), -LogicalToDeviceUnits(4));
                using var ring = new Pen(Theme.Text, LogicalToDeviceUnits(2));
                g.DrawRectangle(ring, inner);
            }
            var caption = new Rectangle(r.Left, r.Bottom + LogicalToDeviceUnits(4), r.Width, CaptionHeight);
            TextRenderer.DrawText(g, L.F("Écran {0}", m.Info.Number), chosen ? Theme.SmallBold : Theme.Small, caption, chosen ? Theme.AccentText : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var t = Transform();
        int i = _monitors.ToList().FindIndex(m => Area(t, m).Contains(e.Location));
        if (i < 0) return;
        _focus = i;
        if ((ModifierKeys & Keys.Control) != 0) Toggle(_monitors[i].Id);
        else Choose(Present(_monitors[i].Id).ToList());
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Space || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_monitors.Count == 0) return;
        if (e.KeyCode == Keys.Space) { Toggle(_monitors[_focus].Id); return; }
        int step = e.KeyCode is Keys.Right or Keys.Down ? 1 : e.KeyCode is Keys.Left or Keys.Up ? -1 : 0;
        if (step == 0) return;
        _focus = (_focus + step + _monitors.Count) % _monitors.Count;
        if (e.Control) Invalidate();
        else Choose(Present(_monitors[_focus].Id).ToList());
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) foreach (var b in _previews.Values) b.Dispose();
        base.Dispose(disposing);
    }
}
